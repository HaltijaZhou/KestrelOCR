using ClosedXML.Excel;
using Kestrel.Core.Export;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Export;

public class TableExcelExporterTests
{
    [Fact]
    public void ExportMergedWorkbook_WritesMergedCells_AndHandlesDuplicateSheetNames()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelTableExport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var outputPath = Path.Combine(tempDir, "merged.xlsx");
            var grid = new TableGrid
            {
                TotalRows = 2,
                TotalCols = 2,
                Cells =
                [
                    new TableCell { RowIndex = 0, ColIndex = 0, RowSpan = 1, ColSpan = 2, Text = "总标题" },
                    new TableCell { RowIndex = 1, ColIndex = 0, RowSpan = 1, ColSpan = 1, Text = "项目" },
                    new TableCell { RowIndex = 1, ColIndex = 1, RowSpan = 1, ColSpan = 1, Text = "金额" }
                ]
            };

            TableExcelExporter.ExportMergedWorkbook(
            [
                ("报价单:2026/11", grid),
                ("报价单:2026/11", grid)
            ], outputPath);

            using var wb = new XLWorkbook(outputPath);
            Assert.Equal(2, wb.Worksheets.Count);

            var ws1 = wb.Worksheet(1);
            Assert.True(ws1.Cell(1, 1).IsMerged());
            Assert.Equal("总标题", ws1.Cell(1, 1).GetString());
            Assert.Equal("金额", ws1.Cell(2, 2).GetString());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExportTable_ClampsOutOfBoundsMergeSpans()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelTableClamp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var outputPath = Path.Combine(tempDir, "clamped.xlsx");
            var dirtyGrid = new TableGrid
            {
                TotalRows = 3,
                TotalCols = 3,
                Cells =
                [
                    new TableCell { RowIndex = 0, ColIndex = 0, RowSpan = 99, ColSpan = 50, Text = "越界单元格" },
                    new TableCell { RowIndex = 5, ColIndex = 5, RowSpan = 2, ColSpan = 2, Text = "完全越界" }
                ]
            };

            TableExcelExporter.ExportMergedWorkbook([("Clamped", dirtyGrid)], outputPath);

            using var wb = new XLWorkbook(outputPath);
            var ws = wb.Worksheet(1);
            var merged = ws.MergedRanges.Single();
            Assert.Equal("A1:C3", merged.RangeAddress.ToStringRelative());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
