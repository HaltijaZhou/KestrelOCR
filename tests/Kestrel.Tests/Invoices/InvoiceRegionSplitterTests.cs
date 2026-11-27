using Kestrel.Core.Invoices;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Invoices;

public class InvoiceRegionSplitterTests
{
    private static OcrTextBlock MakeBlock(string text, float x, float y, float w = 180, float h = 24) =>
        new(text, 0.96f, [(x, y), (x + w, y), (x + w, y + h), (x, y + h)], new BoundingBox(x, y, w, h));

    [Fact]
    public void SplitRegions_SeparatesTwoStackedInvoices()
    {
        var blocks = new[]
        {
            // Top invoice (y = 40..420)
            MakeBlock("增值税电子普通发票", 320, 40, 260, 32),
            MakeBlock("发票号码：11112222", 620, 80),
            MakeBlock("价税合计（小写） ¥106.00", 520, 380),

            // Bottom invoice (y = 580..960)
            MakeBlock("增值税专用发票", 320, 580, 240, 32),
            MakeBlock("发票号码：33334444", 620, 620),
            MakeBlock("价税合计（小写） ¥226.00", 520, 920)
        };

        var regions = InvoiceRegionSplitter.SplitRegions(blocks, imageWidth: 1000, imageHeight: 1050);

        Assert.Equal(2, regions.Count);
        Assert.True(regions[0].Bounds.Bottom <= regions[1].Bounds.Y);
        Assert.Equal("票据 #1", regions[0].Label);
        Assert.Equal("票据 #2", regions[1].Label);
    }
}
