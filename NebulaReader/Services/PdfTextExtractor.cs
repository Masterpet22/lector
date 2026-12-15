using UglyToad.PdfPig;
using UglyToad.PdfPig.Actions;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Tokens;
using SkiaSharp;

namespace NebulaReader.Services;

public sealed record PdfTextFragment(string Text, int StartIndex, int Length,
    double Left, double Bottom, double Right, double Top);
public sealed record PdfTextLineElement(string Text, int StartIndex, int Length,
    double Left, double Bottom, double Right, double Top,
    IReadOnlyList<PdfTextFragment>? Words = null);
public sealed record PdfTextElement(string Text, double Left, double Bottom, double Right, double Top,
    IReadOnlyList<PdfTextLineElement>? Lines = null);
public sealed record PdfImageElement(byte[] Data, double Left, double Bottom, double Right, double Top,
    string MimeType = "image/png");
public sealed record PdfOutlineItem(string Title, int PageNumber, int Level)
{
    public string PageLabel => $"Pág. {PageNumber}";
    public int IndentPx => Math.Min(Math.Max(0, Level), 5) * 14;
    public string IndentedTitle => Level <= 0 ? Title : $"{new string(' ', Math.Min(Level, 5) * 3)}↳ {Title}";
}

public sealed record PdfTextPage(int Number, double Width, double Height,
    IReadOnlyList<PdfTextElement> Text, IReadOnlyList<PdfImageElement> Images,
    IReadOnlyList<PdfDocumentLink>? Links = null)
{
    public bool HasText => Text.Any(item => !string.IsNullOrWhiteSpace(item.Text));
}

/// <summary>Extracts one PDF page at a time. Coordinates use PDF points from the lower left.</summary>
public sealed class PdfTextExtractor : IDisposable
{
    private const int MaxImagesPerPage = 16;
    private const int MaxPageImageBytes = 8_000_000;
    private const int MaxSingleImageBytes = 3_000_000;
    private const long MaxDirectImageSamples = 8_000_000;
    private const long MaxSupportedImageSamples = 64_000_000;
    private const int MaxRawImageBytes = 32_000_000;
    private const int MaxDownscaledDimension = 2048;

    private readonly Stream _stream;
    private readonly PdfDocument _document;
    private readonly string? _temporaryPath;
    private bool _disposed;
    public int PageCount => _document.NumberOfPages;

    private PdfTextExtractor(Stream stream, string? temporaryPath)
    {
        _stream = stream;
        _temporaryPath = temporaryPath;
        try { _document = PdfDocument.Open(stream); }
        catch { stream.Dispose(); if (temporaryPath != null) File.Delete(temporaryPath); throw; }
    }

    public static PdfTextExtractor Open(Stream stream) => new(stream, null);

    public static async Task<PdfTextExtractor> OpenAsync(string pathOrUri, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);
#if ANDROID
        if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var source = Android.App.Application.Context.ContentResolver?.OpenInputStream(Android.Net.Uri.Parse(pathOrUri)!)
                ?? throw new FileNotFoundException("No se pudo abrir el PDF.", pathOrUri);
            var tempPath = Path.Combine(FileSystem.CacheDirectory, $"pdf_text_{Guid.NewGuid():N}.tmp");
            try
            {
                await using (source)
                await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, FileOptions.Asynchronous))
                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
                return new PdfTextExtractor(File.OpenRead(tempPath), tempPath);
            }
            catch { File.Delete(tempPath); throw; }
        }
