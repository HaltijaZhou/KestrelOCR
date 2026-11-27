using Kestrel.Core.Models;
using SkiaSharp;

namespace Kestrel.Ocr.Imaging;

public static class ImagePreprocessor
{
    public static SKBitmap LoadWithExifOrientation(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Image file not found: {path}", path);
        }

        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException($"Unable to decode image file: {path}");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var rawBitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, rawBitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            rawBitmap.Dispose();
            throw new InvalidDataException($"Failed to decode pixels from '{path}': {result}");
        }

        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
        {
            return rawBitmap;
        }

        using (rawBitmap)
        {
            return ApplyOrigin(rawBitmap, codec.EncodedOrigin);
        }
    }

    public static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(source);

        var swapDimensions = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;

        var targetWidth = swapDimensions ? source.Height : source.Width;
        var targetHeight = swapDimensions ? source.Width : source.Height;

        var target = new SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);

        switch (origin)
        {
            case SKEncodedOrigin.TopLeft:
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1, targetWidth / 2f, targetHeight / 2f);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180, targetWidth / 2f, targetHeight / 2f);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1, targetWidth / 2f, targetHeight / 2f);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.LeftTop:
                canvas.Translate(targetWidth, 0);
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1, source.Width / 2f, source.Height / 2f);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.RightTop:
                canvas.Translate(targetWidth, 0);
                canvas.RotateDegrees(90);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.RightBottom:
                canvas.Translate(0, targetHeight);
                canvas.RotateDegrees(270);
                canvas.Scale(1, -1, source.Width / 2f, source.Height / 2f);
                canvas.DrawBitmap(source, 0, 0);
                break;

            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, targetHeight);
                canvas.RotateDegrees(270);
                canvas.DrawBitmap(source, 0, 0);
                break;

            default:
                canvas.DrawBitmap(source, 0, 0);
                break;
        }

        canvas.Flush();
        return target;
    }

    public static SKBitmap Transform(SKBitmap source, int rotationDegrees, BoundingBox? cropNormalized = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        var normalizedDegrees = ((rotationDegrees % 360) + 360) % 360;
        var rotated = normalizedDegrees switch
        {
            0 => CopyBitmap(source),
            90 => ApplyOrigin(source, SKEncodedOrigin.RightTop),
            180 => ApplyOrigin(source, SKEncodedOrigin.BottomRight),
            270 => ApplyOrigin(source, SKEncodedOrigin.LeftBottom),
            _ => RotateArbitrary(source, normalizedDegrees)
        };

        if (cropNormalized is null)
        {
            return rotated;
        }

        using (rotated)
        {
            var nx = Math.Clamp(cropNormalized.X, 0f, 1f);
            var ny = Math.Clamp(cropNormalized.Y, 0f, 1f);
            var nw = Math.Clamp(cropNormalized.Width, 0f, 1f - nx);
            var nh = Math.Clamp(cropNormalized.Height, 0f, 1f - ny);

            if (nw <= 0f || nh <= 0f)
            {
                return CopyBitmap(rotated);
            }

            var left = Math.Clamp((int)Math.Floor(nx * rotated.Width), 0, Math.Max(0, rotated.Width - 1));
            var top = Math.Clamp((int)Math.Floor(ny * rotated.Height), 0, Math.Max(0, rotated.Height - 1));
            var width = Math.Clamp((int)Math.Ceiling(nw * rotated.Width), 1, rotated.Width - left);
            var height = Math.Clamp((int)Math.Ceiling(nh * rotated.Height), 1, rotated.Height - top);

            var cropped = new SKBitmap(width, height, rotated.ColorType, rotated.AlphaType);
            using var canvas = new SKCanvas(cropped);
            canvas.DrawBitmap(
                rotated,
                new SKRect(left, top, left + width, top + height),
                new SKRect(0, 0, width, height));
            canvas.Flush();
            return cropped;
        }
    }

    public static SKBitmap CropPixelBounds(SKBitmap source, BoundingBox pixelBounds)
    {
        ArgumentNullException.ThrowIfNull(source);

        var left = Math.Clamp((int)Math.Floor(pixelBounds.X), 0, Math.Max(0, source.Width - 1));
        var top = Math.Clamp((int)Math.Floor(pixelBounds.Y), 0, Math.Max(0, source.Height - 1));
        var width = Math.Clamp((int)Math.Ceiling(pixelBounds.Width), 1, source.Width - left);
        var height = Math.Clamp((int)Math.Ceiling(pixelBounds.Height), 1, source.Height - top);

        var cropped = new SKBitmap(width, height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(cropped);
        canvas.DrawBitmap(
            source,
            new SKRect(left, top, left + width, top + height),
            new SKRect(0, 0, width, height));
        canvas.Flush();
        return cropped;
    }

    private static SKBitmap CopyBitmap(SKBitmap source)
    {
        var copy = new SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(copy);
        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return copy;
    }

    private static SKBitmap RotateArbitrary(SKBitmap source, int degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        var cos = Math.Abs(Math.Cos(radians));
        var sin = Math.Abs(Math.Sin(radians));
        var newWidth = Math.Max(1, (int)Math.Ceiling(source.Width * cos + source.Height * sin));
        var newHeight = Math.Max(1, (int)Math.Ceiling(source.Width * sin + source.Height * cos));

        var rotated = new SKBitmap(newWidth, newHeight, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(rotated);
        canvas.Clear(SKColors.White);
        canvas.Translate(newWidth / 2f, newHeight / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return rotated;
    }
}
