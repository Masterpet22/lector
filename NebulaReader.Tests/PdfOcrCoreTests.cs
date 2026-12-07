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
    public void OrdersScrambledSingleColumnOcrLinesTopToBottomIncludingNestledTitleAndMiddleWords()
    {
        // Mirrors an illustrated cover where OCR returns blocks out of vertical order:
        // "EL" overlaps the upper edge of "SEÑOR", and "DE" / "LOS" arrive after "ANILLOS".
        var scrambled = new PdfOcrResult(1, "es", PdfOcrCache.CacheVersion,
        [
            new PdfOcrLine("J.R.R. TOLKIEN", 150, 690, 440, 735,
                [new PdfOcrWord("J.R.R.", 150, 690, 260, 735), new PdfOcrWord("TOLKIEN", 270, 690, 440, 735)]),
            new PdfOcrLine("EL", 205, 585, 265, 618,
                [new PdfOcrWord("EL", 205, 585, 265, 618)]),
            new PdfOcrLine("SEÑOR", 115, 495, 480, 602,
                [new PdfOcrWord("SEÑOR", 115, 495, 480, 602)]),
            new PdfOcrLine("ANILLOS", 85, 360, 510, 452,
                [new PdfOcrWord("ANILLOS", 85, 360, 510, 452)]),
            new PdfOcrLine("Lectulandia", 435, 145, 585, 180,
                [new PdfOcrWord("Lectulandia", 435, 145, 585, 180)]),
            new PdfOcrLine("LOS", 275, 456, 365, 488,
                [new PdfOcrWord("LOS", 275, 456, 365, 488)]),
            new PdfOcrLine("DE", 195, 455, 260, 487,
                [new PdfOcrWord("DE", 195, 455, 260, 487)])
        ]);

        var map = PdfPageTextMap.FromOcr(600, 842, scrambled);
        Assert.Equal("J.R.R. TOLKIEN EL SEÑOR DE LOS ANILLOS Lectulandia", map.Text);

        var elIndex = map.Words.ToList().FindIndex(w => w.Text == "EL");
        var anillosIndex = map.Words.ToList().FindIndex(w => w.Text == "ANILLOS");
        var selection = map.Selection(elIndex, anillosIndex);
        Assert.NotNull(selection);
        Assert.Equal("EL SEÑOR DE LOS ANILLOS", selection.Value.Text);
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
