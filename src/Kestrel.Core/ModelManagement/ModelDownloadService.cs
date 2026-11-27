using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Kestrel.Core.ModelManagement;

public enum ModelFileState
{
    Valid,
    Missing,
    ChecksumMismatch,
    SizeMismatch
}

public sealed record ModelFileStatus(
    ModelFileEntry Entry,
    string LocalPath,
    ModelFileState State,
    long ActualBytes,
    string? ActualSha256);

public sealed record ModelIntegrityReport(
    string ModelDirectory,
    IReadOnlyList<ModelFileStatus> Files)
{
    public bool AllValid => Files.Count > 0 && Files.All(f => f.State == ModelFileState.Valid);
    public IReadOnlyList<ModelFileStatus> MissingOrCorrupt =>
        Files.Where(f => f.State != ModelFileState.Valid).ToList();
    public long TotalMissingBytes =>
        MissingOrCorrupt.Sum(f => Math.Max(0, f.Entry.ExpectedBytes));
}

public sealed record ModelDownloadProgress(
    string CurrentFileId,
    int CompletedFiles,
    int TotalFiles,
    long FileBytesDownloaded,
    long FileTotalBytes,
    long OverallBytesDownloaded,
    long OverallTotalBytes);

public sealed class ModelVerificationException : Exception
{
    public ModelVerificationException(string message) : base(message)
    {
    }

