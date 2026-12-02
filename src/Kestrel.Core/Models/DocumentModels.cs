namespace Kestrel.Core.Models;

public enum WorkspaceMode
{
    Invoice,
    Table
}

public enum PageProcessingStatus
{
    Pending,
    Processing,
    Completed,
    Warning,
    Error
}

public enum ValidationSeverity
{
    Info,
    Warning,
    Error
}

public enum TextExtractionSource
{
    None,
    Ocr,
    PdfTextLayer,
    PdfTextWithOcrAssist
}

public sealed record BoundingBox(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public float CenterX => X + (Width / 2f);
    public float CenterY => Y + (Height / 2f);
    public float Area => Math.Max(0f, Width) * Math.Max(0f, Height);
    public bool IsEmpty => Width <= 0f || Height <= 0f;

    public bool ContainsPoint(float px, float py) =>
        px >= X && px <= Right && py >= Y && py <= Bottom;

    public float IntersectionArea(BoundingBox other)
    {
        var ix = Math.Max(0f, Math.Min(Right, other.Right) - Math.Max(X, other.X));
        var iy = Math.Max(0f, Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y));
        return ix * iy;
    }

    public float IoU(BoundingBox other)
    {
        var inter = IntersectionArea(other);
        if (inter <= 0f)
        {
            return 0f;
        }

        var union = Area + other.Area - inter;
        return union > 0f ? inter / union : 0f;
    }

    public static BoundingBox FromPoints(IReadOnlyList<(float X, float Y)> points)
    {
        if (points.Count == 0)
        {
            return new BoundingBox(0f, 0f, 0f, 0f);
        }

        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;

        foreach (var (x, y) in points)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        return new BoundingBox(minX, minY, Math.Max(0f, maxX - minX), Math.Max(0f, maxY - minY));
    }
}

public sealed record OcrTextBlock(
    string Text,
    float Confidence,
    IReadOnlyList<(float X, float Y)> BoxPoints,
    BoundingBox Bounds);

public sealed class InvoiceRegion
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public BoundingBox Bounds { get; set; } = new(0f, 0f, 0f, 0f);
    public bool IsManual { get; set; }
    public string Label { get; set; } = string.Empty;
}

public sealed class DocumentPage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string FilePath { get; init; } = string.Empty;
    public int PageIndex { get; init; }
    public int PageCount { get; init; } = 1;
    public int RotationDegrees { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public PageProcessingStatus Status { get; set; } = PageProcessingStatus.Pending;
    public List<OcrTextBlock> OcrBlocks { get; set; } = [];
    public List<InvoiceRegion> Regions { get; set; } = [];
    public BoundingBox? ManualTableCropNormalized { get; set; }
    public TableGrid? TableResult { get; set; }
    public string? ErrorMessage { get; set; }
    public long DurationMs { get; set; }
    public TextExtractionSource ExtractionSource { get; set; } = TextExtractionSource.None;

    public string DisplayName
    {
        get
        {
            var name = Path.GetFileName(FilePath);
            return PageCount > 1 ? $"{name} [{PageIndex + 1}/{PageCount}]" : name;
        }
    }
}

public sealed record InvoiceSourceRef(
    Guid PageId,
    Guid RegionId,
    string FilePath,
    int PageIndex,
    BoundingBox RegionBounds);

public sealed record ValidationIssue(
    string FieldName,
    string Message,
    ValidationSeverity Severity,
    BoundingBox? HighlightBounds = null);

public sealed class InvoiceItem
{
    public string Name { get; set; } = string.Empty;
    public string Specification { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? Amount { get; set; }
    public string TaxRate { get; set; } = string.Empty;
    public decimal? TaxAmount { get; set; }
    public float Confidence { get; set; } = 1f;
    public BoundingBox? SourceBounds { get; set; }
    public Dictionary<string, BoundingBox> FieldBounds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Guid? SourcePageId { get; set; }
}

public sealed class InvoiceRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string InvoiceType { get; set; } = string.Empty;
    public string InvoiceCode { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string IssueDate { get; set; } = string.Empty;
    public string BuyerName { get; set; } = string.Empty;
    public string BuyerTaxId { get; set; } = string.Empty;
    public string SellerName { get; set; } = string.Empty;
    public string SellerTaxId { get; set; } = string.Empty;
    public decimal? TotalAmount { get; set; }
    public decimal? TotalTax { get; set; }
    public decimal? TotalWithTax { get; set; }
    public string CheckCode { get; set; } = string.Empty;
    public string Remarks { get; set; } = string.Empty;

    public List<InvoiceItem> Items { get; set; } = [];
    public List<InvoiceSourceRef> SourceRefs { get; set; } = [];
    public List<ValidationIssue> ValidationIssues { get; set; } = [];
    public Dictionary<string, BoundingBox> FieldBounds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> FieldConfidences { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsDuplicate { get; set; }
    public bool IsStandaloneContinuation { get; set; }
    public bool NeedsContinuationMergeConfirm { get; set; }
    public Guid? ParentInvoiceId { get; set; }

    public bool HasErrors => ValidationIssues.Any(i => i.Severity == ValidationSeverity.Error);
    public bool HasWarnings => IsDuplicate || NeedsContinuationMergeConfirm || ValidationIssues.Any(i => i.Severity == ValidationSeverity.Warning);
}

public sealed class TableCell
{
    public int RowIndex { get; set; }
    public int ColIndex { get; set; }
    public int RowSpan { get; set; } = 1;
    public int ColSpan { get; set; } = 1;
    public string Text { get; set; } = string.Empty;
    public float Confidence { get; set; } = 1f;
    public BoundingBox? SourceBounds { get; set; }
}

public sealed class TableGrid
{
    public int TotalRows { get; set; }
    public int TotalCols { get; set; }
    public List<TableCell> Cells { get; set; } = [];
}
