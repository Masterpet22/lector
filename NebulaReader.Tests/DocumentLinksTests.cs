using System.IO.Compression;
using System.Text;
using NebulaReader.Models;
using NebulaReader.Services;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace NebulaReader.Tests;

public sealed class DocumentLinksTests
{
    [Fact]
    public void DocumentLinkHelper_ValidatesWebUrls_AndRejectsUnsafeSchemes()
    {
        Assert.True(DocumentLinkHelper.TryNormalizeWebUrl("https://example.org/libro.", out var u1));
        Assert.Equal("https://example.org/libro", u1);

        Assert.True(DocumentLinkHelper.TryNormalizeWebUrl("www.lectulandia.com", out var u2));
        Assert.Equal("https://www.lectulandia.com/", u2);

        Assert.True(DocumentLinkHelper.TryNormalizeWebUrl("https://es.wikipedia.org/wiki/Tolkien_(escritor)", out var u3));
        Assert.Equal("https://es.wikipedia.org/wiki/Tolkien_(escritor)", u3);

        Assert.False(DocumentLinkHelper.TryNormalizeWebUrl("javascript:alert(1)", out _));
        Assert.False(DocumentLinkHelper.TryNormalizeWebUrl("file:///etc/passwd", out _));
        Assert.False(DocumentLinkHelper.TryNormalizeWebUrl("data:text/html,<h1>x</h1>", out _));
        Assert.False(DocumentLinkHelper.TryNormalizeWebUrl("localhost", out _));
    }

    [Fact]
    public void DocumentLinkHelper_RoundTripsInternalSchemes_AndHitTestsLinks()
    {
        var pdfHref = DocumentLinkHelper.BuildPdfPageHref(42);
        Assert.True(DocumentLinkHelper.TryParsePdfPageHref(pdfHref, out var page));
        Assert.Equal(42, page);
        Assert.False(DocumentLinkHelper.TryParsePdfPageHref("https://example.org", out _));

        var epubHref = DocumentLinkHelper.BuildEpubChapterHref(3, "nota 1");
        Assert.True(DocumentLinkHelper.TryParseEpubChapterHref(epubHref, out var chapter, out var fragment));
        Assert.Equal(3, chapter);
        Assert.Equal("nota 1", fragment);

        var big = new PdfDocumentLink(PdfLinkKind.InternalPage, 10, 10, 200, 100, TargetPageNumber: 5);
        var small = new PdfDocumentLink(PdfLinkKind.WebUrl, 40, 40, 100, 60, Url: "https://example.org/");
        Assert.Equal(small, DocumentLinkHelper.HitTest([big, small], 60, 50));
        Assert.Equal(big, DocumentLinkHelper.HitTest([big, small], 150, 80));
        Assert.Null(DocumentLinkHelper.HitTest([big, small], 300, 300));
    }

    [Fact]
    public void PdfTextExtractor_AndAdaptiveHtml_DetectInternalPageLinks_AndWebUrls()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        var page1 = builder.AddPage(595, 842);
        page1.AddText("Ir al capitulo 2", 12, new PdfPoint(72, 740), font);
        page1.AddLink(
            new ExplicitDestination(2, ExplicitDestinationType.FitPage, ExplicitDestinationCoordinates.Empty),
            new PdfRectangle(70, 735, 190, 758));

        page1.AddText("Visitar https://example.org/guia para mas detalles.", 12, new PdfPoint(72, 690), font);
        page1.AddText("Sitio www.lectulandia.com disponible.", 12, new PdfPoint(72, 650), font);

        var page2 = builder.AddPage(595, 842);
        page2.AddText("Capitulo 2 destino", 14, new PdfPoint(72, 740), font);

        var bytes = builder.Build();
        using var stream = new MemoryStream(bytes);
        using var extractor = PdfTextExtractor.Open(stream);

        var map = extractor.ExtractTextMap(1);
        var links = extractor.ExtractLinks(1, map);

        var internalLink = Assert.Single(links, l => l.Kind == PdfLinkKind.InternalPage);
        Assert.Equal(2, internalLink.TargetPageNumber);
        Assert.Equal(internalLink, DocumentLinkHelper.HitTest(links, 120, 745));

        var webLinks = links.Where(l => l.Kind == PdfLinkKind.WebUrl).Select(l => l.Url).ToArray();
        Assert.Contains("https://example.org/guia", webLinks);
        Assert.Contains("https://www.lectulandia.com/", webLinks);

        var pageData = extractor.ExtractPage(1);
        Assert.NotNull(pageData.Links);
        var html = PdfAdaptiveHtmlBuilder.Build(pageData, new BookReaderPreferences { TextNightMode = true });
        Assert.Contains("href='nebula-pdf://page/2'", html);
        Assert.Contains("href='https://example.org/guia'", html);
        Assert.Contains("href='https://www.lectulandia.com/'", html);
    }

    [Fact]
    public void EpubBookSource_PreservesSafeInternalAndWebLinks_AndStripsUnsafeHrefs()
    {
        using var epubStream = BuildLinkTestEpub();
        using var epub = new EpubBookSource("Enlaces", epubStream);

        var html = epub.BuildChapterHtml(0, new BookReaderPreferences());
        Assert.Contains("href=\"#nota1\"", html);
        Assert.Contains("href=\"nebula-epub://chapter/1?fragment=fin\"", html);
        Assert.Contains("href=\"https://example.org/info\"", html);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file:///", html, StringComparison.OrdinalIgnoreCase);
    }

    private static MemoryStream BuildLinkTestEpub()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                w.Write(content);
            }

            Add("mimetype", "application/epub+zip");
            Add("META-INF/container.xml",
                "<container version='1.0' xmlns='urn:oasis:names:tc:opendocument:xmlns:container'>" +
                "<rootfiles><rootfile full-path='OEBPS/content.opf' media-type='application/oebps-package+xml'/></rootfiles></container>");
            Add("OEBPS/content.opf",
                "<package xmlns='http://www.idpf.org/2007/opf' version='3.0'>" +
                "<metadata xmlns:dc='http://purl.org/dc/elements/1.1/'><dc:title>Enlaces</dc:title></metadata>" +
                "<manifest>" +
                "<item id='nav' href='nav.xhtml' media-type='application/xhtml+xml' properties='nav'/>" +
                "<item id='c1' href='one.xhtml' media-type='application/xhtml+xml'/>" +
                "<item id='c2' href='two.xhtml' media-type='application/xhtml+xml'/>" +
                "</manifest>" +
                "<spine><itemref idref='c1'/><itemref idref='c2'/></spine></package>");
            Add("OEBPS/nav.xhtml",
                "<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol>" +
                "<li><a href='one.xhtml'>Uno</a></li><li><a href='two.xhtml'>Dos</a></li></ol></nav></body></html>");
            Add("OEBPS/one.xhtml",
                "<html><body>" +
                "<p><a href='#nota1'>Ancla local</a></p>" +
                "<p><a href='two.xhtml#fin'>Ir al capitulo 2</a></p>" +
                "<p><a href='https://example.org/info'>Sitio web</a></p>" +
                "<p><a href='javascript:alert(1)'>Malo JS</a></p>" +
                "<p><a href='file:///etc/passwd'>Malo archivo</a></p>" +
                "<p id='nota1'>Nota local</p>" +
                "</body></html>");
            Add("OEBPS/two.xhtml", "<html><body><p id='fin'>Destino capitulo 2</p></body></html>");
        }
        ms.Position = 0;
        return ms;
    }
}
