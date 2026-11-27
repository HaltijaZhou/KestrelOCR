using Kestrel.Core.Models;
using Kestrel.Ocr.Engines;

namespace Kestrel.Tests.Ocr;

public class OrientationHelperTests
{
    private static OcrTextBlock MakeBlock(string text, float x, float y, float w, float h, float conf = 0.95f) =>
        new(
            text,
            conf,
            [(x, y), (x + w, y), (x + w, y + h), (x, y + h)],
            new BoundingBox(x, y, w, h));

    [Fact]
    public void ShouldTrySidewaysRotation_ReturnsTrue_WhenVerticalBoxesDominate()
    {
        var verticalBlocks = new[]
        {
            MakeBlock("发", 10, 10, 20, 120),
            MakeBlock("票", 40, 10, 22, 130),
            MakeBlock("金", 70, 10, 18, 110),
            MakeBlock("100", 100, 10, 40, 20)
        };

        Assert.True(OrientationHelper.ShouldTrySidewaysRotation(verticalBlocks));

        var horizontalBlocks = new[]
        {
            MakeBlock("增值税电子普通发票", 10, 10, 220, 24),
            MakeBlock("发票号码：12345678", 10, 50, 180, 20),
            MakeBlock("价税合计：106.00", 10, 90, 160, 20)
        };

        Assert.False(OrientationHelper.ShouldTrySidewaysRotation(horizontalBlocks));
    }

    [Fact]
    public void PickBestRotation_SelectsCandidateWithHorizontalBoxesAndHigherConfidence()
    {
        var candidates = new List<(int Degrees, IReadOnlyList<OcrTextBlock> Blocks)>
        {
            (0, [MakeBlock("竖", 10, 10, 20, 120, 0.55f), MakeBlock("排", 40, 10, 20, 120, 0.60f)]),
            (90, [MakeBlock("增值税发票", 10, 10, 180, 24, 0.96f), MakeBlock("价税合计", 10, 50, 150, 22, 0.94f)]),
            (270, [MakeBlock("乱码", 10, 10, 150, 24, 0.45f), MakeBlock("错字", 10, 50, 120, 22, 0.50f)])
        };

        var best = OrientationHelper.PickBestRotation(candidates);
        Assert.Equal(90, best);
    }
}
