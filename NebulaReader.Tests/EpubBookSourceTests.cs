using System.IO.Compression;
using System.Text;
using NebulaReader.Services;
using NebulaReader.Models;
using Xunit;

namespace NebulaReader.Tests;

public class EpubBookSourceTests
{
    [Fact]
    public async Task ReadsSpineNavigationMetadataAndMixedLayout()
    {
        using var epub = new EpubBookSource("Archivo", CreateBook());
        Assert.Equal("Libro de prueba", epub.Title);
        Assert.Equal("Autora", epub.Metadata.Author);
        Assert.Equal("es", epub.Metadata.Language);
        Assert.Equal(2, epub.PageCount);
        Assert.Equal("Inicio", epub.Navigation[0].Title);
        Assert.False(epub.Chapters[0].FixedLayout);
        Assert.True(epub.Chapters[1].FixedLayout);
        Assert.Contains("width=700,height=1000", epub.BuildChapterHtml(1));
        var html = epub.BuildChapterHtml(0);
        Assert.Contains("Texto de prueba", html);
        Assert.Contains("data:image/png;base64,", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://evil.example", html);
        using var cover = await epub.GetCoverThumbnailAsync();
        Assert.True(cover.Length > 0);
    }

    [Fact]
    public void RejectsEncryptedBook()
    {
        using var stream = CreateBook(encrypted: true);
        Assert.Throws<NotSupportedException>(() => new EpubBookSource("Archivo", stream));
    }

    [Fact]
    public void ExplainsMalformedPackage()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("META-INF/container.xml").Open()))
            writer.Write("<container><invalid>");
        stream.Position = 0;

        var error = Assert.Throws<InvalidDataException>(() => new EpubBookSource("Archivo", stream));
        Assert.Contains("dañado", error.Message);
    }

    [Fact]
    public void ReadsLegacyNcxWithDtdWithoutLoadingExternalResources()
    {
        using var epub = new EpubBookSource("Archivo", CreateBook(legacyNcx: true));
        Assert.Equal("Entrada NCX", epub.Navigation[0].Title);
        Assert.Equal("Entrada NCX", epub.Chapters[0].Title);
        var html = epub.BuildChapterHtml(0);
        Assert.Contains("Texto\u00a0de prueba — fin", html);
        Assert.DoesNotContain("&nbsp;", html);
    }

    [Fact]
    public void PerChapterLayoutOverridesGlobalLayout()
    {
        using var epub = new EpubBookSource("Archivo", CreateBook(globalFixed: true));
        Assert.False(epub.Chapters[0].FixedLayout);
        Assert.True(epub.Chapters[1].FixedLayout);
    }

    [Fact]
    public void NightAndTypographyChangeTextWithoutChangingImageData()
    {
        using var epub = new EpubBookSource("Archivo", CreateBook());
        var light = epub.BuildChapterHtml(0, new BookReaderPreferences { TextFontPercent = 100 });
        var night = epub.BuildChapterHtml(0, new BookReaderPreferences { TextNightMode = true,
            TextFontPercent = 150, TextFontFamily = TextFontFamily.SansSerif });
        var image = "data:image/png;base64,iVBORw0KGgo";
        Assert.Contains(image, light);
        Assert.Contains(image, night);
        Assert.Contains("#121018", night);
        Assert.Contains("1.65rem", night);
        Assert.DoesNotContain("invert(", night);
        var fixedHtml = epub.BuildChapterHtml(1, new BookReaderPreferences { TextNightMode = true,
            TextFontPercent = 150 });
        Assert.Contains(image, fixedHtml);
        Assert.DoesNotContain("1.65rem", fixedHtml);
    }

    [Fact]
    public void IllustratedFixtureSupportsReflowAndFixedZoomChapter()
    {
        using var stream = typeof(EpubBookSourceTests).Assembly.GetManifestResourceStream(
            "NebulaReader.Tests.Fixtures.mixed_reflow_fixed.epub");
        Assert.NotNull(stream);
        using var epub = new EpubBookSource("Fixture", stream);
        Assert.False(epub.Chapters[0].FixedLayout);
        Assert.True(epub.Chapters[1].FixedLayout);
        var html = epub.BuildChapterHtml(0, new BookReaderPreferences { TextNightMode = true });
        Assert.Contains("#121018", html);
        Assert.Contains("data:image/png;base64,", html);
    }

    [Fact]
    public void SearchTextFollowsReadableBodyAndExcludesScript()
    {
        using var epub = new EpubBookSource("Archivo", CreateBook());
        Assert.Equal("Texto de prueba", epub.ReadChapterText(0));
        Assert.DoesNotContain("bad()", epub.ReadChapterText(0));
        Assert.Empty(epub.ReadChapterText(1));
    }

    private static MemoryStream CreateBook(bool encrypted = false, bool globalFixed = false,
        bool legacyNcx = false)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8);
                writer.Write(text);
            }
            Add("mimetype", "application/epub+zip");
            Add("META-INF/container.xml", "<container><rootfiles><rootfile full-path='OEBPS/content.opf'/></rootfiles></container>");
            if (encrypted) Add("META-INF/encryption.xml", "<encryption/>");
            var package = """
                <package xmlns:dc='http://purl.org/dc/elements/1.1/'><metadata>
                <dc:title>Libro de prueba</dc:title><dc:creator>Autora</dc:creator><dc:language>es</dc:language>
                <meta property='rendition:layout' refines='#fixed'>pre-paginated</meta></metadata>
                <manifest><item id='one' href='one.xhtml' media-type='application/xhtml+xml'/>
                <item id='fixed' href='two.xhtml' media-type='application/xhtml+xml'/>
                <item id='nav' href='nav.xhtml' media-type='application/xhtml+xml' properties='nav'/>
                <item id='cover' href='cover.png' media-type='image/png' properties='cover-image'/></manifest>
                <spine><itemref idref='one'/><itemref idref='fixed'/></spine></package>
                """;
            if (globalFixed)
                package = package.Replace("<metadata>", "<metadata><meta property='rendition:layout'>pre-paginated</meta><meta property='rendition:layout' refines='#one'>reflowable</meta>");
            if (legacyNcx)
            {
                package = package.Replace(" properties='nav'", "")
                    .Replace("</manifest>", "<item id='toc' href='toc.ncx' media-type='application/x-dtbncx+xml'/></manifest>")
                    .Replace("<spine>", "<spine toc='toc'>");
                Add("OEBPS/toc.ncx", "<!DOCTYPE ncx PUBLIC '-//NISO//DTD ncx 2005-1//EN' " +
                    "'http://www.daisy.org/z3986/2005/ncx-2005-1.dtd'>" +
                    "<ncx><navMap><navPoint><navLabel><text>Entrada NCX</text></navLabel>" +
                    "<content src='one.xhtml'/></navPoint></navMap></ncx>");
            }
            Add("OEBPS/content.opf", package);
            Add("OEBPS/nav.xhtml", "<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol><li><a href='one.xhtml'>Inicio</a></li><li><a href='two.xhtml'>Imagen</a></li></ol></nav></body></html>");
            var firstChapter = "<html><head><style>body{background:url(https://evil.example/x)}</style></head><body onload='bad()'><p>Texto de prueba</p><img src='cover.png'/><img src='https://evil.example/x'/><script>bad()</script></body></html>";
            if (legacyNcx) firstChapter = firstChapter.Replace("Texto de prueba", "Texto&nbsp;de prueba &mdash; fin")
                .Replace("<html>", "<!DOCTYPE html PUBLIC '-//W3C//DTD XHTML 1.1//EN' 'http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd'><html>");
            Add("OEBPS/one.xhtml", firstChapter);
            Add("OEBPS/two.xhtml", "<html><head><meta name='viewport' content='width=700,height=1000'/></head><body><img src='cover.png'/></body></html>");
            using var cover = zip.CreateEntry("OEBPS/cover.png").Open();
            cover.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/2ioAAAAASUVORK5CYII="));
        }
        output.Position = 0;
        return output;
    }
}
