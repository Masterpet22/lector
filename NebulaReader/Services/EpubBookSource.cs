using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NebulaReader.Models;

namespace NebulaReader.Services;

public sealed record EpubChapter(string Path, string Title, bool FixedLayout);
public sealed record EpubNavigationItem(string Title, string Path, string? Fragment);

/// <summary>Reads an EPUB package without extracting arbitrary files to disk.</summary>
public sealed class EpubBookSource : IBookSource
{
    private const long MaxArchiveBytes = 600L * 1024 * 1024;
    private const long MaxEntryBytes = 40L * 1024 * 1024;
    private const int MaxHtmlBytes = 4 * 1024 * 1024;
    private const int MaxEmbeddedBytes = 48 * 1024 * 1024;
    private readonly Stream _stream;
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries;
    private readonly Dictionary<string, PackageItem> _manifest;
    private readonly string? _coverPath;
    private bool _disposed;

    private sealed record PackageItem(string Id, string Path, string MediaType, string Properties);

    public string Title { get; }
    public int PageCount => Chapters.Count;
    public IReadOnlyList<EpubChapter> Chapters { get; }
    public IReadOnlyList<EpubNavigationItem> Navigation { get; }
    public BookMetadata Metadata { get; }
    public bool HasFixedLayout => Chapters.Any(chapter => chapter.FixedLayout);

