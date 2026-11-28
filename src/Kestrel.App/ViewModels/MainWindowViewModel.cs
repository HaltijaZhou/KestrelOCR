using CommunityToolkit.Mvvm.ComponentModel;
using Kestrel.Core.Export;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Models;
using Kestrel.Core.Settings;
using Kestrel.Ocr.Engines;
using Kestrel.Ocr.Pipeline;
using Kestrel.Ocr.Tables;

namespace Kestrel.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly ModelManifest _manifest;
    private readonly SettingsStore _settingsStore;
    private readonly Func<AppSettings, ModelManifest, RecognitionCoordinator>? _coordinatorFactory;

    private IOcrEngine? _ocrEngine;
    private ITableEngine? _tableEngine;
    private RecognitionCoordinator? _coordinator;
    private CancellationTokenSource? _runCts;
    private int _loadedThreadCount = -1;
    private string _loadedModelDir = string.Empty;

    [ObservableProperty]
    private WorkspaceMode _activeMode = WorkspaceMode.Invoice;

    [ObservableProperty]
    private bool _isProcessing;

    [ObservableProperty]
    private bool _isBoxSelectionMode;

    [ObservableProperty]
    private double _batchProgressPercent;

    [ObservableProperty]
    private string _statusMessage = "就绪 · 请导入 PDF 或图片文件";

    [ObservableProperty]
    private string _engineStatusText = string.Empty;

    [ObservableProperty]
    private string _lastPageTimingText = string.Empty;

    public InvoiceWorkspaceViewModel InvoiceWorkspace { get; } = new();
    public TableWorkspaceViewModel TableWorkspace { get; } = new();

    public bool IsInvoiceMode
    {
        get => ActiveMode == WorkspaceMode.Invoice;
        set
        {
            if (value)
            {
                ActiveMode = WorkspaceMode.Invoice;
            }
        }
    }

    public bool IsTableMode
    {
        get => ActiveMode == WorkspaceMode.Table;
        set
        {
            if (value)
            {
                ActiveMode = WorkspaceMode.Table;
            }
        }
    }

    public string DefaultExportButtonText => ActiveMode == WorkspaceMode.Invoice
        ? "导出发票台账 (.xlsx)"
        : "导出表格 (.xlsx)";

    public string RunButtonText => IsProcessing ? "停止识别" : "开始识别";

    public AppSettings CurrentSettings => _settings;
    public ModelManifest Manifest => _manifest;
    public SettingsStore SettingsStore => _settingsStore;

    public MainWindowViewModel(
        AppSettings settings,
        ModelManifest manifest,
        SettingsStore settingsStore,
        Func<AppSettings, ModelManifest, RecognitionCoordinator>? coordinatorFactory = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _coordinatorFactory = coordinatorFactory;

        TableWorkspace.MergeWorkbookOnExport = _settings.TableExportMergeWorkbook;
        UpdateEngineStatusText();
    }

    partial void OnActiveModeChanged(WorkspaceMode value)
    {
        IsBoxSelectionMode = false;
        OnPropertyChanged(nameof(IsInvoiceMode));
        OnPropertyChanged(nameof(IsTableMode));
        OnPropertyChanged(nameof(DefaultExportButtonText));
    }

    partial void OnIsProcessingChanged(bool value)
    {
        OnPropertyChanged(nameof(RunButtonText));
    }

    public void UpdateEngineStatusText()
    {
        EngineStatusText = $"CPU 推理（{_settings.MaxCpuThreads} 线程） · 阈值 {_settings.LowConfidenceThreshold:P0}";
    }

    public void ApplyUpdatedSettings()
    {
        TableWorkspace.MergeWorkbookOnExport = _settings.TableExportMergeWorkbook;
        UpdateEngineStatusText();

        if (_loadedThreadCount != _settings.MaxCpuThreads ||
            !string.Equals(_loadedModelDir, _settings.ModelDirectory, StringComparison.OrdinalIgnoreCase))
        {
            DisposeEngines();
        }
    }

    public void ImportFiles(IEnumerable<string> paths, Func<string, int>? pdfPageCounter = null)
    {
        if (ActiveMode == WorkspaceMode.Invoice)
        {
            InvoiceWorkspace.ImportFiles(paths, pdfPageCounter);
            StatusMessage = $"发票队列共 {InvoiceWorkspace.Pages.Count} 页";
        }
        else
        {
            TableWorkspace.ImportFiles(paths, pdfPageCounter);
            StatusMessage = $"表格队列共 {TableWorkspace.Pages.Count} 页";
        }
    }

    public async Task StartOrStopRecognitionAsync()
    {
        if (IsProcessing)
        {
            _runCts?.Cancel();
            StatusMessage = "正在停止识别...";
            return;
        }

        var coordinator = EnsureCoordinator();
        IsProcessing = true;
        BatchProgressPercent = 0;
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<BatchProgress>(p =>
            {
                BatchProgressPercent = p.TotalPages > 0 ? (double)p.CompletedPages / p.TotalPages * 100.0 : 0;
                StatusMessage = $"已处理 {p.CompletedPages}/{p.TotalPages} · {p.CurrentPageName}";
                LastPageTimingText = $"单页耗时 {p.LastPageDurationMs} ms";
            });

            if (ActiveMode == WorkspaceMode.Invoice)
            {
                if (InvoiceWorkspace.Pages.Count == 0)
                {
                    StatusMessage = "发票队列为空，请先导入文件";
                    return;
                }

                var pages = InvoiceWorkspace.Pages.Select(p => p.Model).ToList();
                var records = new List<InvoiceRecord>();
                await coordinator.RunInvoiceBatchAsync(pages, records, _settings, progress, _runCts.Token);
                InvoiceWorkspace.RefreshAfterBatch(records);
                var pdfDirectCount = pages.Count(p => p.ExtractionSource == TextExtractionSource.PdfTextLayer);
                var assistCount = pages.Count(p => p.ExtractionSource == TextExtractionSource.PdfTextWithOcrAssist);
                var sourceNote = BuildSourceSummary(pdfDirectCount, assistCount);
                StatusMessage = $"发票识别完成：共 {pages.Count} 页，提取 {records.Count} 条记录{sourceNote}";
            }
            else
            {
                if (TableWorkspace.Pages.Count == 0)
                {
                    StatusMessage = "表格队列为空，请先导入文件";
                    return;
                }

                var pages = TableWorkspace.Pages.Select(p => p.Model).ToList();
                await coordinator.RunTableBatchAsync(pages, _settings, progress, _runCts.Token);
                TableWorkspace.RefreshAfterRecognition();
                var pdfDirectCount = pages.Count(p => p.ExtractionSource == TextExtractionSource.PdfTextLayer);
                var assistCount = pages.Count(p => p.ExtractionSource == TextExtractionSource.PdfTextWithOcrAssist);
                var sourceNote = BuildSourceSummary(pdfDirectCount, assistCount);
                StatusMessage = $"表格识别完成：共 {pages.Count} 页{sourceNote}";
            }
        }
        catch (OperationCanceledException)
        {
            if (ActiveMode == WorkspaceMode.Invoice)
            {
                foreach (var p in InvoiceWorkspace.Pages) p.RefreshFromModel();
                InvoiceWorkspace.RefreshCurrentPageRecords();
            }
            else
            {
                TableWorkspace.RefreshAfterRecognition();
            }

            StatusMessage = "已停止批量识别";
        }
        catch (Exception ex)
        {
            StatusMessage = $"识别出错：{ex.Message}";
        }
        finally
        {
            IsProcessing = false;
        }
    }

    public async Task ReprocessSelectedPageAsync()
    {
        if (IsProcessing) return;
        var coordinator = EnsureCoordinator();

        var selectedPage = ActiveMode == WorkspaceMode.Invoice
            ? InvoiceWorkspace.SelectedPage
            : TableWorkspace.SelectedPage;

        if (selectedPage is null) return;

        IsProcessing = true;
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();

        try
        {
            StatusMessage = $"正在重新识别：{selectedPage.DisplayName}...";
            var result = await coordinator.ReprocessPageAsync(selectedPage.Model, ActiveMode, _settings, _runCts.Token);

            if (ActiveMode == WorkspaceMode.Invoice)
            {
                InvoiceWorkspace.ReplacePageRecords(
                    selectedPage.Model,
                    result.ExtractedInvoices,
                    _settings.LowConfidenceThreshold);
            }
            else
            {
                TableWorkspace.RefreshAfterRecognition();
            }

            LastPageTimingText = $"单页耗时 {selectedPage.Model.DurationMs} ms";
            StatusMessage = $"重新识别完成：{selectedPage.DisplayName}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "已取消重新识别";
        }
        catch (Exception ex)
        {
            StatusMessage = $"重新识别失败：{ex.Message}";
        }
        finally
        {
            IsProcessing = false;
        }
    }

    public void ExportDefaultExcel(string outputPathOrDir)
    {
        if (ActiveMode == WorkspaceMode.Invoice)
        {
            InvoiceExcelExporter.Export(InvoiceWorkspace.Records.ToList(), outputPathOrDir);
            StatusMessage = $"已导出发票台账：{outputPathOrDir}";
        }
        else if (TableWorkspace.MergeWorkbookOnExport)
        {
            var sheets = TableWorkspace.Pages
                .Where(p => p.Model.TableResult is not null)
                .Select(p => (p.DisplayName, p.Model.TableResult!))
                .ToList();
            TableExcelExporter.ExportMergedWorkbook(sheets, outputPathOrDir);
            StatusMessage = $"已导出合并表格：{outputPathOrDir}";
        }
        else
        {
            var tables = TableWorkspace.Pages
                .Where(p => p.Model.TableResult is not null)
                .Select(p => (p.DisplayName, p.Model.TableResult!))
                .ToList();
            var files = TableExcelExporter.ExportSeparateWorkbooks(tables, outputPathOrDir);
            StatusMessage = $"已导出 {files.Count} 个独立表格文件至：{outputPathOrDir}";
        }
    }

    public void ExportCsv(string outputPath)
    {
        if (ActiveMode == WorkspaceMode.Invoice)
        {
            var csv = CsvClipboardExporter.FormatInvoicesAsCsv(InvoiceWorkspace.Records.ToList());
            CsvClipboardExporter.WriteUtf8BomFile(csv, outputPath);
        }
        else if (TableWorkspace.CurrentTableGrid is not null)
        {
            var csv = CsvClipboardExporter.FormatTableAsCsv(TableWorkspace.CurrentTableGrid);
            CsvClipboardExporter.WriteUtf8BomFile(csv, outputPath);
        }

        StatusMessage = $"已导出 CSV：{outputPath}";
    }

    public string BuildClipboardText()
    {
        if (ActiveMode == WorkspaceMode.Invoice && InvoiceWorkspace.SelectedRecord is not null)
        {
            return CsvClipboardExporter.FormatInvoiceForClipboard(InvoiceWorkspace.SelectedRecord);
        }

        if (ActiveMode == WorkspaceMode.Table && TableWorkspace.CurrentTableGrid is not null)
        {
            return CsvClipboardExporter.FormatTableAsTsv(TableWorkspace.CurrentTableGrid);
        }

        return string.Empty;
    }

    private RecognitionCoordinator EnsureCoordinator()
    {
        if (_coordinator is not null)
        {
            return _coordinator;
        }

        if (_coordinatorFactory is not null)
        {
            _coordinator = _coordinatorFactory(_settings, _manifest);
            return _coordinator;
        }

        var detPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "det");
        var clsPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "cls");
        var recPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "rec");
        var keysPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "keys");
        var tableModelPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "table_model");
        var tableDictPath = _manifest.ResolveFilePath(_settings.ModelDirectory, "table_dict");

        _ocrEngine = new RapidOcrEngine(detPath, clsPath, recPath, keysPath, _settings.MaxCpuThreads);
        _tableEngine = new SLANetTableEngine(tableModelPath, tableDictPath, _settings.MaxCpuThreads);
        _coordinator = new RecognitionCoordinator(_ocrEngine, _tableEngine);
        _loadedThreadCount = _settings.MaxCpuThreads;
        _loadedModelDir = _settings.ModelDirectory;
        return _coordinator;
    }

    private static string BuildSourceSummary(int pdfDirectCount, int assistCount)
    {
        if (pdfDirectCount > 0 && assistCount > 0)
        {
            return $"（PDF文本直提 {pdfDirectCount} 页，文本+OCR辅助 {assistCount} 页）";
        }

        if (pdfDirectCount > 0)
        {
            return $"（PDF文本直提 {pdfDirectCount} 页）";
        }

        if (assistCount > 0)
        {
            return $"（文本+OCR辅助 {assistCount} 页）";
        }

        return string.Empty;
    }

    private void DisposeEngines()
    {
        _coordinator = null;
        _ocrEngine?.Dispose();
        _ocrEngine = null;
        _tableEngine?.Dispose();
        _tableEngine = null;
    }

    public void Dispose()
    {
        _runCts?.Cancel();
        _runCts?.Dispose();
        DisposeEngines();
    }
}
