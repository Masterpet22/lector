using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class LibraryViewModeCatalogTests
{
    [Fact]
    public void ExposesThreeDistinctStreamlinedModes()
    {
        Assert.Equal(3, LibraryViewModeCatalog.Options.Count);
        Assert.Equal(["Cuadrícula", "Cuadrícula compacta", "Lista"], LibraryViewModeCatalog.Options);
        Assert.Equal(LibraryViewModeCatalog.Grid, LibraryViewModeCatalog.Clamp(-5));
        Assert.Equal(LibraryViewModeCatalog.List, LibraryViewModeCatalog.Clamp(3));
        Assert.Equal(LibraryViewModeCatalog.List, LibraryViewModeCatalog.Clamp(99));
    }

    [Theory]
    [InlineData(0, LibraryViewModeCatalog.Grid)]        // Iconos muy grandes -> Cuadrícula
    [InlineData(1, LibraryViewModeCatalog.Grid)]        // Iconos grandes -> Cuadrícula
    [InlineData(2, LibraryViewModeCatalog.Grid)]        // Iconos medianos -> Cuadrícula
    [InlineData(3, LibraryViewModeCatalog.CompactGrid)] // Iconos pequeños -> Cuadrícula compacta
    [InlineData(4, LibraryViewModeCatalog.List)]        // Lista -> Lista
    [InlineData(5, LibraryViewModeCatalog.List)]        // Detalles -> Lista
    [InlineData(6, LibraryViewModeCatalog.CompactGrid)] // Iconos -> Cuadrícula compacta
    [InlineData(7, LibraryViewModeCatalog.List)]        // Contenido -> Lista
    [InlineData(99, LibraryViewModeCatalog.Grid)]       // Fuera de rango -> Cuadrícula
    public void MigratesAllLegacyEightModeIndicesSafely(int legacyMode, int expectedMode)
    {
        Assert.Equal(expectedMode, LibraryViewModeCatalog.MigrateLegacyMode(legacyMode));
    }
}
