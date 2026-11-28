using System.Runtime.InteropServices;
using System.Text;
using Kestrel.Core.Models;

namespace Kestrel.Ocr.Imaging;

public static class PdfTextExtractor
{
    private static bool _libraryInitialized;

    public static IReadOnlyList<OcrTextBlock> ExtractPageBlocks(
        string pdfPath,
        int pageIndex,
        int targetImageWidth,
        int targetImageHeight)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException($"PDF file not found: {pdfPath}", pdfPath);
        }

        var bytes = File.ReadAllBytes(pdfPath);
        return ExtractPageBlocks(bytes, pageIndex, targetImageWidth, targetImageHeight);
    }

    public static IReadOnlyList<OcrTextBlock> ExtractPageBlocks(
        byte[] pdfBytes,
        int pageIndex,
        int targetImageWidth,
        int targetImageHeight)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pageIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        if (pdfBytes.Length == 0 || targetImageWidth <= 0 || targetImageHeight <= 0)
        {
            return [];
        }

        List<PdfCharGlyph> glyphs;
        float pageWidthPt;
        float pageHeightPt;

        lock (PdfPageRenderer.PdfiumLock)
        {
            EnsureInitialized();

            var handle = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            nint doc = 0;
            nint page = 0;
            nint textPage = 0;
            try
            {
                doc = FPDF_LoadMemDocument(handle.AddrOfPinnedObject(), pdfBytes.Length, 0);
                if (doc == 0)
                {
                    return [];
                }

                page = FPDF_LoadPage(doc, pageIndex);
                if (page == 0)
                {
                    return [];
                }

                pageWidthPt = FPDF_GetPageWidthF(page);
                pageHeightPt = FPDF_GetPageHeightF(page);
                if (pageWidthPt <= 0f || pageHeightPt <= 0f)
                {
                    return [];
                }

                textPage = FPDFText_LoadPage(page);
                if (textPage == 0)
                {
                    return [];
                }

                var charCount = FPDFText_CountChars(textPage);
                if (charCount <= 0)
                {
                    return [];
                }

                glyphs = new List<PdfCharGlyph>(charCount);
                for (var i = 0; i < charCount; i++)
                {
                    var unicode = FPDFText_GetUnicode(textPage, i);
                    if (unicode == 0 || unicode > char.MaxValue)
                    {
                        continue;
                    }

                    var ch = (char)unicode;
                    if (char.IsWhiteSpace(ch) || char.IsControl(ch))
                    {
                        continue;
                    }

                    if (FPDFText_GetCharOrigin(textPage, i, out _, out var originY) == 0)
                    {
                        continue;
                    }

                    if (FPDFText_GetLooseCharBox(textPage, i, out var rect) == 0)
                    {
                        if (FPDFText_GetCharBox(textPage, i, out var left, out var right, out var bottom, out var top) == 0)
                        {
                            continue;
                        }

                        rect = new FsRectF((float)left, (float)top, (float)right, (float)bottom);
                    }

                    if (rect.Right <= rect.Left || rect.Top <= rect.Bottom)
                    {
                        continue;
                    }

                    var fontSize = (float)FPDFText_GetFontSize(textPage, i);
                    if (fontSize <= 0f)
                    {
                        fontSize = rect.Top - rect.Bottom;
                    }

                    var topDownTop = pageHeightPt - rect.Top;
                    var topDownBottom = pageHeightPt - rect.Bottom;
                    var topDownBaseline = pageHeightPt - (float)originY;

                    glyphs.Add(new PdfCharGlyph(
                        ch,
                        rect.Left,
                        rect.Right,
                        topDownTop,
                        topDownBottom,
                        topDownBaseline,
                        fontSize));
                }
            }
            finally
            {
                if (textPage != 0) FPDFText_ClosePage(textPage);
                if (page != 0) FPDF_ClosePage(page);
                if (doc != 0) FPDF_CloseDocument(doc);
                handle.Free();
            }
        }

        if (glyphs.Count == 0)
        {
            return [];
        }

        return BuildBlocks(glyphs, pageWidthPt, pageHeightPt, targetImageWidth, targetImageHeight);
    }

    public static bool HasUsableTextLayer(IReadOnlyList<OcrTextBlock> blocks, int minReadableChars = 6)
    {
        if (blocks.Count == 0)
        {
            return false;
        }

        var totalNonSpace = 0;
        var readable = 0;
        var suspicious = 0;

        foreach (var block in blocks)
        {
            foreach (var ch in block.Text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    continue;
                }

                totalNonSpace++;

                if (IsSuspiciousChar(ch))
                {
                    suspicious++;
                }
                else if (IsReadableChar(ch))
                {
                    readable++;
                }
            }
        }

        if (readable < minReadableChars || totalNonSpace == 0)
        {
            return false;
        }

        var suspiciousRatio = (double)suspicious / totalNonSpace;
        return suspiciousRatio <= 0.15;
    }

    public static IReadOnlyList<OcrTextBlock> TransformBlocks(
        IReadOnlyList<OcrTextBlock> blocks,
        int sourceWidth,
        int sourceHeight,
        int rotationDegrees,
        BoundingBox? cropNormalized = null)
    {
        if (blocks.Count == 0)
        {
            return [];
        }

        var normalizedDegrees = ((rotationDegrees % 360) + 360) % 360;
        var rotatedWidth = normalizedDegrees is 90 or 270 ? sourceHeight : sourceWidth;
        var rotatedHeight = normalizedDegrees is 90 or 270 ? sourceWidth : sourceHeight;

        var rotated = new List<OcrTextBlock>(blocks.Count);
        foreach (var blk in blocks)
        {
            var pts = blk.BoxPoints
                .Select(p => RotatePoint(p.X, p.Y, sourceWidth, sourceHeight, normalizedDegrees))
                .ToArray();
            var bounds = BoundingBox.FromPoints(pts);
            rotated.Add(new OcrTextBlock(blk.Text, blk.Confidence, pts, bounds));
        }

        if (cropNormalized is null)
        {
            return rotated;
        }

        var nx = Math.Clamp(cropNormalized.X, 0f, 1f);
        var ny = Math.Clamp(cropNormalized.Y, 0f, 1f);
        var nw = Math.Clamp(cropNormalized.Width, 0f, 1f - nx);
        var nh = Math.Clamp(cropNormalized.Height, 0f, 1f - ny);
        if (nw <= 0f || nh <= 0f)
        {
            return rotated;
        }

        var cropLeft = (float)Math.Clamp(Math.Floor(nx * rotatedWidth), 0, Math.Max(0, rotatedWidth - 1));
        var cropTop = (float)Math.Clamp(Math.Floor(ny * rotatedHeight), 0, Math.Max(0, rotatedHeight - 1));
        var cropWidth = (float)Math.Clamp(Math.Ceiling(nw * rotatedWidth), 1, rotatedWidth - cropLeft);
        var cropHeight = (float)Math.Clamp(Math.Ceiling(nh * rotatedHeight), 1, rotatedHeight - cropTop);
        var cropRect = new BoundingBox(cropLeft, cropTop, cropWidth, cropHeight);

        var cropped = new List<OcrTextBlock>();
        foreach (var blk in rotated)
        {
            if (!cropRect.ContainsPoint(blk.Bounds.CenterX, blk.Bounds.CenterY))
            {
                continue;
            }

            var shiftedPts = blk.BoxPoints
                .Select(p => (
                    Math.Clamp(p.X - cropLeft, 0f, cropWidth),
                    Math.Clamp(p.Y - cropTop, 0f, cropHeight)))
                .ToArray();
            var shiftedBounds = BoundingBox.FromPoints(shiftedPts);
            if (!shiftedBounds.IsEmpty)
            {
                cropped.Add(new OcrTextBlock(blk.Text, blk.Confidence, shiftedPts, shiftedBounds));
            }
        }

        return cropped;
    }

    public static IReadOnlyList<OcrTextBlock> MergeWithOcrFallback(
        IReadOnlyList<OcrTextBlock> pdfBlocks,
        IReadOnlyList<OcrTextBlock> ocrBlocks)
    {
        if (pdfBlocks.Count == 0)
        {
            return ocrBlocks;
        }

        if (ocrBlocks.Count == 0)
        {
            return pdfBlocks;
        }

        var merged = new List<OcrTextBlock>(pdfBlocks.Count + ocrBlocks.Count);
        merged.AddRange(pdfBlocks);

        foreach (var ocr in ocrBlocks)
        {
            if (string.IsNullOrWhiteSpace(ocr.Text) || ocr.Bounds.IsEmpty)
            {
                continue;
            }

            var coveredByPdf = false;
            foreach (var pdf in pdfBlocks)
            {
                var inter = ocr.Bounds.IntersectionArea(pdf.Bounds);
                if (inter <= 0f)
                {
                    continue;
                }

                var minArea = Math.Min(ocr.Bounds.Area, pdf.Bounds.Area);
                if (minArea > 0f && (inter / minArea) >= 0.35f)
                {
                    coveredByPdf = true;
                    break;
                }
            }

            if (!coveredByPdf)
            {
                merged.Add(ocr);
            }
        }

        return merged;
    }

    private static List<OcrTextBlock> BuildBlocks(
        List<PdfCharGlyph> glyphs,
        float pageWidthPt,
        float pageHeightPt,
        int targetImageWidth,
        int targetImageHeight)
    {
        var scaleX = targetImageWidth / pageWidthPt;
        var scaleY = targetImageHeight / pageHeightPt;

        // 1. Group glyphs into horizontal lines by font baseline proximity
        var orderedGlyphs = glyphs
            .OrderBy(g => g.BaselineY)
            .ThenBy(g => g.Left)
            .ToList();

        var lines = new List<List<PdfCharGlyph>>();
        foreach (var glyph in orderedGlyphs)
        {
            var placed = false;
            foreach (var line in lines)
            {
                var refGlyph = line[0];
                var minFont = Math.Max(6f, Math.Min(glyph.FontSize, refGlyph.FontSize));
                var tol = Math.Max(2.5f, minFont * 0.45f);
                if (Math.Abs(glyph.BaselineY - refGlyph.BaselineY) <= tol)
                {
                    line.Add(glyph);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                lines.Add([glyph]);
            }
        }

        // 2. Split each line into word/column segments by loose-box horizontal gap
        var blocks = new List<OcrTextBlock>();
        foreach (var line in lines)
        {
            line.Sort((a, b) => a.Left.CompareTo(b.Left));

            var segments = new List<List<PdfCharGlyph>>();
            var current = new List<PdfCharGlyph> { line[0] };

            for (var i = 1; i < line.Count; i++)
            {
                var prev = current[^1];
                var next = line[i];
                var gap = next.Left - prev.Right;
                var refFont = Math.Max(6f, Math.Max(prev.FontSize, next.FontSize));
                var splitThreshold = Math.Max(2.5f, refFont * 0.45f);

                if (gap > splitThreshold)
                {
                    segments.Add(current);
                    current = [next];
                }
                else
                {
                    current.Add(next);
                }
            }

            segments.Add(current);

            foreach (var seg in segments)
            {
                var text = BuildSegmentText(seg);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var minX = Math.Clamp(seg.Min(g => g.Left) * scaleX, 0f, targetImageWidth);
                var maxX = Math.Clamp(seg.Max(g => g.Right) * scaleX, 0f, targetImageWidth);
                var minY = Math.Clamp(seg.Min(g => g.Top) * scaleY, 0f, targetImageHeight);
                var maxY = Math.Clamp(seg.Max(g => g.Bottom) * scaleY, 0f, targetImageHeight);

                if (maxX <= minX || maxY <= minY)
                {
                    continue;
                }

                var bounds = new BoundingBox(minX, minY, maxX - minX, maxY - minY);
                (float X, float Y)[] pts =
                [
                    (minX, minY),
                    (maxX, minY),
                    (maxX, maxY),
                    (minX, maxY)
                ];

                blocks.Add(new OcrTextBlock(text, 1.0f, pts, bounds));
            }
        }

        return blocks;
    }

    private static string BuildSegmentText(List<PdfCharGlyph> seg)
    {
        var sb = new StringBuilder(seg.Count + 4);
        for (var i = 0; i < seg.Count; i++)
        {
            if (i > 0)
            {
                var prev = seg[i - 1];
                var curr = seg[i];
                var gap = curr.Left - prev.Right;
                var refFont = Math.Max(6f, Math.Max(prev.FontSize, curr.FontSize));
                if (gap > refFont * 0.22f && IsAsciiWordChar(prev.Char) && IsAsciiWordChar(curr.Char))
                {
                    sb.Append(' ');
                }
            }

            sb.Append(seg[i].Char);
        }

        return sb.ToString().Trim();
    }

    private static (float X, float Y) RotatePoint(float x, float y, int width, int height, int normalizedDegrees) =>
        normalizedDegrees switch
        {
            90 => (height - y, x),
            180 => (width - x, height - y),
            270 => (y, width - x),
            _ => (x, y)
        };

    private static bool IsAsciiWordChar(char ch) =>
        (ch >= '0' && ch <= '9') ||
        (ch >= 'A' && ch <= 'Z') ||
        (ch >= 'a' && ch <= 'z');

    private static bool IsReadableChar(char ch) =>
        char.IsLetterOrDigit(ch) || (ch >= '\u4E00' && ch <= '\u9FFF');

    private static bool IsSuspiciousChar(char ch) =>
        ch == '\uFFFD' || (ch >= '\uE000' && ch <= '\uF8FF');

    private static void EnsureInitialized()
    {
        if (!_libraryInitialized)
        {
            FPDF_InitLibrary();
            _libraryInitialized = true;
        }
    }

    private readonly record struct PdfCharGlyph(
        char Char,
        float Left,
        float Right,
        float Top,
        float Bottom,
        float BaselineY,
        float FontSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct FsRectF(float left, float top, float right, float bottom)
    {
        public float Left = left;
        public float Top = top;
        public float Right = right;
        public float Bottom = bottom;
    }

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_InitLibrary();

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDF_LoadMemDocument(nint dataBuf, int size, nint password);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_CloseDocument(nint document);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDF_LoadPage(nint document, int pageIndex);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_ClosePage(nint page);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern float FPDF_GetPageWidthF(nint page);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern float FPDF_GetPageHeightF(nint page);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDFText_LoadPage(nint page);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDFText_ClosePage(nint textPage);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDFText_CountChars(nint textPage);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint FPDFText_GetUnicode(nint textPage, int index);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern double FPDFText_GetFontSize(nint textPage, int index);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDFText_GetCharOrigin(nint textPage, int index, out double x, out double y);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDFText_GetCharBox(
        nint textPage,
        int index,
        out double left,
        out double right,
        out double bottom,
        out double top);

    [DllImport("pdfium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDFText_GetLooseCharBox(nint textPage, int index, out FsRectF rect);
}
