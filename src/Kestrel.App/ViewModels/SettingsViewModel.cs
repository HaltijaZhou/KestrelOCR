using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Settings;

namespace Kestrel.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ModelManifest _manifest;
    private readonly ModelDownloadService _downloadService;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;

    [ObservableProperty]
    private string _selectedMirrorId;

    [ObservableProperty]
    private string _modelDirectory;

    [ObservableProperty]
    private int _maxCpuThreads;

    [ObservableProperty]
    private double _lowConfidenceThreshold;

    [ObservableProperty]
    private bool _autoOrientEnabled;

    [ObservableProperty]
    private bool _tableExportMergeWorkbook;

    [ObservableProperty]
    private string _latencyResultText = "尚未测速";

    [ObservableProperty]
    private string _modelStatusText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public ObservableCollection<ModelMirrorInfo> Mirrors { get; }
    public int MaxProcessorCount { get; } = Math.Max(1, Environment.ProcessorCount);

    public SettingsViewModel(
        ModelManifest manifest,
        ModelDownloadService downloadService,
        SettingsStore settingsStore,
        AppSettings settings)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        Mirrors = new ObservableCollection<ModelMirrorInfo>(_manifest.Mirrors);

        _selectedMirrorId = _settings.SelectedMirrorId;
        _modelDirectory = _settings.ModelDirectory;
        _maxCpuThreads = _settings.MaxCpuThreads;
        _lowConfidenceThreshold = Math.Round(_settings.LowConfidenceThreshold, 2);
        _autoOrientEnabled = _settings.AutoOrientEnabled;
        _tableExportMergeWorkbook = _settings.TableExportMergeWorkbook;

        RefreshModelStatus();
    }

    public void RefreshModelStatus()
    {
        var report = _downloadService.CheckLocalModels(_manifest, ModelDirectory);
        ModelStatusText = report.AllValid
            ? $"全部 {report.Files.Count} 个模型文件校验正常"
            : $"缺失或校验异常 {report.MissingOrCorrupt.Count}/{report.Files.Count} 个文件";
    }

    [RelayCommand]
    public async Task TestMirrorLatencyAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        LatencyResultText = "正在测速...";

        try
        {
            var elapsed = await _downloadService.ProbeMirrorLatencyAsync(_manifest, SelectedMirrorId);
            LatencyResultText = elapsed.HasValue
                ? $"连通正常：{elapsed.Value.TotalMilliseconds:0} ms"
                : "连接失败或超时";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RedownloadMissingAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ModelStatusText = "正在从所选镜像源下载并校验...";

        try
        {
            var progress = new Progress<ModelDownloadProgress>(p =>
            {
                ModelStatusText = $"正在下载 {p.CurrentFileId} ({p.CompletedFiles + 1}/{p.TotalFiles})...";
            });
            var usedMirror = await _downloadService.DownloadMissingWithFallbackAsync(_manifest, ModelDirectory, SelectedMirrorId, progress);
            SelectedMirrorId = usedMirror;
            RefreshModelStatus();
        }
        catch (Exception ex)
        {
            ModelStatusText = $"下载失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void ClearModelCache()
    {
        ModelDownloadService.ClearModelCache(_manifest, ModelDirectory);
        RefreshModelStatus();
    }

    public void Save()
    {
        _settings.SelectedMirrorId = SelectedMirrorId;
        _settings.ModelDirectory = ModelDirectory;
        _settings.MaxCpuThreads = MaxCpuThreads;
        _settings.LowConfidenceThreshold = (float)LowConfidenceThreshold;
        _settings.AutoOrientEnabled = AutoOrientEnabled;
        _settings.TableExportMergeWorkbook = TableExportMergeWorkbook;
        _settings.Normalize();
        _settingsStore.Save(_settings);
    }
}
