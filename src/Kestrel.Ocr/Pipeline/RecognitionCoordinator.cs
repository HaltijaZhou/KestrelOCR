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
    private readonly Func<DocumentPage, int, int, IReadOnlyList<OcrTextBlock>> _pdfTextExtractor;

    public RecognitionCoordinator(
        IOcrEngine ocrEngine,
        ITableEngine tableEngine,
        Func<DocumentPage, SKBitmap>? bitmapLoader = null,
        Func<DocumentPage, int, int, IReadOnlyList<OcrTextBlock>>? pdfTextExtractor = null)
    {
        _ocrEngine = ocrEngine ?? throw new ArgumentNullException(nameof(ocrEngine));
        _tableEngine = tableEngine ?? throw new ArgumentNullException(nameof(tableEngine));
        _bitmapLoader = bitmapLoader ?? DefaultLoadPageBitmap;
        _pdfTextExtractor = pdfTextExtractor ?? DefaultExtractPdfTextBlocks;
    }

    public static IReadOnlyList<OcrTextBlock> DefaultExtractPdfTextBlocks(DocumentPage page, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (!IsPdfPage(page) || !File.Exists(page.FilePath))
        {
            return [];
        }

        try
        {
            return PdfTextExtractor.ExtractPageBlocks(page.FilePath, page.PageIndex, imageWidth, imageHeight);
        }
        catch
        {
            return [];
        }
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

        if (IsPdfPage(page))
        {
            var rawPdfBlocks = _pdfTextExtractor(page, rawBitmap.Width, rawBitmap.Height);
            var pdfBlocks = PdfTextExtractor.TransformBlocks(
                rawPdfBlocks,
                rawBitmap.Width,
                rawBitmap.Height,
                page.RotationDegrees);

            if (PdfTextExtractor.HasUsableTextLayer(pdfBlocks))
            {
                var normalizedDegrees = ((page.RotationDegrees % 360) + 360) % 360;
                var width = normalizedDegrees is 90 or 270 ? rawBitmap.Height : rawBitmap.Width;
                var height = normalizedDegrees is 90 or 270 ? rawBitmap.Width : rawBitmap.Height;

                var (pdfInvoices, pdfContinuations) = ParseInvoiceRegions(
                    pdfBlocks,
                    page,
                    width,
                    height,
                    preserveManualRegions);

                if (!NeedsInvoiceOcrAssist(pdfInvoices, pdfContinuations))
                {
                    page.OcrBlocks = pdfBlocks.ToList();
                    page.ImageWidth = width;
                    page.ImageHeight = height;
                    page.ExtractionSource = TextExtractionSource.PdfTextLayer;
                    return new PageReprocessResult(page, pdfInvoices, pdfContinuations);
                }

                // Hybrid PDF: keep exact PDF text layer and fill uncovered image regions with OCR
                using var uprightBitmap = ImagePreprocessor.Transform(rawBitmap, page.RotationDegrees);
                var ocrBlocks = await _ocrEngine.RecognizeAsync(uprightBitmap, ct).ConfigureAwait(false);
                var mergedBlocks = PdfTextExtractor.MergeWithOcrFallback(pdfBlocks, ocrBlocks);

                var (mergedInvoices, mergedContinuations) = ParseInvoiceRegions(
                    mergedBlocks,
                    page,
                    uprightBitmap.Width,
                    uprightBitmap.Height,
                    preserveManualRegions);

                page.OcrBlocks = mergedBlocks.ToList();
                page.ImageWidth = uprightBitmap.Width;
                page.ImageHeight = uprightBitmap.Height;
                page.ExtractionSource = TextExtractionSource.PdfTextWithOcrAssist;
                return new PageReprocessResult(page, mergedInvoices, mergedContinuations);
            }
        }

        var (blocks, ocrWidth, ocrHeight) = await RecognizeWithAutoOrientAsync(rawBitmap, page, settings, allowAutoOrient: true, ct)
            .ConfigureAwait(false);

        page.OcrBlocks = blocks.ToList();
        page.ImageWidth = ocrWidth;
        page.ImageHeight = ocrHeight;
        page.ExtractionSource = TextExtractionSource.Ocr;

        var (extractedInvoices, extractedContinuations) = ParseInvoiceRegions(
            blocks,
            page,
            ocrWidth,
            ocrHeight,
            preserveManualRegions);

        return new PageReprocessResult(page, extractedInvoices, extractedContinuations);
    }

    private static (List<InvoiceRecord> Invoices, List<InvoiceContinuationPage> Continuations) ParseInvoiceRegions(
        IReadOnlyList<OcrTextBlock> blocks,
        DocumentPage page,
        int width,
        int height,
        bool preserveManualRegions)
    {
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

        return (extractedInvoices, extractedContinuations);
    }

    private static bool NeedsInvoiceOcrAssist(
        IReadOnlyList<InvoiceRecord> invoices,
        IReadOnlyList<InvoiceContinuationPage> continuations)
    {
        if (invoices.Count == 0 && continuations.Count == 0)
        {
            return true;
        }

        return invoices.Any(inv =>
            string.IsNullOrWhiteSpace(inv.InvoiceNumber) ||
            !inv.TotalWithTax.HasValue);
    }

    private async Task ProcessTablePageInternalAsync(
        DocumentPage page,
        AppSettings settings,
        CancellationToken ct)
    {
        using var rawBitmap = _bitmapLoader(page);

        if (IsPdfPage(page))
        {
            var rawPdfBlocks = _pdfTextExtractor(page, rawBitmap.Width, rawBitmap.Height);
            var pdfBlocks = PdfTextExtractor.TransformBlocks(
                rawPdfBlocks,
                rawBitmap.Width,
                rawBitmap.Height,
                page.RotationDegrees,
                page.ManualTableCropNormalized);

            var minReadable = page.ManualTableCropNormalized is not null ? 2 : 6;
            if (PdfTextExtractor.HasUsableTextLayer(pdfBlocks, minReadable))
            {
                using var targetBitmap = ImagePreprocessor.Transform(
                    rawBitmap,
                    page.RotationDegrees,
                    page.ManualTableCropNormalized);

                page.ImageWidth = targetBitmap.Width;
                page.ImageHeight = targetBitmap.Height;

                var finalBlocks = pdfBlocks;
                var needsOcrAssist = page.ManualTableCropNormalized is null &&
                    (pdfBlocks.Count < 4 || !PdfTextExtractor.HasUsableTextLayer(pdfBlocks, minReadableChars: 20));

                if (needsOcrAssist)
                {
                    var ocrBlocks = await _ocrEngine.RecognizeAsync(targetBitmap, ct).ConfigureAwait(false);
                    finalBlocks = PdfTextExtractor.MergeWithOcrFallback(pdfBlocks, ocrBlocks);
                    page.ExtractionSource = TextExtractionSource.PdfTextWithOcrAssist;
                }
                else
                {
                    page.ExtractionSource = TextExtractionSource.PdfTextLayer;
                }

                page.OcrBlocks = finalBlocks.ToList();
                page.TableResult = _tableEngine.RecognizeTable(targetBitmap, finalBlocks);
                return;
            }
        }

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
            page.ExtractionSource = TextExtractionSource.Ocr;
            page.TableResult = _tableEngine.RecognizeTable(transformed, blocks);
            return;
        }

        var (ocrBlocksFull, width, height) = await RecognizeWithAutoOrientAsync(
            rawBitmap,
            page,
            settings,
            allowAutoOrient: true,
            ct).ConfigureAwait(false);

        page.OcrBlocks = ocrBlocksFull.ToList();
        page.ImageWidth = width;
        page.ImageHeight = height;
        page.ExtractionSource = TextExtractionSource.Ocr;

        using var uprightBitmapFull = ImagePreprocessor.Transform(rawBitmap, page.RotationDegrees);
        page.TableResult = _tableEngine.RecognizeTable(uprightBitmapFull, ocrBlocksFull);
    }

    private static bool IsPdfPage(DocumentPage page) =>
        string.Equals(Path.GetExtension(page.FilePath), ".pdf", StringComparison.OrdinalIgnoreCase);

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
