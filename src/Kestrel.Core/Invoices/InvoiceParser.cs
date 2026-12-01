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

    [GeneratedRegex(@"(?<!\d\.)[¥￥]?\s*(-?[0-9,]+\.\d{1,2})(?!\.\d|\d)")]
    private static partial Regex CurrencyRegex();

    [GeneratedRegex(@"(?<!\d\.)[¥￥]?\s*(-?[0-9,]+(?:\.\d+)?)(?!\.\d)")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(?<=\d)\s*[\.。·．]\s*(?=\d)")]
    private static partial Regex SplitDecimalDotRegex();

    [GeneratedRegex(@"(?<=\d),(?=\d{2}(?!\d))")]
    private static partial Regex DecimalCommaRegex();

    [GeneratedRegex(@"(?<![A-Z0-9])([0-9A-Z]{15}|[0-9A-Z]{18}|[0-9A-Z]{20})(?![A-Z0-9])")]
    private static partial Regex TaxIdRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?%|免税|不征税)")]
    private static partial Regex TaxRateRegex();

    [GeneratedRegex(@"负?[零壹贰貮叁肆伍陆柒捌玖拾佰仟万亿圆园元角分整正]+")]
    private static partial Regex ChineseUpperAmountRegex();

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\s])([A-Za-z0-9][A-Za-z0-9\*\-×xX/\.\+]*)$")]
    private static partial Regex TrailingSpecInNameRegex();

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
            var contItems = ExtractItems(blocks, region.Bounds, page.Id);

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
        ExtractTotals(blocks, region.Bounds, record);
        ExtractRemarks(blocks, region.Bounds, record);
        record.Items = ExtractItems(blocks, region.Bounds, page.Id);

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

        var seenNameBlocks = new HashSet<OcrTextBlock>(ReferenceEqualityComparer.Instance);

        foreach (var blk in blocks)
        {
            var text = blk.Text.Trim();
            var nameMatch = Regex.Match(text, @"名\s*称[：:\s]*(.+)");
            if (nameMatch.Success)
            {
                var candidate = nameMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) && !candidate.StartsWith("纳税人", StringComparison.Ordinal))
                {
                    if (seenNameBlocks.Add(blk))
                    {
                        nameMatches.Add((candidate, blk));
                    }
                }
                else
                {
                    var right = FindRightNeighbor(blocks, blk);
                    if (right is not null && !right.Text.Contains("名称", StringComparison.Ordinal) && seenNameBlocks.Add(right))
                    {
                        nameMatches.Add((right.Text.Trim(), right));
                    }
                }
            }
            else if (Regex.Match(text, @"^称\s*[：:]\s*(.*)$") is { Success: true } splitNameMatch)
            {
                // RapidOCR occasionally splits "名" and "称：公司名" into two adjacent horizontal boxes
                var candidate = splitNameMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) && !candidate.StartsWith("纳税人", StringComparison.Ordinal))
                {
                    if (seenNameBlocks.Add(blk))
                    {
                        nameMatches.Add((candidate, blk));
                    }
                }
                else
                {
                    var right = FindRightNeighbor(blocks, blk);
                    if (right is not null && !right.Text.Contains("名称", StringComparison.Ordinal) && seenNameBlocks.Add(right))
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

    private static void ExtractTotals(List<OcrTextBlock> blocks, BoundingBox regionBounds, InvoiceRecord record)
    {
        var lowerHalfY = regionBounds.Y + (regionBounds.Height * 0.45f);
        var (summaryAnchor, summarySecondBlock) = FindSummaryTotalAnchor(blocks, regionBounds);

        // 1. 价税合计（小写优先，缺失或小数点丢失时回退到大写金额）
        var totalRowAnchors = blocks
            .Where(b => b.Text.Contains("价税合计", StringComparison.Ordinal) ||
                        b.Text.Contains("小写", StringComparison.Ordinal) ||
                        (b.Bounds.CenterY >= lowerHalfY && b.Text.Contains("大写", StringComparison.Ordinal)))
            .OrderBy(b => b.Text.Contains("小写", StringComparison.Ordinal) && ParseLastCurrency(b.Text).HasValue ? 0
                : b.Text.Contains("价税合计", StringComparison.Ordinal) ? 1
                : b.Text.Contains("小写", StringComparison.Ordinal) ? 2 : 3)
            .ThenByDescending(b => b.Bounds.CenterY >= lowerHalfY)
            .ThenBy(b => b.Bounds.CenterY)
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

            var hasDistinctSummaryAbove = summaryAnchor is not null &&
                (anchor.Bounds.CenterY - summaryAnchor.Bounds.CenterY) >= 16f;

            var sameRow = blocks
                .Where(b =>
                {
                    var tol = Math.Max(18f, Math.Min(anchor.Bounds.Height, b.Bounds.Height) * 0.85f);
                    var distToAnchor = Math.Abs(b.Bounds.CenterY - anchor.Bounds.CenterY);
                    if (distToAnchor > tol)
                    {
                        return false;
                    }

                    // Never pull values from the 合计 row above into the 价税合计 row
                    if (hasDistinctSummaryAbove &&
                        Math.Abs(b.Bounds.CenterY - summaryAnchor!.Bounds.CenterY) < distToAnchor)
                    {
                        return false;
                    }

                    return true;
                })
                .OrderBy(b => b.Text.Contains("小写", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(b => HasCurrencySymbol(b.Text) ? 0 : 1)
                .ThenBy(b => Math.Abs(b.Bounds.CenterY - anchor.Bounds.CenterY) <= 14f ? 0 : 1)
                .ThenByDescending(b => b.Bounds.X)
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

            foreach (var cand in sameRow)
            {
                if (TryParseChineseUpperAmount(cand.Text, out var upperVal))
                {
                    record.TotalWithTax = upperVal;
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
            if (summaryAnchor is not null)
            {
                var rowBlocks = blocks
                    .Where(b => !ReferenceEquals(b, summaryAnchor) &&
                                !ReferenceEquals(b, summarySecondBlock) &&
                                Math.Abs(b.Bounds.CenterY - summaryAnchor.Bounds.CenterY) <= Math.Max(18f, Math.Min(summaryAnchor.Bounds.Height, b.Bounds.Height) * 1.1f))
                    .OrderBy(b => b.Bounds.X)
                    .ToList();

                var currencyBlocks = new List<(decimal Amount, OcrTextBlock Block)>();
                foreach (var rb in rowBlocks)
                {
                    var normalized = NormalizeNumericText(rb.Text);
                    foreach (Match m in CurrencyRegex().Matches(normalized))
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

    private sealed record TableColumnLayout(
        BoundingBox? Spec,
        BoundingBox? Unit,
        BoundingBox? Quantity,
        BoundingBox? UnitPrice,
        BoundingBox? Amount,
        BoundingBox? TaxRate,
        BoundingBox? TaxAmount);

    private sealed record ParsedNumberToken(
        decimal Value,
        bool HasDecimal,
        int DecimalPlaces,
        float CenterX,
        OcrTextBlock Block);

    private static List<InvoiceItem> ExtractItems(List<OcrTextBlock> blocks, BoundingBox regionBounds, Guid pageId)
    {
        var headerBlock = blocks.FirstOrDefault(b =>
            b.Text.Contains("货物或应税劳务", StringComparison.Ordinal) ||
            b.Text.Contains("项目名称", StringComparison.Ordinal) ||
            b.Text.Contains("应税劳务", StringComparison.Ordinal));

        var (summaryAnchor, summarySecondBlock) = FindSummaryTotalAnchor(blocks, regionBounds, headerBlock?.Bounds.CenterY);
        var totalWithTaxAnchor = blocks.FirstOrDefault(b =>
            b.Text.Contains("价税合计", StringComparison.Ordinal) &&
            (headerBlock is null || b.Bounds.CenterY > headerBlock.Bounds.CenterY));

        List<OcrTextBlock> headerRowBlocks = [];
        if (headerBlock is not null)
        {
            headerRowBlocks = blocks
                .Where(b => Math.Abs(b.Bounds.CenterY - headerBlock.Bounds.CenterY) <= Math.Max(8f, Math.Min(headerBlock.Bounds.Height, b.Bounds.Height) * 0.55f))
                .OrderBy(b => b.Bounds.X)
                .ToList();
        }

        var layout = DetectTableColumnLayout(headerRowBlocks);
        var minY = headerRowBlocks.Count > 0
            ? headerRowBlocks.Max(b => b.Bounds.Bottom)
            : regionBounds.Y + (regionBounds.Height * 0.25f);

        float maxY;
        if (summaryAnchor is not null)
        {
            var summaryMidX = regionBounds.X + (regionBounds.Width * 0.45f);
            var summaryRowBlocks = blocks
                .Where(b =>
                    ReferenceEquals(b, summaryAnchor) ||
                    ReferenceEquals(b, summarySecondBlock) ||
                    (b.Bounds.CenterX >= summaryMidX &&
                     Math.Abs(b.Bounds.CenterY - summaryAnchor.Bounds.CenterY) <= Math.Max(14f, Math.Min(summaryAnchor.Bounds.Height, b.Bounds.Height) * 0.75f)))
                .ToList();
            maxY = summaryRowBlocks.Count > 0 ? summaryRowBlocks.Min(b => b.Bounds.Y) : summaryAnchor.Bounds.Y;
        }
        else if (totalWithTaxAnchor is not null)
        {
            maxY = totalWithTaxAnchor.Bounds.Y;
        }
        else
        {
            maxY = regionBounds.Y + (regionBounds.Height * 0.78f);
        }

        var bodyBlocks = blocks
            .Where(b => b.Bounds.CenterY > minY && b.Bounds.CenterY < maxY)
            .OrderBy(b => b.Bounds.CenterY)
            .ToList();

        if (bodyBlocks.Count == 0)
        {
            return [];
        }

        // Group into horizontal rows, keeping vertically stacked blocks in the same column
        // (e.g. tightly-spaced wrapped item name lines) on separate rows in Y order.
        var rows = new List<List<OcrTextBlock>>();
        foreach (var blk in bodyBlocks)
        {
            var placed = false;
            foreach (var row in rows)
            {
                var refBlk = row[0];
                var tol = Math.Max(14f, Math.Min(refBlk.Bounds.Height, blk.Bounds.Height) * 0.7f);
                if (Math.Abs(blk.Bounds.CenterY - refBlk.Bounds.CenterY) <= tol &&
                    !HasStrongHorizontalOverlap(row, blk))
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
                (joined.Contains("税率", StringComparison.Ordinal) && joined.Contains("税额", StringComparison.Ordinal)))
            {
                continue;
            }

            var itemName = ordered[0].Text.Trim();
            if (string.IsNullOrWhiteSpace(itemName) || itemName.All(ch => char.IsDigit(ch) || ch == '.'))
            {
                continue;
            }

            if (TryMergeWrappedItemName(items, ordered, joined, layout, regionBounds))
            {
                continue;
            }

            var item = new InvoiceItem
            {
                Name = itemName,
                Confidence = ordered.Min(b => b.Confidence),
                SourcePageId = pageId,
                SourceBounds = BoundingBox.FromPoints(ordered
                    .SelectMany(b => new[]
                    {
                        (b.Bounds.X, b.Bounds.Y),
                        (b.Bounds.Right, b.Bounds.Bottom)
                    }).ToArray())
            };
            SetItemFieldBounds(item, nameof(InvoiceItem.Name), ordered[0].Bounds);

            OcrTextBlock? rateBlock = null;
            foreach (var blk in ordered.Skip(1))
            {
                var rateMatch = TaxRateRegex().Match(blk.Text.Trim());
                if (rateMatch.Success)
                {
                    item.TaxRate = rateMatch.Groups[1].Value;
                    rateBlock = blk;
                    SetItemFieldBounds(item, nameof(InvoiceItem.TaxRate), blk.Bounds);
                    break;
                }
            }

            if (string.IsNullOrEmpty(item.TaxRate))
            {
                var rateMatch = TaxRateRegex().Match(joined);
                if (rateMatch.Success)
                {
                    item.TaxRate = rateMatch.Groups[1].Value;
                    var fallbackRateBlock = ordered.FirstOrDefault(b => TaxRateRegex().IsMatch(b.Text));
                    if (fallbackRateBlock is not null)
                    {
                        SetItemFieldBounds(item, nameof(InvoiceItem.TaxRate), fallbackRateBlock.Bounds);
                    }
                }
            }

            var numberTokens = new List<ParsedNumberToken>();
            foreach (var blk in ordered.Skip(1))
            {
                if (ReferenceEquals(blk, rateBlock))
                {
                    continue;
                }

                var clean = blk.Text.Trim();
                if (clean.EndsWith('%') || clean is "免税" or "不征税")
                {
                    continue;
                }

                if (string.IsNullOrEmpty(item.Specification) &&
                    IsLikelySpecBlock(blk, clean, rateBlock, layout))
                {
                    item.Specification = clean;
                    SetItemFieldBounds(item, nameof(InvoiceItem.Specification), blk.Bounds);
                    continue;
                }

                var normalized = NormalizeNumericText(clean);
                var matches = NumberRegex().Matches(normalized);
                if (matches.Count == 0)
                {
                    if (string.IsNullOrEmpty(item.Unit) &&
                        IsLikelyUnitBlock(blk, clean, rateBlock, layout))
                    {
                        item.Unit = clean;
                        SetItemFieldBounds(item, nameof(InvoiceItem.Unit), blk.Bounds);
                    }

                    continue;
                }

                var count = matches.Count;
                for (var idx = 0; idx < count; idx++)
                {
                    var rawVal = matches[idx].Groups[1].Value;
                    if (!TryParseDecimal(rawVal, out var d))
                    {
                        continue;
                    }

                    var dotIdx = rawVal.IndexOf('.');
                    var decimalPlaces = dotIdx >= 0 ? rawVal.Length - dotIdx - 1 : 0;
                    // Spread multiple numbers inside one merged OCR box evenly across its X span
                    var estCenterX = count == 1
                        ? blk.Bounds.CenterX
                        : blk.Bounds.X + (blk.Bounds.Width * ((idx + 0.5f) / count));

                    numberTokens.Add(new ParsedNumberToken(d, dotIdx >= 0, decimalPlaces, estCenterX, blk));
                }
            }

            AssignItemNumericFields(item, numberTokens, rateBlock, layout);
            TrySplitMergedNameAndSpec(item, ordered[0], layout);
            TryInferMissingQuantityFromAmountAndPrice(item);
            items.Add(item);
        }

        return items;
    }

    private static (OcrTextBlock? Anchor, OcrTextBlock? SecondBlock) FindSummaryTotalAnchor(
        List<OcrTextBlock> blocks,
        BoundingBox regionBounds,
        float? minY = null)
    {
        var single = blocks.FirstOrDefault(b =>
            (!minY.HasValue || b.Bounds.CenterY > minY.Value) &&
            !b.Text.Contains("价税合计", StringComparison.Ordinal) &&
            !b.Text.Contains('*', StringComparison.Ordinal) &&
            Regex.IsMatch(b.Text, @"合\s*计"));

        if (single is not null)
        {
            return (single, null);
        }

        var leftLimitX = regionBounds.X + (regionBounds.Width * 0.55f);
        var maxPairGap = Math.Max(120f, regionBounds.Width * 0.25f);
        var minFallbackY = minY ?? (regionBounds.Y + (regionBounds.Height * 0.35f));

        foreach (var heBlock in blocks)
        {
            if (heBlock.Bounds.CenterY <= minFallbackY || heBlock.Bounds.CenterX > leftLimitX)
            {
                continue;
            }

            if (!string.Equals(heBlock.Text.Trim(), "合", StringComparison.Ordinal))
            {
                continue;
            }

            var jiBlock = blocks.FirstOrDefault(other =>
                !ReferenceEquals(other, heBlock) &&
                other.Bounds.X > heBlock.Bounds.X &&
                (other.Bounds.X - heBlock.Bounds.Right) <= maxPairGap &&
                Math.Abs(other.Bounds.CenterY - heBlock.Bounds.CenterY) <= Math.Max(24f, heBlock.Bounds.Height * 1.4f) &&
                string.Equals(other.Text.Trim(), "计", StringComparison.Ordinal));

            if (jiBlock is not null)
            {
                return (heBlock, jiBlock);
            }
        }

        return (null, null);
    }

    private static TableColumnLayout DetectTableColumnLayout(List<OcrTextBlock> headerRowBlocks)
    {
        if (headerRowBlocks.Count == 0)
        {
            return new TableColumnLayout(null, null, null, null, null, null, null);
        }

        static BoundingBox? FindBounds(List<OcrTextBlock> row, Func<string, bool> predicate) =>
            row.FirstOrDefault(b => predicate(Regex.Replace(b.Text, @"\s+", "")))?.Bounds;

        static BoundingBox? FindPairedBounds(List<OcrTextBlock> row, string firstChar, string secondChar)
        {
            for (var i = 0; i < row.Count - 1; i++)
            {
                if (string.Equals(row[i].Text.Trim(), firstChar, StringComparison.Ordinal) &&
                    string.Equals(row[i + 1].Text.Trim(), secondChar, StringComparison.Ordinal))
                {
                    return BoundingBox.FromPoints(
                    [
                        (row[i].Bounds.X, row[i].Bounds.Y),
                        (row[i].Bounds.Right, row[i].Bounds.Bottom),
                        (row[i + 1].Bounds.X, row[i + 1].Bounds.Y),
                        (row[i + 1].Bounds.Right, row[i + 1].Bounds.Bottom)
                    ]);
                }
            }

            return null;
        }

        var amountBounds = FindBounds(headerRowBlocks, t => t == "金额" || t.Contains("金额", StringComparison.Ordinal))
            ?? FindPairedBounds(headerRowBlocks, "金", "额");
        var taxRateBounds = FindBounds(headerRowBlocks, t => t.Contains("税率", StringComparison.Ordinal) || t.Contains("征收率", StringComparison.Ordinal));

        // RapidOCR occasionally merges adjacent "金额" and "税率/征收率" headers into one box
        if (amountBounds is not null &&
            taxRateBounds is not null &&
            Math.Abs(amountBounds.X - taxRateBounds.X) < 1f &&
            Math.Abs(amountBounds.Width - taxRateBounds.Width) < 1f)
        {
            var splitW = amountBounds.Width * 0.42f;
            var orig = amountBounds;
            amountBounds = new BoundingBox(orig.X, orig.Y, splitW, orig.Height);
            taxRateBounds = new BoundingBox(orig.X + splitW, orig.Y, Math.Max(1f, orig.Width - splitW), orig.Height);
        }

        return new TableColumnLayout(
            Spec: FindBounds(headerRowBlocks, t => t.Contains("规格", StringComparison.Ordinal)),
            Unit: FindBounds(headerRowBlocks, t => t == "单位" || t.Contains("单位", StringComparison.Ordinal))
                  ?? FindPairedBounds(headerRowBlocks, "单", "位"),
            Quantity: FindBounds(headerRowBlocks, t => t == "数量" || t.Contains("数量", StringComparison.Ordinal))
                      ?? FindPairedBounds(headerRowBlocks, "数", "量"),
            UnitPrice: FindBounds(headerRowBlocks, t => t == "单价" || t.Contains("单价", StringComparison.Ordinal))
                       ?? FindPairedBounds(headerRowBlocks, "单", "价"),
            Amount: amountBounds,
            TaxRate: taxRateBounds,
            TaxAmount: FindBounds(headerRowBlocks, t => t == "税额" || t.Contains("税额", StringComparison.Ordinal))
                       ?? FindPairedBounds(headerRowBlocks, "税", "额"));
    }

    private static bool HasStrongHorizontalOverlap(List<OcrTextBlock> row, OcrTextBlock candidate)
    {
        foreach (var existing in row)
        {
            var overlapX = Math.Min(existing.Bounds.Right, candidate.Bounds.Right) -
                           Math.Max(existing.Bounds.X, candidate.Bounds.X);
            if (overlapX <= 0f)
            {
                continue;
            }

            var minWidth = Math.Max(1f, Math.Min(existing.Bounds.Width, candidate.Bounds.Width));
            if (overlapX / minWidth >= 0.45f)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMergeWrappedItemName(
        List<InvoiceItem> items,
        List<OcrTextBlock> ordered,
        string joined,
        TableColumnLayout layout,
        BoundingBox regionBounds)
    {
        if (items.Count == 0 || TaxRateRegex().IsMatch(joined))
        {
            return false;
        }

        var prev = items[^1];
        if (prev.SourceBounds is null)
        {
            return false;
        }

        var first = ordered[0];
        // A new VAT line item typically starts with "*税收分类简称*..."
        if (first.Text.TrimStart().StartsWith('*'))
        {
            return false;
        }

        var rightLimit = layout.Spec?.X
            ?? layout.Unit?.X
            ?? layout.Quantity?.X
            ?? layout.Amount?.X
            ?? layout.TaxRate?.X
            ?? (regionBounds.X + (regionBounds.Width * 0.42f));

        if (ordered.Any(b => b.Bounds.CenterX >= rightLimit))
        {
            return false;
        }

        var verticalGap = first.Bounds.Y - prev.SourceBounds.Bottom;
        if (verticalGap > Math.Max(30f, first.Bounds.Height * 2.0f))
        {
            return false;
        }

        var extraText = string.Concat(ordered.Select(b => b.Text.Trim()));
        prev.Name = string.Concat(prev.Name, extraText);
        prev.Confidence = Math.Min(prev.Confidence, ordered.Min(b => b.Confidence));
        prev.SourceBounds = BoundingBox.FromPoints(
        [
            (prev.SourceBounds.X, prev.SourceBounds.Y),
            (prev.SourceBounds.Right, prev.SourceBounds.Bottom),
            (first.Bounds.X, first.Bounds.Y),
            (ordered[^1].Bounds.Right, ordered[^1].Bounds.Bottom)
        ]);
        if (prev.FieldBounds.TryGetValue(nameof(InvoiceItem.Name), out var existingNameBounds))
        {
            prev.FieldBounds[nameof(InvoiceItem.Name)] = BoundingBox.FromPoints(
            [
                (existingNameBounds.X, existingNameBounds.Y),
                (existingNameBounds.Right, existingNameBounds.Bottom),
                (first.Bounds.X, first.Bounds.Y),
                (ordered[^1].Bounds.Right, ordered[^1].Bounds.Bottom)
            ]);
        }
        return true;
    }

    private static bool IsLikelySpecBlock(
        OcrTextBlock blk,
        string clean,
        OcrTextBlock? rateBlock,
        TableColumnLayout layout)
    {
        if (layout.Spec is null || string.IsNullOrWhiteSpace(clean))
        {
            return false;
        }

        if (rateBlock is not null && blk.Bounds.CenterX >= rateBlock.Bounds.X)
        {
            return false;
        }

        var specLeft = layout.Spec.X - Math.Max(40f, layout.Spec.Width * 0.5f);
        var specRight = layout.Unit is not null
            ? (layout.Spec.Right + layout.Unit.X) / 2f
            : layout.Quantity is not null
                ? (layout.Spec.Right + layout.Quantity.X) / 2f
                : layout.Spec.Right + Math.Max(40f, layout.Spec.Width * 0.5f);

        return blk.Bounds.CenterX >= specLeft && blk.Bounds.CenterX < specRight;
    }

    private static void TrySplitMergedNameAndSpec(
        InvoiceItem item,
        OcrTextBlock nameBlock,
        TableColumnLayout layout)
    {
        if (layout.Spec is null || !string.IsNullOrEmpty(item.Specification))
        {
            return;
        }

        // Only split when the Name OCR box physically extends across the left edge of 规格型号
        if (nameBlock.Bounds.Right < layout.Spec.X + 12f)
        {
            return;
        }

        var match = TrailingSpecInNameRegex().Match(item.Name);
        if (!match.Success || match.Index <= 0)
        {
            return;
        }

        var specText = match.Groups[1].Value.Trim();
        var namePart = item.Name[..match.Index].TrimEnd();
        if (string.IsNullOrWhiteSpace(namePart) || string.IsNullOrWhiteSpace(specText))
        {
            return;
        }

        item.Name = namePart;
        item.Specification = specText;

        var splitX = Math.Clamp(layout.Spec.X, nameBlock.Bounds.X + 1f, nameBlock.Bounds.Right - 1f);
        SetItemFieldBounds(item, nameof(InvoiceItem.Name), new BoundingBox(
            nameBlock.Bounds.X,
            nameBlock.Bounds.Y,
            Math.Max(1f, splitX - nameBlock.Bounds.X),
            nameBlock.Bounds.Height));
        SetItemFieldBounds(item, nameof(InvoiceItem.Specification), new BoundingBox(
            splitX,
            nameBlock.Bounds.Y,
            Math.Max(1f, nameBlock.Bounds.Right - splitX),
            nameBlock.Bounds.Height));
    }

    private static void TryInferMissingQuantityFromAmountAndPrice(InvoiceItem item)
    {
        if (item.Quantity.HasValue || !item.Amount.HasValue || !item.UnitPrice.HasValue || item.UnitPrice.Value == 0m)
        {
            return;
        }

        var rawQty = item.Amount.Value / item.UnitPrice.Value;
        if (rawQty <= 0m)
        {
            return;
        }

        var roundedInt = Math.Round(rawQty, 0, MidpointRounding.AwayFromZero);
        if (roundedInt >= 1m && Math.Abs((roundedInt * item.UnitPrice.Value) - item.Amount.Value) <= 0.01m)
        {
            item.Quantity = roundedInt;
            return;
        }

        var rounded4 = Math.Round(rawQty, 4, MidpointRounding.AwayFromZero);
        if (rounded4 > 0m && Math.Abs((rounded4 * item.UnitPrice.Value) - item.Amount.Value) <= 0.01m)
        {
            item.Quantity = rounded4 / 1.000000000000000000000000000000m;
        }
    }

    private static void ExtractRemarks(List<OcrTextBlock> blocks, BoundingBox regionBounds, InvoiceRecord record)
    {
        var lowerHalfY = regionBounds.Y + (regionBounds.Height * 0.45f);
        var totalRowBlocks = blocks
            .Where(b => b.Bounds.CenterY >= lowerHalfY &&
                        (b.Text.Contains("价税合计", StringComparison.Ordinal) ||
                         b.Text.Contains("小写", StringComparison.Ordinal)))
            .ToList();

        if (totalRowBlocks.Count == 0)
        {
            return;
        }

        var minRemarkY = totalRowBlocks.Max(b => b.Bounds.Bottom);

        var footerBlock = blocks.FirstOrDefault(b =>
            b.Bounds.CenterY > minRemarkY &&
            (b.Text.Contains("开票人", StringComparison.Ordinal) ||
             b.Text.Contains("收款人", StringComparison.Ordinal) ||
             b.Text.Contains("复核", StringComparison.Ordinal)));

        var maxRemarkY = footerBlock is not null
            ? footerBlock.Bounds.Y
            : regionBounds.Bottom;

        if (maxRemarkY <= minRemarkY + 4f)
        {
            return;
        }

        var leftLabelLimitX = regionBounds.X + (regionBounds.Width * 0.25f);
        var remarkLabelBlocks = blocks
            .Where(b => b.Bounds.CenterY > minRemarkY &&
                        b.Bounds.CenterY < maxRemarkY &&
                        b.Bounds.CenterX <= leftLabelLimitX &&
                        b.Text.Trim() is "备" or "注" or "备注")
            .ToList();

        var remarkLabelSet = new HashSet<OcrTextBlock>(remarkLabelBlocks, ReferenceEqualityComparer.Instance);
        var minContentX = remarkLabelBlocks.Count > 0
            ? remarkLabelBlocks.Max(b => b.Bounds.Right) - 4f
            : regionBounds.X;

        var contentBlocks = blocks
            .Where(b => !remarkLabelSet.Contains(b) &&
                        b.Bounds.CenterY > minRemarkY &&
                        b.Bounds.CenterY < maxRemarkY &&
                        b.Bounds.CenterX >= minContentX &&
                        !b.Text.Contains("下载次数", StringComparison.Ordinal))
            .OrderBy(b => b.Bounds.CenterY)
            .ThenBy(b => b.Bounds.X)
            .ToList();

        if (contentBlocks.Count == 0)
        {
            return;
        }

        var lines = new List<List<OcrTextBlock>>();
        foreach (var blk in contentBlocks)
        {
            var placed = false;
            foreach (var line in lines)
            {
                var refBlk = line[0];
                var tol = Math.Max(12f, Math.Min(refBlk.Bounds.Height, blk.Bounds.Height) * 0.6f);
                if (Math.Abs(blk.Bounds.CenterY - refBlk.Bounds.CenterY) <= tol)
                {
                    line.Add(blk);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                lines.Add([blk]);
            }
        }

        var remarkText = string.Join(
            "\n",
            lines.Select(l => string.Join(" ", l.OrderBy(b => b.Bounds.X).Select(b => b.Text.Trim()))));

        if (string.IsNullOrWhiteSpace(remarkText))
        {
            return;
        }

        record.Remarks = remarkText;
        record.FieldBounds[nameof(InvoiceRecord.Remarks)] = BoundingBox.FromPoints(contentBlocks
            .SelectMany(b => new[]
            {
                (b.Bounds.X, b.Bounds.Y),
                (b.Bounds.Right, b.Bounds.Bottom)
            }).ToArray());
        record.FieldConfidences[nameof(InvoiceRecord.Remarks)] = contentBlocks.Min(b => b.Confidence);
    }

    private static bool IsLikelyUnitBlock(
        OcrTextBlock blk,
        string clean,
        OcrTextBlock? rateBlock,
        TableColumnLayout layout)
    {
        if (clean.Length > 6 || clean.Any(char.IsDigit))
        {
            return false;
        }

        if (rateBlock is not null && blk.Bounds.CenterX >= rateBlock.Bounds.X)
        {
            return false;
        }

        if (layout.Unit is not null)
        {
            var tol = Math.Max(45f, layout.Unit.Width * 1.4f);
            return Math.Abs(blk.Bounds.CenterX - layout.Unit.CenterX) <= tol;
        }

        return clean.Length <= 3;
    }

    private static void AssignItemNumericFields(
        InvoiceItem item,
        List<ParsedNumberToken> tokens,
        OcrTextBlock? rateBlock,
        TableColumnLayout layout)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        var taxRateBoundaryX = rateBlock?.Bounds.CenterX ?? layout.TaxRate?.CenterX;

        if (taxRateBoundaryX.HasValue)
        {
            var rightOfRate = tokens.Where(t => t.CenterX > taxRateBoundaryX.Value).ToList();
            if (rightOfRate.Count > 0)
            {
                var taxTok = rightOfRate.FirstOrDefault(t => t.HasDecimal) ?? rightOfRate[^1];
                item.TaxAmount = taxTok.Value;
                SetItemFieldBounds(item, nameof(InvoiceItem.TaxAmount), taxTok.Block.Bounds);
            }

            var leftOfRate = tokens.Where(t => t.CenterX < taxRateBoundaryX.Value).ToList();
            AssignLeftOfTaxRateTokens(item, leftOfRate, taxRateBoundaryX.Value, layout);
            return;
        }

        var currencyTokens = tokens.Where(t => t.HasDecimal && t.DecimalPlaces <= 2).ToList();
        if (currencyTokens.Count >= 2)
        {
            item.TaxAmount = currencyTokens[^1].Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.TaxAmount), currencyTokens[^1].Block.Bounds);
            item.Amount = currencyTokens[^2].Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.Amount), currencyTokens[^2].Block.Bounds);
            var remaining = tokens.Where(t => !ReferenceEquals(t, currencyTokens[^1]) && !ReferenceEquals(t, currencyTokens[^2])).ToList();
            AssignQuantityAndUnitPrice(item, remaining, layout);
        }
        else if (currencyTokens.Count == 1)
        {
            if (layout.TaxAmount is not null &&
                layout.Amount is not null &&
                Math.Abs(currencyTokens[0].CenterX - layout.TaxAmount.CenterX) < Math.Abs(currencyTokens[0].CenterX - layout.Amount.CenterX))
            {
                item.TaxAmount = currencyTokens[0].Value;
                SetItemFieldBounds(item, nameof(InvoiceItem.TaxAmount), currencyTokens[0].Block.Bounds);
            }
            else
            {
                item.Amount = currencyTokens[0].Value;
                SetItemFieldBounds(item, nameof(InvoiceItem.Amount), currencyTokens[0].Block.Bounds);
            }

            var remaining = tokens.Where(t => !ReferenceEquals(t, currencyTokens[0])).ToList();
            AssignQuantityAndUnitPrice(item, remaining, layout);
        }
        else
        {
            AssignQuantityAndUnitPrice(item, tokens, layout);
        }
    }

    private static void AssignLeftOfTaxRateTokens(
        InvoiceItem item,
        List<ParsedNumberToken> leftTokens,
        float taxRateBoundaryX,
        TableColumnLayout layout)
    {
        if (leftTokens.Count == 0)
        {
            return;
        }

        ParsedNumberToken? amountTok = null;
        if (layout.Amount is not null)
        {
            var amountLeftEdge = layout.UnitPrice is not null
                ? (layout.UnitPrice.Right + layout.Amount.X) / 2f
                : layout.Amount.X - 40f;

            amountTok = leftTokens
                .Where(t => t.CenterX >= amountLeftEdge && t.CenterX < taxRateBoundaryX)
                .OrderByDescending(t => t.HasDecimal && t.DecimalPlaces <= 2 ? 1 : 0)
                .ThenBy(t => Math.Abs(t.CenterX - layout.Amount.CenterX))
                .FirstOrDefault();
        }
        else
        {
            amountTok = leftTokens.LastOrDefault(t => t.HasDecimal && t.DecimalPlaces <= 2)
                ?? (leftTokens.Count == 1 ? leftTokens[0] : null);
        }

        if (amountTok is not null)
        {
            item.Amount = amountTok.Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.Amount), amountTok.Block.Bounds);
        }

        var remaining = leftTokens.Where(t => !ReferenceEquals(t, amountTok)).ToList();
        AssignQuantityAndUnitPrice(item, remaining, layout);
    }

    private static void AssignQuantityAndUnitPrice(
        InvoiceItem item,
        List<ParsedNumberToken> tokens,
        TableColumnLayout layout)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        if (tokens.Count >= 2)
        {
            item.Quantity = tokens[0].Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.Quantity), tokens[0].Block.Bounds);
            item.UnitPrice = tokens[^1].Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.UnitPrice), tokens[^1].Block.Bounds);
            return;
        }

        var single = tokens[0];
        if (layout.Quantity is not null && layout.UnitPrice is not null)
        {
            if (Math.Abs(single.CenterX - layout.Quantity.CenterX) <= Math.Abs(single.CenterX - layout.UnitPrice.CenterX))
            {
                item.Quantity = single.Value;
                SetItemFieldBounds(item, nameof(InvoiceItem.Quantity), single.Block.Bounds);
            }
            else
            {
                item.UnitPrice = single.Value;
                SetItemFieldBounds(item, nameof(InvoiceItem.UnitPrice), single.Block.Bounds);
            }
        }
        else if (single.DecimalPlaces > 2)
        {
            item.UnitPrice = single.Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.UnitPrice), single.Block.Bounds);
        }
        else
        {
            item.Quantity = single.Value;
            SetItemFieldBounds(item, nameof(InvoiceItem.Quantity), single.Block.Bounds);
        }
    }

    private static OcrTextBlock? FindRightNeighbor(List<OcrTextBlock> blocks, OcrTextBlock anchor) =>
        blocks
            .Where(b => !ReferenceEquals(b, anchor) &&
                        b.Bounds.X > anchor.Bounds.X &&
                        Math.Abs(b.Bounds.CenterY - anchor.Bounds.CenterY) <= Math.Max(20f, anchor.Bounds.Height * 1.2f))
            .OrderBy(b => b.Bounds.X)
            .FirstOrDefault();

    private static bool HasCurrencySymbol(string? text) =>
        !string.IsNullOrEmpty(text) && (text.Contains('¥') || text.Contains('￥'));

    private static string NormalizeNumericText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                >= '０' and <= '９' => (char)('0' + (chars[i] - '０')),
                '．' => '.',
                '，' => ',',
                _ => chars[i]
            };
        }

        var normalized = new string(chars);
        normalized = SplitDecimalDotRegex().Replace(normalized, ".");
        normalized = DecimalCommaRegex().Replace(normalized, ".");
        return normalized;
    }

    private static decimal? ParseLastCurrency(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = NormalizeNumericText(text);
        var matches = CurrencyRegex().Matches(normalized);
        if (matches.Count == 0)
        {
            return null;
        }

        return TryParseDecimal(matches[^1].Groups[1].Value, out var val) ? val : null;
    }

    public static bool TryParseChineseUpperAmount(string? text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var m = ChineseUpperAmountRegex().Match(text);
        if (!m.Success)
        {
            return false;
        }

        var raw = m.Value;
        var hasUnit = raw.IndexOfAny(['圆', '园', '元', '万', '亿', '角', '分']) >= 0;
        if (!hasUnit)
        {
            return false;
        }

        var isNegative = raw.StartsWith('负');
        if (isNegative)
        {
            raw = raw[1..];
        }

        raw = raw.Replace("整", "", StringComparison.Ordinal)
                 .Replace("正", "", StringComparison.Ordinal)
                 .Replace('园', '圆');

        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        var yuanIdx = raw.IndexOfAny(['圆', '元']);
        string intPart;
        string fracPart;

        if (yuanIdx >= 0)
        {
            intPart = raw[..yuanIdx];
            fracPart = raw[(yuanIdx + 1)..];
        }
        else if (raw.IndexOfAny(['角', '分']) >= 0)
        {
            intPart = string.Empty;
            fracPart = raw;
        }
        else
        {
            intPart = raw;
            fracPart = string.Empty;
        }

        decimal total = 0m;
        decimal section = 0m;
        decimal currentDigit = 0m;
        var hasDigit = false;
        var parsedAny = false;

        foreach (var ch in intPart)
        {
            if (TryGetChineseDigit(ch, out var digit))
            {
                currentDigit = digit;
                hasDigit = true;
                parsedAny = true;
                continue;
            }

            switch (ch)
            {
                case '拾':
                    section += (hasDigit ? currentDigit : 1m) * 10m;
                    currentDigit = 0m;
                    hasDigit = false;
                    parsedAny = true;
                    break;
                case '佰':
                    section += (hasDigit ? currentDigit : 1m) * 100m;
                    currentDigit = 0m;
                    hasDigit = false;
                    parsedAny = true;
                    break;
                case '仟':
                    section += (hasDigit ? currentDigit : 1m) * 1000m;
                    currentDigit = 0m;
                    hasDigit = false;
                    parsedAny = true;
                    break;
                case '万':
                    section += currentDigit;
                    total += section * 10000m;
                    section = 0m;
                    currentDigit = 0m;
                    hasDigit = false;
                    parsedAny = true;
                    break;
                case '亿':
                    section += currentDigit;
                    total = (total + section) * 100000000m;
                    section = 0m;
                    currentDigit = 0m;
                    hasDigit = false;
                    parsedAny = true;
                    break;
            }
        }

        total += section + currentDigit;

        decimal frac = 0m;
        decimal fracDigit = 0m;
        foreach (var ch in fracPart)
        {
            if (TryGetChineseDigit(ch, out var digit))
            {
                fracDigit = digit;
                parsedAny = true;
                continue;
            }

            switch (ch)
            {
                case '角':
                    frac += fracDigit * 0.1m;
                    fracDigit = 0m;
                    parsedAny = true;
                    break;
                case '分':
                    frac += fracDigit * 0.01m;
                    fracDigit = 0m;
                    parsedAny = true;
                    break;
            }
        }

        if (!parsedAny)
        {
            return false;
        }

        amount = total + frac;
        if (isNegative)
        {
            amount = -amount;
        }

        return true;
    }

    private static bool TryGetChineseDigit(char ch, out decimal value)
    {
        switch (ch)
        {
            case '零': value = 0m; return true;
            case '壹': value = 1m; return true;
            case '贰':
            case '貮': value = 2m; return true;
            case '叁': value = 3m; return true;
            case '肆': value = 4m; return true;
            case '伍': value = 5m; return true;
            case '陆': value = 6m; return true;
            case '柒': value = 7m; return true;
            case '捌': value = 8m; return true;
            case '玖': value = 9m; return true;
            default: value = 0m; return false;
        }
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

    private static void SetItemFieldBounds(InvoiceItem item, string fieldName, BoundingBox? bounds)
    {
        if (bounds is null || bounds.IsEmpty)
        {
            return;
        }

        item.FieldBounds[fieldName] = bounds;
    }
}
