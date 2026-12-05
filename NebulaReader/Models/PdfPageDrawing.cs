using SQLite;

namespace NebulaReader.Models;

/// <summary>Persistent freehand drawing strokes anchored in PDF page coordinates, kept separate from the source PDF.</summary>
[Table("PdfPageDrawings")]
public sealed class PdfPageDrawing
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;
    [Indexed]
    public string BookId { get; set; } = string.Empty;
    public int PageNumber { get; set; }
    public double PageWidth { get; set; } = 595.28;
    public double PageHeight { get; set; } = 841.89;
    public int StrokeCount { get; set; }
    public string StrokesJson { get; set; } = "[]";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public static string CreateId(string bookId, int pageNumber) => $"{bookId}:{pageNumber}";
}