    public EpubBookSource(string fallbackTitle, Stream stream)
    {
        if (!stream.CanSeek) throw new ArgumentException("El EPUB requiere un flujo con acceso aleatorio.", nameof(stream));
        _stream = stream;
        try
        {
            _zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (_zip.Entries.Count > 10_000 || _zip.Entries.Sum(e => e.Length) > MaxArchiveBytes ||
                _zip.Entries.Any(e => e.Length > MaxEntryBytes))
                throw new InvalidDataException("El EPUB supera los límites de tamaño permitidos.");
            _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in _zip.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                var path = NormalizeArchivePath(entry.FullName);
                if (!_entries.TryAdd(path, entry))
                    throw new InvalidDataException("El EPUB contiene recursos duplicados.");
            }
            if (_entries.ContainsKey("META-INF/encryption.xml") || _entries.ContainsKey("META-INF/rights.xml"))
                throw new NotSupportedException("Este EPUB usa DRM o recursos cifrados y no se puede abrir.");

            var container = ReadXml("META-INF/container.xml");
            var packagePath = container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
            if (string.IsNullOrWhiteSpace(packagePath))
                throw new InvalidDataException("El EPUB no contiene un paquete OPF válido.");
            packagePath = NormalizeArchivePath(packagePath);
            var package = ReadXml(packagePath);
            var metadata = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata")
                ?? throw new InvalidDataException("El EPUB no contiene metadatos.");
            string? Value(string name) => metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            var embeddedTitle = Value("title");
            Title = string.IsNullOrWhiteSpace(embeddedTitle) ? fallbackTitle : embeddedTitle;
            var subjects = metadata.Elements().Where(e => e.Name.LocalName == "subject")
                .Select(e => e.Value.Trim()).Where(s => s.Length > 0).Distinct().ToArray();
            Metadata = new BookMetadata(null, subjects, embeddedTitle)
            {
                Author = Value("creator"), Publisher = Value("publisher"),
                Language = Value("language"), Description = Value("description")
            };

            _manifest = package.Descendants().Where(e => e.Name.LocalName == "item")
                .Select(e => new PackageItem(e.Attribute("id")?.Value ?? "",
                    ResolvePath(packagePath, e.Attribute("href")?.Value ?? ""),
                    e.Attribute("media-type")?.Value ?? "", e.Attribute("properties")?.Value ?? ""))
                .Where(item => item.Id.Length > 0 && item.Path.Length > 0)
                .ToDictionary(item => item.Id, StringComparer.Ordinal);
            var globalFixed = metadata.Elements().Any(e => e.Name.LocalName == "meta" &&
                e.Attribute("property")?.Value == "rendition:layout" && e.Attribute("refines") == null &&
                e.Value.Trim() == "pre-paginated");
            var perItemLayout = metadata.Elements().Where(e => e.Name.LocalName == "meta" &&
                e.Attribute("property")?.Value == "rendition:layout" && e.Attribute("refines") != null)
                .Select(e => new { Id = e.Attribute("refines")!.Value.TrimStart('#'), Layout = e.Value.Trim() })
                .Where(entry => entry.Id.Length > 0)
                .GroupBy(entry => entry.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last().Layout, StringComparer.Ordinal);
            var spine = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "spine")
                ?? throw new InvalidDataException("El EPUB no contiene un orden de lectura.");
            var chapters = new List<EpubChapter>();
            foreach (var reference in spine.Elements().Where(e => e.Name.LocalName == "itemref"))
            {
                var id = reference.Attribute("idref")?.Value;
                if (id == null || !_manifest.TryGetValue(id, out var item) || !_entries.ContainsKey(item.Path))
                    throw new InvalidDataException("El EPUB contiene un capítulo ausente.");
                if (reference.Attribute("linear")?.Value == "no") continue;
                if (item.MediaType is not ("application/xhtml+xml" or "image/svg+xml"))
                    throw new NotSupportedException("El EPUB contiene un capítulo con formato no admitido.");
                var fixedLayout = perItemLayout.TryGetValue(id, out var itemLayout)
                    ? itemLayout == "pre-paginated" : globalFixed;
                chapters.Add(new EpubChapter(item.Path, $"Capítulo {chapters.Count + 1}", fixedLayout));
            }
            if (chapters.Count == 0) throw new InvalidDataException("El EPUB no contiene capítulos legibles.");
            Chapters = chapters;
            Navigation = ReadNavigation(packagePath, package, chapters);
            for (var index = 0; index < chapters.Count; index++)
            {
                var label = Navigation.FirstOrDefault(nav => nav.Path == chapters[index].Path)?.Title;
                if (!string.IsNullOrWhiteSpace(label)) chapters[index] = chapters[index] with { Title = label };
            }
            _coverPath = _manifest.Values.FirstOrDefault(item => item.Properties.Split(' ').Contains("cover-image"))?.Path;
            var legacyCoverId = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "meta" &&
                e.Attribute("name")?.Value == "cover")?.Attribute("content")?.Value;
            if (_coverPath == null && legacyCoverId != null && _manifest.TryGetValue(legacyCoverId, out var legacyCover))
                _coverPath = legacyCover.Path;
            _coverPath ??= _manifest.Values.FirstOrDefault(item => item.MediaType.StartsWith("image/", StringComparison.Ordinal)
                && item.MediaType != "image/svg+xml")?.Path;
        }
        catch (XmlException ex)
        {
            stream.Dispose();
            throw new InvalidDataException("El EPUB está dañado o contiene XML no válido.", ex);
        }
        catch (ArgumentException ex)
        {
            stream.Dispose();
            throw new InvalidDataException("El EPUB está dañado o contiene entradas duplicadas.", ex);
        }
        catch (InvalidDataException ex) when (!ex.Message.StartsWith("El EPUB", StringComparison.Ordinal) &&
            !ex.Message.StartsWith("Falta un recurso EPUB", StringComparison.Ordinal))
        {
            stream.Dispose();
            throw new InvalidDataException("El EPUB está dañado o incompleto.", ex);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private IReadOnlyList<EpubNavigationItem> ReadNavigation(string packagePath, XDocument package,
        IReadOnlyList<EpubChapter> chapters)
    {
        var nav = _manifest.Values.FirstOrDefault(item => item.Properties.Split(' ').Contains("nav"));
        if (nav != null && _entries.ContainsKey(nav.Path))
        {
            var document = ReadXml(nav.Path);
            var toc = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav" &&
                e.Attributes().Any(a => a.Name.LocalName == "type" && a.Value.Split(' ').Contains("toc")));
            if (toc != null)
            {
                var result = toc.Descendants().Where(e => e.Name.LocalName == "a")
                    .Select(e => CreateNavigationItem(e.Value.Trim(), nav.Path, e.Attribute("href")?.Value))
                    .Where(item => item != null).Cast<EpubNavigationItem>().Take(1000).ToArray();
                if (result.Length > 0) return result;
            }
        }
        var tocId = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "spine")?.Attribute("toc")?.Value;
        if (tocId != null && _manifest.TryGetValue(tocId, out var ncx) && _entries.ContainsKey(ncx.Path))
        {
            var result = ReadXml(ncx.Path).Descendants().Where(e => e.Name.LocalName == "navPoint")
                .Select(e => CreateNavigationItem(e.Descendants().FirstOrDefault(n => n.Name.LocalName == "text")?.Value.Trim() ?? "",
                    ncx.Path, e.Elements().FirstOrDefault(n => n.Name.LocalName == "content")?.Attribute("src")?.Value))
                .Where(item => item != null).Cast<EpubNavigationItem>().Take(1000).ToArray();
            if (result.Length > 0) return result;
        }
        return chapters.Select(chapter => new EpubNavigationItem(chapter.Title, chapter.Path, null)).ToArray();
    }

    private static EpubNavigationItem? CreateNavigationItem(string title, string basePath, string? href)
    {
        if (title.Length == 0 || string.IsNullOrWhiteSpace(href)) return null;
        try
        {
            var parts = href.Split('#', 2);
            return new EpubNavigationItem(title, ResolvePath(basePath, parts[0]),
                parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : null);
        }
        catch (InvalidDataException) { return null; }
    }

    public string BuildChapterHtml(int chapterIndex, BookReaderPreferences? preferences = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)chapterIndex >= Chapters.Count) throw new ArgumentOutOfRangeException(nameof(chapterIndex));
        var chapter = Chapters[chapterIndex];
        var document = ReadXml(chapter.Path, MaxHtmlBytes);
        var embedded = 0;
        foreach (var element in document.Descendants().ToArray())
        {
            var name = element.Name.LocalName.ToLowerInvariant();
            if (name is "script" or "iframe" or "frame" or "object" or "embed" or "form" or "input" or
                "button" or "video" or "audio" or "source" or "foreignobject" or "base")
            { element.Remove(); continue; }
            if (name == "link")
            {
                if (element.Attribute("rel")?.Value.Split(' ').Contains("stylesheet") == true &&
                    element.Attribute("href")?.Value is { } cssHref)
                {
                    try
                    {
                        var cssPath = ResolvePath(chapter.Path, cssHref);
                        if (_entries.TryGetValue(cssPath, out var cssEntry) && cssEntry.Length <= 1024 * 1024)
                        {
                            var stylesheetText = Encoding.UTF8.GetString(ReadBytes(cssPath, 1024 * 1024));
                            element.ReplaceWith(new XElement("style", SanitizeCss(stylesheetText, cssPath, ref embedded)));
                            continue;
                        }
                    }
                    catch (InvalidDataException) { }
                }
                element.Remove(); continue;
            }
            if (name == "meta" && element.Attribute("http-equiv") != null) { element.Remove(); continue; }
            if (name == "style") element.Value = SanitizeCss(element.Value, chapter.Path, ref embedded);
            foreach (var attribute in element.Attributes().ToArray())
            {
                var attr = attribute.Name.LocalName.ToLowerInvariant();
                if (attr.StartsWith("on", StringComparison.Ordinal) || attr is "srcset" or "formaction" or "base")
                { attribute.Remove(); continue; }
                if (attr == "style") { attribute.Value = SanitizeCss(attribute.Value, chapter.Path, ref embedded); continue; }
                if (attr is "src" or "poster" || (attr == "href" && name == "image"))
                {
                    attribute.Value = ToDataUri(chapter.Path, attribute.Value, ref embedded);
                    if (attribute.Value.Length == 0) attribute.Remove();
                }
                else if (attr == "href" && name == "a")
                {
                    var sanitized = SanitizeAnchorHref(chapter.Path, attribute.Value);
                    if (sanitized != null) attribute.Value = sanitized;
                    else attribute.Remove();
                }
                else if (attr == "href" && name != "a") attribute.Remove();
            }
        }
        var head = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "head");
        if (head == null && document.Root?.Name.LocalName == "html")
        {
            head = new XElement(document.Root.Name.Namespace + "head");
            document.Root.AddFirst(head);
        }
        var css = chapter.FixedLayout
            ? "html,body{margin:0;padding:0;} img,svg{max-width:none;}"
            : "html{background:#fff;color:#181621;}body{max-width:50rem;margin:auto;padding:1.2rem 1.4rem 4rem;font:1.1rem/1.65 Georgia,serif;overflow-wrap:break-word;}img,svg{max-width:100%;height:auto;}";
        head?.Add(new XElement("style", css));
        if (preferences != null)
        {
            head?.Add(new XElement("style", new XAttribute("id", "nebula-font-face"),
                ReadingTextStyle.BuildFontFaceCss(preferences, chapter.FixedLayout)));
            head?.Add(new XElement("style", new XAttribute("id", "nebula-reader-style"),
                ReadingTextStyle.BuildThemeAndTypeCss(preferences, chapter.FixedLayout)));
        }
        if (!chapter.FixedLayout || head?.Elements().Any(e => e.Name.LocalName == "meta" &&
            e.Attribute("name")?.Value.Equals("viewport", StringComparison.OrdinalIgnoreCase) == true) != true)
            head?.Add(new XElement("meta", new XAttribute("name", "viewport"),
                new XAttribute("content", chapter.FixedLayout ? "width=980" :
                    "width=device-width, initial-scale=1, maximum-scale=5")));
        head?.Add(new XElement("meta", new XAttribute("http-equiv", "Content-Security-Policy"),
            new XAttribute("content", "default-src 'none'; img-src data:; font-src data:; style-src 'unsafe-inline'; script-src 'none'; connect-src 'none'")));
        var html = document.ToString(SaveOptions.DisableFormatting);
        if (document.Root?.Name.LocalName == "svg")
        {
            var svgTextStyle = chapter.FixedLayout && preferences?.TextNightMode == true
                ? "<style>svg text{fill:#eae5f1 !important;}</style>" : "";
            return "<html><head><meta name='viewport' content='width=device-width,initial-scale=1'>" +
                "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'none'\">" +
                svgTextStyle + "</head><body style='margin:0'>" + html + "</body></html>";
        }
        return html;
    }

    /// <summary>Returns the same body text node order used by the WebView, without loading images or stylesheets.</summary>
    public string ReadChapterText(int chapterIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)chapterIndex >= Chapters.Count) throw new ArgumentOutOfRangeException(nameof(chapterIndex));
        var document = ReadXml(Chapters[chapterIndex].Path, MaxHtmlBytes);
        var root = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "body") ?? document.Root;
        if (root == null) return "";
        return string.Concat(root.DescendantNodes().OfType<XText>()
            .Where(node => !node.Ancestors().Any(e => e.Name.LocalName.ToLowerInvariant() is
                "script" or "style" or "noscript" or "iframe" or "frame" or "object" or "embed" or
                "form" or "input" or "button" or "video" or "audio" or "source" or "foreignobject" or "base"))
            .Select(node => node.Value));
    }

    private string SanitizeCss(string css, string basePath, ref int embedded)
    {
        css = Regex.Replace(css, "@import\\s+[^;]+;", "", RegexOptions.IgnoreCase);
        var size = embedded;
        var cleaned = Regex.Replace(css, "url\\(\\s*(['\"]?)(.*?)\\1\\s*\\)", match =>
        {
            var uri = ToDataUri(basePath, match.Groups[2].Value.Trim(), ref size);
            return uri.Length == 0 ? "url()" : $"url('{uri}')";
        }, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        embedded = size;
        return cleaned;
    }

    private string ToDataUri(string basePath, string reference, ref int embedded)
    {
        try
        {
            var path = ResolvePath(basePath, reference);
            if (!_entries.TryGetValue(path, out var entry) || entry.Length > 16 * 1024 * 1024 ||
                embedded + entry.Length > MaxEmbeddedBytes) return "";
            var mediaType = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif",
                ".webp" => "image/webp", ".svg" => "image/svg+xml", ".woff" => "font/woff",
                ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".otf" => "font/otf", _ => null
            };
            if (mediaType == null) return "";
            var bytes = ReadBytes(path, 16 * 1024 * 1024);
            embedded += bytes.Length;
            return $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (InvalidDataException) { return ""; }
    }

    public Task<Stream> GetPageStreamAsync(int pageIndex, CancellationToken ct = default) =>
        throw new NotSupportedException("Los capítulos EPUB se muestran como texto HTML, no como imágenes.");

    public Task<Stream> GetCoverThumbnailAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_coverPath == null || !_entries.ContainsKey(_coverPath)) return Task.FromResult<Stream>(new MemoryStream());
        return Task.FromResult<Stream>(new MemoryStream(ReadBytes(_coverPath, 16 * 1024 * 1024), writable: false));
    }

    private XDocument ReadXml(string path, int maxBytes = 2 * 1024 * 1024)
    {
        using var input = new MemoryStream(ReadBytes(path, maxBytes), writable: false);
        using var textReader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = textReader.ReadToEnd();
        // XHTML 1.1 declares named HTML entities in an external DTD. Resolve only known
        // character entities locally; never fetch the DTD or expand custom entities.
        if (text.Contains('&'))
            text = Regex.Replace(text, @"&[A-Za-z][A-Za-z0-9]+;", match =>
            {
                if (match.Value is "&amp;" or "&lt;" or "&gt;" or "&quot;" or "&apos;")
                    return match.Value;
                var decoded = WebUtility.HtmlDecode(match.Value);
                return decoded == match.Value ? match.Value :
                    string.Concat(decoded.EnumerateRunes().Select(rune => $"&#x{rune.Value:X};"));
            }, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        using var xml = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            // EPUB 2 NCX files commonly declare an external DTD. Ignore it without loading it.
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null,
            MaxCharactersInDocument = maxBytes * 2L
        });
        return XDocument.Load(xml, LoadOptions.None);
    }

    private byte[] ReadBytes(string path, int limit)
    {
        if (!_entries.TryGetValue(path, out var entry) || entry.Length > limit)
            throw new InvalidDataException($"Falta un recurso EPUB o supera el límite: {path}");
        using var input = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        input.CopyTo(output);
        if (output.Length > limit) throw new InvalidDataException("Un recurso EPUB supera el límite permitido.");
        return output.ToArray();
    }

    private static string NormalizeArchivePath(string path)
    {
        if (path.StartsWith('/') || path.Contains('\\') || path.Contains(':'))
            throw new InvalidDataException("El EPUB contiene una ruta no válida.");
        var parts = new List<string>();
        foreach (var segment in Uri.UnescapeDataString(path).Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            {
                if (parts.Count == 0) throw new InvalidDataException("El EPUB contiene una ruta fuera del paquete.");
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(segment);
        }
        return string.Join('/', parts);
    }

    private string? SanitizeAnchorHref(string currentChapterPath, string? rawHref)
    {
        if (string.IsNullOrWhiteSpace(rawHref)) return null;
        var href = rawHref.Trim();
        if (href.StartsWith('#')) return href;

        if (DocumentLinkHelper.TryNormalizeWebUrl(href, out var webUrl))
            return webUrl;

        // Bloquea esquemas peligrosos o absolutos no web (javascript:, file:, data:, etc.)
        if (Uri.TryCreate(href, UriKind.Absolute, out _) || href.StartsWith("//", StringComparison.Ordinal))
            return null;

        try
        {
            var parts = href.Split('#', 2);
            var targetPath = ResolvePath(currentChapterPath, parts[0]);
            var fragment = parts.Length == 2 && parts[1].Length > 0 ? Uri.UnescapeDataString(parts[1]) : null;
            for (var i = 0; i < Chapters.Count; i++)
            {
                if (string.Equals(Chapters[i].Path, targetPath, StringComparison.OrdinalIgnoreCase))
                    return DocumentLinkHelper.BuildEpubChapterHref(i, fragment);
            }
        }
        catch (InvalidDataException) { }
        return null;
    }

    private static string ResolvePath(string basePath, string href)
    {
        if (href.StartsWith('#')) return basePath;
        if (Uri.TryCreate(href, UriKind.Absolute, out _) || href.StartsWith("//") || href.StartsWith('/'))
            throw new InvalidDataException("El EPUB referencia un recurso externo.");
        var clean = href.Split(['#', '?'], 2)[0];
        return NormalizeArchivePath(basePath[..(basePath.LastIndexOf('/') + 1)] + clean);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _zip.Dispose();
        _stream.Dispose();
    }
}
