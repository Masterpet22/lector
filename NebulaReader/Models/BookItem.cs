using CommunityToolkit.Mvvm.ComponentModel;
using SQLite;

namespace NebulaReader.Models;

/// <summary>
/// Representa un cómic o documento indexado en la biblioteca local y persistido en SQLite.
/// </summary>
[Table("Books")]
public partial class BookItem : ObservableObject
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = string.Empty;

    [Indexed(Name = "IX_Books_FilePath", Unique = true)]
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Ubicación anterior mostrada al asociar un libro restaurado de otro dispositivo.</summary>
    public string? OriginalFilePath { get; set; }

    public BookFormat Format { get; set; } = BookFormat.Unknown;

    [ObservableProperty]
    public partial int TotalPages { get; set; }

    [ObservableProperty]
    public partial int CurrentPage { get; set; } = 1;

    public string? EpubSpinePath { get; set; }
    public int EpubTextOffset { get; set; }
    public double EpubScrollFraction { get; set; }
    public int PdfTextOffset { get; set; }
    public double PdfScrollFraction { get; set; }

    [ObservableProperty]
    public partial string? CoverThumbnailPath { get; set; }

    [ObservableProperty]
    public partial string? SeriesName { get; set; }

    [ObservableProperty]
    public partial string? Tags { get; set; }

    public string? Author { get; set; }
    public DateTime? PublicationDate { get; set; }
    public string? Publisher { get; set; }
    public string? Language { get; set; }
    public string? Description { get; set; }

    public bool MetadataExtracted { get; set; }
    public bool DetailedMetadataExtracted { get; set; }

    public bool TitleEditedManually { get; set; }
    public bool SeriesEditedManually { get; set; }
    public bool TagsEditedManually { get; set; }
    public string? CoverError { get; set; }
    public string? ContentFingerprint { get; set; }

    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;

    [ObservableProperty]
    public partial DateTime? LastReadAtUtc { get; set; }

    [ObservableProperty]
    public partial ReadingStatus Status { get; set; } = ReadingStatus.Unread;

    [ObservableProperty]
    public partial bool IsFavorite { get; set; }

    /// <summary>Estanterías o colecciones personalizadas separadas por coma (p. ej. "Por leer, Estudio").</summary>
    [ObservableProperty]
    public partial string? Shelf { get; set; }
}
