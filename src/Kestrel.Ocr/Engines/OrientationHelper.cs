using Kestrel.Core.Models;

namespace Kestrel.Ocr.Engines;

public static class OrientationHelper
{
    public const float VerticalBoxAspectRatio = 1.3f;
    public const float SidewaysTriggerThreshold = 0.65f;

    public static bool ShouldTrySidewaysRotation(IReadOnlyList<OcrTextBlock> blocks)
    {
        if (blocks.Count == 0)
        {
            return false;
        }

        var validCount = 0;
        var verticalCount = 0;

        foreach (var block in blocks)
        {
            if (block.Bounds.Width <= 0f || block.Bounds.Height <= 0f)
            {
                continue;
            }

            validCount++;
            if (block.Bounds.Height > block.Bounds.Width * VerticalBoxAspectRatio)
            {
                verticalCount++;
            }
        }

        if (validCount == 0)
        {
            return false;
        }

        return (float)verticalCount / validCount >= SidewaysTriggerThreshold;
    }

    public static int PickBestRotation(IReadOnlyList<(int Degrees, IReadOnlyList<OcrTextBlock> Blocks)> candidates)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var bestDegrees = candidates[0].Degrees;
        var bestScore = double.NegativeInfinity;

        foreach (var (degrees, blocks) in candidates)
        {
            var score = ScoreCandidate(blocks);
            if (score > bestScore)
            {
                bestScore = score;
                bestDegrees = degrees;
            }
        }

        return bestDegrees;
    }

    private static double ScoreCandidate(IReadOnlyList<OcrTextBlock> blocks)
    {
        if (blocks.Count == 0)
        {
            return -1.0;
        }

        var validBlocks = blocks.Where(b => b.Bounds.Width > 0f && b.Bounds.Height > 0f).ToList();
        if (validBlocks.Count == 0)
        {
            return -1.0;
        }

        var horizontalCount = validBlocks.Count(b => b.Bounds.Width >= b.Bounds.Height * 0.9f);
        var horizontalRatio = (double)horizontalCount / validBlocks.Count;
        var avgConfidence = validBlocks.Average(b => (double)Math.Clamp(b.Confidence, 0f, 1f));
        var textLengthFactor = Math.Min(1.0, validBlocks.Sum(b => b.Text?.Trim().Length ?? 0) / 40.0);

        return (horizontalRatio * 0.60) + (avgConfidence * 0.30) + (textLengthFactor * 0.10);
    }
}
