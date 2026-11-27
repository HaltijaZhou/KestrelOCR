using Kestrel.Core.Invoices;
using Kestrel.Core.Models;

namespace Kestrel.Tests.Invoices;

public class InvoiceValidatorTests
{
    [Fact]
    public void ValidateBatch_AllowsTwoFenTolerance_FlagsLargerMismatch_AndDetects20DigitEInvoiceDuplicates()
    {
        var toleranceOk = new InvoiceRecord
        {
            InvoiceNumber = "12345678",
            IssueDate = "2026-11-20",
            TotalAmount = 100.00m,
            TotalTax = 6.00m,
            TotalWithTax = 106.01m // 0.01 diff <= 0.02
        };

        var mismatchError = new InvoiceRecord
        {
            InvoiceNumber = "87654321",
            IssueDate = "2026-11-20",
            TotalAmount = 100.00m,
            TotalTax = 6.00m,
            TotalWithTax = 166.00m // 60.00 diff > 0.02
        };

        var eInvDup1 = new InvoiceRecord
        {
            InvoiceCode = "",
            InvoiceNumber = "00000000000000000008",
            IssueDate = "2026-11-21",
            TotalAmount = 50.00m,
            TotalTax = 3.00m,
            TotalWithTax = 53.00m
        };

        var eInvDup2 = new InvoiceRecord
        {
            InvoiceCode = "",
            InvoiceNumber = "00000000000000000008",
            IssueDate = "2026-11-21",
            TotalAmount = 50.00m,
            TotalTax = 3.00m,
            TotalWithTax = 53.00m
        };

        var records = new List<InvoiceRecord> { toleranceOk, mismatchError, eInvDup1, eInvDup2 };
        InvoiceValidator.ValidateBatch(records, lowConfidenceThreshold: 0.85f);

        Assert.False(toleranceOk.HasErrors);
        Assert.False(toleranceOk.IsDuplicate);

        Assert.True(mismatchError.HasErrors);
        Assert.Contains(mismatchError.ValidationIssues, i => i.FieldName == nameof(InvoiceRecord.TotalWithTax) && i.Severity == ValidationSeverity.Error);

        Assert.True(eInvDup1.IsDuplicate);
        Assert.True(eInvDup2.IsDuplicate);
    }
}
