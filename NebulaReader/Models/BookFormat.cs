namespace NebulaReader.Models;

/// <summary>
/// Formatos de archivo compatibles con Nebula Reader.
/// </summary>
public enum BookFormat
{
    Unknown = 0,
    Cbz = 1,
    Cbr = 2,
    Pdf = 3,
    Epub = 4,
    Cb7 = 5,
    Cbt = 6
}

public static class BookFormatExtensions
{
    /// <summary>Formatos paginados visuales abiertos en ReaderPage (PDF, CBZ, CBR, CB7 y CBT).</summary>
    public static bool IsVisualReaderFormat(this BookFormat format) =>
        format is BookFormat.Pdf or BookFormat.Cbz or BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt;

    /// <summary>Todos los formatos de documentos soportados por la biblioteca.</summary>
    public static bool IsSupportedBookFormat(this BookFormat format) =>
        format == BookFormat.Epub || format.IsVisualReaderFormat();
}

/// <summary>
/// Estado de lectura de un libro o cómic en la biblioteca.
/// </summary>
public enum ReadingStatus
{
    Unread = 0,
    Reading = 1,
    Completed = 2
}

