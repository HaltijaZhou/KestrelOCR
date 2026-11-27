using System.Text.RegularExpressions;
using Kestrel.Core.Models;

namespace Kestrel.Core.Invoices;

public static class InvoiceValidator
{
    public const decimal AmountToleranceYuan = 0.02m;

    public static void ValidateBatch(IList<InvoiceRecord> records, float lowConfidenceThreshold = 0.85f)
    {
        ArgumentNullException.ThrowIfNull(records);

        foreach (var record in records)
        {
            record.ValidationIssues.Clear();
            record.IsDuplicate = false;

            if (record.NeedsContinuationMergeConfirm)
            {
                record.ValidationIssues.Add(new ValidationIssue(
                    nameof(InvoiceRecord.ParentInvoiceId),
                    "未匹配到关联发票号，疑似上一张发票的《销货清单》续页，请确认并入或拆分",
                    ValidationSeverity.Warning));
                continue;
            }

            ValidateSingleRecord(record, lowConfidenceThreshold);
        }

        DetectBatchDuplicates(records);
    }

    private static void ValidateSingleRecord(InvoiceRecord record, float lowConfidenceThreshold)
    {
        // 1. 发票号码校验（传统8位或全电20位）
        var num = record.InvoiceNumber?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(num))
        {
            record.ValidationIssues.Add(new ValidationIssue(
                nameof(InvoiceRecord.InvoiceNumber),
                "缺少发票号码",
                ValidationSeverity.Error,
                record.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.InvoiceNumber))));
        }
        else if (!Regex.IsMatch(num, @"^(\d{8}|\d{20})$"))
        {
            record.ValidationIssues.Add(new ValidationIssue(
                nameof(InvoiceRecord.InvoiceNumber),
                $"发票号码格式异常（应为 8 位或 20 位数字）：{num}",
                ValidationSeverity.Warning,
                record.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.InvoiceNumber))));
        }

        // 2. 开票日期校验
        if (string.IsNullOrWhiteSpace(record.IssueDate))
        {
            record.ValidationIssues.Add(new ValidationIssue(
                nameof(InvoiceRecord.IssueDate),
                "未识别到开票日期",
                ValidationSeverity.Warning,
                record.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.IssueDate))));
        }

        // 3. 价税合计缺失与一致性校验（允许 <= 0.02 元分厘舍入误差）
        if (!record.TotalWithTax.HasValue)
        {
            record.ValidationIssues.Add(new ValidationIssue(
                nameof(InvoiceRecord.TotalWithTax),
                "缺少价税合计金额",
                ValidationSeverity.Error,
                record.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.TotalWithTax))));
        }
        else if (record.TotalAmount.HasValue && record.TotalTax.HasValue)
        {
            var expected = record.TotalAmount.Value + record.TotalTax.Value;
            var diff = Math.Abs(expected - record.TotalWithTax.Value);
            if (diff > AmountToleranceYuan)
            {
                record.ValidationIssues.Add(new ValidationIssue(
                    nameof(InvoiceRecord.TotalWithTax),
                    $"价税合计不一致：合计金额({record.TotalAmount.Value:0.00}) + 合计税额({record.TotalTax.Value:0.00}) = {expected:0.00}，与价税合计({record.TotalWithTax.Value:0.00})相差 {diff:0.00} 元",
                    ValidationSeverity.Error,
                    record.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.TotalWithTax))));
            }
        }

        // 4. 低置信度字段提醒
        foreach (var (field, confidence) in record.FieldConfidences)
        {
            if (confidence < lowConfidenceThreshold)
            {
                record.ValidationIssues.Add(new ValidationIssue(
                    field,
                    $"字段「{TranslateFieldName(field)}」识别置信度较低 ({confidence:P0})，请核对原图",
                    ValidationSeverity.Warning,
                    record.FieldBounds.GetValueOrDefault(field)));
            }
        }
    }

    private static void DetectBatchDuplicates(IList<InvoiceRecord> records)
    {
        var groups = new Dictionary<string, List<InvoiceRecord>>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in records)
        {
            if (record.IsStandaloneContinuation || record.NeedsContinuationMergeConfirm)
            {
                continue;
            }

            var number = record.InvoiceNumber?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(number))
            {
                continue;
            }

            var code = record.InvoiceCode?.Trim() ?? string.Empty;
            // 20-digit all-electronic invoices have empty InvoiceCode; deduplicate by 20-digit InvoiceNumber
            var key = string.IsNullOrEmpty(code)
                ? $"NO_CODE:{number}"
                : $"VAT:{code}:{number}";

            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
            }

            list.Add(record);
        }

        foreach (var (_, duplicates) in groups)
        {
            if (duplicates.Count <= 1)
            {
                continue;
            }

            foreach (var dup in duplicates)
            {
                dup.IsDuplicate = true;
                dup.ValidationIssues.Add(new ValidationIssue(
                    nameof(InvoiceRecord.InvoiceNumber),
                    $"批次内检测到重复发票号码：{dup.InvoiceNumber}",
                    ValidationSeverity.Warning,
                    dup.FieldBounds.GetValueOrDefault(nameof(InvoiceRecord.InvoiceNumber))));
            }
        }
    }

    private static string TranslateFieldName(string field) => field switch
    {
        nameof(InvoiceRecord.InvoiceCode) => "发票代码",
        nameof(InvoiceRecord.InvoiceNumber) => "发票号码",
        nameof(InvoiceRecord.IssueDate) => "开票日期",
        nameof(InvoiceRecord.BuyerName) => "购买方名称",
        nameof(InvoiceRecord.BuyerTaxId) => "购买方税号",
        nameof(InvoiceRecord.SellerName) => "销售方名称",
        nameof(InvoiceRecord.SellerTaxId) => "销售方税号",
        nameof(InvoiceRecord.TotalAmount) => "合计金额",
        nameof(InvoiceRecord.TotalTax) => "合计税额",
        nameof(InvoiceRecord.TotalWithTax) => "价税合计",
        _ => field
    };
}
