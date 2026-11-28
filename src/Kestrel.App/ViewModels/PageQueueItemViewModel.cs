using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Kestrel.Core.Models;

namespace Kestrel.App.ViewModels;

public partial class PageQueueItemViewModel : ObservableObject
{
    public DocumentPage Model { get; }

    public PageQueueItemViewModel(DocumentPage model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
    }

    public Guid Id => Model.Id;
    public string FilePath => Model.FilePath;
    public string DisplayName => Model.DisplayName;
    public int PageIndex => Model.PageIndex;
    public int PageCount => Model.PageCount;

    public int RotationDegrees
    {
        get => Model.RotationDegrees;
        set
        {
            if (Model.RotationDegrees != value)
            {
                Model.RotationDegrees = value;
                OnPropertyChanged();
            }
        }
    }

    public PageProcessingStatus Status
    {
        get => Model.Status;
        set
        {
            Model.Status = value;
            RefreshFromModel();
        }
    }

    public string StatusText => Model.Status switch
    {
        PageProcessingStatus.Pending => "待识别",
        PageProcessingStatus.Processing => "识别中",
        PageProcessingStatus.Completed => "已完成",
        PageProcessingStatus.Warning => "需核对",
        PageProcessingStatus.Error => "失败",
        _ => "未知"
    };

    public string StatusColorHex => Model.Status switch
    {
        PageProcessingStatus.Completed => "#16A34A",
        PageProcessingStatus.Processing => "#2563EB",
        PageProcessingStatus.Warning => "#D97706",
        PageProcessingStatus.Error => "#DC2626",
        _ => "#94A3B8"
    };

    public string RegionBadgeText =>
        Model.Regions.Count > 1 ? $"{Model.Regions.Count} 张票" : string.Empty;

    public bool HasRegionBadge => Model.Regions.Count > 1;

    public string ExtractionSourceBadgeText => Model.ExtractionSource switch
    {
        TextExtractionSource.PdfTextLayer => "PDF直提",
        TextExtractionSource.PdfTextWithOcrAssist => "文本+OCR",
        TextExtractionSource.Ocr => "OCR",
        _ => string.Empty
    };

    public bool HasExtractionSourceBadge => Model.ExtractionSource != TextExtractionSource.None;

    public string DurationText =>
        Model.DurationMs > 0 ? $"{Model.DurationMs} ms" : string.Empty;

    public string? ErrorMessage => Model.ErrorMessage;

    public string FileTypeIconText =>
        string.Equals(Path.GetExtension(Model.FilePath), ".pdf", StringComparison.OrdinalIgnoreCase)
            ? "PDF"
            : "IMG";

    public void RefreshFromModel()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColorHex));
        OnPropertyChanged(nameof(RegionBadgeText));
        OnPropertyChanged(nameof(HasRegionBadge));
        OnPropertyChanged(nameof(ExtractionSourceBadgeText));
        OnPropertyChanged(nameof(HasExtractionSourceBadge));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(RotationDegrees));
    }
}
