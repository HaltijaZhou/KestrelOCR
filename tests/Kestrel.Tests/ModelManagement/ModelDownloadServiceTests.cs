using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Kestrel.Core.ModelManagement;

namespace Kestrel.Tests.ModelManagement;

public class ModelDownloadServiceTests
{
    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    [Fact]
    public void CheckLocalModels_DetectsMissingAndChecksumMismatch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelModelCheck_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var payloadA = Encoding.UTF8.GetBytes("valid-model-bytes");
            var payloadB = Encoding.UTF8.GetBytes("expected-model-b");

            var manifest = new ModelManifest
            {
                Files =
                [
                    new ModelFileEntry
                    {
                        Id = "a",
                        Role = "det",
                        RelativePath = "det.onnx",
                        ExpectedBytes = payloadA.Length,
                        Sha256 = Sha256Hex(payloadA),
                        MirrorUrls = new() { ["modelscope"] = "https://example.invalid/a.onnx" }
                    },
                    new ModelFileEntry
                    {
                        Id = "b",
                        Role = "rec",
                        RelativePath = "rec.onnx",
                        ExpectedBytes = payloadB.Length,
                        Sha256 = Sha256Hex(payloadB),
                        MirrorUrls = new() { ["modelscope"] = "https://example.invalid/b.onnx" }
                    },
                    new ModelFileEntry
                    {
                        Id = "c",
                        Role = "cls",
                        RelativePath = "cls.onnx",
                        ExpectedBytes = 10,
                        Sha256 = "0000",
                        MirrorUrls = new() { ["modelscope"] = "https://example.invalid/c.onnx" }
                    }
                ]
            };

            File.WriteAllBytes(Path.Combine(tempDir, "det.onnx"), payloadA);
            File.WriteAllBytes(Path.Combine(tempDir, "rec.onnx"), Encoding.UTF8.GetBytes("corrupted-same-ln"));
            // Note: "corrupted-same-ln" is 17 bytes vs "expected-model-b" 16 bytes -> let's match exact length 16
            File.WriteAllBytes(Path.Combine(tempDir, "rec.onnx"), Encoding.UTF8.GetBytes("corrupted-byte16"));

            var service = new ModelDownloadService(new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
            var report = service.CheckLocalModels(manifest, tempDir);

            Assert.False(report.AllValid);
            Assert.Equal(ModelFileState.Valid, report.Files.Single(f => f.Entry.Id == "a").State);
            Assert.Equal(ModelFileState.ChecksumMismatch, report.Files.Single(f => f.Entry.Id == "b").State);
            Assert.Equal(ModelFileState.Missing, report.Files.Single(f => f.Entry.Id == "c").State);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadMissingAsync_SupportsRangeResume_AndVerifiesSha256()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelModelResume_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var fullPayload = Encoding.UTF8.GetBytes("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ");
            var prefixBytes = fullPayload[..10];
            var suffixBytes = fullPayload[10..];

            var manifest = new ModelManifest
            {
                Files =
                [
                    new ModelFileEntry
                    {
                        Id = "det",
                        Role = "det",
                        RelativePath = "ocr/det.onnx",
                        ExpectedBytes = fullPayload.Length,
                        Sha256 = Sha256Hex(fullPayload),
                        MirrorUrls = new() { ["modelscope"] = "https://mirror.local/det.onnx" }
                    }
                ]
            };

            var partPath = Path.Combine(tempDir, "ocr", "det.onnx.part");
            Directory.CreateDirectory(Path.GetDirectoryName(partPath)!);
            await File.WriteAllBytesAsync(partPath, prefixBytes);

            long? observedRangeFrom = null;
            var handler = new StubHttpMessageHandler(req =>
            {
                observedRangeFrom = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(suffixBytes)
                };
                resp.Content.Headers.ContentLength = suffixBytes.Length;
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(10, fullPayload.Length - 1, fullPayload.Length);
                return resp;
            });

            var service = new ModelDownloadService(new HttpClient(handler));
            await service.DownloadMissingAsync(manifest, tempDir, "modelscope");

            Assert.Equal(10, observedRangeFrom);
            var finalPath = Path.Combine(tempDir, "ocr", "det.onnx");
            Assert.True(File.Exists(finalPath));
            Assert.False(File.Exists(partPath));
            Assert.Equal(fullPayload, await File.ReadAllBytesAsync(finalPath));
            Assert.True(service.CheckLocalModels(manifest, tempDir).AllValid);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadMissingAsync_RejectsCorruptPayload_AndPreservesExistingState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelModelCorrupt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var expectedBytes = Encoding.UTF8.GetBytes("real-onnx-binary-content");
            var previousCorruptTarget = Encoding.UTF8.GetBytes("previous-state");

            var manifest = new ModelManifest
            {
                Files =
                [
                    new ModelFileEntry
                    {
                        Id = "slanet",
                        Role = "table_model",
                        RelativePath = "table/slanet-plus.onnx",
                        ExpectedBytes = expectedBytes.Length,
                        Sha256 = Sha256Hex(expectedBytes),
                        MirrorUrls = new() { ["modelscope"] = "https://mirror.local/slanet-plus.onnx" }
                    }
                ]
            };

            var finalPath = Path.Combine(tempDir, "table", "slanet-plus.onnx");
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
            await File.WriteAllBytesAsync(finalPath, previousCorruptTarget);

            // Simulate mirror returning 200 OK with an HTML error page instead of ONNX binary
            var htmlErrorPayload = Encoding.UTF8.GetBytes("<html><body>502 Bad Gateway</body></html>");
            var handler = new StubHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(htmlErrorPayload)
                });

            var service = new ModelDownloadService(new HttpClient(handler));

            await Assert.ThrowsAsync<ModelVerificationException>(() =>
                service.DownloadMissingAsync(manifest, tempDir, "modelscope"));

            Assert.Equal(previousCorruptTarget, await File.ReadAllBytesAsync(finalPath));
            Assert.False(File.Exists(finalPath + ".part"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadMissingWithFallbackAsync_FallsBackToWorkingMirror_WhenFirstMirrorFails()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelModelFallback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var validPayload = Encoding.UTF8.GetBytes("valid-onnx-from-modelscope");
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
                        ExpectedBytes = validPayload.Length,
                        Sha256 = Sha256Hex(validPayload),
                        MirrorUrls = new()
                        {
                            ["hf-mirror"] = "https://broken.local/det.onnx",
                            ["modelscope"] = "https://working.local/det.onnx"
                        }
                    }
                ]
            };

            var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.Host == "broken.local")
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(validPayload)
                };
            });

            var service = new ModelDownloadService(new HttpClient(handler));
            var usedMirror = await service.DownloadMissingWithFallbackAsync(manifest, tempDir, "hf-mirror");

            Assert.Equal("modelscope", usedMirror);
            Assert.True(service.CheckLocalModels(manifest, tempDir).AllValid);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
