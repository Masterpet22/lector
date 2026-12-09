using System.Xml.Linq;
using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class TextFontCatalogTests
{
    [Fact]
    public void CatalogCoversAllFontFamiliesAndBuildsSingleSamplePreview()
    {
        var allFamilies = Enum.GetValues<TextFontFamily>();
        Assert.Equal(allFamilies.Length, TextFontCatalog.Options.Count);
        foreach (var family in allFamilies)
        {
            var idx = TextFontCatalog.IndexOf(family);
            Assert.Equal(family, TextFontCatalog.FamilyAt(idx));
            var option = TextFontCatalog.Get(family);
            Assert.False(string.IsNullOrWhiteSpace(option.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(option.CssFamily));

            var html = TextFontCatalog.BuildPreviewHtml(family, 22);
            Assert.Contains(option.CssFamily, html);
            Assert.Contains(TextFontCatalog.SampleText, html);
            // Single sample occurrence (no repeated sample lines).
            var firstIdx = html.IndexOf(TextFontCatalog.SampleText, StringComparison.Ordinal);
            var lastIdx = html.LastIndexOf(TextFontCatalog.SampleText, StringComparison.Ordinal);
            Assert.Equal(firstIdx, lastIdx);

            var readerCss = ReadingTextStyle.BuildCss(new BookReaderPreferences { TextFontFamily = family });
            Assert.Contains(option.CssFamily, readerCss);
        }

        Assert.Equal(TextFontFamily.Serif, TextFontCatalog.FamilyAt(-1));
        Assert.Equal(TextFontFamily.Serif, TextFontCatalog.FamilyAt(99));

        Assert.Equal(10, TextFontCatalog.Options.Count);
        Assert.Equal("Serif", TextFontCatalog.GetDisplayName(TextFontFamily.Serif));
        Assert.Equal("Sans-serif", TextFontCatalog.GetDisplayName(TextFontFamily.SansSerif));
        Assert.Equal("Monospace", TextFontCatalog.GetDisplayName(TextFontFamily.Monospace));
        Assert.Equal("Literata", TextFontCatalog.GetDisplayName(TextFontFamily.Literata));
        Assert.Equal("Merriweather", TextFontCatalog.GetDisplayName(TextFontFamily.Merriweather));
        Assert.Equal("Open Sans", TextFontCatalog.GetDisplayName(TextFontFamily.OpenSans));
        Assert.Equal("Inter", TextFontCatalog.GetDisplayName(TextFontFamily.Inter));
        Assert.Equal("Atkinson Hyperlegible", TextFontCatalog.GetDisplayName(TextFontFamily.AtkinsonHyperlegible));
        Assert.Equal("OpenDyslexic", TextFontCatalog.GetDisplayName(TextFontFamily.OpenDyslexic));
        Assert.Equal("JetBrains Mono", TextFontCatalog.GetDisplayName(TextFontFamily.JetBrainsMono));

        Assert.Equal("Georgia", TextFontCatalog.GetUiFontFamily(TextFontFamily.Serif, isWindows: true));
        Assert.Equal("Arial", TextFontCatalog.GetUiFontFamily(TextFontFamily.SansSerif, isWindows: true));
        Assert.Equal("Consolas", TextFontCatalog.GetUiFontFamily(TextFontFamily.Monospace, isWindows: true));

        Assert.Equal("serif", TextFontCatalog.GetUiFontFamily(TextFontFamily.Serif, isWindows: false));
        Assert.Equal("sans-serif", TextFontCatalog.GetUiFontFamily(TextFontFamily.SansSerif, isWindows: false));
        Assert.Equal("monospace", TextFontCatalog.GetUiFontFamily(TextFontFamily.Monospace, isWindows: false));

        Assert.Equal("Literata", TextFontCatalog.GetUiFontFamily(TextFontFamily.Literata, isWindows: false));
        Assert.Equal("OpenSansRegular", TextFontCatalog.GetUiFontFamily(TextFontFamily.OpenSans, isWindows: true));
        Assert.Equal("OpenDyslexic", TextFontCatalog.GetUiFontFamily(TextFontFamily.OpenDyslexic, isWindows: false));
        Assert.Equal("JetBrainsMono", TextFontCatalog.GetUiFontFamily(TextFontFamily.JetBrainsMono, isWindows: true));
    }

    [Fact]
    public void BundledFontsExistWithValidHeadersAndEmbedFontFaceCss()
    {
        var fontsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "NebulaReader", "Resources", "Fonts"));
        var bundled = TextFontCatalog.Options.Where(o => !string.IsNullOrWhiteSpace(o.BundledFileName)).ToArray();
        Assert.Equal(7, bundled.Length);

        var previousLoader = TextFontCatalog.FontAssetLoader;
        try
        {
            TextFontCatalog.FontAssetLoader = name => File.ReadAllBytes(Path.Combine(fontsDir, name));
            foreach (var opt in bundled)
            {
                var path = Path.Combine(fontsDir, opt.BundledFileName!);
                Assert.True(File.Exists(path), $"Falta archivo de fuente: {opt.BundledFileName}");
                var bytes = File.ReadAllBytes(path);
                Assert.True(bytes.Length > 20_000, $"Fuente demasiado pequeña: {opt.BundledFileName}");
                var magic = BitConverter.ToString(bytes, 0, 4).Replace("-", string.Empty);
                Assert.True(magic is "00010000" or "4F54544F" or "74727565",
                    $"Cabecera inválida {magic} en {opt.BundledFileName}");

                var css = TextFontCatalog.GetEmbeddedFontFaceCss(opt.Family);
                Assert.Contains($"@font-face{{font-family:'{opt.DisplayName}';", css);
                var expectedMime = opt.BundledFileName!.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)
                    ? "data:font/otf;base64,"
                    : "data:font/ttf;base64,";
                Assert.Contains(expectedMime, css);

                var readerCss = ReadingTextStyle.BuildCss(new BookReaderPreferences { TextFontFamily = opt.Family });
                Assert.Contains(css, readerCss);
            }

            Assert.Equal(string.Empty, TextFontCatalog.GetEmbeddedFontFaceCss(TextFontFamily.Serif));

            // PDF adaptable must allow data: fonts in CSP so bundled @font-face rules actually render.
            var samplePage = new PdfTextPage(1, 595, 842,
                [new PdfTextElement("Texto de prueba en PDF adaptable.", 50, 700, 500, 730)], []);
            var html = PdfAdaptiveHtmlBuilder.Build(samplePage, new BookReaderPreferences
            {
                TextFontFamily = TextFontFamily.Literata,
                TextFontPercent = 110
            });
            Assert.Contains("font-src data:;", html);
            Assert.Contains("@font-face{font-family:'Literata';", html);
        }
        finally
        {
            TextFontCatalog.FontAssetLoader = previousLoader;
        }
    }

    [Fact]
    public void UnusedPlaceholderImagesAreRemovedFromBundledResources()
    {
        var imagesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "NebulaReader", "Resources", "Images"));
        Assert.False(File.Exists(Path.Combine(imagesDir, "nebula_brand.png")));
        Assert.False(File.Exists(Path.Combine(imagesDir, "dotnet_bot.png")));
    }

    [Fact]
    public void NewAnnotationSvgIconsAreValidAndMatchNebulaStyle()
    {
        var imagesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "NebulaReader", "Resources", "Images"));
        string[] expected =
        [
            "nebula_pencil.svg", "nebula_eraser.svg", "nebula_undo.svg", "nebula_redo.svg",
            "nebula_highlight.svg", "nebula_copy.svg", "nebula_share.svg", "nebula_comment.svg",
            "nebula_trash.svg", "nebula_ocr.svg", "nebula_font.svg", "nebula_manage.svg"
        ];
        foreach (var name in expected)
        {
            var path = Path.Combine(imagesDir, name);
            Assert.True(File.Exists(path), $"Missing SVG icon: {name}");
            var doc = XDocument.Load(path);
            var root = doc.Root!;
            Assert.Equal("svg", root.Name.LocalName);
            Assert.Equal("0 0 32 32", root.Attribute("viewBox")?.Value);
            Assert.Equal("#F5F3FF", root.Attribute("stroke")?.Value);
        }
    }
}
