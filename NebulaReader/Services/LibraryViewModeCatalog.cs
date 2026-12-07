namespace NebulaReader.Services;

/// <summary>Catalog and legacy preference migration for the 3 streamlined library view modes.</summary>
public static class LibraryViewModeCatalog
{
    public const int Grid = 0;
    public const int CompactGrid = 1;
    public const int List = 2;

    public const string PreferenceKey = "library_view_mode_v2";
    public const string LegacyPreferenceKey = "library_view_mode";

    public static IReadOnlyList<string> Options { get; } =
    [
        "Cuadrícula",
        "Cuadrícula compacta",
        "Lista"
    ];

    public static int Clamp(int mode) => Math.Clamp(mode, 0, Options.Count - 1);

    /// <summary>Maps legacy 8-mode Explorer indices (0..7) into the 3 streamlined library views.</summary>
    public static int MigrateLegacyMode(int legacyMode) => legacyMode switch
    {
        0 or 1 or 2 => Grid,        // Iconos muy grandes / grandes / medianos
        3 or 6 => CompactGrid,      // Iconos pequeños / Iconos
        4 or 5 or 7 => List,        // Lista / Detalles / Contenido
        _ => Grid
    };
}
