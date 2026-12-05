using System.Text.RegularExpressions;

namespace NebulaReader.Services;

public enum PdfLinkKind
{
    InternalPage,
    WebUrl
}

public sealed record PdfDocumentLink(
    PdfLinkKind Kind,
    double Left,
    double Bottom,
    double Right,
    double Top,
    int? TargetPageNumber = null,
    string? Url = null,
    string? Label = null)
{
    public double Area => Math.Max(0, Right - Left) * Math.Max(0, Top - Bottom);
}

public sealed record TextUrlMatch(int Start, int Length, string RawText, string NormalizedUrl);

/// <summary>
/// Utilidades compartidas para validar, detectar y resolver enlaces internos y web en PDF y EPUB.
/// </summary>
public static partial class DocumentLinkHelper
{
    private const string PdfPagePrefix = "nebula-pdf://page/";
    private const string EpubChapterPrefix = "nebula-epub://chapter/";
    private static readonly char[] TrailingUrlPunctuation = ['.', ',', ';', ':', ')', ']', '}', '!', '?', '»', '”', '’', '"', '\''];

    [GeneratedRegex(@"(?<url>(?:https?://[^\s<>""'{}|\\^`\[\]]+|www\.[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)+(?:/[^\s<>""'{}|\\^`\[\]]*)?))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainTextUrlRegex();

    public static bool TryNormalizeWebUrl(string? raw, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var candidate = raw.Trim();
        if (candidate.Length > 2048) return false;

        // Limpia puntuación final frecuente cuando una URL aparece dentro de una oración.
        candidate = TrimTrailingPunctuation(candidate);
        if (candidate.Length == 0) return false;

        if (candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            candidate = "https://" + candidate;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(uri.Host) || !uri.Host.Contains('.', StringComparison.Ordinal))
            return false;

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static IReadOnlyList<TextUrlMatch> FindPlainTextUrls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var matches = PlainTextUrlRegex().Matches(text);
        if (matches.Count == 0) return [];

        var results = new List<TextUrlMatch>(matches.Count);
        foreach (Match match in matches)
        {
            if (!match.Success) continue;
            var raw = TrimTrailingPunctuation(match.Value);
            if (raw.Length == 0) continue;
            if (!TryNormalizeWebUrl(raw, out var normalized)) continue;
            results.Add(new TextUrlMatch(match.Index, raw.Length, raw, normalized));
        }
        return results;
    }

    public static PdfDocumentLink? HitTest(IReadOnlyList<PdfDocumentLink>? links, double pdfX, double pdfY, double tolerancePt = 4.0)
    {
        if (links == null || links.Count == 0) return null;
        PdfDocumentLink? best = null;
        var pad = Math.Max(0, tolerancePt);
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (pdfX >= link.Left - pad && pdfX <= link.Right + pad &&
                pdfY >= link.Bottom - pad && pdfY <= link.Top + pad)
            {
                if (best == null || link.Area < best.Area)
                    best = link;
            }
        }
        return best;
    }

    public static bool Overlaps(PdfDocumentLink a, double left, double bottom, double right, double top)
    {
        var xOverlap = Math.Min(a.Right, right) - Math.Max(a.Left, left);
        var yOverlap = Math.Min(a.Top, top) - Math.Max(a.Bottom, bottom);
        return xOverlap > 0.5 && yOverlap > 0.5;
    }

    public static string BuildPdfPageHref(int pageNumber) => $"{PdfPagePrefix}{pageNumber}";

    public static bool TryParsePdfPageHref(string? url, out int pageNumber)
    {
        pageNumber = 0;
        if (string.IsNullOrWhiteSpace(url) ||
            !url.StartsWith(PdfPagePrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var tail = url[PdfPagePrefix.Length..].Trim('/');
        return int.TryParse(tail, out pageNumber) && pageNumber > 0;
    }

    public static string BuildEpubChapterHref(int chapterIndex, string? fragment = null)
    {
        var baseUrl = $"{EpubChapterPrefix}{chapterIndex}";
        if (string.IsNullOrWhiteSpace(fragment)) return baseUrl;
        return $"{baseUrl}?fragment={Uri.EscapeDataString(fragment)}";
    }

    public static bool TryParseEpubChapterHref(string? url, out int chapterIndex, out string? fragment)
    {
        chapterIndex = -1;
        fragment = null;
        if (string.IsNullOrWhiteSpace(url) ||
            !url.StartsWith(EpubChapterPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var tail = url[EpubChapterPrefix.Length..];
        var parts = tail.Split('?', 2);
        if (!int.TryParse(parts[0].Trim('/'), out chapterIndex) || chapterIndex < 0)
            return false;

        if (parts.Length == 2 && parts[1].StartsWith("fragment=", StringComparison.OrdinalIgnoreCase))
        {
            var rawFrag = parts[1]["fragment=".Length..];
            if (rawFrag.Length > 0)
                fragment = Uri.UnescapeDataString(rawFrag);
        }
        return true;
    }

    private static string TrimTrailingPunctuation(string value)
    {
        var end = value.Length;
        while (end > 0)
        {
            var c = value[end - 1];
            if (Array.IndexOf(TrailingUrlPunctuation, c) < 0) break;
            // Conserva ')' si forma parte de un paréntesis balanceado dentro de la URL (p. ej. Wikipedia).
            if (c == ')')
            {
                var openCount = 0;
                var closeCount = 0;
                for (var i = 0; i < end; i++)
                {
                    if (value[i] == '(') openCount++;
                    else if (value[i] == ')') closeCount++;
                }
                if (openCount >= closeCount) break;
            }
            end--;
        }
        return value[..end];
    }
}