#endif
        ct.ThrowIfCancellationRequested();
        var path = pathOrUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(pathOrUri).LocalPath : pathOrUri;
        return new PdfTextExtractor(File.OpenRead(path), null);
    }

    public IReadOnlyList<PdfOutlineItem> ExtractOutline()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var items = new List<PdfOutlineItem>();
        try
        {
            if (!_document.TryGetBookmarks(out var bookmarks) || bookmarks?.Roots == null)
            {
                return items;
            }

            void Visit(BookmarkNode node, int level)
            {
                if (level > 16) return;
                if (node is DocumentBookmarkNode docNode &&
                    !string.IsNullOrWhiteSpace(docNode.Title) &&
                    docNode.PageNumber >= 1 &&
                    docNode.PageNumber <= PageCount)
                {
                    items.Add(new PdfOutlineItem(docNode.Title.Trim(), docNode.PageNumber, level));
                }

                if (node.Children != null)
                {
                    foreach (var child in node.Children)
                    {
                        Visit(child, level + 1);
                    }
                }
            }

            foreach (var root in bookmarks.Roots)
            {
                Visit(root, 0);
            }
        }
        catch
        {
            // Un esquema PDF malformado no debe impedir abrir ni leer el documento.
        }
        return items;
    }

    public static async Task<IReadOnlyList<PdfOutlineItem>> ExtractOutlineAsync(string pathOrUri, CancellationToken ct = default)
    {
        try
        {
            using var extractor = await OpenAsync(pathOrUri, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return await Task.Run(extractor.ExtractOutline, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Array.Empty<PdfOutlineItem>();
        }
    }

    public PdfTextPage ExtractPage(int pageNumber, bool includeImages = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        var ordered = new UnsupervisedReadingOrderDetector(5,
            UnsupervisedReadingOrderDetector.SpatialReasoningRules.ColumnWise,
            useRenderingOrder: false).Get(blocks);
        var images = new List<PdfImageElement>();
        var imageBytes = 0;
        if (includeImages)
        {
            foreach (var image in page.GetImages())
            {
                if (images.Count >= MaxImagesPerPage || imageBytes >= MaxPageImageBytes) break;
                if (image.IsImageMask || image.WidthInSamples <= 0 || image.HeightInSamples <= 0 ||
                    (long)image.WidthInSamples * image.HeightInSamples > MaxSupportedImageSamples)
                    continue;
                try
                {
                    var maxBytes = Math.Min(MaxSingleImageBytes, MaxPageImageBytes - imageBytes);
                    if (!TryGetDisplayImage(image, maxBytes, out var data, out var mimeType) ||
                        data.Length > maxBytes) continue;
                    var bounds = image.BoundingBox;
                    var left = Math.Min(bounds.Left, bounds.Right);
                    var right = Math.Max(bounds.Left, bounds.Right);
                    var bottom = Math.Min(bounds.Bottom, bounds.Top);
                    var top = Math.Max(bounds.Bottom, bounds.Top);
                    if (images.Any(existing => Math.Abs(existing.Left - left) < 0.5 &&
                        Math.Abs(existing.Bottom - bottom) < 0.5 &&
                        Math.Abs(existing.Right - right) < 0.5 &&
                        Math.Abs(existing.Top - top) < 0.5 &&
                        existing.Data.AsSpan().SequenceEqual(data))) continue;
                    images.Add(new PdfImageElement(data, left, bottom, right, top, mimeType));
                    imageBytes += data.Length;
                }
                catch { /* The original page still shows images unsupported by this decoder. */ }
            }
        }
        var text = RejoinDropCaps(ordered.SelectMany(block =>
        {
            var lines = BuildNormalizedLines(block);
            if (lines.Length == 0)
            {
                var bounds = block.BoundingBox;
                return [new PdfTextElement(block.Text, bounds.Left, bounds.Bottom, bounds.Right, bounds.Top)];
            }
            if (images.Count == 0 || lines.Length < 2) return [MergeLines(lines, 0, lines.Length - 1)];
            var blockLeft = lines.Min(line => line.Left);
            var blockRight = lines.Max(line => line.Right);
            var parts = new List<PdfTextElement>();
            var start = 0;
            for (var i = 0; i < lines.Length - 1; i++)
            {
                var upper = lines[i];
                var lower = lines[i + 1];
                if (upper.Bottom - lower.Top <= 2) continue;
                if (!images.Any(image => image.Top <= upper.Bottom + 2 &&
                    image.Bottom >= lower.Top - 2 &&
                    Math.Min(blockRight, image.Right) > Math.Max(blockLeft, image.Left))) continue;
                parts.Add(MergeLines(lines, start, i));
                start = i + 1;
            }
            if (start == 0) return [MergeLines(lines, 0, lines.Length - 1)];
            parts.Add(MergeLines(lines, start, lines.Length - 1));
            return parts;
        }).ToArray());
        var links = ExtractLinksFromPage(page, pageNumber, words);
        return new PdfTextPage(pageNumber, page.Width, page.Height, text, images, links);
    }

    public IReadOnlyList<PdfDocumentLink> ExtractLinks(int pageNumber, PdfPageTextMap? textMap = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        return ExtractLinksFromPage(page, pageNumber, words: null, textMap: textMap);
    }

    /// <summary>
    /// Devuelve los rectángulos normalizados [0..1] (origen arriba-izquierda) de las imágenes incrustadas
    /// en la página PDF sin decodificar sus bytes. Omite máscaras tipográficas y elementos diminutos.
    /// </summary>
    public IReadOnlyList<SKRect> ExtractNormalizedImageBounds(int pageNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        if (page.Width <= 0 || page.Height <= 0) return Array.Empty<SKRect>();

        var regions = new List<SKRect>();
        try
        {
            foreach (var image in page.GetImages())
            {
                if (regions.Count >= MaxImagesPerPage) break;
                if (image.IsImageMask || image.WidthInSamples < 8 || image.HeightInSamples < 8)
                {
                    continue;
                }

                var bounds = image.BoundingBox;
                var left = Math.Clamp((float)(Math.Min(bounds.Left, bounds.Right) / page.Width), 0f, 1f);
                var right = Math.Clamp((float)(Math.Max(bounds.Left, bounds.Right) / page.Width), 0f, 1f);
                var top = Math.Clamp((float)((page.Height - Math.Max(bounds.Bottom, bounds.Top)) / page.Height), 0f, 1f);
                var bottom = Math.Clamp((float)((page.Height - Math.Min(bounds.Bottom, bounds.Top)) / page.Height), 0f, 1f);

                if (right - left < 0.015f || bottom - top < 0.015f)
                {
                    continue;
                }

                var rect = new SKRect(left, top, right, bottom);
                var duplicate = false;
                for (var i = 0; i < regions.Count; i++)
                {
                    var existing = regions[i];
                    if (Math.Abs(existing.Left - rect.Left) < 0.005f &&
                        Math.Abs(existing.Top - rect.Top) < 0.005f &&
                        Math.Abs(existing.Right - rect.Right) < 0.005f &&
                        Math.Abs(existing.Bottom - rect.Bottom) < 0.005f)
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    regions.Add(rect);
                }
            }
        }
        catch
        {
            // Una página con XObjects malformados sigue renderizándose normalmente.
        }

        return regions;
    }

    private IReadOnlyList<PdfDocumentLink> ExtractLinksFromPage(
        UglyToad.PdfPig.Content.Page page,
        int pageNumber,
        Word[]? words,
        PdfPageTextMap? textMap = null)
    {
        var links = new List<PdfDocumentLink>();

        try
        {
            foreach (var annotation in page.GetAnnotations())
            {
                if (annotation.Type != AnnotationType.Link) continue;
                var rect = annotation.Rectangle;
                var left = Math.Min(rect.Left, rect.Right);
                var right = Math.Max(rect.Left, rect.Right);
                var bottom = Math.Min(rect.Bottom, rect.Top);
                var top = Math.Max(rect.Bottom, rect.Top);
                if (right - left < 1 || top - bottom < 1) continue;

                var extracted = TryConvertAnnotationLink(annotation, pageNumber, left, bottom, right, top);
                if (extracted != null) links.Add(extracted);
            }
        }
        catch
        {
            // Un PDF con anotaciones malformadas sigue siendo legible sin bloquear texto ni renderizado.
        }

        // Respaldo: detecta URLs impresas en el texto cuando el PDF no define anotaciones /Link sobre ellas.
        if (textMap != null)
        {
            foreach (var word in textMap.Words)
            {
                TryAddPlainTextUrlLink(links, word.Text, word.Left, word.Bottom, word.Right, word.Top);
            }
        }
        else if (words != null)
        {
            foreach (var word in words)
            {
                var box = word.BoundingBox;
                TryAddPlainTextUrlLink(links, word.Text, box.Left, box.Bottom, box.Right, box.Top);
            }
        }

        return links;
    }

    private PdfDocumentLink? TryConvertAnnotationLink(
        Annotation annotation,
        int currentPageNumber,
        double left,
        double bottom,
        double right,
        double top)
    {
        switch (annotation.Action)
        {
            case UriAction uriAction when DocumentLinkHelper.TryNormalizeWebUrl(uriAction.Uri, out var url):
                return new PdfDocumentLink(PdfLinkKind.WebUrl, left, bottom, right, top, Url: url);

            case GoToAction goTo when goTo.Destination is { PageNumber: >= 1 } dest && dest.PageNumber <= PageCount:
                return new PdfDocumentLink(PdfLinkKind.InternalPage, left, bottom, right, top,
                    TargetPageNumber: dest.PageNumber);

            case NamedAction namedAction:
                var target = ResolveNamedPageAction(namedAction.Name, currentPageNumber);
                if (target.HasValue)
                    return new PdfDocumentLink(PdfLinkKind.InternalPage, left, bottom, right, top,
                        TargetPageNumber: target.Value);
                break;
        }

        // Respaldo de diccionario crudo para PDFs con /A /URI no resuelto por ActionProvider.
        if (annotation.AnnotationDictionary != null &&
            annotation.AnnotationDictionary.TryGet(NameToken.A, out DictionaryToken actionDict) &&
            actionDict != null &&
            actionDict.TryGet(NameToken.Uri, out var uriToken))
        {
            var rawUri = uriToken switch
            {
                StringToken str => str.Data,
                HexToken hex => hex.Data,
                _ => null
            };
            if (DocumentLinkHelper.TryNormalizeWebUrl(rawUri, out var fallbackUrl))
                return new PdfDocumentLink(PdfLinkKind.WebUrl, left, bottom, right, top, Url: fallbackUrl);
        }

        return null;
    }

    private int? ResolveNamedPageAction(string? name, int currentPageNumber)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return name switch
        {
            "NextPage" => Math.Clamp(currentPageNumber + 1, 1, PageCount),
            "PrevPage" => Math.Clamp(currentPageNumber - 1, 1, PageCount),
            "FirstPage" => 1,
            "LastPage" => PageCount,
            _ => null
        };
    }

    private static void TryAddPlainTextUrlLink(
        List<PdfDocumentLink> links,
        string? text,
        double left,
        double bottom,
        double right,
        double top)
    {
        if (string.IsNullOrWhiteSpace(text) || right - left < 1 || top - bottom < 1) return;
        var matches = DocumentLinkHelper.FindPlainTextUrls(text);
        if (matches.Count == 0) return;

        var url = matches[0].NormalizedUrl;
        if (links.Any(existing => DocumentLinkHelper.Overlaps(existing, left, bottom, right, top)))
            return;

        links.Add(new PdfDocumentLink(PdfLinkKind.WebUrl, left, bottom, right, top, Url: url, Label: matches[0].RawText));
    }

    public PdfPageTextMap ExtractTextMap(int pageNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageNumber < 1 || pageNumber > PageCount) throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var page = _document.GetPage(pageNumber);
        var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        var ordered = new UnsupervisedReadingOrderDetector(5,
            UnsupervisedReadingOrderDetector.SpatialReasoningRules.ColumnWise,
            useRenderingOrder: false).Get(blocks);
        var mapped = ordered.SelectMany(block => block.TextLines)
            .SelectMany(line => line.Words)
            .Select(word => (word.Text, word.BoundingBox.Left, word.BoundingBox.Bottom,
                word.BoundingBox.Right, word.BoundingBox.Top)).ToArray();
        return new PdfPageTextMap(page.Width, page.Height, mapped);
    }

    private sealed class VisualLineRow
    {
        public List<TextLine> Lines { get; } = [];
        public double Bottom { get; set; }
        public double Top { get; set; }
        public double Left { get; set; }
        public double Baseline { get; set; }

        public bool CanContain(TextLine candidate)
        {
            var box = candidate.BoundingBox;
            var candidateHeight = Math.Max(box.Top - box.Bottom, 0.5);
            var rowHeight = Math.Max(Top - Bottom, 0.5);
            var verticalOverlap = Math.Min(Top, box.Top) - Math.Max(Bottom, box.Bottom);
            var sameBand = verticalOverlap >= Math.Min(candidateHeight, rowHeight) * 0.5 ||
                (verticalOverlap >= -1 && Math.Abs(box.Bottom - Baseline) <= Math.Max(3.0, Math.Min(candidateHeight, rowHeight) * 0.4));
            if (!sameBand) return false;
            return !Lines.Any(existing =>
                Math.Min(existing.BoundingBox.Right, box.Right) -
                Math.Max(existing.BoundingBox.Left, box.Left) > 2);
        }

        public void Add(TextLine line)
        {
            var box = line.BoundingBox;
            if (Lines.Count == 0)
            {
                Bottom = box.Bottom;
                Top = box.Top;
                Left = box.Left;
                Baseline = box.Bottom;
            }
            else
            {
                Bottom = Math.Min(Bottom, box.Bottom);
                Top = Math.Max(Top, box.Top);
                Left = Math.Min(Left, box.Left);
            }
            Lines.Add(line);
        }
    }

    private static PdfTextLineElement[] BuildNormalizedLines(TextBlock block)
    {
        if (block.TextLines.Count == 0) return [];
        var rows = new List<VisualLineRow>();
        foreach (var line in block.TextLines
            .OrderByDescending(line => line.BoundingBox.Top)
            .ThenBy(line => line.BoundingBox.Left))
        {
            var row = rows.FirstOrDefault(existing => existing.CanContain(line));
            if (row == null)
            {
                row = new VisualLineRow();
                rows.Add(row);
            }
            row.Add(line);
        }
        var result = new List<PdfTextLineElement>(rows.Count);
        foreach (var row in rows.OrderByDescending(r => r.Top).ThenBy(r => r.Left))
        {
            var orderedLines = row.Lines.OrderBy(l => l.BoundingBox.Left).ToArray();
            var rawWords = orderedLines.SelectMany(l => l.Words)
                .OrderBy(w => w.BoundingBox.Left).ToArray();
            if (rawWords.Length == 0)
            {
                var text = string.Join(' ', orderedLines.Select(l => l.Text));
                result.Add(new PdfTextLineElement(text, 0, text.Length,
                    orderedLines.Min(l => l.BoundingBox.Left),
                    orderedLines.Min(l => l.BoundingBox.Bottom),
                    orderedLines.Max(l => l.BoundingBox.Right),
                    orderedLines.Max(l => l.BoundingBox.Top)));
                continue;
            }
            var sb = new System.Text.StringBuilder();
            var fragments = new List<PdfTextFragment>(rawWords.Length);
            foreach (var word in rawWords)
            {
                if (sb.Length > 0) sb.Append(' ');
                var wordStart = sb.Length;
                sb.Append(word.Text);
                var wb = word.BoundingBox;
                fragments.Add(new PdfTextFragment(word.Text, wordStart, word.Text.Length,
                    wb.Left, wb.Bottom, wb.Right, wb.Top));
            }
            var lineText = sb.ToString();
            result.Add(new PdfTextLineElement(lineText, 0, lineText.Length,
                fragments.Min(w => w.Left),
                fragments.Min(w => w.Bottom),
                fragments.Max(w => w.Right),
                fragments.Max(w => w.Top),
                fragments));
        }
        return result.ToArray();
    }

    private static PdfTextElement MergeLines(IReadOnlyList<PdfTextLineElement> lines, int start, int end)
    {
        var count = end - start + 1;
        var textBuilder = new System.Text.StringBuilder();
        var mergedLines = new List<PdfTextLineElement>(count);
        var minLeft = double.MaxValue;
        var minBottom = double.MaxValue;
        var maxRight = double.MinValue;
        var maxTop = double.MinValue;
        for (var i = start; i <= end; i++)
        {
            var line = lines[i];
            if (textBuilder.Length > 0) textBuilder.Append('\n');
            var lineOffset = textBuilder.Length;
            textBuilder.Append(line.Text);
            var shiftedWords = line.Words == null ? null :
                line.Words.Select(w => w with { StartIndex = w.StartIndex + lineOffset }).ToArray();
            mergedLines.Add(line with { StartIndex = lineOffset, Length = line.Text.Length, Words = shiftedWords });
            minLeft = Math.Min(minLeft, line.Left);
            minBottom = Math.Min(minBottom, line.Bottom);
            maxRight = Math.Max(maxRight, line.Right);
            maxTop = Math.Max(maxTop, line.Top);
        }
        return new PdfTextElement(textBuilder.ToString(), minLeft, minBottom, maxRight, maxTop, mergedLines);
    }

    private static bool TryGetDisplayImage(IPdfImage image, int maxBytes, out byte[] data, out string mimeType)
    {
        data = [];
        mimeType = "image/png";
        if (maxBytes <= 0) return false;
        if (image.TryGetPng(out var png))
        {
            if (png.Length > MaxRawImageBytes) return false;
            data = png;
        }
        else
        {
            // PdfPig deliberately does not transcode JPEG. Its DCT bytes can be shown by WebView.
            var raw = image.RawBytes;
            if (raw.Length > MaxRawImageBytes) return false;
            var end = raw.Length;
            while (end > 2 && (raw[end - 1] == 0x00 || raw[end - 1] == 0x0A ||
                raw[end - 1] == 0x0D || raw[end - 1] == 0x20))
                end--;
            if (end < 4 || raw[0] != 0xFF || raw[1] != 0xD8 ||
                raw[end - 2] != 0xFF || raw[end - 1] != 0xD9) return false;
            data = raw[..end].ToArray();
            mimeType = "image/jpeg";
        }

        var samples = (long)image.WidthInSamples * image.HeightInSamples;
        var needsDownscale = samples > MaxDirectImageSamples || data.Length > maxBytes;
        var mask = image.MaskImage;
        if (!needsDownscale && mask == null)
            return data.Length <= maxBytes;

        var maxDimension = needsDownscale
            ? MaxDownscaledDimension
            : Math.Max(image.WidthInSamples, image.HeightInSamples);
        using var picture = DecodeBoundedBitmap(data, maxDimension);
        if (picture == null) return false;

        SKBitmap? composited = null;
        try
        {
            var working = picture;
            var preserveAlpha = false;
            if (mask != null)
            {
                // A PDF soft mask is stored separately from the picture. Preserve its alpha in the
                // reflowed copy; the original page remains available if a mask cannot be decoded.
                byte[] maskData;
                if (mask.TryGetPng(out var maskPng)) maskData = maskPng;
                else
                {
                    var rawMask = mask.RawBytes;
                    if (rawMask.Length > MaxRawImageBytes) return false;
                    maskData = rawMask.ToArray();
                }
                using var decodedAlpha = DecodeBoundedBitmap(maskData, Math.Max(picture.Width, picture.Height));
                if (decodedAlpha == null) return false;
                SKBitmap? resizedAlpha = null;
                try
                {
                    var alpha = decodedAlpha;
                    if (alpha.Width != picture.Width || alpha.Height != picture.Height)
                    {
                        resizedAlpha = alpha.Resize(new SKImageInfo(picture.Width, picture.Height,
                            SKColorType.Rgba8888, SKAlphaType.Unpremul), SKSamplingOptions.Default);
                        if (resizedAlpha == null) return false;
                        alpha = resizedAlpha;
                    }
                    // Decoded JPEG bitmaps have SKAlphaType.Opaque, which drops alpha when re-encoded.
                    composited = new SKBitmap(picture.Width, picture.Height,
                        SKColorType.Rgba8888, SKAlphaType.Unpremul);
                    for (var y = 0; y < picture.Height; y++)
                    for (var x = 0; x < picture.Width; x++)
                    {
                        var color = picture.GetPixel(x, y);
                        var maskValue = alpha.GetPixel(x, y).Red;
                        composited.SetPixel(x, y, color.WithAlpha((byte)(color.Alpha * maskValue / 255)));
                    }
                    working = composited;
                    preserveAlpha = true;
                }
                finally { resizedAlpha?.Dispose(); }
            }
            else if (mimeType == "image/png")
            {
                preserveAlpha = HasTransparentPixels(working);
            }

            return TryEncodeBounded(working, preserveAlpha, maxBytes, out data, out mimeType);
        }
        finally { composited?.Dispose(); }
    }

    private static SKBitmap? DecodeBoundedBitmap(byte[] bytes, int maxDimension)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return null;
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) return null;
        var longest = Math.Max(info.Width, info.Height);
        var targetWidth = info.Width;
        var targetHeight = info.Height;
        if (longest > maxDimension)
        {
            var scale = (double)maxDimension / longest;
            targetWidth = Math.Max(1, (int)Math.Round(info.Width * scale));
            targetHeight = Math.Max(1, (int)Math.Round(info.Height * scale));
        }

        // Native scaled decode avoids allocating the full uncompressed bitmap for large JPEGs.
        var desiredScale = longest > maxDimension ? (float)maxDimension / longest : 1f;
        var scaledSize = codec.GetScaledDimensions(desiredScale);
        if (scaledSize.Width < targetWidth || scaledSize.Height < targetHeight)
            scaledSize = new SKSizeI(info.Width, info.Height);

        var decodeInfo = new SKImageInfo(scaledSize.Width, scaledSize.Height,
            SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var decoded = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            decoded.Dispose();
            return null;
        }
        if (decoded.Width == targetWidth && decoded.Height == targetHeight)
            return decoded;

        using (decoded)
        {
            return decoded.Resize(new SKImageInfo(targetWidth, targetHeight,
                SKColorType.Rgba8888, SKAlphaType.Unpremul), SKSamplingOptions.Default);
        }
    }

    private static bool HasTransparentPixels(SKBitmap bitmap)
    {
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            if (bitmap.GetPixel(x, y).Alpha < 255) return true;
        return false;
    }

    private static bool TryEncodeBounded(SKBitmap source, bool preserveAlpha, int maxBytes,
        out byte[] data, out string mimeType)
    {
        data = [];
        mimeType = preserveAlpha ? "image/png" : "image/jpeg";
        int[] dimensions = [Math.Max(source.Width, source.Height), 1600, 1200, 900];
        foreach (var limit in dimensions.Distinct().OrderByDescending(v => v))
        {
            SKBitmap? resized = null;
            try
            {
                var candidate = source;
                var longest = Math.Max(source.Width, source.Height);
                if (longest > limit)
                {
                    var scale = (double)limit / longest;
                    var w = Math.Max(1, (int)Math.Round(source.Width * scale));
                    var h = Math.Max(1, (int)Math.Round(source.Height * scale));
                    resized = source.Resize(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul),
                        SKSamplingOptions.Default);
                    if (resized == null) continue;
                    candidate = resized;
                }
                if (preserveAlpha)
                {
                    using var encoded = candidate.Encode(SKEncodedImageFormat.Png, 100);
                    if (encoded != null && encoded.Size <= maxBytes)
                    {
                        data = encoded.ToArray();
                        mimeType = "image/png";
                        return true;
                    }
                }
                else
                {
                    foreach (var quality in new[] { 88, 78, 68 })
                    {
                        using var encoded = candidate.Encode(SKEncodedImageFormat.Jpeg, quality);
                        if (encoded != null && encoded.Size <= maxBytes)
                        {
                            data = encoded.ToArray();
                            mimeType = "image/jpeg";
                            return true;
                        }
                    }
                }
            }
            finally { resized?.Dispose(); }
        }
        return false;
    }

    internal static PdfTextElement[] RejoinDropCaps(IReadOnlyList<PdfTextElement> blocks)
    {
        var result = blocks.ToArray();
        var removed = new bool[result.Length];
        for (var index = 0; index < result.Length; index++)
        {
            var initial = result[index];
            var letter = initial.Text.Trim();
            if (letter.Length != 1 || !char.IsUpper(letter[0])) continue;
            var height = initial.Top - initial.Bottom;
            if (height <= 0) continue;

            var target = -1;
            var closest = double.MaxValue;
            for (var candidate = 0; candidate < result.Length; candidate++)
            {
                if (candidate == index || removed[candidate]) continue;
                var body = result[candidate];
                var bodyText = body.Text.TrimStart();
                if (bodyText.Length == 0 || !char.IsLower(bodyText[0]) ||
                    Math.Abs(body.Left - initial.Left) > Math.Max(8, height * 0.5) ||
                    body.Right <= initial.Right || body.Bottom >= initial.Bottom ||
                    initial.Top < body.Top || initial.Top - body.Top > height * 0.6 ||
                    body.Top - initial.Bottom > height * 1.2)
                    continue;
                var distance = Math.Abs(body.Top - initial.Top) + Math.Abs(body.Left - initial.Left);
                if (distance >= closest) continue;
                closest = distance;
                target = candidate;
            }
            if (target < 0) continue;
            var paragraph = result[target];
            var trimmed = paragraph.Text.TrimStart();
            var trimmedCount = paragraph.Text.Length - trimmed.Length;
            var delta = letter.Length - trimmedCount;
            IReadOnlyList<PdfTextLineElement>? updatedLines = null;
            if (paragraph.Lines is { Count: > 0 } existingLines)
            {
                var lines = new List<PdfTextLineElement>(existingLines.Count);
                for (var li = 0; li < existingLines.Count; li++)
                {
                    var line = existingLines[li];
                    if (li == 0)
                    {
                        var firstText = letter + line.Text.TrimStart();
                        var lineTrim = line.Text.Length - line.Text.TrimStart().Length;
                        var lineDelta = letter.Length - lineTrim;
                        IReadOnlyList<PdfTextFragment>? words = null;
                        if (line.Words is { Count: > 0 } existingWords)
                        {
                            var updatedWords = new List<PdfTextFragment>(existingWords.Count);
                            for (var wi = 0; wi < existingWords.Count; wi++)
                            {
                                var w = existingWords[wi];
                                if (wi == 0)
                                    updatedWords.Add(w with
                                    {
                                        Text = letter + w.Text,
                                        StartIndex = 0,
                                        Length = letter.Length + w.Length,
                                        Left = Math.Min(initial.Left, w.Left),
                                        Top = Math.Max(initial.Top, w.Top)
                                    });
                                else
                                    updatedWords.Add(w with { StartIndex = Math.Max(0, w.StartIndex + lineDelta) });
                            }
                            words = updatedWords;
                        }
                        lines.Add(line with
                        {
                            Text = firstText,
                            StartIndex = 0,
                            Length = firstText.Length,
                            Left = Math.Min(initial.Left, line.Left),
                            Top = Math.Max(initial.Top, line.Top),
                            Words = words
                        });
                    }
                    else
                    {
                        var shiftedWords = line.Words == null ? null :
                            line.Words.Select(w => w with { StartIndex = Math.Max(0, w.StartIndex + delta) }).ToArray();
                        lines.Add(line with
                        {
                            StartIndex = Math.Max(0, line.StartIndex + delta),
                            Words = shiftedWords
                        });
                    }
                }
                updatedLines = lines;
            }
            result[target] = paragraph with
            {
                Text = letter + trimmed,
                Left = Math.Min(initial.Left, paragraph.Left),
                Top = Math.Max(initial.Top, paragraph.Top),
                Lines = updatedLines
            };
            removed[index] = true;
        }
        return result.Where((_, index) => !removed[index]).ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _document.Dispose();
        _stream.Dispose();
        if (_temporaryPath != null) File.Delete(_temporaryPath);
    }
}
