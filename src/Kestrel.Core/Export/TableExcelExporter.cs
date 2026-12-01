using ClosedXML.Excel;
using Kestrel.Core.Models;

namespace Kestrel.Core.Export;

public static class TableExcelExporter
{
    private static readonly char[] InvalidSheetChars = [':', '\\', '/', '?', '*', '[', ']'];
    private static readonly char[] InvalidFileChars = Path.GetInvalidFileNameChars();

    public static void ExportMergedWorkbook(
        IReadOnlyList<(string SheetName, TableGrid Grid)> sheets,
        string outputPath)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var workbook = new XLWorkbook();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (sheets.Count == 0)
        {
            workbook.Worksheets.Add("Sheet1");
        }
        else
        {
            foreach (var (rawName, grid) in sheets)
            {
                var safeName = MakeUniqueSheetName(rawName, usedNames);
                var ws = workbook.Worksheets.Add(safeName);
                WriteTableGrid(ws, grid);
            }
        }

        workbook.SaveAs(outputPath);
    }

    public static IReadOnlyList<string> ExportSeparateWorkbooks(
        IReadOnlyList<(string FileNameBase, TableGrid Grid)> tables,
        string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        Directory.CreateDirectory(outputDirectory);

        var outputs = new List<string>(tables.Count);
        var usedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawBase, grid) in tables)
        {
            var sanitized = SanitizeFileName(string.IsNullOrWhiteSpace(rawBase) ? "Table" : rawBase);
            var candidate = sanitized;
            var suffix = 2;
            while (!usedFiles.Add(candidate))
            {
                candidate = $"{sanitized}_{suffix++}";
            }

            var path = Path.Combine(outputDirectory, candidate + ".xlsx");
            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add(MakeUniqueSheetName(candidate, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
            WriteTableGrid(ws, grid);
            workbook.SaveAs(path);
            outputs.Add(path);
        }

        return outputs;
    }

    public static void WriteTableGrid(IXLWorksheet ws, TableGrid grid)
    {
        ArgumentNullException.ThrowIfNull(ws);
        ArgumentNullException.ThrowIfNull(grid);

        if (grid.TotalRows <= 0 || grid.TotalCols <= 0 || grid.Cells.Count == 0)
        {
            return;
        }

        var occupied = new bool[grid.TotalRows, grid.TotalCols];

        foreach (var cell in grid.Cells.OrderBy(c => c.RowIndex).ThenBy(c => c.ColIndex))
        {
            if (cell.RowIndex < 0 || cell.ColIndex < 0 ||
                cell.RowIndex >= grid.TotalRows || cell.ColIndex >= grid.TotalCols)
            {
                continue;
            }

            // Clamp spans strictly inside grid bounds (Review Focus #5)
            var clampedRowSpan = Math.Clamp(cell.RowSpan, 1, grid.TotalRows - cell.RowIndex);
            var clampedColSpan = Math.Clamp(cell.ColSpan, 1, grid.TotalCols - cell.ColIndex);

            // Shrink span if it collides with an already-occupied merged cell
            var safeRowSpan = 0;
            for (var dr = 0; dr < clampedRowSpan; dr++)
            {
                if (occupied[cell.RowIndex + dr, cell.ColIndex])
                {
                    break;
                }

                safeRowSpan++;
            }

            if (safeRowSpan == 0)
            {
                continue;
            }

            var safeColSpan = clampedColSpan;
            for (var dr = 0; dr < safeRowSpan; dr++)
            {
                for (var dc = 0; dc < safeColSpan; dc++)
                {
                    if (occupied[cell.RowIndex + dr, cell.ColIndex + dc])
                    {
                        safeColSpan = dc;
                        break;
                    }
                }
            }

            if (safeColSpan <= 0)
            {
                continue;
            }

            for (var dr = 0; dr < safeRowSpan; dr++)
            {
                for (var dc = 0; dc < safeColSpan; dc++)
                {
                    occupied[cell.RowIndex + dr, cell.ColIndex + dc] = true;
                }
            }

            var excelRow = cell.RowIndex + 1;
            var excelCol = cell.ColIndex + 1;
            var xlCell = ws.Cell(excelRow, excelCol);
            xlCell.Value = cell.Text ?? string.Empty;
            xlCell.Style.Alignment.WrapText = true;
            xlCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

            if (safeRowSpan > 1 || safeColSpan > 1)
            {
                var range = ws.Range(
                    excelRow,
                    excelCol,
                    excelRow + safeRowSpan - 1,
                    excelCol + safeColSpan - 1);
                range.Merge();
            }
        }

        var fullRange = ws.Range(1, 1, grid.TotalRows, grid.TotalCols);
        fullRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        fullRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

        ExcelLayoutHelper.AutoFitColumnsCjkAware(ws, grid.TotalCols, minWidth: 8, maxWidth: 65);
    }

    private static string MakeUniqueSheetName(string rawName, HashSet<string> usedNames)
    {
        var cleaned = new string((rawName ?? string.Empty)
            .Select(ch => InvalidSheetChars.Contains(ch) ? '_' : ch)
            .ToArray()).Trim();

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "Sheet";
        }

        if (cleaned.Length > 31)
        {
            cleaned = cleaned[..31];
        }

        if (usedNames.Add(cleaned))
        {
            return cleaned;
        }

        var index = 2;
        while (true)
        {
            var suffix = $" ({index++})";
            var maxBaseLen = Math.Max(1, 31 - suffix.Length);
            var basePart = cleaned.Length > maxBaseLen ? cleaned[..maxBaseLen] : cleaned;
            var candidate = basePart + suffix;
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Select(ch => InvalidFileChars.Contains(ch) ? '_' : ch)
            .ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Table" : cleaned;
    }
}
