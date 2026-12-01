using Kestrel.Ocr.Tables;
using SkiaSharp;

namespace Kestrel.Tests.Ocr;

public class WiredTableDetectorTests
{
    [Fact]
    public void TryDetect_ExtractsExactGridWithRowSpanAndColSpan()
    {
        // Build a synthetic 4x4 bordered table:
        // - Col 0 spans all 4 rows (rowSpan=4)
        // - Row 0 cols 1..3 merged horizontally (colSpan=3)
        // - Rows 1..3, cols 1..3 are individual 1x1 cells
        using var bmp = new SKBitmap(500, 260);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 2, IsAntialias = false };

            float[] xs = [20, 120, 240, 360, 480];
            float[] ys = [20, 80, 140, 200, 240];

            // Outer box
            canvas.DrawLine(xs[0], ys[0], xs[^1], ys[0], paint);
            canvas.DrawLine(xs[0], ys[^1], xs[^1], ys[^1], paint);
            canvas.DrawLine(xs[0], ys[0], xs[0], ys[^1], paint);
            canvas.DrawLine(xs[^1], ys[0], xs[^1], ys[^1], paint);

            // Col 0 right wall (full height)
            canvas.DrawLine(xs[1], ys[0], xs[1], ys[^1], paint);

            // Horizontal inner walls only for cols 1..3 (so col 0 has rowSpan=4)
            for (var r = 1; r < ys.Length - 1; r++)
            {
                canvas.DrawLine(xs[1], ys[r], xs[^1], ys[r], paint);
            }

            // Vertical inner walls for cols 2 and 3 only from row 1 downward (so row 0 cols 1..3 has colSpan=3)
            canvas.DrawLine(xs[2], ys[1], xs[2], ys[^1], paint);
            canvas.DrawLine(xs[3], ys[1], xs[3], ys[^1], paint);
        }

        var detected = WiredTableDetector.TryDetect(bmp, [], out var table);

        Assert.True(detected);
        Assert.Equal(4, table.TotalRows);
        Assert.Equal(4, table.TotalCols);
        Assert.Equal(11, table.Cells.Count); // 1 (col0) + 1 (header span) + 9 (3x3 body)

        var col0 = Assert.Single(table.Cells, c => c.RowIndex == 0 && c.ColIndex == 0);
        Assert.Equal(4, col0.RowSpan);
        Assert.Equal(1, col0.ColSpan);

        var header = Assert.Single(table.Cells, c => c.RowIndex == 0 && c.ColIndex == 1);
        Assert.Equal(1, header.RowSpan);
        Assert.Equal(3, header.ColSpan);

        Assert.Equal(9, table.Cells.Count(c => c.RowIndex >= 1 && c.ColIndex >= 1 && c.RowSpan == 1 && c.ColSpan == 1));
    }

    [Fact]
    public void TryDetect_RejectsBorderlessThreeLineTable_SoCallerFallsBackToSlaNet()
    {
        // Classic academic three-line table: horizontal lines only, zero vertical lines
        using var bmp = new SKBitmap(500, 240);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 2, IsAntialias = false };

            canvas.DrawLine(20, 20, 480, 20, paint);
            canvas.DrawLine(20, 70, 480, 70, paint);
            canvas.DrawLine(20, 220, 480, 220, paint);
        }

        var detected = WiredTableDetector.TryDetect(bmp, [], out _);
        Assert.False(detected);
    }

    [Fact]
    public void TryDetect_DetectsLightGrayExcelGridlines()
    {
        using var bmp = new SKBitmap(440, 200);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = new SKColor(191, 191, 191), StrokeWidth = 1, IsAntialias = false };

            for (var y = 20; y <= 180; y += 40)
            {
                canvas.DrawLine(20, y, 420, y, paint);
            }

            for (var x = 20; x <= 420; x += 100)
            {
                canvas.DrawLine(x, 20, x, 180, paint);
            }
        }

        var detected = WiredTableDetector.TryDetect(bmp, [], out var table);

        Assert.True(detected);
        Assert.Equal(4, table.TotalRows);
        Assert.Equal(4, table.TotalCols);
        Assert.Equal(16, table.Cells.Count);
    }
}
