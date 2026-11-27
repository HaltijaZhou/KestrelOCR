using Kestrel.Core.Models;

namespace Kestrel.Core.Invoices;

public static class InvoiceContinuationMerger
{
    public static void MergeContinuations(
        IList<InvoiceRecord> batchRecords,
        IReadOnlyList<InvoiceContinuationPage> continuations)
    {
        ArgumentNullException.ThrowIfNull(batchRecords);
        ArgumentNullException.ThrowIfNull(continuations);

        foreach (var cont in continuations.OrderBy(c => c.PageIndex))
        {
            var matchedMaster = FindExactMaster(batchRecords, cont);
            if (matchedMaster is not null)
            {
                AppendContinuationToMaster(matchedMaster, cont);
                continue;
            }

            // Unmatched continuation sheet: locate closest preceding invoice record (Review Focus #3)
            var candidateParent = batchRecords
                .Where(r => !r.IsStandaloneContinuation)
                .LastOrDefault(r =>
                    r.SourceRefs.Count == 0 ||
                    r.SourceRefs.Any(s =>
                        string.Equals(s.FilePath, cont.FilePath, StringComparison.OrdinalIgnoreCase)
                            ? s.PageIndex < cont.PageIndex
                            : true));

            var pendingRecord = new InvoiceRecord
            {
                InvoiceType = "销货清单续页（待确认）",
                InvoiceCode = cont.ReferencedInvoiceCode ?? string.Empty,
                InvoiceNumber = cont.ReferencedInvoiceNumber ?? string.Empty,
                Remarks = "疑似上一张发票的《销货清单》续页，请确认并入或拆分为独立记录",
                Items = cont.Items.ToList(),
                SourceRefs =
                [
                    new InvoiceSourceRef(cont.PageId, Guid.NewGuid(), cont.FilePath, cont.PageIndex, new BoundingBox(0f, 0f, 0f, 0f))
                ],
                IsStandaloneContinuation = true,
                NeedsContinuationMergeConfirm = true,
                ParentInvoiceId = candidateParent?.Id
            };

            batchRecords.Add(pendingRecord);
        }
    }

    public static bool MergeIntoParent(IList<InvoiceRecord> batchRecords, InvoiceRecord continuationRecord)
    {
        ArgumentNullException.ThrowIfNull(batchRecords);
        ArgumentNullException.ThrowIfNull(continuationRecord);

        var parent = continuationRecord.ParentInvoiceId.HasValue
            ? batchRecords.FirstOrDefault(r => r.Id == continuationRecord.ParentInvoiceId.Value)
            : null;

        parent ??= batchRecords
            .TakeWhile(r => r.Id != continuationRecord.Id)
            .LastOrDefault(r => !r.IsStandaloneContinuation);

        if (parent is null || ReferenceEquals(parent, continuationRecord))
        {
            return false;
        }

        parent.Items.AddRange(continuationRecord.Items);
        parent.SourceRefs.AddRange(continuationRecord.SourceRefs);
        batchRecords.Remove(continuationRecord);
        return true;
    }

    public static void MarkAsStandalone(InvoiceRecord continuationRecord)
    {
        ArgumentNullException.ThrowIfNull(continuationRecord);

        continuationRecord.NeedsContinuationMergeConfirm = false;
        continuationRecord.IsStandaloneContinuation = false;
        continuationRecord.ParentInvoiceId = null;
        if (continuationRecord.InvoiceType.Contains("待确认", StringComparison.Ordinal))
        {
            continuationRecord.InvoiceType = "销货清单（独立记录）";
        }
    }

    private static InvoiceRecord? FindExactMaster(IList<InvoiceRecord> batchRecords, InvoiceContinuationPage cont)
    {
        if (string.IsNullOrWhiteSpace(cont.ReferencedInvoiceNumber))
        {
            return null;
        }

        return batchRecords.FirstOrDefault(r =>
            !r.IsStandaloneContinuation &&
            string.Equals(r.InvoiceNumber.Trim(), cont.ReferencedInvoiceNumber.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(cont.ReferencedInvoiceCode) ||
             string.IsNullOrWhiteSpace(r.InvoiceCode) ||
             string.Equals(r.InvoiceCode.Trim(), cont.ReferencedInvoiceCode.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    private static void AppendContinuationToMaster(InvoiceRecord master, InvoiceContinuationPage cont)
    {
        master.Items.AddRange(cont.Items);
        master.SourceRefs.Add(new InvoiceSourceRef(
            cont.PageId,
            Guid.NewGuid(),
            cont.FilePath,
            cont.PageIndex,
            new BoundingBox(0f, 0f, 0f, 0f)));
    }
}
