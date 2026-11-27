using System.Globalization;
using System.Text.RegularExpressions;
using Kestrel.Core.Models;

namespace Kestrel.Core.Invoices;

public sealed record InvoiceContinuationPage(
    Guid PageId,
    int PageIndex,
    string FilePath,
    string? ReferencedInvoiceCode,
    string? ReferencedInvoiceNumber,
    IReadOnlyList<InvoiceItem> Items);

public sealed record InvoiceParseOutcome(
    bool IsContinuationSheet,
    InvoiceRecord? Record,
    InvoiceContinuationPage? Continuation);

public static partial class InvoiceParser
{
    [GeneratedRegex(@"发票代码[：:\s]*([0-9]{10,12})")]
    private static partial Regex InvoiceCodeRegex();

    [GeneratedRegex(@"发票号码[：:\s]*([0-9]{20}|[0-9]{8})(?!\d)")]
    private static partial Regex InvoiceNumberRegex();

    [GeneratedRegex(@"(?<!\d)(2\d{19})(?!\d)")]
    private static partial Regex EInvoice20DigitRegex();

    [GeneratedRegex(@"开票日期[：:\s]*(\d{4})\s*[年/\-\.]\s*(\d{1,2})\s*[月/\-\.]\s*(\d{1,2})\s*日?")]
    private static partial Regex IssueDateRegex();

    [GeneratedRegex(@"(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日")]
    private static partial Regex FallbackDateRegex();

    [GeneratedRegex(@"校\s*验\s*码[：:\s]*([0-9\s]{15,28})")]
    private static partial Regex CheckCodeRegex();

    [GeneratedRegex(@"[¥￥]?\s*([0-9,]+(?:\.\d{2}))")]
    private static partial Regex CurrencyRegex();

