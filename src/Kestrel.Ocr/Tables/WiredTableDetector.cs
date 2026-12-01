using Kestrel.Core.Models;
using SkiaSharp;

namespace Kestrel.Ocr.Tables;

/// <summary>
/// Detects grid structure and merged cells directly from explicit horizontal and vertical
/// ruling lines on bordered (wired) tables such as Excel screenshots, financial ledgers,
/// and grid-lined forms. Returns false on borderless or weakly-lined tables so the caller
/// can fall back to SLANet neural structure prediction.
/// </summary>
public static class WiredTableDetector
{
    private readonly record struct LineBand(int Min, int Max, float Center, int SpanPixels);

    public static bool TryDetect(
        SKBitmap image,
        IReadOnlyList<OcrTextBlock> ocrBlocks,
        out SlaRawTable table)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(ocrBlocks);

        table = new SlaRawTable(0, 0, [], []);

        var width = image.Width;
        var height = image.Height;
        if (width < 40 || height < 40)
        {
            return false;
        }

        var luminance = ComputeLuminance(image);
        var bgLum = EstimateBackgroundLuminance(luminance, width, height);
        if (bgLum < 120)
        {
            // Dark-mode / inverted or heavily underexposed image: defer to neural model
            return false;
        }

        var inkThreshold = (byte)Math.Clamp(Math.Min(215, bgLum - 24), 80, 215);
        var isDark = new bool[width * height];
        for (var i = 0; i < luminance.Length; i++)
        {
            isDark[i] = luminance[i] <= inkThreshold;
        }

        var minHRun = Math.Clamp((int)(width * 0.08f), 32, 120);
        var minVRun = Math.Clamp((int)(height * 0.05f), 20, 80);

        var hMask = BuildHorizontalLineMask(isDark, width, height, minHRun, maxGap: 2);
        var vMask = BuildVerticalLineMask(isDark, width, height, minVRun, maxGap: 2);

        // Compute per-row / per-col line coverage
        var rowCounts = new int[height];
        var colCounts = new int[width];
        var maxRowCount = 0;
        var maxColCount = 0;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            var count = 0;
            for (var x = 0; x < width; x++)
            {
                if (hMask[rowOffset + x])
                {
                    count++;
                }
            }

