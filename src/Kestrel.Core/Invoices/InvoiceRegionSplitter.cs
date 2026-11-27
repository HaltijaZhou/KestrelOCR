using Kestrel.Core.Models;

namespace Kestrel.Core.Invoices;

public static class InvoiceRegionSplitter
{
    private static readonly string[] HeaderKeywords =
    [
        "增值税",
        "电子发票",
        "普通发票",
        "专用发票",
        "销售货物或者提供应税劳务清单",
        "销货清单"
    ];

    public static IReadOnlyList<InvoiceRegion> SplitRegions(
        IReadOnlyList<OcrTextBlock> pageBlocks,
        int imageWidth,
        int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(pageBlocks);
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return [];
        }

        if (pageBlocks.Count == 0)
        {
            return [];
        }

        var headerAnchors = FindDistinctAnchors(
            pageBlocks.Where(b => HeaderKeywords.Any(k => b.Text.Contains(k, StringComparison.OrdinalIgnoreCase))).ToList(),
            minVerticalGap: imageHeight * 0.12f,
            minHorizontalGap: imageWidth * 0.25f);

        var footerAnchors = FindDistinctAnchors(
            pageBlocks.Where(b => b.Text.Contains("价税合计", StringComparison.OrdinalIgnoreCase)).ToList(),
            minVerticalGap: imageHeight * 0.12f,
            minHorizontalGap: imageWidth * 0.25f);

        var anchors = headerAnchors.Count >= footerAnchors.Count ? headerAnchors : footerAnchors;
        if (anchors.Count <= 1)
        {
            return
            [
                new InvoiceRegion
                {
                    Bounds = new BoundingBox(0f, 0f, imageWidth, imageHeight),
                    IsManual = false,
                    Label = "票据 #1"
                }
            ];
        }

        // Check whether anchors are stacked vertically or arranged side-by-side horizontally
        var ySpan = anchors.Max(a => a.Bounds.CenterY) - anchors.Min(a => a.Bounds.CenterY);
        var xSpan = anchors.Max(a => a.Bounds.CenterX) - anchors.Min(a => a.Bounds.CenterX);

        var splitVertical = ySpan >= imageHeight * 0.18f || ySpan >= xSpan;
        var regions = splitVertical
            ? SplitAlongAxis(pageBlocks, anchors, imageWidth, imageHeight, vertical: true)
            : SplitAlongAxis(pageBlocks, anchors, imageWidth, imageHeight, vertical: false);

        return regions.Count > 0
            ? regions
            :
            [
                new InvoiceRegion
                {
                    Bounds = new BoundingBox(0f, 0f, imageWidth, imageHeight),
                    IsManual = false,
                    Label = "票据 #1"
                }
            ];
    }

    private static List<OcrTextBlock> FindDistinctAnchors(
        List<OcrTextBlock> candidates,
        float minVerticalGap,
        float minHorizontalGap)
    {
        var distinct = new List<OcrTextBlock>();
        foreach (var candidate in candidates.OrderBy(c => c.Bounds.CenterY).ThenBy(c => c.Bounds.CenterX))
        {
            var isDuplicate = distinct.Any(existing =>
                Math.Abs(existing.Bounds.CenterY - candidate.Bounds.CenterY) < minVerticalGap &&
                Math.Abs(existing.Bounds.CenterX - candidate.Bounds.CenterX) < minHorizontalGap);

            if (!isDuplicate)
            {
                distinct.Add(candidate);
            }
        }

        return distinct;
    }

    private static List<InvoiceRegion> SplitAlongAxis(
        IReadOnlyList<OcrTextBlock> pageBlocks,
        List<OcrTextBlock> anchors,
        int imageWidth,
        int imageHeight,
        bool vertical)
    {
        var orderedAnchors = vertical
            ? anchors.OrderBy(a => a.Bounds.CenterY).ToList()
            : anchors.OrderBy(a => a.Bounds.CenterX).ToList();

        // Cluster blocks to nearest anchor along the split axis first, then refine split boundaries at empty gaps
        var anchorCenters = orderedAnchors
            .Select(a => vertical ? a.Bounds.CenterY : a.Bounds.CenterX)
            .ToList();

        var initialClusters = Enumerable.Range(0, orderedAnchors.Count)
            .Select(_ => new List<OcrTextBlock>())
            .ToList();

        foreach (var block in pageBlocks)
        {
            var pos = vertical ? block.Bounds.CenterY : block.Bounds.CenterX;
            var bestIdx = 0;
            var bestDist = float.MaxValue;
            for (var i = 0; i < anchorCenters.Count; i++)
            {
                var dist = Math.Abs(pos - anchorCenters[i]);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                }
            }

            initialClusters[bestIdx].Add(block);
        }

        // Compute non-overlapping split boundaries between consecutive non-empty clusters
        var activeClusters = initialClusters.Where(c => c.Count > 0).ToList();
        if (activeClusters.Count <= 1)
        {
            return [];
        }

        var boundaries = new List<float> { 0f };
        for (var i = 0; i < activeClusters.Count - 1; i++)
        {
            var prevMax = vertical
                ? activeClusters[i].Max(b => b.Bounds.Bottom)
                : activeClusters[i].Max(b => b.Bounds.Right);
            var nextMin = vertical
                ? activeClusters[i + 1].Min(b => b.Bounds.Top())
                : activeClusters[i + 1].Min(b => b.Bounds.X);

            var splitPos = (prevMax + nextMin) / 2f;
            boundaries.Add(Math.Clamp(splitPos, 0f, vertical ? imageHeight : imageWidth));
        }

        boundaries.Add(vertical ? imageHeight : imageWidth);

        var regions = new List<InvoiceRegion>(activeClusters.Count);
        var padX = Math.Min(24f, imageWidth * 0.02f);
        var padY = Math.Min(24f, imageHeight * 0.02f);

        for (var i = 0; i < activeClusters.Count; i++)
        {
            var cluster = activeClusters[i];
            var bandMin = boundaries[i];
            var bandMax = boundaries[i + 1];

            var minX = Math.Max(0f, cluster.Min(b => b.Bounds.X) - padX);
            var maxX = Math.Min(imageWidth, cluster.Max(b => b.Bounds.Right) + padX);
            var minY = Math.Max(0f, cluster.Min(b => b.Bounds.Y) - padY);
            var maxY = Math.Min(imageHeight, cluster.Max(b => b.Bounds.Bottom) + padY);

            if (vertical)
            {
                minY = Math.Max(bandMin, minY);
                maxY = Math.Min(bandMax, maxY);
            }
            else
            {
                minX = Math.Max(bandMin, minX);
                maxX = Math.Min(bandMax, maxX);
            }

            if (maxX <= minX || maxY <= minY)
            {
                continue;
            }

            regions.Add(new InvoiceRegion
            {
                Bounds = new BoundingBox(minX, minY, maxX - minX, maxY - minY),
                IsManual = false,
                Label = $"票据 #{regions.Count + 1}"
            });
        }

        return regions;
    }

    private static float Top(this BoundingBox box) => box.Y;
}
