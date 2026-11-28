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

    [Fact]
    public void Parse_HandlesSplitSummaryLabel_OcrSpacesInDecimals_AndWrappedItemNames()
    {
        var page = new DocumentPage { FilePath = "dzfp_sample.pdf", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1653, 1417), Label = "票据 #1" };

        var blocks = new[]
        {
            MakeBlock("电子发票（增值税专用发票）", 450, 50, 560, 45),
            MakeBlock("发票号码：00000000000000000001", 1180, 75, 360, 24),
            MakeBlock("开票日期：2026年11月25日", 1180, 115, 290, 24),
            MakeBlock("名称：示例购买方有限公司", 95, 225, 420, 26),
            MakeBlock("统一社会信用代码/纳税人识别号：91320000MA00000001", 95, 305, 650, 26),
            MakeBlock("名称：示例销售方有限公司", 860, 225, 390, 26),
            MakeBlock("统一社会信用代码/纳税人识别号：91320000MA00000002", 860, 305, 650, 26),

            // Table header
            MakeBlock("项目名称", 100, 380, 110, 22),
            MakeBlock("规格型号", 310, 380, 100, 22),
            MakeBlock("单 位", 500, 380, 70, 22),
            MakeBlock("数 量", 690, 380, 70, 22),
            MakeBlock("单 价", 860, 380, 70, 22),
            MakeBlock("金 额", 1070, 380, 80, 22),
            MakeBlock("税率/征收率", 1220, 380, 110, 22),
            MakeBlock("税 额", 1500, 380, 80, 22),

            // Row 1: OCR inserted spaces after decimal dots and merged Qty + UnitPrice
            MakeBlock("*塑料制品*真空吸盘外壳", 35, 415, 260, 22),
            MakeBlock("套", 515, 415, 30, 22),
            MakeBlock("5234 8. 8495575221239", 685, 415, 290, 22),
            MakeBlock("46318. 58", 1065, 415, 110, 22),
            MakeBlock("13%", 1260, 415, 40, 22),
            MakeBlock("6021. 42", 1500, 415, 100, 22),

            // Row 2: Wrapped item name across two lines
            MakeBlock("*塑料制品*泳池清洗机塑", 35, 455, 260, 22),
            MakeBlock("套", 515, 455, 30, 22),
            MakeBlock("3800 21. 858407079646", 685, 455, 290, 22),
            MakeBlock("83061.95", 1065, 455, 110, 22),
            MakeBlock("13%", 1260, 455, 40, 22),
            MakeBlock("10798.05", 1500, 455, 110, 22),
            MakeBlock("料件", 35, 480, 45, 20),

            // Row 3: Missing Amount should NOT put TaxAmount into Amount
            MakeBlock("*塑料制品*电池壳-12V", 35, 515, 240, 22),
            MakeBlock("套", 515, 515, 30, 22),
            MakeBlock("13%", 1260, 515, 40, 22),
            MakeBlock("57.52", 1500, 515, 80, 22),

            // Split "合" and "计" blocks
            MakeBlock("合", 160, 1005, 30, 24),
            MakeBlock("计", 280, 1005, 30, 24),
            MakeBlock("¥543070. 81", 1060, 1005, 140, 24),
            MakeBlock("¥70599. 19", 1500, 1005, 140, 24),

            // 价税合计 row with space after decimal dot
            MakeBlock("价税合计（大写）", 170, 1065, 160, 24),
            MakeBlock("⊗陆拾壹万叁仟陆佰柒拾圆整", 450, 1065, 330, 24),
            MakeBlock("（小写）", 1120, 1065, 90, 24),
            MakeBlock("¥613670. 00", 1230, 1065, 160, 24)
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);

        Assert.False(outcome.IsContinuationSheet);
        Assert.NotNull(outcome.Record);

        var rec = outcome.Record!;
        Assert.Equal(543070.81m, rec.TotalAmount);
        Assert.Equal(70599.19m, rec.TotalTax);
        Assert.Equal(613670.00m, rec.TotalWithTax);

        InvoiceValidator.ValidateBatch([rec], lowConfidenceThreshold: 0.85f);
        Assert.False(rec.HasErrors);
        Assert.Empty(rec.ValidationIssues);

        // "合" / "计" row must NOT be parsed as a line item; wrapped "料件" merged into item 2
        Assert.Equal(3, rec.Items.Count);
        Assert.Equal(page.Id, rec.Items[0].SourcePageId);
        Assert.Equal("套", rec.Items[0].Unit);
        Assert.Equal(5234m, rec.Items[0].Quantity);
        Assert.Equal(8.8495575221239m, rec.Items[0].UnitPrice);
        Assert.Equal(46318.58m, rec.Items[0].Amount);
        Assert.Equal("13%", rec.Items[0].TaxRate);
        Assert.Equal(6021.42m, rec.Items[0].TaxAmount);
        Assert.Equal(new BoundingBox(35, 415, 260, 22), rec.Items[0].FieldBounds[nameof(InvoiceItem.Name)]);
        Assert.Equal(new BoundingBox(1065, 415, 110, 22), rec.Items[0].FieldBounds[nameof(InvoiceItem.Amount)]);
        Assert.Equal(new BoundingBox(1260, 415, 40, 22), rec.Items[0].FieldBounds[nameof(InvoiceItem.TaxRate)]);
        Assert.Equal(new BoundingBox(1500, 415, 100, 22), rec.Items[0].FieldBounds[nameof(InvoiceItem.TaxAmount)]);

        Assert.Equal("*塑料制品*泳池清洗机塑料件", rec.Items[1].Name);
        Assert.Equal(83061.95m, rec.Items[1].Amount);
        Assert.Equal(10798.05m, rec.Items[1].TaxAmount);
        Assert.Equal(new BoundingBox(35, 455, 260, 45), rec.Items[1].FieldBounds[nameof(InvoiceItem.Name)]);

        Assert.Null(rec.Items[2].Amount);
        Assert.Equal(57.52m, rec.Items[2].TaxAmount);
        Assert.False(rec.Items[2].FieldBounds.ContainsKey(nameof(InvoiceItem.Amount)));
        Assert.Equal(new BoundingBox(1500, 515, 80, 22), rec.Items[2].FieldBounds[nameof(InvoiceItem.TaxAmount)]);
    }

    [Fact]
    public void Parse_FallsBackToChineseUpperAmount_WhenLowercaseDotIsMissing()
    {
        var page = new DocumentPage { FilePath = "upper_fallback.pdf", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1000, 700), Label = "票据 #1" };

        var blocks = new[]
        {
            MakeBlock("电子发票（增值税专用发票）", 320, 30, 300, 30),
            MakeBlock("发票号码：00000000000000000002", 680, 55, 260, 24),
            MakeBlock("开票日期：2026年11月27日", 680, 88, 240, 24),
            MakeBlock("合", 100, 500, 24, 22),
            MakeBlock("计", 180, 500, 24, 22),
            MakeBlock("¥355768.15", 580, 500, 120, 22),
            MakeBlock("¥46249.85", 800, 500, 110, 22),
            MakeBlock("价税合计（大写）", 90, 550, 150, 24),
            MakeBlock("⊗肆拾万零贰仟零壹拾捌圆整", 270, 550, 280, 24),
            MakeBlock("（小写）", 660, 550, 70, 24),
            MakeBlock("¥40201800", 740, 550, 120, 24) // OCR dropped decimal point
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);
        var rec = outcome.Record!;

        Assert.Equal(355768.15m, rec.TotalAmount);
        Assert.Equal(46249.85m, rec.TotalTax);
        Assert.Equal(402018.00m, rec.TotalWithTax);

        InvoiceValidator.ValidateBatch([rec]);
        Assert.False(rec.HasErrors);
    }

    [Theory]
    [InlineData("⊗陆拾壹万叁仟陆佰柒拾圆整", 613670.00)]
    [InlineData("肆拾万零贰仟零壹拾捌圆整", 402018.00)]
    [InlineData("壹仟零陆拾元整", 1060.00)]
    [InlineData("壹佰元零伍分", 100.05)]
    [InlineData("壹佰元伍角叁分", 100.53)]
    [InlineData("拾万圆整", 100000.00)]
    [InlineData("伍角整", 0.50)]
    [InlineData("负壹佰元整", -100.00)]
    public void TryParseChineseUpperAmount_ParsesFinancialNumerals(string input, double expected)
    {
        var ok = InvoiceParser.TryParseChineseUpperAmount(input, out var actual);
        Assert.True(ok);
        Assert.Equal((decimal)expected, actual);
    }
}
