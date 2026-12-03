using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class DocumentTextSearchTests
{
    private sealed class CaptureProgress(Action<DocumentSearchProgress> onReport) : IProgress<DocumentSearchProgress>
    {
        public void Report(DocumentSearchProgress value) => onReport(value);
    }

    [Fact]
    public void FindsCaseAndAccentVariantsWithExactOffsets()
    {
        const string text = "CAFÉ, cafe y cafe\u0301.\nOtra línea con café.";
        var matches = DocumentTextSearch.FindMatches(text, "cafe", 3);
        Assert.Equal(4, matches.Count);
        Assert.All(matches, match => Assert.Equal(3, match.UnitIndex));
        Assert.Equal("CAFÉ", text.Substring(matches[0].TextOffset, matches[0].Length));
        Assert.Equal("cafe\u0301", text.Substring(matches[2].TextOffset, matches[2].Length));
        Assert.Contains("Otra línea", matches[3].Context);
    }

    [Fact]
    public void EmptyOrAbsentQueryHasNoResults()
    {
        Assert.Empty(DocumentTextSearch.FindMatches("Texto", " ", 0));
        Assert.Empty(DocumentTextSearch.FindMatches("Texto", "ausente", 0));
    }

    [Fact]
    public async Task StreamsUnitsAndCapsResults()
    {
        var visited = 0;
        var hits = new List<DocumentSearchHit>();
        await DocumentTextSearch.SearchAsync(1000, (index, _) =>
        {
            visited++;
            return string.Join(' ', Enumerable.Repeat("café", 300));
        }, "CAFE", new CaptureProgress(update => hits.AddRange(update.Hits)), CancellationToken.None);
        Assert.Equal(1, visited);
        Assert.Equal(DocumentTextSearch.MaxResults, hits.Count);
    }

    [Fact]
    public async Task CancellationStopsBeforeNextUnit()
    {
        using var cancellation = new CancellationTokenSource();
        var visited = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DocumentTextSearch.SearchAsync(500, (index, _) =>
            {
                visited++;
                if (index == 4) cancellation.Cancel();
                return "sin coincidencias";
            }, "ausente", new CaptureProgress(_ => { }), cancellation.Token));
        Assert.Equal(5, visited);
    }
}