    [GeneratedRegex(@"(?<![A-Z0-9])([0-9A-Z]{15}|[0-9A-Z]{18}|[0-9A-Z]{20})(?![A-Z0-9])")]
    private static partial Regex TaxIdRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?%|免税|不征税)")]
    private static partial Regex TaxRateRegex();

    public static InvoiceParseOutcome Parse(
        IReadOnlyList<OcrTextBlock> regionBlocks,
        DocumentPage page,
        InvoiceRegion region)
    {
        ArgumentNullException.ThrowIfNull(regionBlocks);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(region);

        var blocks = regionBlocks
            .Where(b => !string.IsNullOrWhiteSpace(b.Text))
            .OrderBy(b => b.Bounds.CenterY)
            .ThenBy(b => b.Bounds.X)
            .ToList();

        var fullText = string.Join("\n", blocks.Select(b => b.Text.Trim()));

        if (IsContinuationSheet(fullText))
        {
            var refCode = ExtractCode(blocks, fullText).Value;
            var refNumber = ExtractNumber(blocks, fullText).Value;
            var contItems = ExtractItems(blocks, region.Bounds);

            return new InvoiceParseOutcome(
                IsContinuationSheet: true,
                Record: null,
                Continuation: new InvoiceContinuationPage(
                    page.Id,
                    page.PageIndex,
                    page.FilePath,
                    refCode,
                    refNumber,
                    contItems));
        }

        var record = new InvoiceRecord
        {
            InvoiceType = DetectInvoiceType(fullText),
            SourceRefs =
            [
                new InvoiceSourceRef(page.Id, region.Id, page.FilePath, page.PageIndex, region.Bounds)
            ]
        };

        var codeMatch = ExtractCode(blocks, fullText);
        if (!string.IsNullOrEmpty(codeMatch.Value))
        {
            record.InvoiceCode = codeMatch.Value;
            SetFieldMeta(record, nameof(InvoiceRecord.InvoiceCode), codeMatch.Block);
        }

        var numMatch = ExtractNumber(blocks, fullText);
        if (!string.IsNullOrEmpty(numMatch.Value))
        {
            record.InvoiceNumber = numMatch.Value;
            SetFieldMeta(record, nameof(InvoiceRecord.InvoiceNumber), numMatch.Block);
        }

        var dateMatch = ExtractDate(blocks, fullText);
        if (!string.IsNullOrEmpty(dateMatch.Value))
        {
            record.IssueDate = dateMatch.Value;
            SetFieldMeta(record, nameof(InvoiceRecord.IssueDate), dateMatch.Block);
        }

        var checkMatch = CheckCodeRegex().Match(fullText);
        if (checkMatch.Success)
        {
            record.CheckCode = Regex.Replace(checkMatch.Groups[1].Value, @"\s+", "");
        }

        ExtractParties(blocks, region.Bounds, record);
        ExtractTotals(blocks, record);
        record.Items = ExtractItems(blocks, region.Bounds);

        // Fallback: if TotalAmount/TotalTax missing but Items have sums
        if (!record.TotalAmount.HasValue && record.Items.Count > 0 && record.Items.All(i => i.Amount.HasValue))
        {
            record.TotalAmount = record.Items.Sum(i => i.Amount!.Value);
        }

        if (!record.TotalTax.HasValue && record.Items.Count > 0 && record.Items.All(i => i.TaxAmount.HasValue))
        {
            record.TotalTax = record.Items.Sum(i => i.TaxAmount!.Value);
        }

        return new InvoiceParseOutcome(false, record, null);
    }

    private static bool IsContinuationSheet(string fullText)
    {
        if (fullText.Contains("销货清单", StringComparison.OrdinalIgnoreCase) ||
            fullText.Contains("提供应税劳务清单", StringComparison.OrdinalIgnoreCase) ||
            (fullText.Contains("销售货物", StringComparison.OrdinalIgnoreCase) &&
             fullText.Contains("清单", StringComparison.OrdinalIgnoreCase)))
        {
            return !fullText.Contains("价税合计", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string DetectInvoiceType(string fullText)
    {
        if (fullText.Contains("电子发票", StringComparison.OrdinalIgnoreCase) &&
            fullText.Contains("专用发票", StringComparison.OrdinalIgnoreCase))
        {
            return "电子发票（增值税专用发票）";
        }

        if (fullText.Contains("电子发票", StringComparison.OrdinalIgnoreCase) &&
            fullText.Contains("普通发票", StringComparison.OrdinalIgnoreCase))
        {
            return "电子发票（普通发票）";
        }

        if (fullText.Contains("专用发票", StringComparison.OrdinalIgnoreCase))
        {
            return "增值税专用发票";
        }

        if (fullText.Contains("普通发票", StringComparison.OrdinalIgnoreCase))
        {
            return "增值税普通发票";
        }

        if (EInvoice20DigitRegex().IsMatch(fullText))
        {
            return "电子发票";
        }

        return "增值税发票";
    }

    private static (string Value, OcrTextBlock? Block) ExtractCode(List<OcrTextBlock> blocks, string fullText)
    {
        var m = InvoiceCodeRegex().Match(fullText);
        if (m.Success)
        {
            var code = m.Groups[1].Value;
            var blk = blocks.FirstOrDefault(b => b.Text.Contains(code, StringComparison.Ordinal));
            return (code, blk);
        }

        var label = blocks.FirstOrDefault(b => b.Text.Contains("发票代码", StringComparison.Ordinal));
        if (label is not null)
        {
            var neighbor = FindRightNeighbor(blocks, label);
            if (neighbor is not null)
            {
                var digits = Regex.Match(neighbor.Text, @"\d{10,12}");
                if (digits.Success)
                {
                    return (digits.Value, neighbor);
                }
            }
        }

        return (string.Empty, null);
    }

    private static (string Value, OcrTextBlock? Block) ExtractNumber(List<OcrTextBlock> blocks, string fullText)
    {
        var m = InvoiceNumberRegex().Match(fullText);
        if (m.Success)
        {
            var num = m.Groups[1].Value;
            var blk = blocks.FirstOrDefault(b => b.Text.Contains(num, StringComparison.Ordinal));
            return (num, blk);
        }

        var label = blocks.FirstOrDefault(b => b.Text.Contains("发票号码", StringComparison.Ordinal));
        if (label is not null)
        {
            var neighbor = FindRightNeighbor(blocks, label);
            if (neighbor is not null)
            {
                var digits = Regex.Match(neighbor.Text, @"\d{20}|\d{8}");
                if (digits.Success)
                {
                    return (digits.Value, neighbor);
                }
            }
        }

        var eInv = EInvoice20DigitRegex().Match(fullText);
        if (eInv.Success)
        {
            var num = eInv.Groups[1].Value;
            var blk = blocks.FirstOrDefault(b => b.Text.Contains(num, StringComparison.Ordinal));
            return (num, blk);
        }

        return (string.Empty, null);
    }

    private static (string Value, OcrTextBlock? Block) ExtractDate(List<OcrTextBlock> blocks, string fullText)
    {
        var m = IssueDateRegex().Match(fullText);
        if (!m.Success)
        {
            m = FallbackDateRegex().Match(fullText);
        }

        if (m.Success &&
            int.TryParse(m.Groups[1].Value, out var year) &&
            int.TryParse(m.Groups[2].Value, out var month) &&
            int.TryParse(m.Groups[3].Value, out var day))
        {
            var formatted = $"{year:D4}-{month:D2}-{day:D2}";
            var blk = blocks.FirstOrDefault(b => b.Text.Contains(m.Groups[1].Value, StringComparison.Ordinal) &&
                                                 (b.Text.Contains("年") || b.Text.Contains("-") || b.Text.Contains("/")));
            return (formatted, blk);
        }

        return (string.Empty, null);
    }

    private static void ExtractParties(List<OcrTextBlock> blocks, BoundingBox regionBounds, InvoiceRecord record)
    {
        var midX = regionBounds.X + (regionBounds.Width * 0.5f);
        var nameMatches = new List<(string Name, OcrTextBlock Block)>();
        var taxMatches = new List<(string TaxId, OcrTextBlock Block)>();

        foreach (var blk in blocks)
        {
            var text = blk.Text.Trim();
            var nameMatch = Regex.Match(text, @"名\s*称[：:\s]*(.+)");
            if (nameMatch.Success)
            {
                var candidate = nameMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) && !candidate.StartsWith("纳税人", StringComparison.Ordinal))
                {
                    nameMatches.Add((candidate, blk));
                }
                else
                {
                    var right = FindRightNeighbor(blocks, blk);
                    if (right is not null && !right.Text.Contains("名称", StringComparison.Ordinal))
                    {
                        nameMatches.Add((right.Text.Trim(), right));
                    }
                }
            }

            if (text.Contains("纳税人识别号", StringComparison.Ordinal) ||
                text.Contains("统一社会信用代码", StringComparison.Ordinal) ||
                TaxIdRegex().IsMatch(text))
            {
                // Avoid confusing 20-digit e-invoice number with tax ID
                if (!text.Contains("发票号码", StringComparison.Ordinal) &&
                    !EInvoice20DigitRegex().IsMatch(text))
                {
                    var tm = TaxIdRegex().Match(text);
                    if (tm.Success)
                    {
                        taxMatches.Add((tm.Groups[1].Value, blk));
                    }
                    else
                    {
                        var right = FindRightNeighbor(blocks, blk);
                        if (right is not null)
                        {
                            var rtm = TaxIdRegex().Match(right.Text);
                            if (rtm.Success && !EInvoice20DigitRegex().IsMatch(right.Text))
                            {
                                taxMatches.Add((rtm.Groups[1].Value, right));
                            }
                        }
                    }
                }
            }
        }

        if (nameMatches.Count >= 2)
        {
            // Check horizontal side-by-side layout (e-invoice) vs stacked layout (traditional)
            var first = nameMatches[0];
            var second = nameMatches[1];
            var verticalDiff = Math.Abs(first.Block.Bounds.CenterY - second.Block.Bounds.CenterY);
            if (verticalDiff < Math.Max(40f, regionBounds.Height * 0.12f))
            {
                var orderedByX = new[] { first, second }.OrderBy(x => x.Block.Bounds.CenterX).ToArray();
                record.BuyerName = orderedByX[0].Name;
                record.SellerName = orderedByX[1].Name;
                SetFieldMeta(record, nameof(InvoiceRecord.BuyerName), orderedByX[0].Block);
                SetFieldMeta(record, nameof(InvoiceRecord.SellerName), orderedByX[1].Block);
            }
            else
            {
                record.BuyerName = first.Name;
                record.SellerName = second.Name;
                SetFieldMeta(record, nameof(InvoiceRecord.BuyerName), first.Block);
                SetFieldMeta(record, nameof(InvoiceRecord.SellerName), second.Block);
            }
        }
        else if (nameMatches.Count == 1)
        {
            var single = nameMatches[0];
            if (single.Block.Bounds.CenterX <= midX)
            {
                record.BuyerName = single.Name;
                SetFieldMeta(record, nameof(InvoiceRecord.BuyerName), single.Block);
            }
            else
            {
                record.SellerName = single.Name;
                SetFieldMeta(record, nameof(InvoiceRecord.SellerName), single.Block);
            }
        }

        if (taxMatches.Count >= 2)
        {
            var first = taxMatches[0];
            var second = taxMatches[1];
            var verticalDiff = Math.Abs(first.Block.Bounds.CenterY - second.Block.Bounds.CenterY);
            if (verticalDiff < Math.Max(40f, regionBounds.Height * 0.12f))
            {
                var orderedByX = new[] { first, second }.OrderBy(x => x.Block.Bounds.CenterX).ToArray();
                record.BuyerTaxId = orderedByX[0].TaxId;
                record.SellerTaxId = orderedByX[1].TaxId;
                SetFieldMeta(record, nameof(InvoiceRecord.BuyerTaxId), orderedByX[0].Block);
                SetFieldMeta(record, nameof(InvoiceRecord.SellerTaxId), orderedByX[1].Block);
            }
            else
            {
                record.BuyerTaxId = first.TaxId;
                record.SellerTaxId = second.TaxId;
                SetFieldMeta(record, nameof(InvoiceRecord.BuyerTaxId), first.Block);
                SetFieldMeta(record, nameof(InvoiceRecord.SellerTaxId), second.Block);
            }
        }
        else if (taxMatches.Count == 1)
        {
            record.BuyerTaxId = taxMatches[0].TaxId;
            SetFieldMeta(record, nameof(InvoiceRecord.BuyerTaxId), taxMatches[0].Block);
        }
    }

    private static void ExtractTotals(List<OcrTextBlock> blocks, InvoiceRecord record)
    {
        // 1. 价税合计（小写）
        var totalRowAnchors = blocks
            .Where(b => b.Text.Contains("价税合计", StringComparison.Ordinal) ||
                        b.Text.Contains("小写", StringComparison.Ordinal))
            .ToList();

        foreach (var anchor in totalRowAnchors)
        {
            var inline = ParseLastCurrency(anchor.Text);
            if (inline.HasValue)
            {
                record.TotalWithTax = inline.Value;
                SetFieldMeta(record, nameof(InvoiceRecord.TotalWithTax), anchor);
                break;
            }

            var sameRow = blocks
                .Where(b => Math.Abs(b.Bounds.CenterY - anchor.Bounds.CenterY) <= Math.Max(24f, anchor.Bounds.Height * 1.4f))
                .OrderByDescending(b => b.Bounds.X)
                .ToList();

            foreach (var cand in sameRow)
            {
                var val = ParseLastCurrency(cand.Text);
                if (val.HasValue)
                {
                    record.TotalWithTax = val.Value;
                    SetFieldMeta(record, nameof(InvoiceRecord.TotalWithTax), cand);
                    break;
                }
            }

            if (record.TotalWithTax.HasValue)
            {
                break;
            }
        }

        // 2. 合计金额 & 合计税额
        var explicitAmount = blocks.FirstOrDefault(b => b.Text.Contains("合计金额", StringComparison.Ordinal));
        if (explicitAmount is not null)
        {
            var val = ParseLastCurrency(explicitAmount.Text) ?? ParseLastCurrency(FindRightNeighbor(blocks, explicitAmount)?.Text);
            if (val.HasValue)
            {
                record.TotalAmount = val.Value;
                SetFieldMeta(record, nameof(InvoiceRecord.TotalAmount), explicitAmount);
            }
        }

        var explicitTax = blocks.FirstOrDefault(b => b.Text.Contains("合计税额", StringComparison.Ordinal));
        if (explicitTax is not null)
        {
            var val = ParseLastCurrency(explicitTax.Text) ?? ParseLastCurrency(FindRightNeighbor(blocks, explicitTax)?.Text);
            if (val.HasValue)
            {
                record.TotalTax = val.Value;
                SetFieldMeta(record, nameof(InvoiceRecord.TotalTax), explicitTax);
            }
        }

        if (!record.TotalAmount.HasValue || !record.TotalTax.HasValue)
        {
            var summaryLabel = blocks.FirstOrDefault(b =>
                Regex.IsMatch(b.Text, @"合\s*计") &&
                !b.Text.Contains("价税合计", StringComparison.Ordinal));

            if (summaryLabel is not null)
            {
                var rowBlocks = blocks
                    .Where(b => Math.Abs(b.Bounds.CenterY - summaryLabel.Bounds.CenterY) <= Math.Max(24f, summaryLabel.Bounds.Height * 1.3f))
                    .OrderBy(b => b.Bounds.X)
                    .ToList();

                var currencyBlocks = new List<(decimal Amount, OcrTextBlock Block)>();
                foreach (var rb in rowBlocks)
                {
                    foreach (Match m in CurrencyRegex().Matches(rb.Text))
                    {
                        if (TryParseDecimal(m.Groups[1].Value, out var dec))
                        {
                            currencyBlocks.Add((dec, rb));
                        }
                    }
                }

                if (currencyBlocks.Count >= 2)
                {
                    record.TotalAmount ??= currencyBlocks[0].Amount;
                    record.TotalTax ??= currencyBlocks[^1].Amount;
                    SetFieldMeta(record, nameof(InvoiceRecord.TotalAmount), currencyBlocks[0].Block);
                    SetFieldMeta(record, nameof(InvoiceRecord.TotalTax), currencyBlocks[^1].Block);
                }
                else if (currencyBlocks.Count == 1)
                {
                    record.TotalAmount ??= currencyBlocks[0].Amount;
                    SetFieldMeta(record, nameof(InvoiceRecord.TotalAmount), currencyBlocks[0].Block);
                }
            }
        }
    }

    private static List<InvoiceItem> ExtractItems(List<OcrTextBlock> blocks, BoundingBox regionBounds)
    {
        var headerBlock = blocks.FirstOrDefault(b =>
            b.Text.Contains("货物或应税劳务", StringComparison.Ordinal) ||
            b.Text.Contains("项目名称", StringComparison.Ordinal) ||
            b.Text.Contains("应税劳务", StringComparison.Ordinal));

        var endBlock = blocks.FirstOrDefault(b =>
            (Regex.IsMatch(b.Text, @"合\s*计") || b.Text.Contains("价税合计", StringComparison.Ordinal)) &&
            (headerBlock is null || b.Bounds.CenterY > headerBlock.Bounds.CenterY));

        var minY = headerBlock is not null ? headerBlock.Bounds.Bottom : regionBounds.Y + (regionBounds.Height * 0.25f);
        var maxY = endBlock is not null ? endBlock.Bounds.Y : regionBounds.Y + (regionBounds.Height * 0.78f);

        var bodyBlocks = blocks
            .Where(b => b.Bounds.CenterY > minY && b.Bounds.CenterY < maxY)
            .OrderBy(b => b.Bounds.CenterY)
            .ToList();

        if (bodyBlocks.Count == 0)
        {
            return [];
        }

        // Group into horizontal rows
        var rows = new List<List<OcrTextBlock>>();
        foreach (var blk in bodyBlocks)
        {
            var placed = false;
            foreach (var row in rows)
            {
                var refBlk = row[0];
                var tol = Math.Max(14f, Math.Min(refBlk.Bounds.Height, blk.Bounds.Height) * 0.7f);
                if (Math.Abs(blk.Bounds.CenterY - refBlk.Bounds.CenterY) <= tol)
                {
                    row.Add(blk);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                rows.Add([blk]);
            }
        }

        var items = new List<InvoiceItem>();
        foreach (var row in rows)
        {
            var ordered = row.OrderBy(b => b.Bounds.X).ToList();
            var joined = string.Join(" ", ordered.Select(b => b.Text.Trim()));

            // Filter noise/header continuation lines
            if (joined.Contains("规格型号", StringComparison.Ordinal) ||
                joined.Contains("税率", StringComparison.Ordinal) && joined.Contains("税额", StringComparison.Ordinal))
            {
                continue;
            }

            var itemName = ordered[0].Text.Trim();
            if (string.IsNullOrWhiteSpace(itemName) || itemName.All(ch => char.IsDigit(ch) || ch == '.'))
            {
                continue;
            }

            var item = new InvoiceItem
            {
                Name = itemName,
                Confidence = ordered.Min(b => b.Confidence),
                SourceBounds = BoundingBox.FromPoints(ordered
                    .SelectMany(b => new[]
                    {
                        (b.Bounds.X, b.Bounds.Y),
                        (b.Bounds.Right, b.Bounds.Bottom)
                    }).ToArray())
            };

            var rateMatch = TaxRateRegex().Match(joined);
            if (rateMatch.Success)
            {
                item.TaxRate = rateMatch.Groups[1].Value;
            }

            var decimals = new List<decimal>();
            foreach (var blk in ordered.Skip(1))
            {
                var clean = blk.Text.Trim();
                if (clean.EndsWith('%'))
                {
                    continue;
                }

                foreach (Match m in CurrencyRegex().Matches(clean))
                {
                    if (TryParseDecimal(m.Groups[1].Value, out var d))
                    {
                        decimals.Add(d);
                    }
                }
            }

            if (decimals.Count >= 2)
            {
                item.TaxAmount = decimals[^1];
                item.Amount = decimals[^2];
                if (decimals.Count >= 3)
                {
                    item.UnitPrice = decimals[^3];
                }
            }
            else if (decimals.Count == 1)
            {
                item.Amount = decimals[0];
            }

            items.Add(item);
        }

        return items;
    }

    private static OcrTextBlock? FindRightNeighbor(List<OcrTextBlock> blocks, OcrTextBlock anchor) =>
        blocks
            .Where(b => !ReferenceEquals(b, anchor) &&
                        b.Bounds.X > anchor.Bounds.X &&
                        Math.Abs(b.Bounds.CenterY - anchor.Bounds.CenterY) <= Math.Max(20f, anchor.Bounds.Height * 1.2f))
            .OrderBy(b => b.Bounds.X)
            .FirstOrDefault();

    private static decimal? ParseLastCurrency(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var matches = CurrencyRegex().Matches(text);
        if (matches.Count == 0)
        {
            return null;
        }

        return TryParseDecimal(matches[^1].Groups[1].Value, out var val) ? val : null;
    }

    private static bool TryParseDecimal(string raw, out decimal value)
    {
        var normalized = raw.Replace(",", "", StringComparison.Ordinal).Trim();
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static void SetFieldMeta(InvoiceRecord record, string fieldName, OcrTextBlock? block)
    {
        if (block is null)
        {
            return;
        }

        record.FieldBounds[fieldName] = block.Bounds;
        record.FieldConfidences[fieldName] = block.Confidence;
    }
}
