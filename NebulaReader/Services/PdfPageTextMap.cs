namespace NebulaReader.Services;

public sealed record PdfMappedWord(string Text, int Start, int Length,
    double Left, double Bottom, double Right, double Top);

/// <summary>Text and word boxes in PDF points, in the same order used for search and selection.</summary>
public sealed class PdfPageTextMap
{
    public string Text { get; }
    public double Width { get; }
    public double Height { get; }
    public IReadOnlyList<PdfMappedWord> Words { get; }

    public PdfPageTextMap(double width, double height, IReadOnlyList<(string Text,
        double Left, double Bottom, double Right, double Top)> words)
    {
        Width = width;
        Height = height;
        var mapped = new List<PdfMappedWord>(words.Count);
        var builder = new System.Text.StringBuilder();
        foreach (var word in words)
        {
            if (string.IsNullOrWhiteSpace(word.Text)) continue;
            if (builder.Length > 0) builder.Append(' ');
            var start = builder.Length;
            builder.Append(word.Text);
            mapped.Add(new PdfMappedWord(word.Text, start, word.Text.Length,
                word.Left, word.Bottom, word.Right, word.Top));
        }
        Text = builder.ToString();
        Words = mapped;
    }

    public static PdfPageTextMap FromOcr(double width, double height, PdfOcrResult result) =>
        new(width, height, result.Lines.SelectMany(line => line.Words.Select(word =>
            (word.Text, word.Left, word.Bottom, word.Right, word.Top))).ToArray());

    public (int Start, int Length, string Text)? Selection(int firstWord, int lastWord)
    {
        if (firstWord < 0 || lastWord < 0 || firstWord >= Words.Count || lastWord >= Words.Count)
            return null;
        var first = Words[Math.Min(firstWord, lastWord)];
        var last = Words[Math.Max(firstWord, lastWord)];
        var length = last.Start + last.Length - first.Start;
        return (first.Start, length, Text.Substring(first.Start, length));
    }

    public IEnumerable<PdfMappedWord> InRange(int start, int length) =>
        Words.Where(word => word.Start < start + length && word.Start + word.Length > start);

    public int ClosestWord(double x, double y)
    {
        var best = -1;
        var distance = double.MaxValue;
        for (var i = 0; i < Words.Count; i++)
        {
            var word = Words[i];
            var dx = Math.Max(Math.Max(word.Left - x, 0), x - word.Right);
            var dy = Math.Max(Math.Max(word.Bottom - y, 0), y - word.Top);
            var d = dx * dx + dy * dy;
            if (d >= distance) continue;
            distance = d;
            best = i;
        }
        return best;
    }
}
