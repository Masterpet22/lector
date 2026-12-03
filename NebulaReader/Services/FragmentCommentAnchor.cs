using NebulaReader.Models;

namespace NebulaReader.Services;

public static class FragmentCommentAnchor
{
    /// <summary>Only re-anchor when the saved quote can be identified without ambiguity.</summary>
    public static int? Locate(string text, FragmentComment note)
    {
        if (string.IsNullOrEmpty(note.AnchorText)) return null;
        var quote = note.AnchorText;
        if (note.TextOffset >= 0 && note.TextOffset <= text.Length - quote.Length &&
            string.CompareOrdinal(text, note.TextOffset, quote, 0, quote.Length) == 0)
            return note.TextOffset;

        var candidates = new List<(int Offset, int Score)>();
        var from = 0;
        while (from <= text.Length - quote.Length)
        {
            var offset = text.IndexOf(quote, from, StringComparison.Ordinal);
            if (offset < 0) break;
            var prefixScore = CommonSuffix(text, offset, note.Prefix);
            var suffixScore = CommonPrefix(text, offset + quote.Length, note.Suffix);
            candidates.Add((offset, prefixScore + suffixScore));
            from = offset + Math.Max(1, quote.Length);
            if (candidates.Count > 100) return null;
        }
        if (candidates.Count == 1) return candidates[0].Offset;
        if (candidates.Count == 0) return null;
        var ordered = candidates.OrderByDescending(item => item.Score).ToArray();
        return ordered[0].Score > ordered[1].Score && ordered[0].Score > 0 ? ordered[0].Offset : null;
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