            rowCounts[y] = count;
            if (count > maxRowCount) maxRowCount = count;
        }

        for (var x = 0; x < width; x++)
        {
            var count = 0;
            for (var y = 0; y < height; y++)
            {
                if (vMask[(y * width) + x])
                {
                    count++;
                }
            }

            colCounts[x] = count;
            if (count > maxColCount) maxColCount = count;
        }

        if (maxRowCount < Math.Max(40, width * 0.25f) ||
            maxColCount < Math.Max(30, height * 0.20f))
        {
            return false;
        }

        // Extract candidate horizontal and vertical line bands, rejecting thick solid-filled blocks (>10px)
        var rowThreshold = Math.Max(minHRun, (int)(maxRowCount * 0.22f));
        var colThreshold = Math.Max(minVRun, (int)(maxColCount * 0.22f));

        var rowBands = ExtractLineBands(rowCounts, rowThreshold, maxBandThickness: 10, minGapBetweenLines: 6);
        var colBands = ExtractLineBands(colCounts, colThreshold, maxBandThickness: 10, minGapBetweenLines: 6);

        // If horizontal lines clearly extend beyond the outermost vertical lines (open-sided table),
        // add implicit left/right outer boundaries derived from the horizontal line extents.
        if (rowBands.Count >= 3 && colBands.Count >= 1)
        {
            var (hMinX, hMaxX) = FindHorizontalExtent(hMask, width, rowBands);
            if (hMinX >= 0 && hMaxX > hMinX)
            {
                if (colBands[0].Min - hMinX >= 20)
                {
                    colBands.Insert(0, new LineBand(hMinX, hMinX, hMinX, maxColCount));
                }

                if (hMaxX - colBands[^1].Max >= 20)
                {
                    colBands.Add(new LineBand(hMaxX, hMaxX, hMaxX, maxColCount));
                }
            }
        }

        if (rowBands.Count < 3 || colBands.Count < 3)
        {
            return false;
        }

        // Verify strong structural lines in both orientations (guards against three-line borderless tables)
        var strongRows = rowBands.Count(b => b.SpanPixels >= maxRowCount * 0.55f);
        var strongCols = colBands.Count(b => b.SpanPixels >= maxColCount * 0.55f);
        if (strongRows < 2 || strongCols < 2)
        {
            return false;
        }

        var tableBounds = new BoundingBox(
            colBands[0].Center,
            rowBands[0].Center,
            colBands[^1].Center - colBands[0].Center,
            rowBands[^1].Center - rowBands[0].Center);

        if (tableBounds.Width < 40f || tableBounds.Height < 30f)
        {
            return false;
        }

        // Verify OCR text blocks largely live within this detected grid (if OCR blocks exist)
        var nonEmptyBlocks = ocrBlocks.Where(b => !string.IsNullOrWhiteSpace(b.Text)).ToList();
        if (nonEmptyBlocks.Count >= 4)
        {
            var expanded = new BoundingBox(
                tableBounds.X - 10f,
                tableBounds.Y - 10f,
                tableBounds.Width + 20f,
                tableBounds.Height + 20f);
            var insideCount = nonEmptyBlocks.Count(b => expanded.ContainsPoint(b.Bounds.CenterX, b.Bounds.CenterY));
            if (insideCount < nonEmptyBlocks.Count * 0.60f)
            {
                return false;
            }
        }

        var totalRows = rowBands.Count - 1;
        var totalCols = colBands.Count - 1;

        var hasBottomWall = new bool[totalRows, totalCols];
        var hasRightWall = new bool[totalRows, totalCols];

        // Evaluate internal horizontal walls between (r, c) and (r+1, c)
        for (var r = 0; r < totalRows - 1; r++)
        {
            var wallBand = rowBands[r + 1];
            var y0 = Math.Max(0, wallBand.Min - 1);
            var y1 = Math.Min(height - 1, wallBand.Max + 1);

            for (var c = 0; c < totalCols; c++)
            {
                var xStart = colBands[c].Max + 2;
                var xEnd = colBands[c + 1].Min - 2;
                if (xEnd <= xStart)
                {
                    hasBottomWall[r, c] = true;
                    continue;
                }

                var hMaskCovered = 0;
                var darkCovered = 0;
                var span = xEnd - xStart + 1;
                for (var x = xStart; x <= xEnd; x++)
                {
                    var foundMask = false;
                    var foundDark = false;
                    for (var y = y0; y <= y1; y++)
                    {
                        var idx = (y * width) + x;
                        if (hMask[idx])
                        {
                            foundMask = true;
                            foundDark = true;
                            break;
                        }

                        if (isDark[idx])
                        {
                            foundDark = true;
                        }
                    }

                    if (foundMask) hMaskCovered++;
                    if (foundDark) darkCovered++;
                }

                hasBottomWall[r, c] = (hMaskCovered >= span * 0.55f) || (darkCovered >= span * 0.72f);
            }
        }

        // Evaluate internal vertical walls between (r, c) and (r, c+1)
        for (var c = 0; c < totalCols - 1; c++)
        {
            var wallBand = colBands[c + 1];
            var x0 = Math.Max(0, wallBand.Min - 1);
            var x1 = Math.Min(width - 1, wallBand.Max + 1);

            for (var r = 0; r < totalRows; r++)
            {
                var yStart = rowBands[r].Max + 2;
                var yEnd = rowBands[r + 1].Min - 2;
                if (yEnd <= yStart)
                {
                    hasRightWall[r, c] = true;
                    continue;
                }

                var vMaskCovered = 0;
                var darkCovered = 0;
                var span = yEnd - yStart + 1;
                for (var y = yStart; y <= yEnd; y++)
                {
                    var foundMask = false;
                    var foundDark = false;
                    var rowOffset = y * width;
                    for (var x = x0; x <= x1; x++)
                    {
                        var idx = rowOffset + x;
                        if (vMask[idx])
                        {
                            foundMask = true;
                            foundDark = true;
                            break;
                        }

                        if (isDark[idx])
                        {
                            foundDark = true;
                        }
                    }

                    if (foundMask) vMaskCovered++;
                    if (foundDark) darkCovered++;
                }

                hasRightWall[r, c] = (vMaskCovered >= span * 0.55f) || (darkCovered >= span * 0.75f);
            }
        }

        // Reconstruct rectangular merged cells from walls
        var visited = new bool[totalRows, totalCols];
        var cells = new List<SlaRawCell>(totalRows * totalCols);

        for (var r = 0; r < totalRows; r++)
        {
            for (var c = 0; c < totalCols; c++)
            {
                if (visited[r, c])
                {
                    continue;
                }

                var colSpan = 1;
                while (c + colSpan < totalCols &&
                       !visited[r, c + colSpan] &&
                       !hasRightWall[r, c + colSpan - 1])
                {
                    colSpan++;
                }

                var rowSpan = 1;
                while (r + rowSpan < totalRows)
                {
                    var nextRow = r + rowSpan;
                    var canExtend = true;

                    for (var dc = 0; dc < colSpan; dc++)
                    {
                        if (visited[nextRow, c + dc] || hasBottomWall[nextRow - 1, c + dc])
                        {
                            canExtend = false;
                            break;
                        }
                    }

                    if (canExtend && colSpan > 1)
                    {
                        for (var dc = 0; dc < colSpan - 1; dc++)
                        {
                            if (hasRightWall[nextRow, c + dc])
                            {
                                canExtend = false;
                                break;
                            }
                        }
                    }

                    if (canExtend)
                    {
                        // Do not absorb a row that is horizontally unseparated on its outer left/right edge
                        if (c > 0 && !visited[nextRow, c - 1] && !hasRightWall[nextRow, c - 1])
                        {
                            canExtend = false;
                        }
                        else if (c + colSpan < totalCols && !hasRightWall[nextRow, c + colSpan - 1])
                        {
                            canExtend = false;
                        }
                    }

                    if (!canExtend)
                    {
                        break;
                    }

                    rowSpan++;
                }

                for (var dr = 0; dr < rowSpan; dr++)
                {
                    for (var dc = 0; dc < colSpan; dc++)
                    {
                        visited[r + dr, c + dc] = true;
                    }
                }

                var left = colBands[c].Center;
                var top = rowBands[r].Center;
                var right = colBands[c + colSpan].Center;
                var bottom = rowBands[r + rowSpan].Center;

                cells.Add(new SlaRawCell(
                    r,
                    c,
                    rowSpan,
                    colSpan,
                    new BoundingBox(left, top, Math.Max(0f, right - left), Math.Max(0f, bottom - top))));
            }
        }

        if (cells.Count < 2)
        {
            return false;
        }

        table = new SlaRawTable(totalRows, totalCols, cells, []);
        return true;
    }

    private static byte[] ComputeLuminance(SKBitmap bitmap)
    {
        var pixels = bitmap.Pixels;
        var lum = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var px = pixels[i];
            int r, g, b;
            if (px.Alpha == 255)
            {
                r = px.Red;
                g = px.Green;
                b = px.Blue;
            }
            else
            {
                var invA = 255 - px.Alpha;
                r = ((px.Red * px.Alpha) + (255 * invA)) / 255;
                g = ((px.Green * px.Alpha) + (255 * invA)) / 255;
                b = ((px.Blue * px.Alpha) + (255 * invA)) / 255;
            }

            lum[i] = (byte)(((299 * r) + (587 * g) + (114 * b)) / 1000);
        }

        return lum;
    }

    private static byte EstimateBackgroundLuminance(byte[] lum, int width, int height)
    {
        var hist = new int[256];
        var stepX = Math.Max(1, width / 128);
        var stepY = Math.Max(1, height / 128);
        var total = 0;

        for (var y = 0; y < height; y += stepY)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x += stepX)
            {
                hist[lum[rowOffset + x]]++;
                total++;
            }
        }

        // 85th percentile luminance represents the light paper/sheet background
        var target = (int)(total * 0.85f);
        var acc = 0;
        for (var v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc >= target)
            {
                return (byte)v;
            }
        }

        return 255;
    }

    private static bool[] BuildHorizontalLineMask(bool[] isDark, int width, int height, int minRunLen, int maxGap)
    {
        var mask = new bool[width * height];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            var x = 0;
            while (x < width)
            {
                if (!isDark[rowOffset + x])
                {
                    x++;
                    continue;
                }

                var start = x;
                var end = x;
                var gap = 0;
                x++;
                while (x < width)
                {
                    if (isDark[rowOffset + x])
                    {
                        end = x;
                        gap = 0;
                    }
                    else
                    {
                        gap++;
                        if (gap > maxGap)
                        {
                            break;
                        }
                    }

                    x++;
                }

                if (end - start + 1 >= minRunLen)
                {
                    for (var k = start; k <= end; k++)
                    {
                        mask[rowOffset + k] = true;
                    }
                }
            }
        }

        return mask;
    }

    private static bool[] BuildVerticalLineMask(bool[] isDark, int width, int height, int minRunLen, int maxGap)
    {
        var mask = new bool[width * height];
        for (var x = 0; x < width; x++)
        {
            var y = 0;
            while (y < height)
            {
                if (!isDark[(y * width) + x])
                {
                    y++;
                    continue;
                }

                var start = y;
                var end = y;
                var gap = 0;
                y++;
                while (y < height)
                {
                    if (isDark[(y * width) + x])
                    {
                        end = y;
                        gap = 0;
                    }
                    else
                    {
                        gap++;
                        if (gap > maxGap)
                        {
                            break;
                        }
                    }

                    y++;
                }

                if (end - start + 1 >= minRunLen)
                {
                    for (var k = start; k <= end; k++)
                    {
                        mask[(k * width) + x] = true;
                    }
                }
            }
        }

        return mask;
    }

    private static List<LineBand> ExtractLineBands(
        int[] counts,
        int threshold,
        int maxBandThickness,
        int minGapBetweenLines)
    {
        var bands = new List<LineBand>();
        var i = 0;
        while (i < counts.Length)
        {
            if (counts[i] < threshold)
            {
                i++;
                continue;
            }

            var start = i;
            var bestCount = counts[i];
            var weightedSum = 0.0;
            var totalWeight = 0.0;

            while (i < counts.Length && counts[i] >= threshold)
            {
                if (counts[i] > bestCount) bestCount = counts[i];
                weightedSum += i * (double)counts[i];
                totalWeight += counts[i];
                i++;
            }

            var end = i - 1;
            var thickness = end - start + 1;
            if (thickness > maxBandThickness)
            {
                // Thick dark block (e.g. solid shaded banner) rather than a thin ruling line:
                // treat only its crisp top/bottom edges if it's large enough, or skip.
                continue;
            }

            var center = totalWeight > 0 ? (float)(weightedSum / totalWeight) : (start + end) * 0.5f;
            if (bands.Count > 0 && (center - bands[^1].Center) < minGapBetweenLines)
            {
                // Merge very close double-lines into the stronger representative
                var prev = bands[^1];
                if (bestCount > prev.SpanPixels)
                {
                    bands[^1] = new LineBand(Math.Min(prev.Min, start), Math.Max(prev.Max, end), center, bestCount);
                }
                else
                {
                    bands[^1] = prev with { Max = Math.Max(prev.Max, end) };
                }
            }
            else
            {
                bands.Add(new LineBand(start, end, center, bestCount));
            }
        }

        return bands;
    }

    private static (int MinX, int MaxX) FindHorizontalExtent(bool[] hMask, int width, List<LineBand> rowBands)
    {
        var minX = int.MaxValue;
        var maxX = -1;

        foreach (var band in rowBands)
        {
            for (var y = band.Min; y <= band.Max; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    if (hMask[rowOffset + x])
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                    }
                }
            }
        }

        return minX <= maxX ? (minX, maxX) : (-1, -1);
    }
}
