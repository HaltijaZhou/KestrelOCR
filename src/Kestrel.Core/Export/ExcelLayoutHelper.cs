using ClosedXML.Excel;

namespace Kestrel.Core.Export;

internal static class ExcelLayoutHelper
{
    /// <summary>
    /// Computes Excel column widths with accurate CJK / full-width character metrics.
    /// ClosedXML's built-in AdjustToContents relies on Calibri glyph widths, which
    /// severely underestimates Chinese text (~50% too narrow) and frequently causes
    /// numeric columns to render as "#####" in Microsoft Excel / WPS Office.
    /// </summary>
    public static void AutoFitColumnsCjkAware(
        IXLWorksheet ws,
        int totalCols,
        double minWidth = 8.0,
        double maxWidth = 65.0,
        IReadOnlyDictionary<int, double>? minColumnWidths = null)
    {
        if (totalCols <= 0)
        {
            return;
        }

        var usedRange = ws.RangeUsed();
        var lastRow = usedRange?.RangeAddress.LastAddress.RowNumber ?? 0;

        for (var col = 1; col <= totalCols; col++)
        {
            var requiredWidth = minWidth;
            if (minColumnWidths is not null && minColumnWidths.TryGetValue(col, out var floor))
            {
                requiredWidth = Math.Max(requiredWidth, floor);
            }

            for (var row = 1; row <= lastRow; row++)
            {
                var cell = ws.Cell(row, col);

                // Skip multi-column merged spans so a wide banner does not bloat column 1
                if (cell.IsMerged())
                {
                    var merged = cell.MergedRange();
                    if (merged is not null && merged.ColumnCount() > 1)
                    {
                        continue;
                    }
                }

                var display = GetCellDisplayText(cell);
                if (string.IsNullOrEmpty(display))
                {
                    continue;
                }

                var isBold = cell.Style.Font.Bold;
                var longestLineWidth = MeasureMultilineDisplayWidth(display, isBold);
                // Add generous Excel cell padding so numeric cells never collapse to "#####"
                var candidate = longestLineWidth + 4.0;
                if (candidate > requiredWidth)
                {
                    requiredWidth = candidate;
                }
            }

            ws.Column(col).Width = Math.Clamp(Math.Ceiling(requiredWidth * 2.0) / 2.0, minWidth, maxWidth);
        }
    }

    private static string GetCellDisplayText(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        try
        {
            var formatted = cell.GetFormattedString();
            if (!string.IsNullOrEmpty(formatted))
            {
                return formatted;
            }
        }
        catch
        {
            // Fall back to raw string representation
        }

        return cell.GetString();
    }

    private static double MeasureMultilineDisplayWidth(string text, bool isBold)
    {
        var maxLine = 0.0;
        var current = 0.0;

        foreach (var ch in text)
        {
            if (ch is '\r' or '\n')
            {
                if (current > maxLine) maxLine = current;
                current = 0.0;
                continue;
            }

            current += IsWideChar(ch) ? 2.2 : 1.15;
        }

        if (current > maxLine)
        {
            maxLine = current;
        }

        return isBold ? maxLine * 1.08 : maxLine;
    }

    private static bool IsWideChar(char ch) =>
        ch >= 0x1100 && (
            (ch >= 0x2E80 && ch <= 0xA4CF) || // CJK Radicals, Ideographs, Hiragana, Katakana, Bopomofo
            (ch >= 0xAC00 && ch <= 0xD7AF) || // Hangul Syllables
            (ch >= 0xF900 && ch <= 0xFAFF) || // CJK Compatibility Ideographs
            (ch >= 0xFE10 && ch <= 0xFE6F) || // CJK Compatibility Forms
            (ch >= 0xFF01 && ch <= 0xFF60) || // Fullwidth ASCII variants
            (ch >= 0xFFE0 && ch <= 0xFFE6));  // Fullwidth symbols
}
