using Kestrel.Core.Models;
using Kestrel.Ocr.Engines;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Kestrel.Ocr.Tables;

public sealed class SLANetTableEngine : ITableEngine
{
    private const int ModelInputSize = 488;
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    private readonly InferenceSession _session;
    private readonly IReadOnlyList<string> _vocab;
    private readonly string _inputName;
    private readonly Lock _inferenceLock = new();
    private bool _disposed;

    public SLANetTableEngine(string modelPath, string dictPath, int maxCpuThreads)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("SLANet ONNX model not found.", modelPath);
        }

        var threads = Math.Max(1, maxCpuThreads);
        using var options = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_EXTENDED
        };

        _session = new InferenceSession(modelPath, options);
        _inputName = _session.InputMetadata.Keys.First();

        // Prefer the vocabulary embedded in the ONNX model metadata (slanet-plus embeds the exact
        // merge_no_span_structure token list with "<td></td>" at index 48). Fall back to dictPath
        // with merge_no_span_structure enabled if the model does not embed "character" metadata.
        if (_session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var embeddedChars) &&
            !string.IsNullOrWhiteSpace(embeddedChars))
        {
            _vocab = SlaHtmlDecoder.LoadVocabFromMetadata(embeddedChars);
        }
        else
        {
            _vocab = SlaHtmlDecoder.LoadVocab(dictPath, mergeNoSpanStructure: true);
        }
    }

    public TableGrid RecognizeTable(SKBitmap image, IReadOnlyList<OcrTextBlock> ocrBlocks)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(ocrBlocks);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Fast, exact path for bordered (wired) tables: avoids 488x488 downscale drift and
        // SLANet's rowspan="20" vocabulary ceiling on tall Excel/financial tables.
        if (WiredTableDetector.TryDetect(image, ocrBlocks, out var wiredTable))
        {
            return TableCellMatcher.BuildTableGrid(wiredTable, ocrBlocks);
        }

        var scale = Math.Min((float)ModelInputSize / Math.Max(1, image.Width), (float)ModelInputSize / Math.Max(1, image.Height));
        var scaledW = Math.Clamp((int)Math.Round(image.Width * scale), 1, ModelInputSize);
        var scaledH = Math.Clamp((int)Math.Round(image.Height * scale), 1, ModelInputSize);

        var tensor = BuildInputTensor(image, scaledW, scaledH);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor(_inputName, tensor)
        };

        int[] tokenIds;
        float[] bboxPreds;
        int bboxStride;

        lock (_inferenceLock)
        {
            using var results = _session.Run(inputs);
            (tokenIds, bboxPreds, bboxStride) = ExtractOutputs(results);
        }

        // Unpad scale back to original image dimensions so normalized [0..1] coords in 488x488 map accurately
        var unpaddedWidth = Math.Max(1, (int)Math.Round(ModelInputSize / scale));
        var unpaddedHeight = Math.Max(1, (int)Math.Round(ModelInputSize / scale));

        var rawTable = SlaHtmlDecoder.Decode(
            tokenIds,
            bboxPreds,
            unpaddedWidth,
            unpaddedHeight,
            _vocab,
            bboxStride);

        // Clamp decoded cell boxes strictly inside the real image bounds
        var clampedCells = rawTable.Cells.Select(c =>
        {
            var left = Math.Clamp(c.Bounds.X, 0f, image.Width);
            var top = Math.Clamp(c.Bounds.Y, 0f, image.Height);
            var right = Math.Clamp(c.Bounds.Right, left, image.Width);
            var bottom = Math.Clamp(c.Bounds.Bottom, top, image.Height);
            return c with { Bounds = new BoundingBox(left, top, right - left, bottom - top) };
        }).ToList();

        var clampedTable = rawTable with { Cells = clampedCells };
        return TableCellMatcher.BuildTableGrid(clampedTable, ocrBlocks);
    }

    private static DenseTensor<float> BuildInputTensor(SKBitmap source, int scaledW, int scaledH)
    {
        using var resized = new SKBitmap(scaledW, scaledH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.White);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            using var img = SKImage.FromBitmap(source);
            canvas.DrawImage(img, new SKRect(0, 0, scaledW, scaledH), sampling);
            canvas.Flush();
        }

        var tensor = new DenseTensor<float>([1, 3, ModelInputSize, ModelInputSize]);
        var planeSize = ModelInputSize * ModelInputSize;
        var span = tensor.Buffer.Span;
        var pixels = resized.Pixels;

        for (var y = 0; y < scaledH; y++)
        {
            var rowOffset = y * scaledW;
            var dstRowOffset = y * ModelInputSize;
            for (var x = 0; x < scaledW; x++)
            {
                var px = pixels[rowOffset + x];
                // PaddleOCR / RapidTable SLANet preprocessing uses OpenCV BGR channel order
                var b = ((px.Blue / 255f) - Mean[0]) / Std[0];
                var g = ((px.Green / 255f) - Mean[1]) / Std[1];
                var r = ((px.Red / 255f) - Mean[2]) / Std[2];

                var dstIdx = dstRowOffset + x;
                span[dstIdx] = b;
                span[planeSize + dstIdx] = g;
                span[(2 * planeSize) + dstIdx] = r;
            }
        }

        return tensor;
    }

    private static (int[] TokenIds, float[] BBoxPreds, int BBoxStride) ExtractOutputs(
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
    {
        Tensor<float>? structureTensor = null;
        Tensor<float>? bboxTensor = null;

        foreach (var item in results)
        {
            var t = item.AsTensor<float>();
            if (t.Dimensions.Length == 3)
            {
                var lastDim = t.Dimensions[2];
                if (lastDim is 4 or 8)
                {
                    bboxTensor = t;
                }
                else
                {
                    structureTensor = t;
                }
            }
        }

        if (structureTensor is null || bboxTensor is null)
        {
            return ([], [], 8);
        }

        var seqLen = Math.Min(structureTensor.Dimensions[1], bboxTensor.Dimensions[1]);
        var vocabSize = structureTensor.Dimensions[2];
        var bboxStride = bboxTensor.Dimensions[2];

        var tokenIds = new int[seqLen];
        var bboxPreds = new float[seqLen * bboxStride];

        for (var s = 0; s < seqLen; s++)
        {
            var bestId = 0;
            var bestScore = float.NegativeInfinity;
            for (var v = 0; v < vocabSize; v++)
            {
                var score = structureTensor[0, s, v];
                if (score > bestScore)
                {
                    bestScore = score;
                    bestId = v;
                }
            }

            tokenIds[s] = bestId;

            for (var k = 0; k < bboxStride; k++)
            {
                bboxPreds[(s * bboxStride) + k] = bboxTensor[0, s, k];
            }
        }

        return (tokenIds, bboxPreds, bboxStride);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Dispose();
    }
}
