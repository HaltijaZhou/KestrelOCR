using Kestrel.Core.Models;
using Kestrel.Core.Settings;
using Kestrel.Ocr.Engines;
using Kestrel.Ocr.Pipeline;
using SkiaSharp;

namespace Kestrel.Tests.Ocr;

public class RecognitionCoordinatorTests
{
    private static OcrTextBlock MakeBlock(string text, float x, float y, float w = 180, float h = 22) =>
        new(text, 0.96f, [(x, y), (x + w, y), (x + w, y + h), (x, y + h)], new BoundingBox(x, y, w, h));

    private static SKBitmap MakeDummyBitmap(int width = 1000, int height = 1000) =>
        new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

    [Fact]
    public async Task RunInvoiceBatchAsync_ProcessesMultiInvoicePage_AndValidatesBatch()
    {
        var blocks = new[]
        {
            MakeBlock("增值税普通发票", 320, 40, 220, 28),
            MakeBlock("发票号码：11112222", 640, 70),
            MakeBlock("开票日期：2026年11月20日", 640, 100),
            MakeBlock("价税合计（小写） ¥106.00", 540, 360),

            MakeBlock("增值税专用发票", 320, 560, 220, 28),
            MakeBlock("发票号码：11112222", 640, 590), // duplicate number on purpose
            MakeBlock("开票日期：2026年11月20日", 640, 620),
            MakeBlock("价税合计（小写） ¥200.00", 540, 880)
        };

        var ocrEngine = new FakeOcrEngine(_ => blocks);
        var tableEngine = new FakeTableEngine();
        var coordinator = new RecognitionCoordinator(ocrEngine, tableEngine, _ => MakeDummyBitmap());

        var pages = new List<DocumentPage>
        {
            new() { FilePath = "multi.png", PageIndex = 0, PageCount = 1 }
        };
        var records = new List<InvoiceRecord>();
        var settings = new AppSettings { AutoOrientEnabled = false };

        await coordinator.RunInvoiceBatchAsync(pages, records, settings);

        Assert.Equal(2, pages[0].Regions.Count);
        Assert.Equal(2, records.Count);
        Assert.True(records[0].IsDuplicate);
        Assert.True(records[1].IsDuplicate);
        Assert.Equal(PageProcessingStatus.Warning, pages[0].Status);
    }

