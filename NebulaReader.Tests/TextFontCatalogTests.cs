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
            "nebula_trash.svg", "nebula_ocr.svg", "nebula_font.svg"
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
