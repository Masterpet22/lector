using SQLite;

namespace NebulaReader.Models;

/// <summary>A persistent text highlight anchored to a document without altering the source file.</summary>
[Table("TextHighlights")]
public sealed class TextHighlight
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [Indexed]
    public string BookId { get; set; } = string.Empty;
    public BookFormat Format { get; set; }
    public string? SpinePath { get; set; }
    public int PageNumber { get; set; }
    public int TextOffset { get; set; }
    public string Quote { get; set; } = string.Empty;
    public string AnchorText { get; set; } = string.Empty;
    public string Prefix { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public string ColorKey { get; set; } = "yellow";
    // JSON array of [left, bottom, right, top] boxes in PDF points (lower-left origin) for multi-line fidelity.
    public string? PdfRectsJson { get; set; }
    // Bounding box in PDF points (lower-left origin) used as fallback when line boxes are absent.
    public double PdfLeft { get; set; }
    public double PdfBottom { get; set; }
    public double PdfRight { get; set; }
    public double PdfTop { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
