using System.Globalization;

namespace NebulaReader.Services;

public sealed record DocumentSearchHit(int UnitIndex, int TextOffset, int Length, string Context);
public sealed record DocumentSearchProgress(int UnitIndex, int UnitCount,
    IReadOnlyList<DocumentSearchHit> Hits, bool LimitReached = false);

/// <summary>Searches one chapter or PDF page at a time without retaining an index of the document.</summary>
public static class DocumentTextSearch
{
    public const int MaxResults = 200;
    private const CompareOptions SearchOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static Task SearchAsync(int unitCount, Func<int, CancellationToken, string> readUnit,
        string query, IProgress<DocumentSearchProgress> progress, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var term = query.Trim();
            if (term.Length == 0) return;
            var total = 0;
            for (var unit = 0; unit < unitCount; unit++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = readUnit(unit, cancellationToken);
                var matches = FindMatches(text, term, unit, MaxResults - total, cancellationToken);
                total += matches.Count;
                var reached = total >= MaxResults;
                progress.Report(new DocumentSearchProgress(unit, unitCount, matches, reached));
                if (reached) break;
            }
        }, cancellationToken);

    public static Task SearchAsync(int unitCount, Func<int, CancellationToken, Task<string>> readUnit,
        string query, IProgress<DocumentSearchProgress> progress, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var term = query.Trim();
            if (term.Length == 0) return;
            var total = 0;
            for (var unit = 0; unit < unitCount; unit++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var content = await readUnit(unit, cancellationToken).ConfigureAwait(false);
                var matches = FindMatches(content, term, unit, MaxResults - total, cancellationToken);
                total += matches.Count;
                var reached = total >= MaxResults;
                progress.Report(new DocumentSearchProgress(unit, unitCount, matches, reached));
                if (reached) break;
            }
        }, cancellationToken);

    public static IReadOnlyList<DocumentSearchHit> FindMatches(string text, string query, int unitIndex,
        int limit = MaxResults, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query) || limit <= 0) return [];
        var matches = new List<DocumentSearchHit>();
        var culture = CultureInfo.CurrentCulture.CompareInfo;
        var from = 0;
        while (from < text.Length && matches.Count < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = culture.IndexOf(text, query, from, SearchOptions);
            if (index < 0) break;
            var length = MatchLength(culture, text, query, index);
            if (length <= 0) { from = index + 1; continue; }
            var start = Math.Max(0, index - 36);
            var end = Math.Min(text.Length, index + length + 56);
            var context = string.Join(' ', text[start..end].Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));
            matches.Add(new DocumentSearchHit(unitIndex, index, length,
                (start > 0 ? "…" : "") + context + (end < text.Length ? "…" : "")));
            from = index + Math.Max(1, length);
        }
        return matches;
    }

    private static int MatchLength(CompareInfo culture, string text, string query, int index)
    {
        var maximum = Math.Min(text.Length - index, query.Length + 8);
        for (var length = 1; length <= maximum; length++)
            if (culture.Compare(text, index, length, query, 0, query.Length, SearchOptions) == 0)
            {
                while (index + length < text.Length &&
                    CharUnicodeInfo.GetUnicodeCategory(text, index + length) is
                        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                        UnicodeCategory.EnclosingMark)
                    length++;
                return length;
            }
        return Math.Min(query.Length, text.Length - index);
    }
}
