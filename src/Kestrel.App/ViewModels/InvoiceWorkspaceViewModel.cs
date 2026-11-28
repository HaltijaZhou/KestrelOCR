using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Kestrel.Core.Invoices;
using Kestrel.Core.Models;
using Kestrel.Ocr.Imaging;

namespace Kestrel.App.ViewModels;

public partial class InvoiceWorkspaceViewModel : ObservableObject
{
    private int _alertCursor = -1;

    [ObservableProperty]
    private PageQueueItemViewModel? _selectedPage;

    [ObservableProperty]
    private InvoiceRecord? _selectedRecord;

    [ObservableProperty]
    private BoundingBox? _highlightTarget;

    [ObservableProperty]
    private int _selectedRecordIndexInPage;

    public ObservableCollection<PageQueueItemViewModel> Pages { get; } = [];
    public ObservableCollection<InvoiceRecord> Records { get; } = [];
    public ObservableCollection<InvoiceRecord> CurrentPageRecords { get; } = [];

    public event Action<BoundingBox>? HighlightRequested;

    partial void OnSelectedPageChanged(PageQueueItemViewModel? value)
    {
        RefreshCurrentPageRecords();
    }

    public void ImportFiles(IEnumerable<string> filePaths, Func<string, int>? pdfPageCounter = null)
    {
        var getPdfPages = pdfPageCounter ?? PdfPageRenderer.GetPageCount;

        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var count = Math.Max(1, getPdfPages(path));
                for (var p = 0; p < count; p++)
                {
                    Pages.Add(new PageQueueItemViewModel(new DocumentPage
                    {
                        FilePath = path,
                        PageIndex = p,
                        PageCount = count
                    }));
                }
            }
            else
            {
                Pages.Add(new PageQueueItemViewModel(new DocumentPage
                {
                    FilePath = path,
                    PageIndex = 0,
                    PageCount = 1
                }));
            }
        }

        if (SelectedPage is null && Pages.Count > 0)
        {
            SelectedPage = Pages[0];
        }
    }

    public void RemoveSelectedPage()
    {
        if (SelectedPage is null) return;
        var pageId = SelectedPage.Id;
        var idx = Pages.IndexOf(SelectedPage);
        Pages.Remove(SelectedPage);

        var toRemove = Records.Where(r => r.SourceRefs.Any(s => s.PageId == pageId)).ToList();
        foreach (var rec in toRemove)
        {
            Records.Remove(rec);
        }

        SelectedPage = Pages.Count == 0 ? null : Pages[Math.Clamp(idx, 0, Pages.Count - 1)];
        RefreshCurrentPageRecords();
    }

    public void ClearAll()
    {
        Pages.Clear();
        Records.Clear();
        CurrentPageRecords.Clear();
        SelectedPage = null;
        SelectedRecord = null;
        HighlightTarget = null;
        _alertCursor = -1;
    }

    public void RotateSelectedPage(int deltaDegrees)
    {
        if (SelectedPage is null) return;
        SelectedPage.RotationDegrees = ((SelectedPage.RotationDegrees + deltaDegrees) % 360 + 360) % 360;
    }

    public void AddManualRegion(BoundingBox imageBounds)
    {
        if (SelectedPage is null || imageBounds.IsEmpty) return;

        SelectedPage.Model.Regions.Add(new InvoiceRegion
        {
            Bounds = imageBounds,
            IsManual = true,
            Label = $"手动框选 #{SelectedPage.Model.Regions.Count + 1}"
        });
        SelectedPage.RefreshFromModel();
    }

    public void RemoveRegion(Guid regionId)
    {
        if (SelectedPage is null) return;
        SelectedPage.Model.Regions.RemoveAll(r => r.Id == regionId);
        SelectedPage.RefreshFromModel();
    }

    public void RefreshAfterBatch(IReadOnlyList<InvoiceRecord> batchRecords)
    {
        Records.Clear();
        foreach (var rec in batchRecords)
        {
            Records.Add(rec);
        }

        foreach (var page in Pages)
        {
            page.RefreshFromModel();
        }

        RefreshCurrentPageRecords();
    }

    public void ReplacePageRecords(DocumentPage page, IReadOnlyList<InvoiceRecord> extracted, float lowConfidenceThreshold)
    {
        var existing = Records.Where(r => r.SourceRefs.Any(s => s.PageId == page.Id)).ToList();
        foreach (var r in existing)
        {
            Records.Remove(r);
        }

        foreach (var r in extracted)
        {
            Records.Add(r);
        }

        var list = Records.ToList();
        InvoiceValidator.ValidateBatch(list, lowConfidenceThreshold);

        foreach (var p in Pages)
        {
            p.RefreshFromModel();
        }

        RefreshCurrentPageRecords();
    }

    public void RefreshCurrentPageRecords()
    {
        CurrentPageRecords.Clear();

        if (SelectedPage is null)
        {
            SelectedRecord = null;
            SelectedRecordIndexInPage = -1;
            return;
        }

        var pageId = SelectedPage.Id;
        var matched = Records
            .Where(r => r.SourceRefs.Any(s => s.PageId == pageId))
            .ToList();

        foreach (var rec in matched)
        {
            CurrentPageRecords.Add(rec);
        }

        if (CurrentPageRecords.Count > 0)
        {
            SelectedRecord = CurrentPageRecords[0];
            SelectedRecordIndexInPage = 0;
        }
        else
        {
            SelectedRecord = null;
            SelectedRecordIndexInPage = -1;
        }
    }

    public void SelectRecordInCurrentPage(int index)
    {
        if (index >= 0 && index < CurrentPageRecords.Count)
        {
            SelectedRecordIndexInPage = index;
            SelectedRecord = CurrentPageRecords[index];
            var sourceRef = SelectedRecord.SourceRefs.FirstOrDefault(s => s.PageId == SelectedPage?.Id);
            if (sourceRef is not null && !sourceRef.RegionBounds.IsEmpty)
            {
                TriggerHighlight(sourceRef.RegionBounds);
            }
        }
    }

    public void RequestFieldHighlight(string fieldName)
    {
        if (SelectedRecord is null || string.IsNullOrWhiteSpace(fieldName))
        {
            return;
        }

        if (SelectedRecord.FieldBounds.TryGetValue(fieldName, out var bounds) && !bounds.IsEmpty)
        {
            TriggerHighlight(bounds);
            return;
        }

        var regionRef = SelectedRecord.SourceRefs.FirstOrDefault(s => s.PageId == SelectedPage?.Id)
            ?? SelectedRecord.SourceRefs.FirstOrDefault();
        if (regionRef is not null && !regionRef.RegionBounds.IsEmpty)
        {
            TriggerHighlight(regionRef.RegionBounds);
        }
    }

    public void RequestBoundsHighlight(BoundingBox? bounds)
    {
        if (bounds is not null && !bounds.IsEmpty)
        {
            TriggerHighlight(bounds);
        }
    }

    public void RequestItemHighlight(InvoiceItem? item, string? fieldName = null)
    {
        if (item is null)
        {
            return;
        }

        BoundingBox? targetBounds = null;
        if (!string.IsNullOrWhiteSpace(fieldName) &&
            item.FieldBounds.TryGetValue(fieldName, out var fieldBounds) &&
            !fieldBounds.IsEmpty)
        {
            targetBounds = fieldBounds;
        }
        else if (item.SourceBounds is not null && !item.SourceBounds.IsEmpty)
        {
            targetBounds = item.SourceBounds;
        }

        if (targetBounds is null)
        {
            return;
        }

        if (item.SourcePageId.HasValue && SelectedPage?.Id != item.SourcePageId.Value)
        {
            var targetPage = Pages.FirstOrDefault(p => p.Id == item.SourcePageId.Value);
            if (targetPage is not null)
            {
                var currentRecord = SelectedRecord;
                SelectedPage = targetPage;
                if (currentRecord is not null)
                {
                    var idx = CurrentPageRecords.IndexOf(currentRecord);
                    if (idx >= 0)
                    {
                        SelectedRecord = currentRecord;
                        SelectedRecordIndexInPage = idx;
                    }
                }
            }
        }

        TriggerHighlight(targetBounds);
    }

    public bool JumpToNextAlert()
    {
        var alertRecords = Records
            .Where(r => r.HasErrors || r.HasWarnings)
            .ToList();

        if (alertRecords.Count == 0)
        {
            return false;
        }

        _alertCursor = (_alertCursor + 1) % alertRecords.Count;
        var targetRecord = alertRecords[_alertCursor];

        var firstRef = targetRecord.SourceRefs.FirstOrDefault();
        if (firstRef is not null)
        {
            var pageVm = Pages.FirstOrDefault(p => p.Id == firstRef.PageId);
            if (pageVm is not null)
            {
                SelectedPage = pageVm;
            }
        }

        SelectedRecord = targetRecord;
        var idx = CurrentPageRecords.IndexOf(targetRecord);
        if (idx >= 0)
        {
            SelectedRecordIndexInPage = idx;
        }

        var issueBounds = targetRecord.ValidationIssues
            .Select(i => i.HighlightBounds)
            .FirstOrDefault(b => b is not null && !b.IsEmpty)
            ?? firstRef?.RegionBounds;

        if (issueBounds is not null && !issueBounds.IsEmpty)
        {
            TriggerHighlight(issueBounds);
        }

        return true;
    }

    public bool MergeSelectedContinuationIntoParent(float lowConfidenceThreshold)
    {
        if (SelectedRecord is null || !SelectedRecord.NeedsContinuationMergeConfirm)
        {
            return false;
        }

        var list = Records.ToList();
        if (!InvoiceContinuationMerger.MergeIntoParent(list, SelectedRecord))
        {
            return false;
        }

        InvoiceValidator.ValidateBatch(list, lowConfidenceThreshold);
        RefreshAfterBatch(list);
        return true;
    }

    public void SplitSelectedContinuationAsStandalone(float lowConfidenceThreshold)
    {
        if (SelectedRecord is null || !SelectedRecord.NeedsContinuationMergeConfirm)
        {
            return;
        }

        InvoiceContinuationMerger.MarkAsStandalone(SelectedRecord);
        var list = Records.ToList();
        InvoiceValidator.ValidateBatch(list, lowConfidenceThreshold);
        RefreshAfterBatch(list);
    }

    private void TriggerHighlight(BoundingBox bounds)
    {
        HighlightTarget = bounds;
        HighlightRequested?.Invoke(bounds);
    }
}
