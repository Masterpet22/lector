using System.Text;
using NebulaReader.Models;

namespace NebulaReader.Services;

public static class FragmentCommentAnchor
{
    /// <summary>Only re-anchor when the saved quote can be identified without ambiguity.</summary>
    public static int? Locate(string text, FragmentComment note) =>
        Locate(text, note.TextOffset, note.AnchorText, note.Prefix, note.Suffix);

    public static int? Locate(string text, TextHighlight highlight) =>
        Locate(text, highlight.TextOffset, highlight.AnchorText, highlight.Prefix, highlight.Suffix);

    public static int? Locate(string text, int textOffset, string anchorText, string prefix, string suffix)
    {
        if (string.IsNullOrEmpty(anchorText) || string.IsNullOrEmpty(text)) return null;
        if (textOffset >= 0 && textOffset <= text.Length - anchorText.Length &&
            string.CompareOrdinal(text, textOffset, anchorText, 0, anchorText.Length) == 0)
            return textOffset;

        var candidates = new List<(int Offset, int Score)>();
        var from = 0;
        while (from <= text.Length - anchorText.Length)
        {
            var offset = text.IndexOf(anchorText, from, StringComparison.Ordinal);
            if (offset < 0) break;
            var prefixScore = CommonSuffix(text, offset, prefix ?? string.Empty);
            var suffixScore = CommonPrefix(text, offset + anchorText.Length, suffix ?? string.Empty);
            candidates.Add((offset, prefixScore + suffixScore));
            from = offset + Math.Max(1, anchorText.Length);
            if (candidates.Count > 100) return null;
        }
        if (candidates.Count == 1) return candidates[0].Offset;
        if (candidates.Count == 0) return null;
        var ordered = candidates.OrderByDescending(item => item.Score).ToArray();
        return ordered[0].Score > ordered[1].Score && ordered[0].Score > 0 ? ordered[0].Offset : null;
    }

    /// <summary>
    /// Locates a saved anchor returning exact (Offset, Length) in <paramref name="text"/>.
    /// Falls back to whitespace-normalized matching when text spacing differs between original PDF and adaptive HTML.
    /// </summary>
    public static (int Offset, int Length)? LocateRange(string text, TextHighlight highlight) =>
        LocateRange(text, highlight.TextOffset, highlight.AnchorText, highlight.Prefix, highlight.Suffix);

    public static (int Offset, int Length)? LocateRange(
        string text, int textOffset, string anchorText, string prefix, string suffix)
    {
        if (string.IsNullOrEmpty(anchorText) || string.IsNullOrEmpty(text)) return null;
        var exact = Locate(text, textOffset, anchorText, prefix, suffix);
        if (exact.HasValue) return (exact.Value, anchorText.Length);

        var (normText, map) = NormalizeWhitespaceWithMap(text);
        var normQuote = NormalizeWhitespace(anchorText);
        if (string.IsNullOrEmpty(normQuote) || normQuote.Length > normText.Length) return null;

        var normPrefix = NormalizeWhitespace(prefix ?? string.Empty);
        var normSuffix = NormalizeWhitespace(suffix ?? string.Empty);
        var candidates = new List<(int NormOffset, int Score)>();
        var from = 0;
        while (from <= normText.Length - normQuote.Length)
        {
            var offset = normText.IndexOf(normQuote, from, StringComparison.Ordinal);
            if (offset < 0) break;
            var pScore = CommonSuffix(normText, offset, normPrefix);
            var sScore = CommonPrefix(normText, offset + normQuote.Length, normSuffix);
            candidates.Add((offset, pScore + sScore));
            from = offset + Math.Max(1, normQuote.Length);
            if (candidates.Count > 100) return null;
        }

        int chosenNorm;
        if (candidates.Count == 1)
        {
            chosenNorm = candidates[0].NormOffset;
        }
        else if (candidates.Count > 1)
        {
            var ordered = candidates.OrderByDescending(item => item.Score).ToArray();
            if (ordered[0].Score <= ordered[1].Score || ordered[0].Score == 0) return null;
            chosenNorm = ordered[0].NormOffset;
        }
        else
        {
            return null;
        }

        var origStart = map[chosenNorm];
        var origEndInclusive = map[chosenNorm + normQuote.Length - 1];
        return (origStart, origEndInclusive - origStart + 1);
    }

    private static string NormalizeWhitespace(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        var inSpace = false;
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !inSpace)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                inSpace = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    private static (string Normalized, List<int> OriginalIndices) NormalizeWhitespaceWithMap(string value)
    {
        var sb = new StringBuilder(value.Length);
        var map = new List<int>(value.Length);
        var inSpace = false;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !inSpace)
                {
                    sb.Append(' ');
                    map.Add(i);
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                map.Add(i);
                inSpace = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
            map.RemoveAt(map.Count - 1);
        }
        return (sb.ToString(), map);
    }

    private static int CommonPrefix(string text, int offset, string context)
    {
        var length = Math.Min(text.Length - offset, context.Length);
        var i = 0;
        while (i < length && text[offset + i] == context[i]) i++;
        return i;
    }

    private static int CommonSuffix(string text, int offset, string context)
    {
        var length = Math.Min(offset, context.Length);
        var i = 0;
        while (i < length && text[offset - i - 1] == context[^(i + 1)]) i++;
        return i;
    }
}
