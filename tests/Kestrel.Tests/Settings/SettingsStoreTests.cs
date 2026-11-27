using Kestrel.Core.Settings;

namespace Kestrel.Tests.Settings;

public class SettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsSettings_AndClampsDefaultThreads()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var settingsPath = Path.Combine(tempDir, "settings.json");
            var store = new SettingsStore(settingsPath);

            var defaults = store.Load();
            var expectedDefaultThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            Assert.Equal(expectedDefaultThreads, defaults.MaxCpuThreads);
            Assert.InRange(defaults.MaxCpuThreads, 1, 4);
            Assert.Equal("modelscope", defaults.SelectedMirrorId);
            Assert.True(defaults.AutoOrientEnabled);

            var custom = new AppSettings
            {
                ModelDirectory = Path.Combine(tempDir, "models"),
                SelectedMirrorId = "hf-mirror",
                MaxCpuThreads = 999, // should clamp to ProcessorCount
                LowConfidenceThreshold = 0.20f, // should clamp to 0.50f
                AutoOrientEnabled = false,
                TableExportMergeWorkbook = false
            };

            store.Save(custom);
            var reloaded = store.Load();

            Assert.Equal(Path.Combine(tempDir, "models"), reloaded.ModelDirectory);
            Assert.Equal("hf-mirror", reloaded.SelectedMirrorId);
            Assert.Equal(Math.Max(1, Environment.ProcessorCount), reloaded.MaxCpuThreads);
            Assert.Equal(0.50f, reloaded.LowConfidenceThreshold);
            Assert.False(reloaded.AutoOrientEnabled);
            Assert.False(reloaded.TableExportMergeWorkbook);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
