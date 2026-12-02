using System.IO;
using System.Windows;
using System.Windows.Controls;
using Kestrel.App.Helpers;
using Kestrel.App.ViewModels;
using Kestrel.App.Views;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Models;
using Kestrel.Core.Settings;
using Kestrel.Ocr.Imaging;
using Kestrel.Ocr.Pipeline;
using Microsoft.Win32;
using SkiaSharp;

namespace Kestrel.App;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff", ".pdf"
    };

    private readonly MainWindowViewModel _viewModel;
    private int _previewRequestVersion;

    public MainWindow()
        : this(
            new SettingsStore().Load(),
            ModelManifest.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Resources", "models-manifest.json")),
            new SettingsStore())
    {
    }

    public MainWindow(AppSettings settings, ModelManifest manifest, SettingsStore settingsStore)
    {
        InitializeComponent();
        WindowChromeHelper.ApplyLightIndustrialTitleBar(this);

        _viewModel = new MainWindowViewModel(settings, manifest, settingsStore);
        DataContext = _viewModel;

        InvoicePanel.Bind(_viewModel.InvoiceWorkspace, settings.LowConfidenceThreshold);
        TablePanel.Bind(_viewModel.TableWorkspace, settings.LowConfidenceThreshold);

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ActiveMode))
            {
                _ = LoadActivePagePreviewAsync();
            }
        };

        _viewModel.InvoiceWorkspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InvoiceWorkspaceViewModel.SelectedPage))
            {
                _ = LoadActivePagePreviewAsync();
            }
        };

        _viewModel.TableWorkspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TableWorkspaceViewModel.SelectedPage))
            {
                _ = LoadActivePagePreviewAsync();
            }
        };

        _viewModel.InvoiceWorkspace.HighlightRequested += bounds =>
            Dispatcher.Invoke(() => ImageCanvas.HighlightBounds(bounds));
        _viewModel.TableWorkspace.HighlightRequested += bounds =>
            Dispatcher.Invoke(() => ImageCanvas.HighlightBounds(bounds));

        ImageCanvas.RegionDrawn += OnCanvasRegionDrawn;
        ImageCanvas.RegionRemoved += OnCanvasRegionRemoved;
        Closed += (_, _) => _viewModel.Dispose();
    }

    private void OnCanvasRegionDrawn(BoundingBox bounds)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
        {
            _viewModel.InvoiceWorkspace.AddManualRegion(bounds);
            RefreshCanvasOverlays();
        }
        else
        {
            _viewModel.TableWorkspace.SetManualTableCrop(bounds);
            _ = LoadActivePagePreviewAsync();
        }

        _viewModel.IsBoxSelectionMode = false;
    }

    private void OnCanvasRegionRemoved(Guid regionId)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
        {
            _viewModel.InvoiceWorkspace.RemoveRegion(regionId);
            RefreshCanvasOverlays();
        }
    }

    private async Task LoadActivePagePreviewAsync()
    {
        var version = Interlocked.Increment(ref _previewRequestVersion);
        var activePage = _viewModel.ActiveMode == WorkspaceMode.Invoice
            ? _viewModel.InvoiceWorkspace.SelectedPage
            : _viewModel.TableWorkspace.SelectedPage;

        if (activePage is null)
        {
            ImageCanvas.SetImage(null);
            ImageCanvas.SetOverlays(null, null, null, _viewModel.CurrentSettings.LowConfidenceThreshold);
            return;
        }

        var pageModel = activePage.Model;
        var crop = _viewModel.ActiveMode == WorkspaceMode.Table ? pageModel.ManualTableCropNormalized : null;

        try
        {
            using var bitmap = await Task.Run(() =>
            {
                using var raw = RecognitionCoordinator.DefaultLoadPageBitmap(pageModel);
                return ImagePreprocessor.Transform(raw, pageModel.RotationDegrees, crop);
            });

            if (version != _previewRequestVersion)
            {
                return;
            }

            pageModel.ImageWidth = bitmap.Width;
            pageModel.ImageHeight = bitmap.Height;

            ImageCanvas.SetImage(bitmap);
            RefreshCanvasOverlays();
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"预览加载失败：{ex.Message}";
        }
    }

    private void RefreshCanvasOverlays()
    {
        var activePage = _viewModel.ActiveMode == WorkspaceMode.Invoice
            ? _viewModel.InvoiceWorkspace.SelectedPage
            : _viewModel.TableWorkspace.SelectedPage;

        if (activePage is null)
        {
            ImageCanvas.SetOverlays(null, null, null, _viewModel.CurrentSettings.LowConfidenceThreshold);
            return;
        }

        var model = activePage.Model;
        ImageCanvas.SetOverlays(
            model.OcrBlocks,
            _viewModel.ActiveMode == WorkspaceMode.Invoice ? model.Regions : null,
            _viewModel.ActiveMode == WorkspaceMode.Table ? model.TableResult : null,
            _viewModel.CurrentSettings.LowConfidenceThreshold);
    }

    private void ImportFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择发票或表格图片 / PDF 文件",
            Multiselect = true,
            Filter = "支持的文件|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.tif;*.tiff;*.pdf|PDF 文档|*.pdf|图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.tif;*.tiff"
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.ImportFiles(dialog.FileNames);
            _ = LoadActivePagePreviewAsync();
        }
    }

    private void Queue_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Queue_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

        var files = new List<string>();
        foreach (var path in dropped)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
                    .Where(f => SupportedExtensions.Contains(Path.GetExtension(f))));
            }
            else if (File.Exists(path) && SupportedExtensions.Contains(Path.GetExtension(path)))
            {
                files.Add(path);
            }
        }

        if (files.Count > 0)
        {
            _viewModel.ImportFiles(files);
            _ = LoadActivePagePreviewAsync();
        }
    }

    private async void StartOrStop_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.StartOrStopRecognitionAsync();
        RefreshCanvasOverlays();
    }

    private async void ReprocessPage_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.ReprocessSelectedPageAsync();
        RefreshCanvasOverlays();
    }

    private void RotateLeft_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
            _viewModel.InvoiceWorkspace.RotateSelectedPage(-90);
        else
            _viewModel.TableWorkspace.RotateSelectedPage(-90);

        _ = LoadActivePagePreviewAsync();
    }

    private void RotateRight_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
            _viewModel.InvoiceWorkspace.RotateSelectedPage(90);
        else
            _viewModel.TableWorkspace.RotateSelectedPage(90);

        _ = LoadActivePagePreviewAsync();
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Table &&
            _viewModel.TableWorkspace.SelectedPage?.Model.ManualTableCropNormalized is not null)
        {
            _viewModel.TableWorkspace.ClearManualTableCrop();
            _ = LoadActivePagePreviewAsync();
            return;
        }

        ImageCanvas.ResetView();
    }

    private void RemoveSelectedPage_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
            _viewModel.InvoiceWorkspace.RemoveSelectedPage();
        else
            _viewModel.TableWorkspace.RemoveSelectedPage();
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Invoice)
            _viewModel.InvoiceWorkspace.ClearAll();
        else
            _viewModel.TableWorkspace.ClearAll();
    }

    private void ExportMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu is not null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void ExportContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var isTable = _viewModel.ActiveMode == WorkspaceMode.Table;
        MenuExportExcel.Header = isTable ? "导出表格 Excel (.xlsx)" : "导出发票汇总台账 (.xlsx)";
        MenuCopyClipboard.Header = isTable ? "复制整表为 Tab 文本 (TSV)" : "复制当前发票字段";
        MenuTableSeparator.Visibility = isTable ? Visibility.Visible : Visibility.Collapsed;
        MenuMergeWorkbook.Visibility = isTable ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ExportDefault_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ActiveMode == WorkspaceMode.Table && !_viewModel.TableWorkspace.MergeWorkbookOnExport)
        {
            var folderDialog = new OpenFolderDialog { Title = "选择表格独立导出文件夹" };
            if (folderDialog.ShowDialog(this) == true)
            {
                _viewModel.ExportDefaultExcel(folderDialog.FolderName);
            }

            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "导出 Excel 文件",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = _viewModel.ActiveMode == WorkspaceMode.Invoice
                ? $"发票台账_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
                : $"表格提取_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
        };

        if (saveDialog.ShowDialog(this) == true)
        {
            _viewModel.ExportDefaultExcel(saveDialog.FileName);
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var saveDialog = new SaveFileDialog
        {
            Title = "导出 CSV 文件（UTF-8 BOM）",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = _viewModel.ActiveMode == WorkspaceMode.Invoice
                ? $"发票汇总_{DateTime.Now:yyyyMMdd_HHmm}.csv"
                : $"表格导出_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };

        if (saveDialog.ShowDialog(this) == true)
        {
            _viewModel.ExportCsv(saveDialog.FileName);
        }
    }

    private void CopyClipboard_Click(object sender, RoutedEventArgs e)
    {
        var text = _viewModel.BuildClipboardText();
        if (!string.IsNullOrEmpty(text))
        {
            Clipboard.SetText(text);
            _viewModel.StatusMessage = "已复制到剪贴板";
        }
    }

    private void OpenAbout_Click(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = this }.ShowDialog();
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var settingsVm = new SettingsViewModel(
            _viewModel.Manifest,
            new ModelDownloadService(),
            _viewModel.SettingsStore,
            _viewModel.CurrentSettings);

        var dialog = new SettingsWindow(settingsVm) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.ApplyUpdatedSettings();
            InvoicePanel.UpdateThreshold(_viewModel.CurrentSettings.LowConfidenceThreshold);
            TablePanel.UpdateThreshold(_viewModel.CurrentSettings.LowConfidenceThreshold);
            RefreshCanvasOverlays();
        }
    }
}
