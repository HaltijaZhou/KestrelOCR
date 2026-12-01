using System.Text.RegularExpressions;
using Kestrel.Core.Models;

namespace Kestrel.Ocr.Tables;

public sealed record SlaRawCell(
    int RowIndex,
    int ColIndex,
    int RowSpan,
    int ColSpan,
    BoundingBox Bounds);

public sealed record SlaRawTable(
    int TotalRows,
    int TotalCols,
    IReadOnlyList<SlaRawCell> Cells,
    IReadOnlyList<string> HtmlTokens);

public static partial class SlaHtmlDecoder
{
    [GeneratedRegex(@"colspan\s*=\s*""?(\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex ColSpanRegex();

    [GeneratedRegex(@"rowspan\s*=\s*""?(\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex RowSpanRegex();

    public static IReadOnlyList<string> LoadVocab(string dictPath, bool mergeNoSpanStructure = false)
    {
        if (!File.Exists(dictPath))
        {
            throw new FileNotFoundException("Table structure dictionary not found.", dictPath);
        }

        var lines = File.ReadAllLines(dictPath)
            .Select(l => l.TrimEnd('\r', '\n'))
            .Where(l => l.Length > 0)
            .ToList();

        return BuildVocab(lines, mergeNoSpanStructure);
    }

    public static IReadOnlyList<string> LoadVocabFromMetadata(string characterMetadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(characterMetadata);

        var lines = characterMetadata
            .Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToList();

        return BuildVocab(lines, mergeNoSpanStructure: false);
    }

    public static IReadOnlyList<string> BuildVocab(IEnumerable<string> rawTokens, bool mergeNoSpanStructure = false)
    {
        ArgumentNullException.ThrowIfNull(rawTokens);

        var lines = rawTokens
            .Select(l => l.TrimEnd('\r', '\n'))
            .Where(l => l.Length > 0)
            .ToList();

        if (mergeNoSpanStructure)
        {
            var hasMergedTd = lines.Any(l => l.Trim().Equals("<td></td>", StringComparison.OrdinalIgnoreCase));
            if (!hasMergedTd)
            {
                lines.RemoveAll(l => l.Trim().Equals("<td>", StringComparison.OrdinalIgnoreCase));
                lines.Add("<td></td>");
            }
        }

        var vocab = new List<string>(lines.Count + 2);
        if (lines.Count == 0 || !IsStartToken(lines[0]))
        {
            vocab.Add("sos");
        }

        vocab.AddRange(lines);

        if (!IsEndToken(vocab[^1]))
        {
            vocab.Add("eos");
        }

        return vocab;
    }

    public static SlaRawTable Decode(
        ReadOnlySpan<int> tokenIds,
        ReadOnlySpan<float> bboxPreds,
        int imgWidth,
        int imgHeight,
        IReadOnlyList<string> vocab,
        int bboxStride = 8)
    {
        ArgumentNullException.ThrowIfNull(vocab);
        if (imgWidth <= 0) imgWidth = 1;
        if (imgHeight <= 0) imgHeight = 1;
        if (bboxStride is not (4 or 8)) bboxStride = 8;

        var cells = new List<SlaRawCell>();
        var htmlTokens = new List<string>(tokenIds.Length);
        var occupied = new HashSet<(int Row, int Col)>();

        var currentRow = -1;
        var currentCol = 0;
        var maxRow = 0;
        var maxCol = 0;

        var inTdTag = false;
        var pendingColSpan = 1;
        var pendingRowSpan = 1;
        var tdStartStep = -1;

        // Detect whether bboxPreds are normalized [0..1] or already pixel-scaled
        var isNormalized = true;
        for (var i = 0; i < bboxPreds.Length; i++)
        {
            if (Math.Abs(bboxPreds[i]) > 1.5f)
            {
                isNormalized = false;
                break;
            }
        }

        for (var step = 0; step < tokenIds.Length; step++)
        {
            var tokenId = tokenIds[step];
            if (tokenId < 0 || tokenId >= vocab.Count)
            {
                continue;
            }

            var token = vocab[tokenId];
            if (string.IsNullOrEmpty(token) || IsPadToken(token))
            {
                continue;
            }

            if (IsStartToken(token))
            {
                continue;
            }

            if (IsEndToken(token))
            {
                break;
            }

            htmlTokens.Add(token);
            var trimmed = token.Trim();

            if (trimmed.Equals("<tr>", StringComparison.OrdinalIgnoreCase))
            {
                currentRow++;
                currentCol = 0;
                inTdTag = false;
                continue;
            }

            if (trimmed.Equals("<td>", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("<td></td>", StringComparison.OrdinalIgnoreCase))
            {
                if (currentRow < 0) currentRow = 0;
                currentCol = NextFreeColumn(occupied, currentRow, currentCol);

                var box = ExtractBoundingBox(bboxPreds, step, bboxStride, imgWidth, imgHeight, isNormalized);
                cells.Add(new SlaRawCell(currentRow, currentCol, 1, 1, box));
                occupied.Add((currentRow, currentCol));
                maxRow = Math.Max(maxRow, currentRow);
                maxCol = Math.Max(maxCol, currentCol);
                currentCol += 1;
                continue;
            }

            if (trimmed.Equals("<td", StringComparison.OrdinalIgnoreCase))
            {
                inTdTag = true;
                pendingColSpan = 1;
                pendingRowSpan = 1;
                tdStartStep = step;
                continue;
            }

            if (inTdTag)
            {
                var colMatch = ColSpanRegex().Match(token);
                if (colMatch.Success && int.TryParse(colMatch.Groups[1].Value, out var cs) && cs >= 1)
                {
                    pendingColSpan = cs;
                }

                var rowMatch = RowSpanRegex().Match(token);
                if (rowMatch.Success && int.TryParse(rowMatch.Groups[1].Value, out var rs) && rs >= 1)
                {
                    pendingRowSpan = rs;
                }

                if (trimmed.Equals(">", StringComparison.Ordinal))
                {
                    if (currentRow < 0) currentRow = 0;
                    currentCol = NextFreeColumn(occupied, currentRow, currentCol);

                    // PaddleOCR SLANet emits spanned cell coordinates at the "<td" step, not ">".
                    // Fall back to ">" only if "<td" has no box (e.g. legacy synthetic sequences).
                    var box = tdStartStep >= 0
                        ? ExtractBoundingBox(bboxPreds, tdStartStep, bboxStride, imgWidth, imgHeight, isNormalized)
                        : new BoundingBox(0f, 0f, 0f, 0f);
                    if (box.IsEmpty)
                    {
                        box = ExtractBoundingBox(bboxPreds, step, bboxStride, imgWidth, imgHeight, isNormalized);
                    }

                    cells.Add(new SlaRawCell(currentRow, currentCol, pendingRowSpan, pendingColSpan, box));

                    for (var r = currentRow; r < currentRow + pendingRowSpan; r++)
                    {
                        for (var c = currentCol; c < currentCol + pendingColSpan; c++)
                        {
                            occupied.Add((r, c));
                        }
                    }

                    maxRow = Math.Max(maxRow, currentRow + pendingRowSpan - 1);
                    maxCol = Math.Max(maxCol, currentCol + pendingColSpan - 1);
                    currentCol += pendingColSpan;
                    inTdTag = false;
                    tdStartStep = -1;
                }

                continue;
            }

            if (trimmed.Equals("</td>", StringComparison.OrdinalIgnoreCase))
            {
                inTdTag = false;
            }
        }

        if (cells.Count == 0)
        {
            return new SlaRawTable(0, 0, [], htmlTokens);
        }

        return new SlaRawTable(maxRow + 1, maxCol + 1, cells, htmlTokens);
    }

    private static int NextFreeColumn(HashSet<(int Row, int Col)> occupied, int row, int startCol)
    {
        var col = startCol;
        while (occupied.Contains((row, col)))
        {
            col++;
        }

        return col;
    }

    private static BoundingBox ExtractBoundingBox(
        ReadOnlySpan<float> bboxPreds,
        int step,
        int stride,
        int imgWidth,
        int imgHeight,
        bool isNormalized)
    {
        var offset = step * stride;
        if (offset < 0 || offset + stride > bboxPreds.Length)
        {
            return new BoundingBox(0f, 0f, 0f, 0f);
        }

        var scaleX = isNormalized ? imgWidth : 1f;
        var scaleY = isNormalized ? imgHeight : 1f;

        if (stride == 4)
        {
            var x1 = Math.Clamp(bboxPreds[offset] * scaleX, 0f, imgWidth);
            var y1 = Math.Clamp(bboxPreds[offset + 1] * scaleY, 0f, imgHeight);
            var x2 = Math.Clamp(bboxPreds[offset + 2] * scaleX, 0f, imgWidth);
            var y2 = Math.Clamp(bboxPreds[offset + 3] * scaleY, 0f, imgHeight);
            var left = Math.Min(x1, x2);
            var top = Math.Min(y1, y2);
            return new BoundingBox(left, top, Math.Max(0f, Math.Max(x1, x2) - left), Math.Max(0f, Math.Max(y1, y2) - top));
        }

        // 8-point polygon [x0, y0, x1, y1, x2, y2, x3, y3]
        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;

        for (var i = 0; i < 4; i++)
        {
            var px = Math.Clamp(bboxPreds[offset + (i * 2)] * scaleX, 0f, imgWidth);
            var py = Math.Clamp(bboxPreds[offset + (i * 2) + 1] * scaleY, 0f, imgHeight);
            if (px < minX) minX = px;
            if (py < minY) minY = py;
            if (px > maxX) maxX = px;
            if (py > maxY) maxY = py;
        }

        return new BoundingBox(minX, minY, Math.Max(0f, maxX - minX), Math.Max(0f, maxY - minY));
    }

    private static bool IsStartToken(string token) =>
        token.Equals("sos", StringComparison.OrdinalIgnoreCase)
        || token.Equals("<sos>", StringComparison.OrdinalIgnoreCase)
        || token.Equals("<s>", StringComparison.OrdinalIgnoreCase);

    private static bool IsEndToken(string token) =>
        token.Equals("eos", StringComparison.OrdinalIgnoreCase)
        || token.Equals("<eos>", StringComparison.OrdinalIgnoreCase)
        || token.Equals("</s>", StringComparison.OrdinalIgnoreCase);

    private static bool IsPadToken(string token) =>
        token.Equals("pad", StringComparison.OrdinalIgnoreCase)
        || token.Equals("<pad>", StringComparison.OrdinalIgnoreCase);
}