    [Fact]
    public async Task RunInvoiceBatchAsync_HonorsCancellationToken_MidQueue()
    {
        using var cts = new CancellationTokenSource();
        var callCount = 0;

        var ocrEngine = new FakeOcrEngine(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                cts.Cancel();
            }

            return [MakeBlock("增值税普通发票", 100, 40), MakeBlock("发票号码：12345678", 500, 80), MakeBlock("价税合计（小写） ¥50.00", 500, 300)];
        });

        var coordinator = new RecognitionCoordinator(ocrEngine, new FakeTableEngine(), _ => MakeDummyBitmap(800, 500));

        var pages = new List<DocumentPage>
        {
            new() { FilePath = "p1.png", PageIndex = 0, PageCount = 2 },
            new() { FilePath = "p2.png", PageIndex = 1, PageCount = 2 }
        };
        var records = new List<InvoiceRecord>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            coordinator.RunInvoiceBatchAsync(pages, records, new AppSettings { AutoOrientEnabled = false }, ct: cts.Token));

        Assert.Equal(1, callCount);
        Assert.Single(records);
        Assert.Equal(PageProcessingStatus.Pending, pages[1].Status);
    }

    [Fact]
    public async Task ReprocessPageAsync_UsesManualRegions_WhenProvided()
    {
        var blocks = new[]
        {
            MakeBlock("增值税普通发票", 100, 40),
            MakeBlock("发票号码：99887766", 120, 80),
            MakeBlock("开票日期：2026年11月21日", 120, 120),
            MakeBlock("价税合计（小写） ¥300.00", 120, 200),
            MakeBlock("杂物文字", 700, 700)
        };

        var coordinator = new RecognitionCoordinator(
            new FakeOcrEngine(_ => blocks),
            new FakeTableEngine(),
            _ => MakeDummyBitmap());

        var manualRegion = new InvoiceRegion
        {
            IsManual = true,
            Label = "手动框选 #1",
            Bounds = new BoundingBox(50, 20, 400, 300)
        };

        var page = new DocumentPage
        {
            FilePath = "manual.png",
            Regions = [manualRegion]
        };

        var result = await coordinator.ReprocessPageAsync(
            page,
            WorkspaceMode.Invoice,
            new AppSettings { AutoOrientEnabled = false });

        Assert.Single(page.Regions);
        Assert.True(page.Regions[0].IsManual);
        Assert.Single(result.ExtractedInvoices);
        Assert.Equal("99887766", result.ExtractedInvoices[0].InvoiceNumber);
        Assert.Equal(300.00m, result.ExtractedInvoices[0].TotalWithTax);
    }

    [Fact]
    public async Task RunInvoiceBatchAsync_FallsBackToOcr_WhenPdfHasNoTextLayer()
    {
        var ocrCalls = 0;
        var ocrBlocks = new[]
        {
            MakeBlock("增值税普通发票", 320, 40, 220, 28),
            MakeBlock("发票号码：12345678", 640, 70),
            MakeBlock("开票日期：2026年11月20日", 640, 100),
            MakeBlock("价税合计（小写） ¥106.00", 540, 360)
        };

        var coordinator = new RecognitionCoordinator(
            new FakeOcrEngine(_ =>
            {
                ocrCalls++;
                return ocrBlocks;
            }),
            new FakeTableEngine(),
            _ => MakeDummyBitmap(),
            (_, _, _) => []);

        var pages = new List<DocumentPage> { new() { FilePath = "scanned.pdf", PageIndex = 0, PageCount = 1 } };
        var records = new List<InvoiceRecord>();

        await coordinator.RunInvoiceBatchAsync(pages, records, new AppSettings { AutoOrientEnabled = false });

        Assert.Equal(1, ocrCalls);
        Assert.Equal(TextExtractionSource.Ocr, pages[0].ExtractionSource);
        Assert.Single(records);
        Assert.Equal("12345678", records[0].InvoiceNumber);
        Assert.Equal(106.00m, records[0].TotalWithTax);
    }

    [Fact]
    public async Task RunInvoiceBatchAsync_UsesOcrAssist_WhenHybridPdfMissesTotalWithTax()
    {
        var ocrCalls = 0;
        var pdfBlocks = new[]
        {
            MakeBlock("电子发票（增值税专用发票）", 320, 40, 280, 28),
            MakeBlock("发票号码：00000000000000000007", 640, 70),
            MakeBlock("开票日期：2026年11月25日", 640, 100)
        };
        var ocrBlocks = new[]
        {
            MakeBlock("发票号码：0000000000000000000X", 640, 70), // overlapping typo should be ignored in favor of PDF text
            MakeBlock("价税合计（小写） ¥500.00", 540, 360) // image-only amount should be merged in
        };

        var coordinator = new RecognitionCoordinator(
            new FakeOcrEngine(_ =>
            {
                ocrCalls++;
                return ocrBlocks;
            }),
            new FakeTableEngine(),
            _ => MakeDummyBitmap(),
            (_, _, _) => pdfBlocks);

        var pages = new List<DocumentPage> { new() { FilePath = "hybrid.pdf", PageIndex = 0, PageCount = 1 } };
        var records = new List<InvoiceRecord>();

        await coordinator.RunInvoiceBatchAsync(pages, records, new AppSettings { AutoOrientEnabled = false });

        Assert.Equal(1, ocrCalls);
        Assert.Equal(TextExtractionSource.PdfTextWithOcrAssist, pages[0].ExtractionSource);
        Assert.Single(records);
        Assert.Equal("00000000000000000007", records[0].InvoiceNumber);
        Assert.Equal(500.00m, records[0].TotalWithTax);
    }

    [Fact]
    public async Task RunTableBatchAsync_UsesPdfTextLayerDirectlyWithoutCallingOcr()
    {
        var ocrCalls = 0;
        IReadOnlyList<OcrTextBlock>? capturedBlocks = null;

        var pdfBlocks = new[]
        {
            MakeBlock("产品名称", 40, 40),
            MakeBlock("数量", 260, 40),
            MakeBlock("单价", 420, 40),
            MakeBlock("金额", 580, 40),
            MakeBlock("电机外壳", 40, 100),
            MakeBlock("100", 260, 100),
            MakeBlock("12.50", 420, 100),
            MakeBlock("1250.00", 580, 100)
        };

        var coordinator = new RecognitionCoordinator(
            new FakeOcrEngine(_ =>
            {
                ocrCalls++;
                return [];
            }),
            new CapturingTableEngine(blocks => capturedBlocks = blocks),
            _ => MakeDummyBitmap(),
            (_, _, _) => pdfBlocks);

        var pages = new List<DocumentPage> { new() { FilePath = "report.pdf", PageIndex = 0, PageCount = 1 } };
        await coordinator.RunTableBatchAsync(pages, new AppSettings { AutoOrientEnabled = false });

        Assert.Equal(0, ocrCalls);
        Assert.Equal(TextExtractionSource.PdfTextLayer, pages[0].ExtractionSource);
        Assert.NotNull(capturedBlocks);
        Assert.Equal(pdfBlocks.Length, capturedBlocks!.Count);
    }

    private sealed class FakeOcrEngine(Func<SKBitmap, IReadOnlyList<OcrTextBlock>> handler) : IOcrEngine
    {
        public IReadOnlyList<OcrTextBlock> Recognize(SKBitmap image) => handler(image);

        public Task<IReadOnlyList<OcrTextBlock>> RecognizeAsync(SKBitmap image, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(handler(image));
        }

        public void Dispose() { }
    }

    private sealed class FakeTableEngine : ITableEngine
    {
        public TableGrid RecognizeTable(SKBitmap image, IReadOnlyList<OcrTextBlock> ocrBlocks) =>
            new() { TotalRows = 1, TotalCols = 1, Cells = [new TableCell { RowIndex = 0, ColIndex = 0, Text = "OK" }] };

        public void Dispose() { }
    }

    private sealed class CapturingTableEngine(Action<IReadOnlyList<OcrTextBlock>> onRecognize) : ITableEngine
    {
        public TableGrid RecognizeTable(SKBitmap image, IReadOnlyList<OcrTextBlock> ocrBlocks)
        {
            onRecognize(ocrBlocks);
            return new() { TotalRows = 1, TotalCols = 1, Cells = [new TableCell { RowIndex = 0, ColIndex = 0, Text = "OK" }] };
        }

        public void Dispose() { }
    }
}
