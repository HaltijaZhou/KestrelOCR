using Kestrel.Ocr.Imaging;
using SkiaSharp;

namespace Kestrel.Tests.Ocr;

public class PdfPageRendererTests
{
    private static byte[] CreateMinimalPdfBytes(int pages = 2)
    {
        using var ms = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(ms))
        {
            for (var i = 0; i < pages; i++)
            {
                using var canvas = doc.BeginPage(200, 100);
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.Black };
                canvas.DrawRect(10, 10, 80, 30, paint);
                doc.EndPage();
            }

            doc.Close();
        }

        return ms.ToArray();
    }

    [Fact]
    public void RenderPage_IsThreadSafeUnderConcurrentCalls()
    {
        var pdfBytes = CreateMinimalPdfBytes(2);

        Assert.Equal(2, PdfPageRenderer.GetPageCount(pdfBytes));

        var results = new SKBitmap[12];
        Parallel.For(0, results.Length, i =>
        {
            results[i] = PdfPageRenderer.RenderPage(pdfBytes, pageIndex: i % 2, dpi: 150);
        });

        try
        {
            foreach (var bmp in results)
            {
                Assert.NotNull(bmp);
                Assert.True(bmp.Width > 0);
                Assert.True(bmp.Height > 0);
            }
        }
        finally
        {
            foreach (var bmp in results)
            {
                bmp?.Dispose();
            }
        }
    }
}
