using SQLite;

namespace NebulaReader.Models;

[Table("EpubBookmarks")]
public sealed class EpubBookmark
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;
    [Indexed]
    public string BookId { get; set; } = string.Empty;
    public string SpinePath { get; set; } = string.Empty;
    public int TextOffset { get; set; }
    public double ScrollFraction { get; set; }

    public static string CreateId(string bookId, string spinePath, int textOffset) =>
        $"{bookId}:{spinePath}:{textOffset}";
}