    public ModelVerificationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ModelDownloadService
{
    private readonly HttpClient _httpClient;

    public ModelDownloadService(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _httpClient = httpClient;
        }
        else
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) KestrelOCR/0.1");
        }
    }

    public ModelIntegrityReport CheckLocalModels(ModelManifest manifest, string modelDir)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDir);

        var statuses = new List<ModelFileStatus>(manifest.Files.Count);

        foreach (var entry in manifest.Files)
        {
            var localPath = Path.Combine(modelDir, entry.RelativePath);
            if (!File.Exists(localPath))
            {
                statuses.Add(new ModelFileStatus(entry, localPath, ModelFileState.Missing, 0, null));
                continue;
            }

            var info = new FileInfo(localPath);
            if (entry.ExpectedBytes > 0 && info.Length != entry.ExpectedBytes)
            {
                statuses.Add(new ModelFileStatus(entry, localPath, ModelFileState.SizeMismatch, info.Length, null));
                continue;
            }

            var actualHash = ComputeSha256(localPath);
            if (!string.IsNullOrWhiteSpace(entry.Sha256) &&
                !string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                statuses.Add(new ModelFileStatus(entry, localPath, ModelFileState.ChecksumMismatch, info.Length, actualHash));
                continue;
            }

            statuses.Add(new ModelFileStatus(entry, localPath, ModelFileState.Valid, info.Length, actualHash));
        }

        return new ModelIntegrityReport(modelDir, statuses);
    }

    public async Task DownloadMissingAsync(
        ModelManifest manifest,
        string modelDir,
        string mirrorId,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDir);

        Directory.CreateDirectory(modelDir);

        var report = CheckLocalModels(manifest, modelDir);
        var pending = report.MissingOrCorrupt;
        if (pending.Count == 0)
        {
            return;
        }

        var totalBytes = pending.Sum(p => Math.Max(0, p.Entry.ExpectedBytes));
        long completedBytesBeforeCurrent = 0;

        for (var i = 0; i < pending.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = pending[i];
            var entry = item.Entry;
            var url = manifest.GetUrl(entry, mirrorId);
            var targetPath = item.LocalPath;
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            var partPath = targetPath + ".part";
            var existingPartBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;

            if (entry.ExpectedBytes > 0 && existingPartBytes > entry.ExpectedBytes)
            {
                File.Delete(partPath);
                existingPartBytes = 0L;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existingPartBytes > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existingPartBytes, null);
            }

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                if (File.Exists(partPath))
                {
                    File.Delete(partPath);
                }

                await DownloadFullAsync(url, partPath, entry, i, pending.Count, completedBytesBeforeCurrent, totalBytes, progress, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                var appendMode = existingPartBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (!appendMode && existingPartBytes > 0)
                {
                    existingPartBytes = 0;
                }

                var contentLength = response.Content.Headers.ContentLength;
                var fileTotalBytes = entry.ExpectedBytes > 0
                    ? entry.ExpectedBytes
                    : (appendMode && contentLength.HasValue ? existingPartBytes + contentLength.Value : contentLength ?? 0);

                await WriteStreamToPartAsync(
                    response,
                    partPath,
                    appendMode,
                    existingPartBytes,
                    fileTotalBytes,
                    entry.Id,
                    i,
                    pending.Count,
                    completedBytesBeforeCurrent,
                    totalBytes,
                    progress,
                    ct).ConfigureAwait(false);
            }

            var actualSha = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
            var actualLength = new FileInfo(partPath).Length;

            if ((entry.ExpectedBytes > 0 && actualLength != entry.ExpectedBytes) ||
                (!string.IsNullOrWhiteSpace(entry.Sha256) &&
                 !string.Equals(actualSha, entry.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                TryDeleteFile(partPath);
                throw new ModelVerificationException(
                    $"Model '{entry.Id}' failed integrity verification from '{mirrorId}' (size={actualLength}, expectedSize={entry.ExpectedBytes}, sha256={actualSha}, expectedSha256={entry.Sha256}).");
            }

            File.Move(partPath, targetPath, overwrite: true);
            completedBytesBeforeCurrent += actualLength;

            progress?.Report(new ModelDownloadProgress(
                entry.Id,
                i + 1,
                pending.Count,
                actualLength,
                actualLength,
                completedBytesBeforeCurrent,
                Math.Max(totalBytes, completedBytesBeforeCurrent)));
        }
    }

    public async Task<TimeSpan?> ProbeMirrorLatencyAsync(
        ModelManifest manifest,
        string mirrorId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Files.Count == 0)
        {
            return null;
        }

        var probeEntry = manifest.Files
            .OrderBy(f => f.ExpectedBytes > 0 ? f.ExpectedBytes : long.MaxValue)
            .First();

        var url = manifest.GetUrl(probeEntry, mirrorId);
        var sw = Stopwatch.StartNew();

        try
        {
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, url);
            using var headResp = await _httpClient.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (headResp.IsSuccessStatusCode)
            {
                return sw.Elapsed;
            }

            using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, url);
            rangeRequest.Headers.Range = new RangeHeaderValue(0, 0);
            using var rangeResp = await _httpClient.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            return rangeResp.IsSuccessStatusCode ? sw.Elapsed : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public static void ClearModelCache(ModelManifest manifest, string modelDir)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!Directory.Exists(modelDir))
        {
            return;
        }

        foreach (var entry in manifest.Files)
        {
            var path = Path.Combine(modelDir, entry.RelativePath);
            TryDeleteFile(path);
            TryDeleteFile(path + ".part");
        }
    }

    private async Task DownloadFullAsync(
        string url,
        string partPath,
        ModelFileEntry entry,
        int fileIndex,
        int totalFiles,
        long completedBytesBeforeCurrent,
        long overallTotalBytes,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var fileTotal = entry.ExpectedBytes > 0
            ? entry.ExpectedBytes
            : response.Content.Headers.ContentLength ?? 0;

        await WriteStreamToPartAsync(
            response,
            partPath,
            appendMode: false,
            initialBytes: 0,
            fileTotalBytes: fileTotal,
            entry.Id,
            fileIndex,
            totalFiles,
            completedBytesBeforeCurrent,
            overallTotalBytes,
            progress,
            ct).ConfigureAwait(false);
    }

    private static async Task WriteStreamToPartAsync(
        HttpResponseMessage response,
        string partPath,
        bool appendMode,
        long initialBytes,
        long fileTotalBytes,
        string fileId,
        int fileIndex,
        int totalFiles,
        long completedBytesBeforeCurrent,
        long overallTotalBytes,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken ct)
    {
        await using var sourceStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fileStream = new FileStream(
            partPath,
            appendMode ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        var buffer = new byte[81920];
        var fileBytes = initialBytes;
        int read;
        while ((read = await sourceStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            fileBytes += read;
            progress?.Report(new ModelDownloadProgress(
                fileId,
                fileIndex,
                totalFiles,
                fileBytes,
                fileTotalBytes,
                completedBytesBeforeCurrent + fileBytes,
                overallTotalBytes));
        }

        await fileStream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
