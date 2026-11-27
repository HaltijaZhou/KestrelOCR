using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Settings;

namespace Kestrel.App.ViewModels;

public partial class ModelSetupViewModel : ObservableObject
{
    private readonly ModelManifest _manifest;
    private readonly ModelDownloadService _downloadService;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private CancellationTokenSource? _downloadCts;

    [ObservableProperty]
    private string _selectedMirrorId;

    [ObservableProperty]
    private string _modelDirectory;

    [ObservableProperty]
    private string _statusMessage = "正在准备离线识别模型，完成后即可永久本地离线使用。";

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressDetail = "正在自动选择最佳国内下载线路...";

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _isReady;

    [ObservableProperty]
    private string _totalSizeText = string.Empty;

    public ObservableCollection<ModelMirrorInfo> Mirrors { get; }

    public ModelSetupViewModel(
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

        var defaultMirror = _manifest.Mirrors.FirstOrDefault(m => m.IsDefault)?.Id ?? "modelscope";
        _selectedMirrorId = string.IsNullOrWhiteSpace(_settings.SelectedMirrorId)
            ? defaultMirror
            : _settings.SelectedMirrorId;
        _modelDirectory = _settings.ModelDirectory;

        RefreshStatus();
    }

    public void RefreshStatus()
    {
        var report = _downloadService.CheckLocalModels(_manifest, ModelDirectory);
        IsReady = report.AllValid;

        if (report.AllValid)
        {
            StatusMessage = "所有模型文件已校验通过，正在进入识别工作台...";
            ProgressPercent = 100;
            ProgressDetail = "校验通过";
            TotalSizeText = "0 MB（已就绪）";
            ErrorMessage = null;
        }
        else
        {
            var missingMb = report.TotalMissingBytes / (1024.0 * 1024.0);
            TotalSizeText = $"约 {missingMb:0.0} MB（共 {report.MissingOrCorrupt.Count} 个文件）";
            StatusMessage = $"首次使用正在自动下载轻量离线模型（{TotalSizeText}），全程无需人工配置代理。";
            ProgressPercent = 0;
            ProgressDetail = "等待开始下载";
        }
    }

    [RelayCommand]
    public async Task AutoSelectAndDownloadAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        RefreshStatus();
        if (IsReady)
        {
            return;
        }

        ErrorMessage = null;
        IsDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        try
        {
            ProgressDetail = "正在自动探测国内可用线路（无需代理）...";
            var bestMirrorId = await _downloadService.SelectFastestMirrorAsync(
                _manifest,
                SelectedMirrorId,
                _downloadCts.Token);

            SelectedMirrorId = bestMirrorId;
            var mirrorName = Mirrors.FirstOrDefault(m => m.Id == bestMirrorId)?.DisplayName ?? bestMirrorId;
            ProgressDetail = $"已自动选定线路：{mirrorName}，开始下载...";

            await ExecuteDownloadWithFallbackAsync(bestMirrorId, _downloadCts.Token);
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "已暂停下载（已下载部分已保留，可随时点击重试继续）。";
            ProgressDetail = "已取消";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"所有自动线路均下载失败，请检查本机网络连接，或手动选择本地模型文件夹。\n详情：{ex.Message}";
            ProgressDetail = "下载失败";
        }
        finally
        {
            IsDownloading = false;
        }
    }

    [RelayCommand]
    public async Task DownloadAsync()
    {
        if (IsDownloading)
        {
            return;
        }

        ErrorMessage = null;
        IsDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        try
        {
            await ExecuteDownloadWithFallbackAsync(SelectedMirrorId, _downloadCts.Token);
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "已暂停下载（已下载的断点分片已保留，下次可继续）。";
            ProgressDetail = "已取消";
        }
        catch (ModelVerificationException ex)
        {
            ErrorMessage = $"模型完整性校验失败，请检查网络或尝试切换线路重试。\n详情：{ex.Message}";
            ProgressDetail = "校验失败";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"下载模型失败，请检查网络或重试。\n详情：{ex.Message}";
            ProgressDetail = "下载出错";
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private async Task ExecuteDownloadWithFallbackAsync(string primaryMirrorId, CancellationToken ct)
    {
        var progress = new Progress<ModelDownloadProgress>(p =>
        {
            if (p.OverallTotalBytes > 0)
            {
                ProgressPercent = Math.Clamp((double)p.OverallBytesDownloaded / p.OverallTotalBytes * 100.0, 0, 100);
            }

            var downloadedMb = p.OverallBytesDownloaded / (1024.0 * 1024.0);
            var totalMb = Math.Max(1, p.OverallTotalBytes) / (1024.0 * 1024.0);
            ProgressDetail = $"正在下载 {p.CurrentFileId}（{p.CompletedFiles + 1}/{p.TotalFiles}） · {downloadedMb:0.1} / {totalMb:0.1} MB";
        });

        var effectiveMirror = await _downloadService.DownloadMissingWithFallbackAsync(
            _manifest,
            ModelDirectory,
            primaryMirrorId,
            progress,
            ct);

        SelectedMirrorId = effectiveMirror;
        _settings.ModelDirectory = ModelDirectory;
        _settings.SelectedMirrorId = effectiveMirror;
        _settingsStore.Save(_settings);

        RefreshStatus();
    }

    [RelayCommand]
    public void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    public bool TryUseExistingFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            ErrorMessage = "所选模型目录不存在。";
            return false;
        }

        var report = _downloadService.CheckLocalModels(_manifest, folderPath);
        if (!report.AllValid)
        {
            var missingNames = string.Join("、", report.MissingOrCorrupt.Select(m => m.Entry.RelativePath));
            ErrorMessage = $"所选目录缺少以下文件或校验未通过：{missingNames}";
            return false;
        }

        ModelDirectory = folderPath;
        _settings.ModelDirectory = folderPath;
        _settings.SelectedMirrorId = SelectedMirrorId;
        _settingsStore.Save(_settings);

        ErrorMessage = null;
        RefreshStatus();
        return true;
    }
}
