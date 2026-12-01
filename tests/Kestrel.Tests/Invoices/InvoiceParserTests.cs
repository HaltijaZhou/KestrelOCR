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

    [Fact]
    public void Parse_DoesNotConfuseSummaryTaxWithTotalWithTax_AndExtractsSpecAndAlphanumericWrappedNames()
    {
        var page = new DocumentPage { FilePath = "sample1.jpg", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1506, 1008), Label = "票据 #1" };

        // Minimized repro of a sample invoice: tight spacing between 合计 and 价税合计, 22*9 spec, and wrapped "纹钢HRB400E"
        var blocks = new[]
        {
            MakeBlock("电子发票", 407, 56, 202, 58),
            MakeBlock("增值税专用发票)", 660, 52, 379, 71),
            MakeBlock("发票号码：00000000000000000003", 1095, 76, 343, 36),
            MakeBlock("开票日期：2026年10月22日", 1093, 120, 272, 31),
            MakeBlock("名称：示例购买方有限公司", 87, 239, 330, 30),
            MakeBlock("名称：示例销售方有限公司", 792, 234, 356, 36),
            MakeBlock("项目名称", 112, 376, 99, 31),
            MakeBlock("规格型号", 296, 376, 98, 31),
            MakeBlock("单位", 472, 374, 77, 33),
            MakeBlock("数量", 657, 374, 76, 32),
            MakeBlock("单价", 834, 374, 78, 33),
            MakeBlock("金额", 1014, 374, 78, 33),
            MakeBlock("税率/征收率", 1113, 376, 134, 31),
            MakeBlock("税额", 1375, 372, 81, 35),

            MakeBlock("*黑色金属冶炼压延品*螺", 31, 397, 258, 37),
            MakeBlock("22*9", 276, 401, 75, 32),
            MakeBlock("吨", 488, 401, 39, 32),
            MakeBlock("12.23", 665, 401, 74, 33),
            MakeBlock("2858.41431558839", 738, 401, 174, 30),
            MakeBlock("34958. 41", 988, 399, 103, 34),
            MakeBlock("13%", 1158, 399, 51, 36),
            MakeBlock("4544.59", 1374, 401, 89, 32),
            MakeBlock("纹钢HRB400E", 31, 431, 133, 32),

            // Last wrapped name sitting close above 合计 row
            MakeBlock("*黑色金属冶炼压延品*螺", 29, 586, 258, 41),
            MakeBlock("10", 296, 588, 40, 32),
            MakeBlock("吨", 491, 591, 36, 31),
            MakeBlock("0.5 3008.84955752212", 690, 594, 221, 27),
            MakeBlock("1504.42", 1002, 592, 90, 32),
            MakeBlock("13%", 1160, 590, 47, 33),
            MakeBlock("195.58", 1386, 592, 78, 32),
            MakeBlock("纹钢HRB400E", 29, 619, 138, 38),

            MakeBlock("合", 147, 653, 25, 28),
            MakeBlock("计", 258, 651, 27, 30),
            MakeBlock("￥106226. 54", 966, 648, 131, 32),
            MakeBlock("￥13809.46", 1347, 649, 117, 34),

            MakeBlock("价税合计(大写）", 118, 696, 178, 35),
            MakeBlock("壹拾贰万零叁拾陆圆整", 416, 692, 263, 36),
            MakeBlock("（小写）￥120036.00", 1025, 691, 224, 40)
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);
        var rec = outcome.Record!;

        Assert.Equal(106226.54m, rec.TotalAmount);
        Assert.Equal(13809.46m, rec.TotalTax);
        Assert.Equal(120036.00m, rec.TotalWithTax);
        Assert.Equal(2, rec.Items.Count);
        Assert.Equal("*黑色金属冶炼压延品*螺纹钢HRB400E", rec.Items[0].Name);
        Assert.Equal("22*9", rec.Items[0].Specification);
        Assert.Equal(12.23m, rec.Items[0].Quantity);
        Assert.Equal("*黑色金属冶炼压延品*螺纹钢HRB400E", rec.Items[1].Name);
        Assert.Equal("10", rec.Items[1].Specification);
        Assert.Equal(0.5m, rec.Items[1].Quantity);
    }

    [Fact]
    public void Parse_HandlesSplitBuyerNameLabel_MergedAmountTaxRateHeader_AndTightlyWrappedThreeLineItemNames()
    {
        var page = new DocumentPage { FilePath = "sample3.jpg", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1983, 1280), Label = "票据 #1" };

        // Minimized repro of a sample invoice
        var blocks = new[]
        {
            MakeBlock("电子发票（普通发票）", 699, 75, 618, 104),
            MakeBlock("发票号码：00000000000000000005", 1475, 77, 416, 47),
            MakeBlock("开票日期：2026年11月05日", 1475, 128, 332, 41),
            MakeBlock("名", 129, 314, 35, 33),
            MakeBlock("称：示例购买方有限公司", 152, 308, 347, 45),
            MakeBlock("名", 1057, 311, 36, 37),
            MakeBlock("名称：示例销售方有限公司", 1077, 308, 399, 41),
            MakeBlock("项目名称", 183, 469, 133, 41),
            MakeBlock("规格型号", 512, 469, 131, 41),
            MakeBlock("单位", 756, 467, 70, 43),
            MakeBlock("数量", 999, 469, 76, 43),
            MakeBlock("单价", 1228, 471, 75, 37),
            MakeBlock("金额税率/征收率", 1458, 467, 266, 45),
            MakeBlock("税额", 1839, 469, 92, 43),

            // 3-line wrapped item name where line 2 overlaps Y closely with line 1, plus TP402 spec
            MakeBlock("*文具*得力（deli）票夹90mm", 78, 498, 421, 34),
            MakeBlock("TP402", 509, 500, 70, 36),
            MakeBlock("只", 767, 500, 38, 34),
            MakeBlock("5", 1036, 497, 46, 48),
            MakeBlock("11. 858", 1212, 500, 94, 38),
            MakeBlock("59. 29", 1464, 500, 80, 36),
            MakeBlock("13%", 1594, 502, 48, 30),
            MakeBlock("7.71", 1857, 496, 79, 46),
            MakeBlock("号书夹办公用品资料夹", 78, 516, 419, 35),
            MakeBlock("2只+", 76, 536, 46, 31),

            // Negative discount row with 2-line wrapped name where line 2 X < line 1 X
            MakeBlock("*文具*得力（deli）票夹90mm", 78, 577, 417, 33),
            MakeBlock("-13.63", 1452, 581, 94, 41),
            MakeBlock("13%", 1591, 576, 53, 40),
            MakeBlock("-1.77", 1854, 580, 80, 38),
            MakeBlock("2只+", 74, 596, 417, 34),

            MakeBlock("合", 202, 841, 25, 26),
            MakeBlock("计", 330, 836, 33, 33),
            MakeBlock("¥45.66", 1351, 830, 101, 35),
            MakeBlock("¥5.94", 1844, 825, 92, 44),
            MakeBlock("价税合计(大写)", 175, 892, 209, 45),
            MakeBlock("伍拾壹圆陆角", 577, 890, 190, 48),
            MakeBlock("(小写)¥51.60", 1382, 892, 199, 45)
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);
        var rec = outcome.Record!;

        Assert.Equal("示例购买方有限公司", rec.BuyerName);
        Assert.Equal("示例销售方有限公司", rec.SellerName);
        Assert.Equal(45.66m, rec.TotalAmount);
        Assert.Equal(5.94m, rec.TotalTax);
        Assert.Equal(51.60m, rec.TotalWithTax);
        Assert.Equal(2, rec.Items.Count);
        Assert.Equal("*文具*得力（deli）票夹90mm号书夹办公用品资料夹2只+", rec.Items[0].Name);
        Assert.Equal("TP402", rec.Items[0].Specification);
        Assert.Equal("只", rec.Items[0].Unit);
        Assert.Equal(5m, rec.Items[0].Quantity);
        Assert.Equal(11.858m, rec.Items[0].UnitPrice);
        Assert.Equal(59.29m, rec.Items[0].Amount);
        Assert.Equal(7.71m, rec.Items[0].TaxAmount);
        Assert.Equal("*文具*得力（deli）票夹90mm2只+", rec.Items[1].Name);
        Assert.Equal(-13.63m, rec.Items[1].Amount);
        Assert.Equal(-1.77m, rec.Items[1].TaxAmount);
    }

    [Fact]
    public void Parse_SplitsMergedNameAndSpec_InfersMissingQuantity_AndExtractsRemarks()
    {
        var page = new DocumentPage { FilePath = "merged_spec.jpg", PageIndex = 0, PageCount = 1 };
        var region = new InvoiceRegion { Bounds = new BoundingBox(0, 0, 1506, 1008), Label = "票据 #1" };

        var blocks = new[]
        {
            MakeBlock("电子发票（增值税专用发票）", 450, 50, 500, 60),
            MakeBlock("发票号码：00000000000000000003", 1095, 76, 343, 36),
            MakeBlock("开票日期：2026年10月22日", 1093, 120, 272, 31),
            MakeBlock("项目名称", 112, 376, 99, 31),
            MakeBlock("规格型号", 296, 376, 98, 31),
            MakeBlock("单位", 472, 374, 77, 33),
            MakeBlock("数量", 657, 374, 76, 32),
            MakeBlock("单价", 834, 374, 78, 33),
            MakeBlock("金额", 1014, 374, 78, 33),
            MakeBlock("税率/征收率", 1113, 376, 134, 31),
            MakeBlock("税额", 1375, 372, 81, 35),

            // Name box crosses into 规格型号 (Right=352 > Spec.X=296) with trailing "16*9", followed by wrapped name line
            MakeBlock("*黑色金属冶炼压延品*螺16*9", 32, 461, 320, 35),
            MakeBlock("吨", 491, 463, 36, 33),
            MakeBlock("19.38", 830, 463, 80, 32),
            MakeBlock("58.14", 990, 464, 102, 32),
            MakeBlock("13%", 1160, 464, 46, 30),
            MakeBlock("7.56", 1375, 464, 88, 32),
            MakeBlock("纹钢HRB400E", 32, 493, 132, 33),

            MakeBlock("合", 147, 653, 25, 28),
            MakeBlock("计", 258, 651, 27, 30),
            MakeBlock("¥58.14", 966, 648, 131, 32),
            MakeBlock("¥7.56", 1347, 649, 117, 34),
            MakeBlock("价税合计(大写）", 118, 696, 178, 35),
            MakeBlock("（小写）¥65.70", 1025, 691, 224, 40),
            MakeBlock("备", 44, 774, 25, 31),
            MakeBlock("注", 42, 815, 29, 29),
            MakeBlock("工程名称：示例工程", 79, 740, 703, 30),
            MakeBlock("开票人：示例开票人", 135, 916, 168, 36)
        };

        var outcome = InvoiceParser.Parse(blocks, page, region);
        var rec = outcome.Record!;

        Assert.Single(rec.Items);
        Assert.Equal("*黑色金属冶炼压延品*螺纹钢HRB400E", rec.Items[0].Name);
        Assert.Equal("16*9", rec.Items[0].Specification);
        Assert.Equal("吨", rec.Items[0].Unit);
        Assert.Equal(3m, rec.Items[0].Quantity);
        Assert.Equal(19.38m, rec.Items[0].UnitPrice);
        Assert.Equal("工程名称：示例工程", rec.Remarks);
        Assert.True(rec.FieldBounds.ContainsKey(nameof(InvoiceRecord.Remarks)));
    }
}
