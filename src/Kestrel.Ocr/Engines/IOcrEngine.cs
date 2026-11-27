using Kestrel.Core.Models;
using SkiaSharp;

namespace Kestrel.Ocr.Engines;

public interface IOcrEngine : IDisposable
{
    IReadOnlyList<OcrTextBlock> Recognize(SKBitmap image);
    Task<IReadOnlyList<OcrTextBlock>> RecognizeAsync(SKBitmap image, CancellationToken ct = default);
}

public interface ITableEngine : IDisposable
{
    TableGrid RecognizeTable(SKBitmap image, IReadOnlyList<OcrTextBlock> ocrBlocks);
}
