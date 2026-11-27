using Kestrel.Core.Invoices;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Invoices;

public class InvoiceParserTests
{
    private static OcrTextBlock MakeBlock(string text, float x, float y, float w = 180, float h = 22, float conf = 0.95f) =>
        new(text, conf, [(x, y), (x + w, y), (x + w, y + h), (x, y + h)], new BoundingBox(x, y, w, h));

    [Fact]
    public void Parse_ExtractsVatAndEInvoiceFields_AndLineItems()
    {
        var page = new DocumentPage { FilePath = "vat.png", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1000, 700), Label = "票据 #1" };

        var blocks = new[]
        {
            MakeBlock("电子发票（普通发票）", 360, 30, 280, 32),
            MakeBlock("发票号码：00000000000000000006", 680, 55, 260, 24),
            MakeBlock("开票日期：2026年11月20日", 680, 88, 240, 24),
            MakeBlock("购买方名称：示例购买方有限公司", 80, 140, 320, 24),
            MakeBlock("统一社会信用代码：91310000MA00000007", 80, 175, 340, 24),
            MakeBlock("销售方名称：示例销售方有限公司", 520, 140, 340, 24),
            MakeBlock("统一社会信用代码：91330000MA00000008", 520, 175, 340, 24),
            MakeBlock("项目名称", 60, 240, 120, 20),
            MakeBlock("金额", 580, 240, 80, 20),
            MakeBlock("税率", 700, 240, 60, 20),
            MakeBlock("税额", 800, 240, 80, 20),
            MakeBlock("*信息技术服务*年度运维", 60, 290, 240, 22),
            MakeBlock("1000.00", 580, 290, 90, 22),
            MakeBlock("6%", 700, 290, 50, 22),
            MakeBlock("60.00", 800, 290, 80, 22),
            MakeBlock("合 计", 120, 440, 80, 22),
            MakeBlock("¥1000.00", 580, 440, 100, 22),
            MakeBlock("¥60.00", 800, 440, 90, 22),
            MakeBlock("价税合计（小写）", 120, 490, 180, 24),
            MakeBlock("¥1060.00", 760, 490, 120, 24)
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);

        Assert.False(outcome.IsContinuationSheet);
        Assert.NotNull(outcome.Record);

        var rec = outcome.Record!;
        Assert.Equal("电子发票（普通发票）", rec.InvoiceType);
        Assert.Equal(string.Empty, rec.InvoiceCode);
        Assert.Equal("00000000000000000006", rec.InvoiceNumber);
        Assert.Equal("2026-11-20", rec.IssueDate);
        Assert.Equal("示例购买方有限公司", rec.BuyerName);
        Assert.Equal("91310000MA00000007", rec.BuyerTaxId);
        Assert.Equal("示例销售方有限公司", rec.SellerName);
        Assert.Equal("91330000MA00000008", rec.SellerTaxId);
        Assert.Equal(1000.00m, rec.TotalAmount);
        Assert.Equal(60.00m, rec.TotalTax);
        Assert.Equal(1060.00m, rec.TotalWithTax);
        Assert.Single(rec.Items);
        Assert.Equal("*信息技术服务*年度运维", rec.Items[0].Name);
        Assert.Equal(1000.00m, rec.Items[0].Amount);
        Assert.Equal("6%", rec.Items[0].TaxRate);
        Assert.Equal(60.00m, rec.Items[0].TaxAmount);
    }
}
