using Kestrel.Core.Models;
using RapidOcrNet;
using SkiaSharp;

namespace Kestrel.Ocr.Engines;

public sealed class RapidOcrEngine : IOcrEngine
{
    private readonly RapidOcr _engine;
    private readonly RapidOcrOptions _options;
    private readonly Lock _inferenceLock = new();
    private bool _disposed;

    public RapidOcrEngine(
        string detPath,
        string clsPath,
        string recPath,
        string keysPath,
        int maxCpuThreads)
    {
        if (!File.Exists(detPath)) throw new FileNotFoundException("OCR det model not found.", detPath);
        if (!File.Exists(clsPath)) throw new FileNotFoundException("OCR cls model not found.", clsPath);
        if (!File.Exists(recPath)) throw new FileNotFoundException("OCR rec model not found.", recPath);
        if (!File.Exists(keysPath)) throw new FileNotFoundException("OCR keys dictionary not found.", keysPath);

        var threads = Math.Max(1, maxCpuThreads);
        var sessionOptions = RapidOcr.GetDefaultSessionOptions(threads);
        sessionOptions.IntraOpNumThreads = threads;
        sessionOptions.InterOpNumThreads = 1;

        _engine = new RapidOcr();
        _engine.InitModels(detPath, clsPath, recPath, keysPath, sessionOptions);
        _options = RapidOcrOptions.Default;
    }

    public IReadOnlyList<OcrTextBlock> Recognize(SKBitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);

        OcrResult result;
        lock (_inferenceLock)
        {
            result = _engine.Detect(image, _options);
        }

        return ConvertResult(result);
    }

    public Task<IReadOnlyList<OcrTextBlock>> RecognizeAsync(SKBitmap image, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            lock (_inferenceLock)
            {
                ct.ThrowIfCancellationRequested();
                var result = _engine.Detect(image, _options);
                return ConvertResult(result);
            }
        }, ct);
    }

    private static IReadOnlyList<OcrTextBlock> ConvertResult(OcrResult result)
    {
        if (result.TextBlocks is null || result.TextBlocks.Length == 0)
        {
            return [];
        }

        var blocks = new List<OcrTextBlock>(result.TextBlocks.Length);
        foreach (var tb in result.TextBlocks)
        {
            var points = tb.BoxPoints
                .Select(p => ((float)p.X, (float)p.Y))
                .ToArray();
            var bounds = BoundingBox.FromPoints(points);

            var confidence = tb.CharScores is { Length: > 0 }
                ? Math.Clamp((float)tb.CharScores.Average(), 0f, 1f)
                : 1.0f;

            blocks.Add(new OcrTextBlock(tb.Text ?? string.Empty, confidence, points, bounds));
        }

        return blocks;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.Dispose();
    }
}
