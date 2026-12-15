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
        Assert.NotEmpty(scan.Images);
        Assert.NotEmpty(mixed.Images);
        using var bitmap = SKBitmap.Decode(mixed.Images[0].Data);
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
        var imageOnlyHtml = PdfAdaptiveHtmlBuilder.Build(scan,
            new BookReaderPreferences { TextNightMode = true });
        Assert.Contains("data:image/png;base64,", imageOnlyHtml);
        Assert.Contains("<body class='image-only'>", imageOnlyHtml);
        Assert.DoesNotContain("data-block=", imageOnlyHtml);
        Assert.Contains("#121018", imageOnlyHtml);
    }

    [Fact]
    public void ExtractsJpegIllustrationsAndKeepsThemBetweenParagraphs()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(600, 800);
        page.AddText("BEFORE IMAGE", 12, new PdfPoint(40, 700), font);
        page.AddText("AFTER IMAGE", 12, new PdfPoint(40, 400), font);
        using var bitmap = new SKBitmap(40, 40);
        bitmap.Erase(SKColors.Red);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        page.AddJpeg(jpeg.ToArray(), new PdfRectangle(40, 480, 240, 640));
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var result = extractor.ExtractPage(1);
        var illustration = Assert.Single(result.Images);
        Assert.Equal("image/jpeg", illustration.MimeType);
        using var decoded = SKBitmap.Decode(illustration.Data);
        Assert.NotNull(decoded);
        Assert.True(decoded.GetPixel(20, 20).Red > 200);
        var html = PdfAdaptiveHtmlBuilder.Build(result, new BookReaderPreferences());
        Assert.Contains("data:image/jpeg;base64,", html);
        Assert.True(html.IndexOf("BEFORE IMAGE", StringComparison.Ordinal) < html.IndexOf("<img", StringComparison.Ordinal),
            string.Join(" | ", result.Text.Select(item => $"{item.Text} [{item.Bottom:0},{item.Top:0}]")));
        Assert.True(html.IndexOf("<img", StringComparison.Ordinal) < html.IndexOf("AFTER IMAGE", StringComparison.Ordinal));
    }

    [Fact]
    public void PositionsImagesWithinTheirColumnsAndPreservesImageOrder()
    {
        var blocks = new PdfTextElement[]
        {
            new("LEFT TOP", 30, 670, 250, 700),
            new("LEFT BOTTOM", 30, 300, 250, 330),
            new("RIGHT TOP", 330, 670, 550, 700),
            new("RIGHT BOTTOM", 330, 300, 550, 330)
        };
        var leftImage = new PdfImageElement([1], 40, 420, 240, 610);
        var rightImage = new PdfImageElement([2], 340, 420, 540, 610);
        var page = new PdfTextPage(1, 600, 800, blocks, [rightImage, leftImage]);

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        var left = html.IndexOf("AQ==", StringComparison.Ordinal);
        var right = html.IndexOf("Ag==", StringComparison.Ordinal);
        Assert.True(html.IndexOf("LEFT TOP", StringComparison.Ordinal) < left);
        Assert.True(left < html.IndexOf("LEFT BOTTOM", StringComparison.Ordinal));
        Assert.True(html.IndexOf("RIGHT TOP", StringComparison.Ordinal) < right);
        Assert.True(right < html.IndexOf("RIGHT BOTTOM", StringComparison.Ordinal));
        Assert.True(left < right);

        var rightOpening = new PdfImageElement([3], 340, 710, 540, 750);
        var openingPage = page with { Images = [rightOpening] };
        var openingHtml = PdfAdaptiveHtmlBuilder.Build(openingPage, new BookReaderPreferences());
        var opening = openingHtml.IndexOf("Aw==", StringComparison.Ordinal);
        Assert.True(openingHtml.IndexOf("LEFT BOTTOM", StringComparison.Ordinal) < opening);
        Assert.True(opening < openingHtml.IndexOf("RIGHT TOP", StringComparison.Ordinal));
    }

    [Fact]
    public void LimitsIllustrationsPerPageWithoutAffectingTextOrLaterPages()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var first = builder.AddPage(600, 800);
        first.AddText("FIRST PAGE", 12, new PdfPoint(40, 750), font);
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Blue);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        for (var i = 0; i < 18; i++)
            first.AddJpeg(jpeg.ToArray(), new PdfRectangle(20 + i * 25, 500, 38 + i * 25, 518));
        var second = builder.AddPage(600, 800);
        second.AddText("SECOND PAGE", 12, new PdfPoint(40, 750), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var firstPage = extractor.ExtractPage(1);
        Assert.Equal(16, firstPage.Images.Count);
        Assert.Contains("FIRST PAGE", string.Join(' ', firstPage.Text.Select(item => item.Text)));
        Assert.Empty(extractor.ExtractPage(2).Images);
        Assert.Contains("SECOND PAGE", string.Join(' ', extractor.ExtractPage(2).Text.Select(item => item.Text)));
    }

    [Fact]
    public void DiscardsRepeatedPlacementOfTheSameIllustration()
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Green);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        var box = new PdfRectangle(50, 400, 150, 500);
        page.AddJpeg(jpeg.ToArray(), box);
        page.AddJpeg(jpeg.ToArray(), box);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        Assert.Single(extractor.ExtractPage(1).Images);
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

    [Fact]
    public void KeepsThreeSmallInlineSymbolsInExactReadingOrderAndPassages()
    {
        using var stream = typeof(PdfTextExtractorTests).Assembly.GetManifestResourceStream(
            "NebulaReader.Tests.Fixtures.inline_symbols_regression.pdf");
        Assert.NotNull(stream);
        using var extractor = PdfTextExtractor.Open(stream);
        Assert.Equal(3, extractor.PageCount);

        var page = extractor.ExtractPage(1);
        Assert.Equal(3, page.Images.Count);
        Assert.All(page.Images, img =>
        {
            Assert.True(img.Right - img.Left is > 10 and < 15);
            Assert.True(img.Top - img.Bottom is > 9 and < 14);
        });

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        var sym1 = Convert.ToBase64String(page.Images[0].Data);
        var sym2 = Convert.ToBase64String(page.Images[1].Data);
        var sym3 = Convert.ToBase64String(page.Images[2].Data);

        var nightEnd = html.IndexOf("Do not travel by night!", StringComparison.Ordinal);
        var img1Pos = html.IndexOf(sym1, StringComparison.Ordinal);
        var ppsPos = html.IndexOf("PPS. Make sure", StringComparison.Ordinal);
        var knownPos = html.IndexOf("Strider the faithful.", StringComparison.Ordinal);
        var img2Pos = html.IndexOf(sym2, StringComparison.Ordinal);
        var versePos = html.IndexOf("All that is gold", StringComparison.Ordinal);
        var pppsPos = html.IndexOf("PPPS. I hope", StringComparison.Ordinal);
        var farewellPos = html.IndexOf("Farewell!", StringComparison.Ordinal);
        var img3Pos = html.IndexOf(sym3, StringComparison.Ordinal);
        var narrativePos = html.IndexOf("The traveler read", StringComparison.Ordinal);

        Assert.True(nightEnd > 0 && img1Pos > nightEnd, html);
        Assert.True(img1Pos < ppsPos, html);
        Assert.True(knownPos > ppsPos && img2Pos > knownPos, html);
        Assert.True(img2Pos < versePos, html);
        Assert.True(farewellPos > pppsPos && img3Pos > farewellPos, html);
        Assert.True(img3Pos < narrativePos, html);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "<img ").Count);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "class='pdf-inline-img'").Count);

        // Verify visible text content is preserved without hidden or duplicated characters.
        var body = html[(html.IndexOf("<body>", StringComparison.Ordinal) + 6)..html.IndexOf("</body>", StringComparison.Ordinal)];
        var stripped = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(body, "<[^>]+>", ""));
        Assert.Equal(string.Concat(page.Text.Select(block => block.Text)), stripped);
    }

    [Fact]
    public void OrdersMultipleInlineSymbolsOnSameLineLeftToRightDespiteHeightDifferences()
    {
        using var stream = typeof(PdfTextExtractorTests).Assembly.GetManifestResourceStream(
            "NebulaReader.Tests.Fixtures.inline_symbols_regression.pdf");
        Assert.NotNull(stream);
        using var extractor = PdfTextExtractor.Open(stream);

        var page = extractor.ExtractPage(2);
        Assert.Equal(2, page.Images.Count);
        var leftSym = page.Images.OrderBy(i => i.Left).First();
        var rightSym = page.Images.OrderBy(i => i.Left).Last();
        Assert.True(rightSym.Top > leftSym.Top);

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        var largeG = html.IndexOf("large G", StringComparison.Ordinal);
        var leftPos = html.IndexOf(Convert.ToBase64String(leftSym.Data), StringComparison.Ordinal);
        var elvenRune = html.IndexOf("elven rune,", StringComparison.Ordinal);
        var rightPos = html.IndexOf(Convert.ToBase64String(rightSym.Data), StringComparison.Ordinal);
        var nextLine = html.IndexOf("That was the wizard", StringComparison.Ordinal);

        Assert.True(largeG > 0 && leftPos > largeG, html);
        Assert.True(leftPos < elvenRune, html);
        Assert.True(elvenRune < rightPos, html);
        Assert.True(rightPos < nextLine, html);
        Assert.Contains("'>.", html[rightPos..nextLine]);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "class='pdf-inline-img'").Count);
    }

    [Fact]
    public void PreservesSoftMaskTransparencyAndOrdersSameHeightStandaloneSymbolsLeftToRight()
    {
        using var stream = typeof(PdfTextExtractorTests).Assembly.GetManifestResourceStream(
            "NebulaReader.Tests.Fixtures.inline_symbols_regression.pdf");
        Assert.NotNull(stream);
        using var extractor = PdfTextExtractor.Open(stream);

        var page = extractor.ExtractPage(3);
        Assert.Equal(4, page.Images.Count);

        var emblem = page.Images.OrderByDescending(img => img.Right - img.Left).First();
        Assert.Equal("image/png", emblem.MimeType);
        using (var bmp = SKBitmap.Decode(emblem.Data))
        {
            Assert.NotNull(bmp);
            Assert.Equal(0, bmp.GetPixel(0, 0).Alpha);
            Assert.Equal(255, bmp.GetPixel(bmp.Width / 2, bmp.Height / 2).Alpha);
        }

        var rowSymbols = page.Images.Where(img => !ReferenceEquals(img, emblem))
            .OrderBy(img => img.Left).ToArray();
        Assert.Equal(3, rowSymbols.Length);
        Assert.True(rowSymbols[1].Top > rowSymbols[0].Top);
        Assert.True(rowSymbols[1].Top > rowSymbols[2].Top);

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        var above = html.IndexOf("opening paragraph", StringComparison.Ordinal);
        var emblemPos = html.IndexOf(Convert.ToBase64String(emblem.Data), StringComparison.Ordinal);
        var middle = html.IndexOf("middle paragraph", StringComparison.Ordinal);
        var s0 = html.IndexOf(Convert.ToBase64String(rowSymbols[0].Data), StringComparison.Ordinal);
        var s1 = html.IndexOf(Convert.ToBase64String(rowSymbols[1].Data), StringComparison.Ordinal);
        var s2 = html.IndexOf(Convert.ToBase64String(rowSymbols[2].Data), StringComparison.Ordinal);
        var below = html.IndexOf("closing paragraph", StringComparison.Ordinal);

        Assert.True(above < emblemPos && emblemPos < middle, html);
        Assert.True(middle < s0 && s0 < s1 && s1 < s2 && s2 < below, html);
        Assert.Contains("class='pdf-image-row'", html);
        Assert.DoesNotContain("class='pdf-inline-img'", html);
    }

    [Fact]
    public void DoesNotCrossColumnsOrSkipNarrowBlocksWhenPlacingImages()
    {
        var blocks = new PdfTextElement[]
        {
            new("FULL HEADER", 30, 760, 550, 785),
            new("LEFT TOP", 30, 670, 250, 682),
            new("LEFT MIDDLE", 30, 500, 250, 512),
            new("LEFT BOTTOM", 30, 300, 250, 312),
            new("RIGHT TOP", 330, 670, 550, 682),
            new("RIGHT BOTTOM", 330, 300, 550, 312)
        };
        var leftInline = new PdfImageElement([1], 254, 670, 266, 682);
        var rightOpening = new PdfImageElement([2], 340, 705, 540, 745);
        // Same Y as LEFT MIDDLE (500..512), but sits inside the right column where there is no text line.
        var rightStandaloneSmall = new PdfImageElement([3], 340, 500, 354, 512);
        var page = new PdfTextPage(1, 600, 800, blocks, [rightStandaloneSmall, rightOpening, leftInline]);

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        var leftTop = html.IndexOf("LEFT TOP", StringComparison.Ordinal);
        var leftImg = html.IndexOf("AQ==", StringComparison.Ordinal);
        var leftBottom = html.IndexOf("LEFT BOTTOM", StringComparison.Ordinal);
        var rightOpenImg = html.IndexOf("Ag==", StringComparison.Ordinal);
        var rightTop = html.IndexOf("RIGHT TOP", StringComparison.Ordinal);
        var rightSmallImg = html.IndexOf("Aw==", StringComparison.Ordinal);
        var rightBottom = html.IndexOf("RIGHT BOTTOM", StringComparison.Ordinal);

        Assert.True(leftTop < leftImg && leftImg < leftBottom, html);
        Assert.True(leftBottom < rightOpenImg && rightOpenImg < rightTop, html);
        Assert.True(rightTop < rightSmallImg && rightSmallImg < rightBottom, html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "class='pdf-inline-img'"));

        // Single column with narrow block (e.g. verse) followed by right-shifted block image.
        var singleColumn = new PdfTextElement[]
        {
            new("OPENING PARAGRAPH", 50, 720, 540, 760),
            new("SHORT VERSE", 80, 650, 240, 690),
            new("CLOSING PARAGRAPH", 50, 500, 540, 560)
        };
        var shiftedBlockImage = new PdfImageElement([4], 320, 580, 480, 635);
        Assert.Equal(1, PdfAdaptiveHtmlBuilder.FindInsertionIndex(singleColumn, shiftedBlockImage));
    }

    [Fact]
    public void KeepsMultiLineSideIllustrationAsBlockWithoutMarkingInline()
    {
        var blocks = new PdfTextElement[]
        {
            new("Line one of a multi-line paragraph\nLine two beside the figure\nLine three of the paragraph",
                40, 580, 320, 640),
            new("Following paragraph below", 40, 500, 520, 520)
        };
        var sideFigure = new PdfImageElement([9], 340, 585, 440, 635);
        var page = new PdfTextPage(1, 600, 800, blocks, [sideFigure]);

        var html = PdfAdaptiveHtmlBuilder.Build(page, new BookReaderPreferences());
        Assert.DoesNotContain("class='pdf-inline-img'", html);
        Assert.True(html.IndexOf("Line three of the paragraph", StringComparison.Ordinal) <
            html.IndexOf("CQ==", StringComparison.Ordinal), html);
        Assert.True(html.IndexOf("CQ==", StringComparison.Ordinal) <
            html.IndexOf("Following paragraph below", StringComparison.Ordinal), html);
    }

    [Fact]
    public void DownscalesHighResolutionIllustrationsInsteadOfOmittingThem()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(595.28, 841.89);
        // 3046x4096 (~12.5M samples, exceeding the 8M direct sample threshold like full-page maps).
        using var bitmap = new SKBitmap(3046, 4096);
        bitmap.Erase(new SKColor(30, 120, 210));
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        page.AddJpeg(jpeg.ToArray(), new PdfRectangle(50, 44.7, 545.3, 792.2));
        page.AddText("Map caption - Page 7", 12, new PdfPoint(200, 15.12), font);
        using var extractor = PdfTextExtractor.Open(new MemoryStream(builder.Build()));

        var result = extractor.ExtractPage(1);
        var map = Assert.Single(result.Images);
        Assert.Equal("image/jpeg", map.MimeType);
        Assert.True(map.Data.Length <= 3_000_000);
        using var decoded = SKBitmap.Decode(map.Data);
        Assert.NotNull(decoded);
        Assert.True(Math.Max(decoded.Width, decoded.Height) <= 2048);
        var expectedRatio = 3046.0 / 4096.0;
        var actualRatio = (double)decoded.Width / decoded.Height;
        Assert.InRange(Math.Abs(actualRatio - expectedRatio), 0, 0.01);
        var sample = decoded.GetPixel(decoded.Width / 2, decoded.Height / 2);
        Assert.True(sample.Blue > sample.Red && sample.Blue > 150);

        var html = PdfAdaptiveHtmlBuilder.Build(result, new BookReaderPreferences());
        Assert.Contains("data:image/jpeg;base64,", html);
        Assert.True(html.IndexOf("<img", StringComparison.Ordinal) <
            html.IndexOf("Map caption - Page 7", StringComparison.Ordinal), html);
    }

    [Fact]
    public void ContinuousAdaptiveDocumentBuildsMultiPageStreamAndWiresScrollMode()
    {
        var page1 = new PdfTextPage(1, 595, 842, [new PdfTextElement("Inicio del capítulo uno", 40, 700, 500, 720)], []);
        var page2 = new PdfTextPage(2, 595, 842, [new PdfTextElement("Continuación en página dos", 40, 700, 500, 720)], []);
        var prefs = new BookReaderPreferences
        {
            LayoutMode = ReaderLayoutMode.ContinuousVertical,
            TextTheme = TextReaderTheme.Dark,
            TextNightMode = true
        };

        var html = PdfAdaptiveHtmlBuilder.BuildContinuousDocument([page1, page2], prefs);
        Assert.Contains("font-src data:;", html);
        Assert.Contains("#121018", html);
        Assert.Contains("#eae5f1", html);
        Assert.Contains("<div id='nebula-stream'>", html);
        Assert.Contains("<section class='nebula-pdf-page' data-page='1'", html);
        Assert.DoesNotContain("data-divider-page='1'", html);
        Assert.Contains("<div class='nebula-page-divider' data-divider-page='2'>Página 2</div><section class='nebula-pdf-page' data-page='2'", html);
        var decodedHtml = System.Net.WebUtility.HtmlDecode(html);
        Assert.True(decodedHtml.IndexOf("Inicio del capítulo uno", StringComparison.Ordinal) <
            decodedHtml.IndexOf("Continuación en página dos", StringComparison.Ordinal));

        var fragment3 = PdfAdaptiveHtmlBuilder.BuildContinuousPageFragment(
            new PdfTextPage(3, 595, 842, [new PdfTextElement("Tercera página", 40, 700, 500, 720)], []));
        Assert.Contains("data-divider-page='3'", fragment3);
        Assert.Contains("<section class='nebula-pdf-page' data-page='3'", fragment3);
        Assert.Contains("Tercera página", System.Net.WebUtility.HtmlDecode(fragment3));

        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var adaptiveCs = File.ReadAllText(Path.Combine(repoRoot, "NebulaReader", "Views", "PdfAdaptiveReaderPage.cs"));
        Assert.Contains("IsContinuousMode => _preferences.LayoutMode == ReaderLayoutMode.ContinuousVertical", adaptiveCs);
        Assert.Contains("AppendNextContinuousPageAsync", adaptiveCs);
        Assert.Contains("PrependPrevContinuousPageAsync", adaptiveCs);
        Assert.Contains("ToggleReadingLayoutModeAsync", adaptiveCs);
    }
}
