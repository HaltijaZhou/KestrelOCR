using System.Text;
using Kestrel.Core.Models;

namespace Kestrel.Ocr.Tables;

public static class TableCellMatcher
{
    public static TableGrid BuildTableGrid(SlaRawTable rawTable, IReadOnlyList<OcrTextBlock> ocrBlocks)
    {
        ArgumentNullException.ThrowIfNull(rawTable);
        ArgumentNullException.ThrowIfNull(ocrBlocks);

        if (rawTable.TotalRows <= 0 || rawTable.TotalCols <= 0 || rawTable.Cells.Count == 0)
        {
            return new TableGrid { TotalRows = 0, TotalCols = 0, Cells = [] };
        }

        var cellBuckets = new Dictionary<int, List<OcrTextBlock>>(rawTable.Cells.Count);
        for (var i = 0; i < rawTable.Cells.Count; i++)
        {
            cellBuckets[i] = [];
        }

        foreach (var block in ocrBlocks)
        {
            if (string.IsNullOrWhiteSpace(block.Text))
            {
                continue;
            }

            var matchedIndex = FindBestCellIndex(rawTable.Cells, block.Bounds);
            if (matchedIndex >= 0)
            {
                cellBuckets[matchedIndex].Add(block);
            }
        }

        var gridCells = new List<TableCell>(rawTable.Cells.Count);
        for (var i = 0; i < rawTable.Cells.Count; i++)
        {
            var rawCell = rawTable.Cells[i];
            var matched = cellBuckets[i];

            var text = matched.Count > 0 ? JoinBlocksInReadingOrder(matched) : string.Empty;
            var confidence = matched.Count > 0 ? matched.Min(b => b.Confidence) : 1.0f;

            gridCells.Add(new TableCell
            {
                RowIndex = rawCell.RowIndex,
                ColIndex = rawCell.ColIndex,
                RowSpan = Math.Max(1, rawCell.RowSpan),
                ColSpan = Math.Max(1, rawCell.ColSpan),
                Text = text,
                Confidence = confidence,
                SourceBounds = rawCell.Bounds
            });
        }

        return new TableGrid
        {
            TotalRows = rawTable.TotalRows,
            TotalCols = rawTable.TotalCols,
            Cells = gridCells
        };
    }

    private static int FindBestCellIndex(IReadOnlyList<SlaRawCell> cells, BoundingBox blockBounds)
    {
        var cx = blockBounds.CenterX;
        var cy = blockBounds.CenterY;

        // 1. Exact center-point containment (prefer smallest area or highest IoU if cells overlap)
        var bestContainIndex = -1;
        var bestContainScore = float.NegativeInfinity;

        for (var i = 0; i < cells.Count; i++)
        {
            var cellBox = cells[i].Bounds;
            if (cellBox.IsEmpty)
            {
                continue;
            }

            if (cellBox.ContainsPoint(cx, cy))
            {
                var iou = cellBox.IoU(blockBounds);
                var score = 10f + iou - (cellBox.Area * 1e-9f);
                if (score > bestContainScore)
                {
                    bestContainScore = score;
                    bestContainIndex = i;
                }
            }
        }

        if (bestContainIndex >= 0)
        {
            return bestContainIndex;
        }

        // 2. Fallback: maximum intersection ratio / IoU
        var bestOverlapIndex = -1;
        var bestOverlapRatio = 0f;
        var blockArea = Math.Max(1f, blockBounds.Area);

        for (var i = 0; i < cells.Count; i++)
        {
            var cellBox = cells[i].Bounds;
            if (cellBox.IsEmpty)
            {
                continue;
            }

            var inter = cellBox.IntersectionArea(blockBounds);
            if (inter <= 0f)
            {
                continue;
            }

            var overlapRatio = Math.Max(inter / blockArea, cellBox.IoU(blockBounds));
            if (overlapRatio > bestOverlapRatio)
            {
                bestOverlapRatio = overlapRatio;
                bestOverlapIndex = i;
            }
        }

        if (bestOverlapIndex >= 0 && bestOverlapRatio >= 0.10f)
        {
            return bestOverlapIndex;
        }

        return -1;
    }

    private static string JoinBlocksInReadingOrder(List<OcrTextBlock> blocks)
    {
        if (blocks.Count == 1)
        {
            return blocks[0].Text.Trim();
        }

        var sortedByY = blocks.OrderBy(b => b.Bounds.CenterY).ToList();
        var lines = new List<List<OcrTextBlock>>();

        foreach (var block in sortedByY)
        {
            var placed = false;
            foreach (var line in lines)
            {
                var refBlock = line[0];
                var tolerance = Math.Max(8f, Math.Min(refBlock.Bounds.Height, block.Bounds.Height) * 0.6f);
                if (Math.Abs(block.Bounds.CenterY - refBlock.Bounds.CenterY) <= tolerance)
                {
                    line.Add(block);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                lines.Add([block]);
            }
        }

        var sb = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            var lineBlocks = lines[i].OrderBy(b => b.Bounds.X).ToList();
            for (var j = 0; j < lineBlocks.Count; j++)
            {
                if (j > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(lineBlocks[j].Text.Trim());
            }
        }

        return sb.ToString();
    }
}
