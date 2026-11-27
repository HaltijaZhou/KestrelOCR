using Kestrel.Core.Models;
using Kestrel.Ocr.Tables;

namespace Kestrel.Tests.Ocr;

public class TableCellMatcherTests
{
    private static OcrTextBlock MakeBlock(string text, float x, float y, float w, float h, float conf) =>
        new(
            text,
            conf,
            [(x, y), (x + w, y), (x + w, y + h), (x, y + h)],
            new BoundingBox(x, y, w, h));

    [Fact]
    public void BuildTableGrid_MapsOcrBlocksByCenterAndIoU_AndComputesMinConfidence()
    {
        var raw = new SlaRawTable(
            TotalRows: 1,
            TotalCols: 2,
            Cells:
            [
                new SlaRawCell(0, 0, 1, 1, new BoundingBox(0, 0, 200, 100)),
                new SlaRawCell(0, 1, 1, 1, new BoundingBox(200, 0, 200, 100))
            ],
            HtmlTokens: []);

        var ocrBlocks = new[]
        {
            MakeBlock("笔记本", 10, 15, 60, 20, 0.96f),
            MakeBlock("电脑", 80, 15, 50, 20, 0.78f),
            MakeBlock("Pro", 10, 55, 50, 20, 0.91f),
            MakeBlock("5999.00", 220, 30, 100, 24, 0.99f)
        };

        var grid = TableCellMatcher.BuildTableGrid(raw, ocrBlocks);

        Assert.Equal(1, grid.TotalRows);
        Assert.Equal(2, grid.TotalCols);
        Assert.Equal(2, grid.Cells.Count);

        Assert.Equal("笔记本 电脑\nPro", grid.Cells[0].Text);
        Assert.Equal(0.78f, grid.Cells[0].Confidence, 0.001f);

        Assert.Equal("5999.00", grid.Cells[1].Text);
        Assert.Equal(0.99f, grid.Cells[1].Confidence, 0.001f);
    }
}
