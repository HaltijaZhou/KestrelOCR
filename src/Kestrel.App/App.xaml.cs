using System.IO;
using System.Windows;
using Kestrel.App.ViewModels;
using Kestrel.App.Views;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Settings;
using Serilog;

namespace Kestrel.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KestrelOCR",
            "logs");
        Directory.CreateDirectory(logDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "kestrel-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var settingsStore = new SettingsStore();
        var settings = settingsStore.Load();

        var manifestPath = Path.Combine(AppContext.BaseDirectory, "Resources", "models-manifest.json");
        var manifest = ModelManifest.LoadFromFile(manifestPath);
        var downloadService = new ModelDownloadService();

        var report = downloadService.CheckLocalModels(manifest, settings.ModelDirectory);
        if (!report.AllValid)
        {
            var setupVm = new ModelSetupViewModel(manifest, downloadService, settingsStore, settings);
            var setupWindow = new ModelSetupWindow(setupVm);
            var ok = setupWindow.ShowDialog();
            if (ok != true || !setupVm.IsReady)
            {
                Log.Information("Startup canceled before models were ready.");
                Shutdown(0);
                return;
            }
        }

        var mainWindow = new MainWindow(settings, manifest, settingsStore);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
