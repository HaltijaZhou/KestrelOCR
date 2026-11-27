using System.Diagnostics;
using Kestrel.Core.Invoices;
using Kestrel.Core.Models;
using Kestrel.Core.Settings;
using Kestrel.Ocr.Engines;
using Kestrel.Ocr.Imaging;
using SkiaSharp;

namespace Kestrel.Ocr.Pipeline;

public sealed record BatchProgress(
    int CompletedPages,
    int TotalPages,
    string CurrentPageName,
    long LastPageDurationMs);

public sealed record PageReprocessResult(
    DocumentPage Page,
    IReadOnlyList<InvoiceRecord> ExtractedInvoices,
    IReadOnlyList<InvoiceContinuationPage> ExtractedContinuations);

public sealed class RecognitionCoordinator
{
    private readonly IOcrEngine _ocrEngine;
    private readonly ITableEngine _tableEngine;
    private readonly Func<DocumentPage, SKBitmap> _bitmapLoader;

    public RecognitionCoordinator(
        IOcrEngine ocrEngine,
        ITableEngine tableEngine,
        Func<DocumentPage, SKBitmap>? bitmapLoader = null)
    {
        _ocrEngine = ocrEngine ?? throw new ArgumentNullException(nameof(ocrEngine));
        _tableEngine = tableEngine ?? throw new ArgumentNullException(nameof(tableEngine));
        _bitmapLoader = bitmapLoader ?? DefaultLoadPageBitmap;
    }

    public static SKBitmap DefaultLoadPageBitmap(DocumentPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var ext = Path.GetExtension(page.FilePath);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return PdfPageRenderer.RenderPage(page.FilePath, page.PageIndex, dpi: 200);
        }

