using NebulaReader.Models;
using NebulaReader.Services;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using SkiaSharp;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PdfTextExtractorTests
{
    [Fact]
    public void RejoinsDropCapAfterHeadingWithoutChangingOtherBlocks()
    {
        PdfTextElement[] blocks =
        [
            new("E", 50, 697, 84, 728),
            new("1\nDe los Hobbits", 236, 752, 359, 789),
            new("ste libro trata de los Hobbits", 50, 505, 545, 721),
            new("Otro párrafo", 50, 68, 545, 472)
        ];
        var result = PdfTextExtractor.RejoinDropCaps(blocks);
        Assert.Equal(3, result.Length);
        Assert.StartsWith("1\nDe los Hobbits", result[0].Text);
        Assert.StartsWith("Este libro", result[1].Text);
        Assert.Equal("Otro párrafo", result[2].Text);
    }

    [Fact]
    public void ExtractsPageCoordinatesAndColumnReadingOrder()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(600, 800);
        // Deliberately draw the right column first to reject raw PDF content order.
        page.AddText("RIGHT TOP", 12, new PdfPoint(330, 700), font);
        page.AddText("RIGHT BOTTOM", 12, new PdfPoint(330, 670), font);
        page.AddText("LEFT TOP", 12, new PdfPoint(35, 700), font);
        page.AddText("LEFT BOTTOM", 12, new PdfPoint(35, 670), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var result = extractor.ExtractPage(1);
        var all = string.Join(" | ", result.Text.Select(item => item.Text));
        Assert.True(result.HasText);
        Assert.Contains("LEFT TOP", all);
        Assert.Contains("RIGHT TOP", all);
        Assert.True(all.IndexOf("LEFT TOP", StringComparison.Ordinal) <
            all.IndexOf("RIGHT TOP", StringComparison.Ordinal), all);
        Assert.All(result.Text, block => Assert.True(block.Right > block.Left && block.Top > block.Bottom));
    }

    [Fact]
    public void AdaptiveNightStyleDoesNotTransformIllustrations()
    {
        var page = new PdfTextPage(1, 600, 800,
            [new PdfTextElement("Color illustration", 20, 600, 300, 620)],
            [new PdfImageElement([137, 80, 78, 71], 20, 450, 300, 580)]);
        var light = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences { TextNightMode = false });
        var dark = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences { TextNightMode = true,
            TextFontPercent = 150, TextFontFamily = TextFontFamily.SansSerif });
        Assert.Contains("data:image/png;base64,iVBORw==", light);
        Assert.Contains("data:image/png;base64,iVBORw==", dark);
        Assert.Contains("#121018", dark);
        Assert.Contains("1.65rem", dark);
        Assert.DoesNotContain("invert(", dark);
    }

    [Fact]
    public void ExtractsTableCellsRowByRow()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(600, 800);
        page.AddText("A1", 12, new PdfPoint(40, 700), font);
        page.AddText("A2", 12, new PdfPoint(40, 660), font);
        page.AddText("B1", 12, new PdfPoint(330, 700), font);
        page.AddText("B2", 12, new PdfPoint(330, 660), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));
        var all = string.Join(" | ", extractor.ExtractPage(1).Text.Select(item => item.Text));
        Assert.True(all.IndexOf("A1", StringComparison.Ordinal) < all.IndexOf("B1", StringComparison.Ordinal), all);
        Assert.True(all.IndexOf("B1", StringComparison.Ordinal) < all.IndexOf("A2", StringComparison.Ordinal), all);
    }

    [Fact]
    public void KeepsColorImageAndDetectsScannedPage()
    {
        using var stream = typeof(PdfTextExtractorTests).Assembly.GetManifestResourceStream(
            "NebulaReader.Tests.Fixtures.mixed_and_scanned.pdf");
        Assert.NotNull(stream);
        using var extractor = PdfTextExtractor.Open(stream);
        Assert.Equal(2, extractor.PageCount);
        var mixed = extractor.ExtractPage(1);
        var scan = extractor.ExtractPage(2);
        Assert.True(mixed.HasText);
        Assert.False(scan.HasText);
        Assert.NotEmpty(mixed.Images);
        using var bitmap = SKBitmap.Decode(mixed.Images[0].Png);
        Assert.NotNull(bitmap);
        var red = bitmap.GetPixel(30, 60);
        Assert.True(red.Red > red.Green && red.Red > red.Blue);
        var html = PdfAdaptiveHtmlBuilder.Build(mixed, new BookReaderPreferences { TextNightMode = true });
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains("#121018", html);
        Assert.True(html.IndexOf("following illustration", StringComparison.Ordinal) <
            html.IndexOf("<img", StringComparison.Ordinal));
        Assert.True(html.IndexOf("<img", StringComparison.Ordinal) <
            html.IndexOf("continues below", StringComparison.Ordinal));
    }

    [Fact]
    public void OpensDistantPageWithoutExtractingEveryIntermediatePage()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var number = 1; number <= 120; number++)
        {
            var page = builder.AddPage(600, 800);
            page.AddText($"Page {number}", 12, new PdfPoint(40, 700), font);
        }
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));
        Assert.Equal(120, extractor.PageCount);
        Assert.Contains("Page 120", string.Join(' ', extractor.ExtractPage(120, includeImages: false)
            .Text.Select(item => item.Text)));
    }
}
