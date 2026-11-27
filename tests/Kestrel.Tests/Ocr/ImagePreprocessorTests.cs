using Kestrel.Core.Models;
using Kestrel.Ocr.Imaging;
using SkiaSharp;

namespace Kestrel.Tests.Ocr;

public class ImagePreprocessorTests
{
    [Fact]
    public void ApplyExifOrientation_RotatesPixelsToUpright()
    {
        // Construct a 4x2 bitmap where top-left pixel (0,0) is Red and rest are White
        using var raw = new SKBitmap(4, 2, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(raw))
        {
            canvas.Clear(SKColors.White);
        }
        raw.SetPixel(0, 0, SKColors.Red);

        // RightTop = 90 degrees clockwise -> dimensions become 2x4, and (0,0) moves to top-right (1,0)
        using var rotated = ImagePreprocessor.ApplyOrigin(raw, SKEncodedOrigin.RightTop);
        Assert.Equal(2, rotated.Width);
        Assert.Equal(4, rotated.Height);
        Assert.Equal(SKColors.Red, rotated.GetPixel(1, 0));
        Assert.Equal(SKColors.White, rotated.GetPixel(0, 0));

        // BottomRight = 180 degrees -> dimensions stay 4x2, and (0,0) moves to bottom-right (3,1)
        using var rotated180 = ImagePreprocessor.ApplyOrigin(raw, SKEncodedOrigin.BottomRight);
        Assert.Equal(4, rotated180.Width);
        Assert.Equal(2, rotated180.Height);
        Assert.Equal(SKColors.Red, rotated180.GetPixel(3, 1));
    }

    [Fact]
    public void Transform_CropsAndRotates_Correctly()
    {
        using var source = new SKBitmap(100, 60, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.White);
            using var bluePaint = new SKPaint { Color = SKColors.Blue };
            // Paint right half (x >= 50) blue
            canvas.DrawRect(50, 0, 50, 60, bluePaint);
        }

        // Rotate 90 degrees -> width=60, height=100, blue region is now bottom half (y >= 50)
        // Then crop bottom half (y=0.5, height=0.5)
        using var result = ImagePreprocessor.Transform(
            source,
            rotationDegrees: 90,
            cropNormalized: new BoundingBox(0f, 0.5f, 1f, 0.5f));

        Assert.Equal(60, result.Width);
        Assert.Equal(50, result.Height);
        Assert.Equal(SKColors.Blue, result.GetPixel(30, 25));
    }
}
