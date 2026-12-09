using System.Globalization;
using System.Text;
using NebulaReader.Models;

namespace NebulaReader.Services;

public sealed record ExportableBookmark(string Label, int PageNumber);

/// <summary>
/// Genera exportaciones limpias en Markdown (.md) o texto plano de resaltados, comentarios y marcadores de un libro.
/// </summary>
public static class BookNotesExporter
{
    public static string BuildMarkdown(
        BookItem book,
        IReadOnlyList<TextHighlight> highlights,
        IReadOnlyList<FragmentComment> comments,
        IReadOnlyList<ExportableBookmark> bookmarks,
        Func<TextHighlight, string>? highlightLocation = null,
        Func<FragmentComment, string>? commentLocation = null,
        DateTime? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(book);

        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(book.Title) ? "Documento sin título" : book.Title.Trim();
        var exported = (exportedAtUtc ?? DateTime.UtcNow).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

        sb.Append("# ").AppendLine(title);
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(book.Author))
            sb.Append("- **Autor:** ").AppendLine(book.Author.Trim());
        if (!string.IsNullOrWhiteSpace(book.SeriesName))
            sb.Append("- **Serie:** ").AppendLine(book.SeriesName.Trim());
        sb.Append("- **Formato:** ").AppendLine(book.Format.ToString().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(book.Shelf))
            sb.Append("- **Estanterías:** ").AppendLine(book.Shelf.Trim());
        sb.Append("- **Exportado:** ").AppendLine(exported);
        sb.AppendLine();

        var hasAny = highlights.Count > 0 || comments.Count > 0 || bookmarks.Count > 0;
        if (!hasAny)
        {
            sb.AppendLine("_Este documento aún no tiene resaltados, comentarios ni marcadores guardados._");
            return sb.ToString();
        }

        if (highlights.Count > 0)
        {
            sb.Append("## Resaltados (").Append(highlights.Count).AppendLine(")");
            sb.AppendLine();
            foreach (var hl in highlights)
            {
                var loc = highlightLocation?.Invoke(hl) ?? DefaultLocation(hl.PageNumber, hl.SpinePath);
                var colorName = GetColorLabel(hl.ColorKey);
                sb.Append("### ").Append(loc).Append(" · ").AppendLine(colorName);
                AppendBlockquote(sb, hl.Quote);
                sb.AppendLine();
            }
        }

        if (comments.Count > 0)
        {
            sb.Append("## Comentarios (").Append(comments.Count).AppendLine(")");
            sb.AppendLine();
            foreach (var note in comments)
            {
                var loc = commentLocation?.Invoke(note) ?? DefaultLocation(note.PageNumber, note.SpinePath);
                sb.Append("### ").AppendLine(loc);
                if (!string.IsNullOrWhiteSpace(note.Quote))
                {
                    AppendBlockquote(sb, note.Quote);
                }
                if (!string.IsNullOrWhiteSpace(note.Comment))
                {
                    sb.AppendLine(note.Comment.Trim());
                }
                sb.AppendLine();
            }
        }

        if (bookmarks.Count > 0)
        {
            sb.Append("## Marcadores (").Append(bookmarks.Count).AppendLine(")");
            sb.AppendLine();
            foreach (var mark in bookmarks)
            {
                var label = string.IsNullOrWhiteSpace(mark.Label) ? $"Página {mark.PageNumber}" : mark.Label.Trim();
                sb.Append("- ").AppendLine(label);
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string BuildPlainText(
        BookItem book,
        IReadOnlyList<TextHighlight> highlights,
        IReadOnlyList<FragmentComment> comments,
        IReadOnlyList<ExportableBookmark> bookmarks,
        Func<TextHighlight, string>? highlightLocation = null,
        Func<FragmentComment, string>? commentLocation = null,
        DateTime? exportedAtUtc = null)
    {
        var md = BuildMarkdown(book, highlights, comments, bookmarks, highlightLocation, commentLocation, exportedAtUtc);
        var sb = new StringBuilder(md.Length);
        foreach (var rawLine in md.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("### ", StringComparison.Ordinal)) line = line[4..];
            else if (line.StartsWith("## ", StringComparison.Ordinal)) line = line[3..].ToUpperInvariant();
            else if (line.StartsWith("# ", StringComparison.Ordinal)) line = line[2..].ToUpperInvariant();
            else if (line.StartsWith("> ", StringComparison.Ordinal)) line = "  \"" + line[2..] + "\"";
            line = line.Replace("**", string.Empty, StringComparison.Ordinal);
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    public static string BuildSafeFileName(string? title, string extension = ".md")
    {
        var ext = string.IsNullOrWhiteSpace(extension) ? ".md" : (extension.StartsWith('.') ? extension : "." + extension);
        var raw = string.IsNullOrWhiteSpace(title) ? "notas-nebula" : title.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '/' or '\\' ? '_' : ch);
        }
        var clean = sb.ToString().Trim(' ', '.', '_');
        if (clean.Length > 60) clean = clean[..60].TrimEnd(' ', '.', '_');
        if (clean.Length == 0) clean = "notas-nebula";
        return $"{clean}-notas{ext}";
    }

    public static string GetColorLabel(string? colorKey) => HighlightColors.Get(colorKey).Label;

    private static string DefaultLocation(int pageNumber, string? spinePath) =>
        pageNumber > 0
            ? $"Página {pageNumber}"
            : (!string.IsNullOrWhiteSpace(spinePath) ? spinePath : "Ubicación");

    private static void AppendBlockquote(StringBuilder sb, string? quote)
    {
        if (string.IsNullOrWhiteSpace(quote)) return;
        foreach (var line in quote.Trim().Replace("\r\n", "\n").Split('\n'))
        {
            sb.Append("> ").AppendLine(line.Trim());
        }
    }
}
