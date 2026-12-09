namespace NebulaReader.Models;

/// <summary>Tema visual para lectores de texto (EPUB y PDF adaptable).</summary>
public enum TextReaderTheme
{
    Light = 0,
    Dark = 1,
    Sepia = 2
}

/// <summary>Interlineado editorial para lectores de texto.</summary>
public enum TextLineSpacing
{
    Compact = 0,
    Comfortable = 1,
    Spacious = 2
}

/// <summary>Márgenes horizontales para lectores de texto.</summary>
public enum TextHorizontalMargins
{
    Narrow = 0,
    Normal = 1,
    Wide = 2
}
