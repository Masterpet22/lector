using System.Text.RegularExpressions;

namespace NebulaReader.Services;

/// <summary>
/// Formatea marcadores EPUB con porcentaje aproximado y extracto del párrafo (sin desplazamientos crudos)
/// y filtra la tabla de contenidos completa sin truncamientos silenciosos.
/// </summary>
public static class EpubBookmarkFormatter
{
    public const int MaxExcerptLength = 52;

    public static string FormatLabel(string? chapterTitle, double scrollFraction, int textOffset, string? chapterText)
    {
        var title = string.IsNullOrWhiteSpace(chapterTitle) ? "Capítulo" : chapterTitle.Trim();
        var percent = (int)Math.Round(Math.Clamp(scrollFraction, 0, 1) * 100);
        var excerpt = ExtractExcerpt(chapterText, textOffset, MaxExcerptLength);

        return string.IsNullOrEmpty(excerpt)
            ? $"{title} · {percent}%"
            : $"{title} · {percent}% · «{excerpt}»";
    }

    public static string ExtractExcerpt(string? chapterText, int textOffset, int maxLength = MaxExcerptLength)
    {
        if (string.IsNullOrWhiteSpace(chapterText) || maxLength < 10) return string.Empty;

        var start = Math.Clamp(textOffset, 0, Math.Max(0, chapterText.Length - 1));
        // Avanzar hasta el primer carácter visible cercano al desplazamiento.
        while (start < chapterText.Length && char.IsWhiteSpace(chapterText[start]))
            start++;
        if (start >= chapterText.Length)
            start = 0;

        var sliceLen = Math.Min(chapterText.Length - start, maxLength * 3);
        var raw = chapterText.Substring(start, sliceLen);
        var collapsed = Regex.Replace(raw, "\\s+", " ").Trim();
        if (collapsed.Length == 0) return string.Empty;

        if (collapsed.Length <= maxLength) return collapsed;
        var cut = collapsed.LastIndexOf(' ', maxLength - 1);
        if (cut < maxLength / 2) cut = maxLength - 1;
        return collapsed[..cut].TrimEnd(',', ';', ':', '.', ' ') + "…";
    }

    public static IReadOnlyList<(int Index, EpubNavigationItem Item)> FilterToc(
        IReadOnlyList<EpubNavigationItem> navigation,
        string? query)
    {
        if (navigation.Count == 0) return Array.Empty<(int, EpubNavigationItem)>();
        var trimmed = query?.Trim() ?? string.Empty;
        var result = new List<(int Index, EpubNavigationItem Item)>(navigation.Count);
        for (var i = 0; i < navigation.Count; i++)
        {
            var item = navigation[i];
            if (trimmed.Length == 0
                || item.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || (i + 1).ToString().Contains(trimmed, StringComparison.Ordinal))
            {
                result.Add((i, item));
            }
        }
        return result;
    }
}
