using System.Security.Cryptography;
using System.Text;
using Kestrel.App.ViewModels;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Settings;

namespace Kestrel.Tests.App;

public class SetupAndSettingsViewModelTests
{
    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    [Fact]
    public void ModelSetupViewModel_DefaultsToModelScope_AndImportsValidLocalFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelSetupVm_" + Guid.NewGuid().ToString("N"));
        var existingFolder = Path.Combine(tempDir, "existing_models");
        Directory.CreateDirectory(existingFolder);

        try
        {
            var dummyBytes = Encoding.UTF8.GetBytes("model-payload");
            var manifest = new ModelManifest
            {
                Mirrors =
                [
                    new ModelMirrorInfo { Id = "modelscope", DisplayName = "ModelScope", IsDefault = true },
                    new ModelMirrorInfo { Id = "hf-mirror", DisplayName = "HF-Mirror", IsDefault = false }
                ],
                Files =
                [
                    new ModelFileEntry
                    {
                        Id = "det",
                        Role = "det",
                        RelativePath = "ocr/det.onnx",
                        ExpectedBytes = dummyBytes.Length,
                        Sha256 = Sha256Hex(dummyBytes),
                        MirrorUrls = new() { ["modelscope"] = "https://mirror.local/det.onnx" }
                    }
                ]
            };

            var settingsPath = Path.Combine(tempDir, "settings.json");
            var store = new SettingsStore(settingsPath);
            var settings = new AppSettings { ModelDirectory = Path.Combine(tempDir, "empty_models") }.Normalize();

            var vm = new ModelSetupViewModel(manifest, new ModelDownloadService(), store, settings);

            Assert.Equal("modelscope", vm.SelectedMirrorId);
            Assert.False(vm.IsReady);

            // Populate valid existing folder
            var targetFile = Path.Combine(existingFolder, "ocr", "det.onnx");
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.WriteAllBytes(targetFile, dummyBytes);

            Assert.True(vm.TryUseExistingFolder(existingFolder));
            Assert.True(vm.IsReady);
            Assert.Equal(existingFolder, store.Load().ModelDirectory);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsViewModel_PersistsThreadCountAndConfidenceThreshold()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelSettingsVm_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var settingsPath = Path.Combine(tempDir, "settings.json");
            var store = new SettingsStore(settingsPath);
            var settings = store.Load();
            var manifest = new ModelManifest
            {
                Mirrors = [new ModelMirrorInfo { Id = "modelscope", DisplayName = "ModelScope", IsDefault = true }]
            };

            var vm = new SettingsViewModel(manifest, new ModelDownloadService(), store, settings)
            {
                SelectedMirrorId = "modelscope",
                MaxCpuThreads = Math.Min(2, Environment.ProcessorCount),
                LowConfidenceThreshold = 0.91,
                AutoOrientEnabled = false
            };

            vm.Save();

            var reloaded = store.Load();
            Assert.Equal(Math.Min(2, Environment.ProcessorCount), reloaded.MaxCpuThreads);
            Assert.Equal(0.91f, reloaded.LowConfidenceThreshold, 0.001f);
            Assert.False(reloaded.AutoOrientEnabled);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ModelSetupViewModel_AutoSelectAndDownloadAsync_PicksWorkingMirrorAutomatically()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelAutoSetup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var payload = Encoding.UTF8.GetBytes("auto-downloaded-model");
            var manifest = new ModelManifest
            {
                Mirrors =
                [
                    new ModelMirrorInfo { Id = "modelscope", DisplayName = "ModelScope", IsDefault = true },
                    new ModelMirrorInfo { Id = "hf-mirror", DisplayName = "HF-Mirror", IsDefault = false }
                ],
                Files =
                [
                    new ModelFileEntry
                    {
                        Id = "det",
                        Role = "det",
                        RelativePath = "ocr/det.onnx",
                        ExpectedBytes = payload.Length,
                        Sha256 = Sha256Hex(payload),
                        MirrorUrls = new()
                        {
                            ["hf-mirror"] = "https://unreachable.local/det.onnx",
                            ["modelscope"] = "https://fast.local/det.onnx"
                        }
                    }
                ]
            };

            var handler = new StubHandler(req =>
            {
                if (req.RequestUri!.Host == "unreachable.local")
                {
                    throw new HttpRequestException("No network route");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            });

            var store = new SettingsStore(Path.Combine(tempDir, "settings.json"));
            var settings = new AppSettings
            {
                ModelDirectory = Path.Combine(tempDir, "models"),
                SelectedMirrorId = "hf-mirror" // Simulate stale broken selection
            };

            var vm = new ModelSetupViewModel(manifest, new ModelDownloadService(new HttpClient(handler)), store, settings);
            await vm.AutoSelectAndDownloadAsync();

            Assert.True(vm.IsReady);
            Assert.Equal("modelscope", vm.SelectedMirrorId);
            Assert.Equal("modelscope", store.Load().SelectedMirrorId);
            Assert.Null(vm.ErrorMessage);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
