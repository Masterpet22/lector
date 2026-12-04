using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PdfOcrCoreTests
{
    [Fact]
    public void MapsPixelRectanglesToPdfCoordinates()
    {
        var box = PdfOcrPageComposer.ToPdfBox(100, 200, 300, 100,
            1000, 2000, 500, 1000);
        Assert.Equal(50, box.Left);
        Assert.Equal(200, box.Right);
        Assert.Equal(900, box.Top);
        Assert.Equal(850, box.Bottom);
    }

    [Fact]
    public void SparseRecognitionKeepsFullPageIllustrationAndPageIdentity()
    {
        var page = new PdfTextPage(7, 600, 800, [],
            [new PdfImageElement([1, 2, 3], 0, 0, 600, 800)]);
        var result = new PdfOcrResult(7, "es", PdfOcrCache.CacheVersion,
            [new PdfOcrLine("árbol azul", 20, 680, 140, 710,
                [new PdfOcrWord("árbol", 20, 680, 75, 710),
                    new PdfOcrWord("azul", 80, 680, 140, 710)])]);

        var adapted = PdfOcrPageComposer.WithRecognizedText(page, result);
        Assert.Equal(7, adapted.Number);
        Assert.Equal("árbol azul", Assert.Single(adapted.Text).Text);
        Assert.Single(adapted.Images);
        Assert.True(adapted.HasText);
        Assert.Equal(-1, PdfAdaptiveHtmlBuilder.FindInsertionIndex(adapted.Text, adapted.Images[0]));
        var wordBounds = PdfOcrPageComposer.BoundsForRange(result, 0, 5);
        Assert.NotNull(wordBounds);
        Assert.Equal(20, wordBounds.Value.Left);
        Assert.Equal(75, wordBounds.Value.Right);
    }

    [Fact]
    public void RecognizedTextKeepsSmallerIllustrations()
    {
        var page = new PdfTextPage(2, 600, 800, [],
            [new PdfImageElement([1], 0, 0, 600, 800),
                new PdfImageElement([2], 40, 400, 240, 600)]);
        var result = new PdfOcrResult(2, "en", PdfOcrCache.CacheVersion,
            [new PdfOcrLine(new string('a', 120), 20, 700, 500, 730, [])]);

        var adapted = PdfOcrPageComposer.WithRecognizedText(page, result);
        Assert.Equal(2, Assert.Single(adapted.Images).Data[0]);
    }

    [Fact]
    public void OrdersTwoClearlySeparatedColumnsBeforeFollowingTheNext()
    {
        var lines = new[]
        {
            new PdfOcrLine("left 1", 30, 700, 240, 730, []),
            new PdfOcrLine("right 1", 340, 700, 550, 730, []),
            new PdfOcrLine("left 2", 30, 650, 240, 680, []),
            new PdfOcrLine("right 2", 340, 650, 550, 680, [])
        };

        var ordered = PdfOcrPageComposer.OrderReadingLines(lines, 600);
        Assert.Equal(["left 1", "left 2", "right 1", "right 2"],
            ordered.Select(line => line.Text));
    }

    [Fact]
    public async Task CacheSeparatesDocumentVersionsAndLanguages()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula_ocr_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new PdfOcrCache(directory);
            var first = await PdfOcrCache.FingerprintAsync(new MemoryStream([1, 2, 3]));
            var changed = await PdfOcrCache.FingerprintAsync(new MemoryStream([1, 2, 4]));
            var result = new PdfOcrResult(3, "es", PdfOcrCache.CacheVersion,
                [new PdfOcrLine("hola", 0, 0, 100, 20, [])]);
            await cache.WriteAsync(first, result);

            Assert.Equal("hola", Assert.Single((await cache.ReadAsync(first, 3, "es"))!.Lines).Text);
            Assert.Null(await cache.ReadAsync(first, 3, "en"));
            Assert.Null(await cache.ReadAsync(changed, 3, "es"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
