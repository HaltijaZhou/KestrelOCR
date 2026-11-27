using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Kestrel.Core.Models;
using Kestrel.Ocr.Imaging;

namespace Kestrel.App.ViewModels;

public partial class TableWorkspaceViewModel : ObservableObject
{
    [ObservableProperty]
    private PageQueueItemViewModel? _selectedPage;

    [ObservableProperty]
    private TableGrid? _currentTableGrid;

    [ObservableProperty]
    private BoundingBox? _highlightTarget;

    [ObservableProperty]
    private bool _mergeWorkbookOnExport = true;

    public ObservableCollection<PageQueueItemViewModel> Pages { get; } = [];

    public event Action<BoundingBox>? HighlightRequested;

    partial void OnSelectedPageChanged(PageQueueItemViewModel? value)
    {
        CurrentTableGrid = value?.Model.TableResult;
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
        var idx = Pages.IndexOf(SelectedPage);
        Pages.Remove(SelectedPage);
        SelectedPage = Pages.Count == 0 ? null : Pages[Math.Clamp(idx, 0, Pages.Count - 1)];
    }

    public void ClearAll()
    {
        Pages.Clear();
        SelectedPage = null;
        CurrentTableGrid = null;
        HighlightTarget = null;
    }

    public void RotateSelectedPage(int deltaDegrees)
    {
        if (SelectedPage is null) return;
        SelectedPage.RotationDegrees = ((SelectedPage.RotationDegrees + deltaDegrees) % 360 + 360) % 360;
    }

    public void SetManualTableCrop(BoundingBox imageBounds)
    {
        if (SelectedPage is null || imageBounds.IsEmpty) return;

        var imgW = Math.Max(1, SelectedPage.Model.ImageWidth);
        var imgH = Math.Max(1, SelectedPage.Model.ImageHeight);

        SelectedPage.Model.ManualTableCropNormalized = new BoundingBox(
            Math.Clamp(imageBounds.X / imgW, 0f, 1f),
            Math.Clamp(imageBounds.Y / imgH, 0f, 1f),
            Math.Clamp(imageBounds.Width / imgW, 0.01f, 1f),
            Math.Clamp(imageBounds.Height / imgH, 0.01f, 1f));
        SelectedPage.RefreshFromModel();
    }

    public void ClearManualTableCrop()
    {
        if (SelectedPage is null) return;
        SelectedPage.Model.ManualTableCropNormalized = null;
        SelectedPage.RefreshFromModel();
    }

    public void RefreshAfterRecognition()
    {
        foreach (var page in Pages)
        {
            page.RefreshFromModel();
        }

        CurrentTableGrid = SelectedPage?.Model.TableResult;
    }

    public void RequestCellHighlight(TableCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (cell.SourceBounds is not null && !cell.SourceBounds.IsEmpty)
        {
            HighlightTarget = cell.SourceBounds;
            HighlightRequested?.Invoke(cell.SourceBounds);
        }
    }
}
