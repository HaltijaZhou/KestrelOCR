using ClosedXML.Excel;
using Kestrel.Core.Export;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Export;

public class InvoiceExcelExporterTests
{
    [Fact]
    public void Export_WritesSummaryAndItemSheets_AndHighlightsFailedValidation()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelInvoiceExport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var outputPath = Path.Combine(tempDir, "invoices.xlsx");
            var validRecord = new InvoiceRecord
            {
                InvoiceType = "电子发票（普通发票）",
                InvoiceNumber = "00000000000000000006",
                IssueDate = "2026-11-20",
                BuyerName = "测试买方公司",
                SellerName = "测试卖方公司",
                TotalAmount = 100.00m,
                TotalTax = 6.00m,
                TotalWithTax = 106.00m,
                Items =
                [
                    new InvoiceItem { Name = "*软件服务*技术支持", Amount = 100.00m, TaxRate = "6%", TaxAmount = 6.00m }
                ]
            };

            var invalidRecord = new InvoiceRecord
            {
                InvoiceType = "增值税专用发票",
                InvoiceCode = "031002100111",
                InvoiceNumber = "12345678",
                TotalAmount = 200.00m,
                TotalTax = 26.00m,
                TotalWithTax = 250.00m,
                ValidationIssues =
                [
                    new ValidationIssue("TotalWithTax", "价税合计与金额+税额不一致", ValidationSeverity.Error)
                ]
            };

            InvoiceExcelExporter.Export([validRecord, invalidRecord], outputPath);

            Assert.True(File.Exists(outputPath));
            using var wb = new XLWorkbook(outputPath);
            Assert.True(wb.Worksheets.Contains("发票汇总"));
            Assert.True(wb.Worksheets.Contains("货物明细"));

            var summary = wb.Worksheet("发票汇总");
            Assert.Equal(106.00, summary.Cell(2, 12).GetDouble(), 2);
            Assert.Equal("正常", summary.Cell(2, 13).GetString());
            Assert.Equal("校验失败", summary.Cell(3, 13).GetString());
            Assert.Equal(XLColor.FromHtml("#FCE4E4"), summary.Cell(3, 1).Style.Fill.BackgroundColor);

            var items = wb.Worksheet("货物明细");
            Assert.Equal("*软件服务*技术支持", items.Cell(2, 4).GetString());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Export_PreservesHighPrecisionUnitPrice_TextInvoiceNumberFormat_AndCjkColumnWidths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelInvoiceLayout_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var outputPath = Path.Combine(tempDir, "layout.xlsx");
            var record = new InvoiceRecord
            {
                InvoiceType = "电子发票（增值税专用发票）",
                InvoiceNumber = "00000000000000000003",
                IssueDate = "2026-10-22",
                BuyerName = "示例购买方有限公司",
                BuyerTaxId = "91320000MA00000003",
                SellerName = "示例销售方有限公司",
                SellerTaxId = "91320000MA00000004",
                TotalAmount = 106226.54m,
                TotalTax = 13809.46m,
                TotalWithTax = 120036.00m,
                Remarks = "工程名称：示例工程，工程地点：示例地点",
                Items =
                [
                    new InvoiceItem
                    {
                        Name = "*黑色金属冶炼压延品*螺纹钢HRB400E",
                        Specification = "22*9",
                        Unit = "吨",
                        Quantity = 12.23m,
                        UnitPrice = 2858.41431558839m,
                        Amount = 34958.41m,
                        TaxRate = "13%",
                        TaxAmount = 4544.59m
                    }
                ]
            };

            InvoiceExcelExporter.Export([record], outputPath);

            using var wb = new XLWorkbook(outputPath);
            var summary = wb.Worksheet("发票汇总");
            Assert.Equal("@", summary.Cell(2, 4).Style.NumberFormat.Format);
            Assert.True(summary.Column(2).Width >= 26, $"发票类型列过窄: {summary.Column(2).Width}");
            Assert.True(summary.Column(6).Width >= 24, $"购买方名称列过窄: {summary.Column(6).Width}");
            Assert.True(summary.Column(10).Width >= 14, $"合计金额列过窄: {summary.Column(10).Width}");
            Assert.True(summary.Column(12).Width >= 14, $"价税合计列过窄: {summary.Column(12).Width}");

            var items = wb.Worksheet("货物明细");
            Assert.Equal("@", items.Cell(2, 2).Style.NumberFormat.Format);
            Assert.Equal("@", items.Cell(2, 5).Style.NumberFormat.Format);
            Assert.Equal("2858.41431558839", items.Cell(2, 8).GetFormattedString());
            Assert.True(items.Column(4).Width >= 34, $"货物名称列过窄: {items.Column(4).Width}");
            Assert.True(items.Column(7).Width >= 12, $"数量列过窄: {items.Column(7).Width}");
            Assert.True(items.Column(8).Width >= 20, $"单价列过窄: {items.Column(8).Width}");
            Assert.True(items.Column(9).Width >= 14, $"金额列过窄: {items.Column(9).Width}");
            Assert.True(items.Column(11).Width >= 14, $"税额列过窄: {items.Column(11).Width}");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
