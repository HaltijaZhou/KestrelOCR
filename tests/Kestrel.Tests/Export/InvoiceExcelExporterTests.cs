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
}
