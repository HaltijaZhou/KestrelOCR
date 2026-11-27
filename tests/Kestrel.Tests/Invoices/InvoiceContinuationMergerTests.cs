using Kestrel.Core.Invoices;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Invoices;

public class InvoiceContinuationMergerTests
{
    [Fact]
    public void MatchedContinuationSheet_AppendsItemsToMasterInvoice()
    {
        var master = new InvoiceRecord
        {
            InvoiceCode = "031002100111",
            InvoiceNumber = "88776655",
            Items = [new InvoiceItem { Name = "办公用品A", Amount = 100m }],
            SourceRefs = [new InvoiceSourceRef(Guid.NewGuid(), Guid.NewGuid(), "batch.pdf", 0, new BoundingBox(0, 0, 100, 100))]
        };

        var records = new List<InvoiceRecord> { master };
        var continuations = new[]
        {
            new InvoiceContinuationPage(
                Guid.NewGuid(),
                PageIndex: 1,
                FilePath: "batch.pdf",
                ReferencedInvoiceCode: "031002100111",
                ReferencedInvoiceNumber: "88776655",
                Items: [new InvoiceItem { Name = "办公用品B", Amount = 200m }])
        };

        InvoiceContinuationMerger.MergeContinuations(records, continuations);

        Assert.Single(records);
        Assert.Equal(2, master.Items.Count);
        Assert.Equal("办公用品B", master.Items[1].Name);
    }

    [Fact]
    public void UnmatchedContinuationSheet_FlagsPendingAttachToPrevious()
    {
        var master = new InvoiceRecord
        {
            InvoiceNumber = "00000000000000000006",
            SourceRefs = [new InvoiceSourceRef(Guid.NewGuid(), Guid.NewGuid(), "batch.pdf", 0, new BoundingBox(0, 0, 100, 100))]
        };

        var records = new List<InvoiceRecord> { master };
        var continuations = new[]
        {
            new InvoiceContinuationPage(
                Guid.NewGuid(),
                PageIndex: 1,
                FilePath: "batch.pdf",
                ReferencedInvoiceCode: null,
                ReferencedInvoiceNumber: null,
                Items: [new InvoiceItem { Name = "续页商品X", Amount = 50m }])
        };

        InvoiceContinuationMerger.MergeContinuations(records, continuations);

        Assert.Equal(2, records.Count);
        var pending = records[1];
        Assert.True(pending.NeedsContinuationMergeConfirm);
        Assert.True(pending.IsStandaloneContinuation);
        Assert.Equal(master.Id, pending.ParentInvoiceId);
        Assert.Single(pending.Items);

        // User confirms merge into previous invoice
        Assert.True(InvoiceContinuationMerger.MergeIntoParent(records, pending));
        Assert.Single(records);
        Assert.Single(master.Items);
        Assert.Equal("续页商品X", master.Items[0].Name);
    }
}
