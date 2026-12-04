using NebulaReader.Services;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PdfPageTextMapTests
{
    [Fact]
    public void NativePdfKeepsSearchOffsetsAndBoxesInReadingOrder()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(600, 800);
        page.AddText("RIGHT END", 12, new PdfPoint(330, 690), font);
        page.AddText("LEFT FIRST", 12, new PdfPoint(35, 690), font);
        page.AddText("LEFT SECOND", 12, new PdfPoint(35, 660), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var map = extractor.ExtractTextMap(1);
        Assert.True(map.Text.IndexOf("LEFT FIRST", StringComparison.Ordinal) <
            map.Text.IndexOf("RIGHT END", StringComparison.Ordinal));
        var hits = DocumentTextSearch.FindMatches(map.Text, "LEFT SECOND", 0);
        var hit = Assert.Single(hits);
        Assert.Equal("LEFT SECOND", map.Text.Substring(hit.TextOffset, hit.Length));
        var words = map.InRange(hit.TextOffset, hit.Length).ToArray();
        Assert.Equal(2, words.Length);
        Assert.All(words, word => Assert.True(word.Right > word.Left && word.Top > word.Bottom));
    }

    [Fact]
    public void OcrSelectionAcrossLinesPreservesExactTextAndIndividualBoxes()
    {
        var ocr = new PdfOcrResult(2, "es", PdfOcrCache.CacheVersion,
        [
            new PdfOcrLine("primera línea", 20, 700, 150, 720,
            [new PdfOcrWord("primera", 20, 700, 85, 720),
                new PdfOcrWord("línea", 95, 700, 150, 720)]),
            new PdfOcrLine("segunda línea", 20, 670, 165, 690,
            [new PdfOcrWord("segunda", 20, 670, 90, 690),
                new PdfOcrWord("línea", 100, 670, 165, 690)])
        ]);
        var map = PdfPageTextMap.FromOcr(600, 800, ocr);

        var selection = map.Selection(1, 2);
        Assert.NotNull(selection);
        Assert.Equal("línea segunda", selection.Value.Text);
        Assert.Equal(["línea", "segunda"],
            map.InRange(selection.Value.Start, selection.Value.Length).Select(word => word.Text));
        Assert.Equal(2, map.ClosestWord(45, 680));
        Assert.Single(DocumentTextSearch.FindMatches(map.Text, "linea segunda", 1));
    }
}