        return ImagePreprocessor.LoadWithExifOrientation(page.FilePath);
    }

    public async Task RunInvoiceBatchAsync(
        IList<DocumentPage> pages,
        IList<InvoiceRecord> records,
        AppSettings settings,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(settings);

        records.Clear();
        var allContinuations = new List<InvoiceContinuationPage>();
        var total = pages.Count;

        for (var i = 0; i < total; i++)
        {
            if (ct.IsCancellationRequested)
            {
                FinalizeInvoiceBatch(records, allContinuations, pages, settings.LowConfidenceThreshold);
                ct.ThrowIfCancellationRequested();
            }

            var page = pages[i];
            var sw = Stopwatch.StartNew();
            page.Status = PageProcessingStatus.Processing;
            page.ErrorMessage = null;

            try
            {
                var result = await ProcessInvoicePageInternalAsync(page, settings, preserveManualRegions: true, ct)
                    .ConfigureAwait(false);

                foreach (var rec in result.ExtractedInvoices)
                {
                    records.Add(rec);
                }

                allContinuations.AddRange(result.ExtractedContinuations);
                page.Status = PageProcessingStatus.Completed;
            }
            catch (OperationCanceledException)
            {
                page.Status = PageProcessingStatus.Pending;
                FinalizeInvoiceBatch(records, allContinuations, pages, settings.LowConfidenceThreshold);
                throw;
            }
            catch (Exception ex)
            {
                page.Status = PageProcessingStatus.Error;
                page.ErrorMessage = ex.Message;
            }
            finally
            {
                sw.Stop();
                page.DurationMs = sw.ElapsedMilliseconds;
            }

            progress?.Report(new BatchProgress(i + 1, total, page.DisplayName, page.DurationMs));
        }

        FinalizeInvoiceBatch(records, allContinuations, pages, settings.LowConfidenceThreshold);
    }

    public async Task RunTableBatchAsync(
        IList<DocumentPage> pages,
        AppSettings settings,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(settings);

        var total = pages.Count;
        for (var i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();

            var page = pages[i];
            var sw = Stopwatch.StartNew();
            page.Status = PageProcessingStatus.Processing;
            page.ErrorMessage = null;

            try
            {
                await ProcessTablePageInternalAsync(page, settings, ct).ConfigureAwait(false);
                page.Status = PageProcessingStatus.Completed;
            }
            catch (OperationCanceledException)
            {
                page.Status = PageProcessingStatus.Pending;
                throw;
            }
            catch (Exception ex)
            {
                page.Status = PageProcessingStatus.Error;
                page.ErrorMessage = ex.Message;
            }
            finally
            {
                sw.Stop();
                page.DurationMs = sw.ElapsedMilliseconds;
            }

            progress?.Report(new BatchProgress(i + 1, total, page.DisplayName, page.DurationMs));
        }
    }

    public async Task<PageReprocessResult> ReprocessPageAsync(
        DocumentPage page,
        WorkspaceMode mode,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(settings);

        var sw = Stopwatch.StartNew();
        page.Status = PageProcessingStatus.Processing;
        page.ErrorMessage = null;

        try
        {
            if (mode == WorkspaceMode.Invoice)
            {
                var result = await ProcessInvoicePageInternalAsync(page, settings, preserveManualRegions: true, ct)
                    .ConfigureAwait(false);
                page.Status = result.ExtractedInvoices.Any(r => r.HasErrors || r.HasWarnings)
                    ? PageProcessingStatus.Warning
                    : PageProcessingStatus.Completed;
                return result;
            }
            else
            {
                await ProcessTablePageInternalAsync(page, settings, ct).ConfigureAwait(false);
                page.Status = PageProcessingStatus.Completed;
                return new PageReprocessResult(page, [], []);
            }
        }
        catch (OperationCanceledException)
        {
            page.Status = PageProcessingStatus.Pending;
            throw;
        }
        catch (Exception ex)
        {
            page.Status = PageProcessingStatus.Error;
            page.ErrorMessage = ex.Message;
            throw;
        }
        finally
        {
            sw.Stop();
            page.DurationMs = sw.ElapsedMilliseconds;
        }
    }

    public static void FinalizeInvoiceBatch(
        IList<InvoiceRecord> records,
        IReadOnlyList<InvoiceContinuationPage> continuations,
        IList<DocumentPage> pages,
        float lowConfidenceThreshold)
    {
        if (continuations.Count > 0)
        {
            InvoiceContinuationMerger.MergeContinuations(records, continuations);
        }

        InvoiceValidator.ValidateBatch(records, lowConfidenceThreshold);

        foreach (var page in pages)
        {
            if (page.Status is PageProcessingStatus.Error or PageProcessingStatus.Pending)
            {
                continue;
            }

            var linkedRecords = records
                .Where(r => r.SourceRefs.Any(s => s.PageId == page.Id))
                .ToList();

            page.Status = linkedRecords.Any(r => r.HasErrors || r.HasWarnings)
                ? PageProcessingStatus.Warning
                : PageProcessingStatus.Completed;
        }
    }

    private async Task<PageReprocessResult> ProcessInvoicePageInternalAsync(
        DocumentPage page,
        AppSettings settings,
        bool preserveManualRegions,
        CancellationToken ct)
    {
        using var rawBitmap = _bitmapLoader(page);
        var (blocks, width, height) = await RecognizeWithAutoOrientAsync(rawBitmap, page, settings, allowAutoOrient: true, ct)
            .ConfigureAwait(false);

        page.OcrBlocks = blocks.ToList();
        page.ImageWidth = width;
        page.ImageHeight = height;

        var hasManualRegions = preserveManualRegions && page.Regions.Any(r => r.IsManual);
        if (!hasManualRegions)
        {
            page.Regions = InvoiceRegionSplitter.SplitRegions(blocks, width, height).ToList();
        }

        var extractedInvoices = new List<InvoiceRecord>();
        var extractedContinuations = new List<InvoiceContinuationPage>();

        foreach (var region in page.Regions)
        {
            var regionBlocks = FilterBlocksInRegion(blocks, region.Bounds);
            if (regionBlocks.Count == 0 && page.Regions.Count == 1)
            {
                regionBlocks = blocks;
            }

            var outcome = InvoiceParser.Parse(regionBlocks, page, region);
            if (outcome.IsContinuationSheet && outcome.Continuation is not null)
            {
                extractedContinuations.Add(outcome.Continuation);
            }
            else if (outcome.Record is not null)
            {
                extractedInvoices.Add(outcome.Record);
            }
        }

        return new PageReprocessResult(page, extractedInvoices, extractedContinuations);
    }

    private async Task ProcessTablePageInternalAsync(
        DocumentPage page,
        AppSettings settings,
        CancellationToken ct)
    {
        using var rawBitmap = _bitmapLoader(page);
        if (page.ManualTableCropNormalized is not null)
        {
            using var transformed = ImagePreprocessor.Transform(
                rawBitmap,
                page.RotationDegrees,
                page.ManualTableCropNormalized);

            page.ImageWidth = transformed.Width;
            page.ImageHeight = transformed.Height;

            var blocks = await _ocrEngine.RecognizeAsync(transformed, ct).ConfigureAwait(false);
            page.OcrBlocks = blocks.ToList();
            page.TableResult = _tableEngine.RecognizeTable(transformed, blocks);
            return;
        }

        var (ocrBlocks, width, height) = await RecognizeWithAutoOrientAsync(
            rawBitmap,
            page,
            settings,
            allowAutoOrient: true,
            ct).ConfigureAwait(false);

        page.OcrBlocks = ocrBlocks.ToList();
        page.ImageWidth = width;
        page.ImageHeight = height;

        using var uprightBitmap = ImagePreprocessor.Transform(rawBitmap, page.RotationDegrees);
        page.TableResult = _tableEngine.RecognizeTable(uprightBitmap, ocrBlocks);
    }

    private async Task<(IReadOnlyList<OcrTextBlock> Blocks, int Width, int Height)> RecognizeWithAutoOrientAsync(
        SKBitmap rawBitmap,
        DocumentPage page,
        AppSettings settings,
        bool allowAutoOrient,
        CancellationToken ct)
    {
        using var currentBitmap = ImagePreprocessor.Transform(rawBitmap, page.RotationDegrees);
        var currentBlocks = await _ocrEngine.RecognizeAsync(currentBitmap, ct).ConfigureAwait(false);
        var bestWidth = currentBitmap.Width;
        var bestHeight = currentBitmap.Height;

        if (allowAutoOrient &&
            settings.AutoOrientEnabled &&
            page.RotationDegrees == 0 &&
            OrientationHelper.ShouldTrySidewaysRotation(currentBlocks))
        {
            using var rot90 = ImagePreprocessor.Transform(rawBitmap, 90);
            var blocks90 = await _ocrEngine.RecognizeAsync(rot90, ct).ConfigureAwait(false);

            using var rot270 = ImagePreprocessor.Transform(rawBitmap, 270);
            var blocks270 = await _ocrEngine.RecognizeAsync(rot270, ct).ConfigureAwait(false);

            var bestDegrees = OrientationHelper.PickBestRotation(
            [
                (0, currentBlocks),
                (90, blocks90),
                (270, blocks270)
            ]);

            if (bestDegrees == 90)
            {
                page.RotationDegrees = 90;
                return (blocks90, rot90.Width, rot90.Height);
            }

            if (bestDegrees == 270)
            {
                page.RotationDegrees = 270;
                return (blocks270, rot270.Width, rot270.Height);
            }
        }

        return (currentBlocks, bestWidth, bestHeight);
    }

    private static IReadOnlyList<OcrTextBlock> FilterBlocksInRegion(
        IReadOnlyList<OcrTextBlock> blocks,
        BoundingBox regionBounds)
    {
        const float tolerance = 4f;
        var expanded = new BoundingBox(
            regionBounds.X - tolerance,
            regionBounds.Y - tolerance,
            regionBounds.Width + (tolerance * 2f),
            regionBounds.Height + (tolerance * 2f));

        return blocks
            .Where(b => expanded.ContainsPoint(b.Bounds.CenterX, b.Bounds.CenterY))
            .ToList();
    }
}
