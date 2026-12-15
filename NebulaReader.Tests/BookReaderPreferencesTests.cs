using NebulaReader.Models;
using NebulaReader.Services;
using SQLite;
using Xunit;

namespace NebulaReader.Tests;

public class BookReaderPreferencesTests
{
    [Fact]
    public async Task PreferencesArePerBookSurviveRelocationAndResetWithoutLosingProgress()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nebula_preferences_{Guid.NewGuid():N}.db3");
        try
        {
            // Simula una biblioteca creada antes de existir la tabla de preferencias.
            using (var legacy = new SQLiteConnection(path))
            {
                legacy.CreateTable<BookItem>();
                legacy.Insert(new BookItem { Id = "manga", Title = "Manga", FilePath = "manga.cbz", TotalPages = 20, CurrentPage = 7 });
                legacy.Insert(new BookItem { Id = "pdf", Title = "PDF", FilePath = "manual.pdf", TotalPages = 40, CurrentPage = 3 });
            }

            var database = new LibraryDatabase(path);
            Assert.Null(await database.GetReaderPreferencesAsync("manga"));
            Assert.Null(await database.GetReaderPreferencesAsync("pdf"));

            await database.SaveReaderPreferencesAsync(new BookReaderPreferences
            {
                BookId = "manga", LayoutMode = ReaderLayoutMode.SinglePage,
                PageFitMode = PageFitMode.FitPage, RightToLeftManga = true,
                VisualFilter = ReaderVisualFilter.Sepia
            });
            await database.SaveReaderPreferencesAsync(new BookReaderPreferences
            {
                BookId = "pdf", LayoutMode = ReaderLayoutMode.ContinuousVertical,
                PageFitMode = PageFitMode.FitWidth, RightToLeftManga = false,
                VisualFilter = ReaderVisualFilter.None
            });
            await database.RelocateBookAsync("manga", "moved.cbz");
            await database.UpdateProgressAsync(new ReadingProgress { BookId = "manga", CurrentPage = 9, TotalPages = 20 });

            var reopened = new LibraryDatabase(path);
            var manga = await reopened.GetReaderPreferencesAsync("manga");
            var pdf = await reopened.GetReaderPreferencesAsync("pdf");
            Assert.NotNull(manga);
            Assert.NotNull(pdf);
            Assert.True(manga.RightToLeftManga);
            Assert.Equal(ReaderLayoutMode.SinglePage, manga.LayoutMode);
            Assert.Equal(ReaderVisualFilter.Sepia, manga.VisualFilter);
            Assert.Equal(PageFitMode.FitWidth, pdf.PageFitMode);
            Assert.False(pdf.RightToLeftManga);
            Assert.Equal("moved.cbz", (await reopened.GetBookByIdAsync("manga"))!.FilePath);
            Assert.Equal(9, (await reopened.GetBookByIdAsync("manga"))!.CurrentPage);

            await reopened.DeleteReaderPreferencesAsync("manga");
            Assert.Null(await database.GetReaderPreferencesAsync("manga"));
            Assert.NotNull(await database.GetReaderPreferencesAsync("pdf"));
            Assert.Equal(9, (await database.GetBookByIdAsync("manga"))!.CurrentPage);

            await reopened.DeleteBookAsync("pdf");
            Assert.Null(await database.GetReaderPreferencesAsync("pdf"));
        }
        finally
        {
            await new SQLiteAsyncConnection(path,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache).CloseAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MigratesLegacyPreferencesAndBacksUpPdfTextLocation()
    {
        var firstPath = Path.Combine(Path.GetTempPath(), $"nebula_text_prefs_{Guid.NewGuid():N}.db3");
        var secondPath = Path.Combine(Path.GetTempPath(), $"nebula_text_restore_{Guid.NewGuid():N}.db3");
        try
        {
            using (var legacy = new SQLiteConnection(firstPath))
            {
                legacy.CreateTable<BookItem>();
                legacy.Insert(new BookItem { Id = "pdf-text", Title = "PDF", FilePath = "text.pdf",
                    Format = BookFormat.Pdf, TotalPages = 5 });
                legacy.Execute("ALTER TABLE Books DROP COLUMN PdfTextOffset");
                legacy.Execute("ALTER TABLE Books DROP COLUMN PdfScrollFraction");
                legacy.Execute("CREATE TABLE BookReaderPreferences (BookId TEXT PRIMARY KEY, " +
                    "LayoutMode INTEGER, PageFitMode INTEGER, RightToLeftManga INTEGER, VisualFilter INTEGER)");
                legacy.Execute("INSERT INTO BookReaderPreferences VALUES ('pdf-text', 0, 0, 0, 0)");
            }
            var database = new LibraryDatabase(firstPath);
            var initial = await database.GetReaderPreferencesAsync("pdf-text");
            Assert.NotNull(initial);
            Assert.Equal(100, initial.TextFontPercent);
            initial.TextNightMode = true;
            initial.TextFontPercent = 140;
            initial.TextFontFamily = TextFontFamily.SansSerif;
            await database.SaveReaderPreferencesAsync(initial);
            await database.UpdateProgressAsync(new ReadingProgress { BookId = "pdf-text", CurrentPage = 3,
                TotalPages = 5, PdfTextOffset = 77, PdfScrollFraction = .42 });

            using var backup = new MemoryStream();
            await new LibraryBackupService(database).ExportAsync(backup);
            backup.Position = 0;
            var restored = new LibraryDatabase(secondPath);
            await new LibraryBackupService(restored).ImportAsync(backup);
            var book = await restored.GetBookByIdAsync("pdf-text");
            var preferences = await restored.GetReaderPreferencesAsync("pdf-text");
            Assert.NotNull(book);
            Assert.NotNull(preferences);
            Assert.Equal(3, book.CurrentPage);
            Assert.Equal(77, book.PdfTextOffset);
            Assert.Equal(.42, book.PdfScrollFraction);
            Assert.True(preferences.TextNightMode);
            Assert.Equal(140, preferences.TextFontPercent);
            Assert.Equal(TextFontFamily.SansSerif, preferences.TextFontFamily);
        }
        finally
        {
            try { File.Delete(firstPath); } catch (IOException) { }
            try { File.Delete(secondPath); } catch (IOException) { }
        }
    }

    [Fact]
    public void DefaultReadingLayoutModeIsContinuousVertical()
    {
        Assert.Equal(ReaderLayoutMode.ContinuousVertical, new BookReaderPreferences().LayoutMode);
        Assert.Equal(ReaderLayoutMode.ContinuousVertical, new BackupGlobalPreferences().LayoutMode);

        var settingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "NebulaReader", "Services", "ReaderSettingsService.cs"));
        var source = File.ReadAllText(settingsPath);
        Assert.Contains("public const ReaderLayoutMode DefaultLayoutMode = ReaderLayoutMode.ContinuousVertical;", source);
        Assert.Contains("return DefaultLayoutMode;", source);
    }
}
