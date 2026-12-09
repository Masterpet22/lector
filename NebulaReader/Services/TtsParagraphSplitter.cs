using System.Globalization;
using System.Text.RegularExpressions;

namespace NebulaReader.Services;

/// <summary>
/// Divide texto de capítulos EPUB o páginas PDF en segmentos naturales para lectura en voz alta (TTS),
/// manteniendo pausas fluidas y navegación precisa párrafo a párrafo.
/// </summary>
public static partial class TtsParagraphSplitter
{
    public static readonly float[] SpeedPresets = [0.75f, 1.0f, 1.25f, 1.5f, 1.75f, 2.0f];

    public static string FormatSpeed(float speed) =>
        $"{speed.ToString("0.##", CultureInfo.InvariantCulture)}×";

    public static IReadOnlyList<string> SplitParagraphs(string? text, int maxSegmentLength = 420)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var limit = Math.Max(80, maxSegmentLength);
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawBlocks = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var segments = new List<string>();
        foreach (var rawBlock in rawBlocks)
        {
            var clean = MultiSpaceRegex().Replace(rawBlock, " ").Trim();
            if (clean.Length == 0) continue;

            if (clean.Length <= limit)
            {
                segments.Add(clean);
                continue;
            }

            // Dividir bloques largos respetando finales de oración o espacios.
            var start = 0;
            while (start < clean.Length)
            {
                var remaining = clean.Length - start;
                if (remaining <= limit)
                {
                    var tail = clean[start..].Trim();
                    if (tail.Length > 0) segments.Add(tail);
                    break;
                }

                var searchEnd = start + limit;
                var cut = -1;
                for (var i = searchEnd; i > start + limit / 2; i--)
                {
                    var ch = clean[i - 1];
                    if ((ch is '.' or '!' or '?' or ';' or '…') && i < clean.Length && char.IsWhiteSpace(clean[i]))
                    {
                        cut = i;
                        break;
                    }
                }

                if (cut < 0)
                {
                    cut = clean.LastIndexOf(' ', searchEnd, Math.Min(limit, searchEnd - start));
                }

                if (cut <= start)
                {
                    cut = searchEnd;
                }

                var piece = clean[start..cut].Trim();
                if (piece.Length > 0) segments.Add(piece);
                start = cut;
                while (start < clean.Length && char.IsWhiteSpace(clean[start])) start++;
            }
        }

        return segments;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
