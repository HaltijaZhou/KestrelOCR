#pragma warning disable CA1416
using PDFtoImage;
using SkiaSharp;

namespace Kestrel.Ocr.Imaging;

public static class PdfPageRenderer
{
    internal static readonly Lock PdfiumLock = new();

    public static int GetPageCount(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException($"PDF file not found: {pdfPath}", pdfPath);
        }

        lock (PdfiumLock)
        {
            using var stream = File.OpenRead(pdfPath);
            return Conversion.GetPageCount(stream, leaveOpen: false);
        }
    }

    public static int GetPageCount(byte[] pdfBytes)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);

        lock (PdfiumLock)
        {
            using var stream = new MemoryStream(pdfBytes, writable: false);
            return Conversion.GetPageCount(stream, leaveOpen: false);
        }
    }

    public static SKBitmap RenderPage(string pdfPath, int pageIndex, int dpi = 200)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException($"PDF file not found: {pdfPath}", pdfPath);
        }

        if (pageIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        var clampedDpi = Math.Clamp(dpi, 72, 600);
        lock (PdfiumLock)
        {
            using var stream = File.OpenRead(pdfPath);
            return Conversion.ToImage(
                stream,
                page: pageIndex,
                leaveOpen: false,
                options: new RenderOptions(Dpi: clampedDpi));
        }
    }

    public static SKBitmap RenderPage(byte[] pdfBytes, int pageIndex, int dpi = 200)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pageIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        var clampedDpi = Math.Clamp(dpi, 72, 600);
        lock (PdfiumLock)
        {
            using var stream = new MemoryStream(pdfBytes, writable: false);
            return Conversion.ToImage(
                stream,
                page: pageIndex,
                leaveOpen: false,
                options: new RenderOptions(Dpi: clampedDpi));
        }
    }
}
