using System.Text.Json;
using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseEightFeaturesTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void LibraryBrowseService_SupportsAllSixSortCriteriaAscendingAndDescending()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var books = new[]
        {
            new BookItem
            {
                Id = "b1", Title = "Zelda", Author = "Shigeru", Format = BookFormat.Cbz,
                CurrentPage = 90, TotalPages = 100, AddedAtUtc = now.AddDays(-5), LastReadAtUtc = now.AddHours(-2)
            },
            new BookItem
            {
                Id = "b2", Title = "Akira", Author = "Katsuhiro", Format = BookFormat.Cbr,
                CurrentPage = 20, TotalPages = 200, AddedAtUtc = now.AddDays(-1), LastReadAtUtc = now.AddDays(-3)
            },
            new BookItem
            {
                Id = "b3", Title = "Dune", Author = "Frank", Format = BookFormat.Epub,
                CurrentPage = 5, TotalPages = 10, AddedAtUtc = now.AddDays(-10), LastReadAtUtc = null
            }
        };

        string[] Ids(LibrarySortOrder order, bool desc) =>
            LibraryBrowseService.Browse(books, grouping: LibraryGrouping.Documents, sortOrder: order, sortDescending: desc)
                .Groups.Select(g => g.Items[0].Id).ToArray();

        // Título (A-Z y Z-A)
        Assert.Equal(["b2", "b3", "b1"], Ids(LibrarySortOrder.Title, false));
        Assert.Equal(["b1", "b3", "b2"], Ids(LibrarySortOrder.Title, true));

        // Última lectura (más reciente primero)
        Assert.Equal(["b1", "b2", "b3"], Ids(LibrarySortOrder.LastRead, true));

        // Añadidos recientemente (más nuevo primero y más antiguo primero)
        Assert.Equal(["b2", "b1", "b3"], Ids(LibrarySortOrder.DateAdded, true));
        Assert.Equal(["b3", "b1", "b2"], Ids(LibrarySortOrder.DateAdded, false));

        // Progreso (%) descendente: b1 (90%) > b3 (40% epub page 5/10) > b2 (10%)
        Assert.Equal(["b1", "b3", "b2"], Ids(LibrarySortOrder.Progress, true));
        Assert.Equal(["b2", "b3", "b1"], Ids(LibrarySortOrder.Progress, false));

        // Autor A-Z: Frank (b3), Katsuhiro (b2), Shigeru (b1)
        Assert.Equal(["b3", "b2", "b1"], Ids(LibrarySortOrder.Author, false));
        Assert.Equal(["b1", "b2", "b3"], Ids(LibrarySortOrder.Author, true));

        // Páginas descendente: 200 (b2) > 100 (b1) > 10 (b3)
        Assert.Equal(["b2", "b1", "b3"], Ids(LibrarySortOrder.PageCount, true));
        Assert.Equal(["b3", "b1", "b2"], Ids(LibrarySortOrder.PageCount, false));
    }

    [Fact]
    public void LibraryBrowseService_FiltersFavoritesShelvesAndComputesHomeCollections()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var b1 = new BookItem { Id = "1", Title = "Uno", IsFavorite = true, Shelf = "Estudio, Por leer", AddedAtUtc = now.AddDays(-1) };
        var b2 = new BookItem { Id = "2", Title = "Dos", IsFavorite = false, Shelf = "Por leer", AddedAtUtc = now };
        var b3 = new BookItem { Id = "3", Title = "Tres", IsFavorite = true, Shelf = null, AddedAtUtc = now.AddDays(-3) };

        Assert.Equal("Estudio, Por leer", LibraryBrowseService.NormalizeShelves(["por leer", " Estudio ", "POR LEER"]));

        var favs = LibraryBrowseService.Browse([b1, b2, b3], grouping: LibraryGrouping.Documents, favoritesOnly: true);
        Assert.Equal(2, favs.Groups.Count);
        Assert.All(favs.Groups, g => Assert.True(g.Items[0].IsFavorite));

        var study = LibraryBrowseService.Browse([b1, b2, b3], grouping: LibraryGrouping.Documents, shelf: "estudio");
        Assert.Single(study.Groups);
        Assert.Equal("1", study.Groups[0].Items[0].Id);

        var recent = LibraryBrowseService.GetRecentlyAdded([b1, b2, b3], maxCount: 2);
        Assert.Equal(["2", "1"], recent.Select(b => b.Id).ToArray());

        var homeFavs = LibraryBrowseService.GetFavorites([b1, b2, b3]);
        Assert.Equal(2, homeFavs.Count);

        var shelfOptions = LibraryBrowseService.GetShelfOptions([b1, b2, b3]);
        Assert.Contains(shelfOptions, o => o.Shelf == "Estudio");
        Assert.Contains(shelfOptions, o => o.Shelf == "Por leer");
        Assert.Contains(shelfOptions, o => o.Shelf == "Terminados");
    }

    [Fact]
    public async Task LibraryDatabaseAndBackup_RoundTripFavoritesShelvesAndReadingSessionsBackwardsCompatibly()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"nebula_p8_db_{Guid.NewGuid():N}.db3");
        var importDbPath = Path.Combine(Path.GetTempPath(), $"nebula_p8_imp_{Guid.NewGuid():N}.db3");
        try
        {
            var db = new LibraryDatabase(dbPath);
            var book = new BookItem
            {
                Id = "book-p8",
                Title = "Fundación",
                Author = "Isaac Asimov",
                FilePath = "fundacion.epub",
                Format = BookFormat.Epub,
                TotalPages = 15,
                CurrentPage = 4
            };
            await db.SaveBookAsync(book);
            await db.SetFavoriteAsync(book.Id, true);
            await db.UpdateShelfAsync(book.Id, "Estudio, Ciencia Ficción");

            var session = new ReadingSession
            {
                Id = "sess-1",
                BookId = book.Id,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-20),
                ActiveSeconds = 720,
                PagesRead = 3,
                ProgressDelta = 0.2
            };
            await db.SaveReadingSessionAsync(session);

            var loadedBook = await db.GetBookByIdAsync(book.Id);
            Assert.NotNull(loadedBook);
            Assert.True(loadedBook.IsFavorite);
            Assert.Equal("Estudio, Ciencia Ficción", loadedBook.Shelf);

            var loadedSessions = await db.GetReadingSessionsAsync(book.Id);
            Assert.Single(loadedSessions);
            Assert.Equal(720, loadedSessions[0].ActiveSeconds);

            // Export + Import round-trip preserves Favorites, Shelves, and ReadingSessions.
            var backupService = new LibraryBackupService(db);
            using var exported = new MemoryStream();
            await backupService.ExportAsync(exported);
            exported.Position = 0;

            var targetDb = new LibraryDatabase(importDbPath);
            var targetBackup = new LibraryBackupService(targetDb);
            await targetBackup.ImportAsync(exported);

            var restoredBook = await targetDb.GetBookByIdAsync(book.Id);
            Assert.NotNull(restoredBook);
            Assert.True(restoredBook.IsFavorite);
            Assert.Equal("Ciencia Ficción, Estudio", restoredBook.Shelf);

            var restoredSessions = await targetDb.GetReadingSessionsAsync(book.Id);
            Assert.Single(restoredSessions);
            Assert.Equal(720, restoredSessions[0].ActiveSeconds);

            // Backwards compatibility: legacy backup without isFavorite / shelf / readingSessions imports cleanly.
            var legacyJson = """
                {
                  "schema": "nebula-reader-data",
                  "version": 1,
                  "books": [
                    {
                      "id": "legacy-1",
                      "title": "Libro Antiguo",
                      "format": "Pdf",
                      "currentPage": 2,
                      "totalPages": 10,
                      "status": "Reading"
                    }
                  ]
                }
                """;
            using var legacyStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(legacyJson));
            var legacyRes = await targetBackup.ImportAsync(legacyStream);
            Assert.Equal(1, legacyRes.Added);
            var legacyBook = await targetDb.GetBookByIdAsync("legacy-1");
            Assert.NotNull(legacyBook);
            Assert.False(legacyBook.IsFavorite);
            Assert.Null(legacyBook.Shelf);
        }
        finally
        {
            TryDelete(dbPath);
            TryDelete(importDbPath);
        }
    }

    [Fact]
    public void BookNotesExporter_GeneratesCleanMarkdownPlainTextAndSafeFileNames()
    {
        var book = new BookItem
        {
            Id = "b-exp",
            Title = "El Nombre del Viento: Edición 1/2?",
            Author = "Patrick Rothfuss",
            SeriesName = "Crónica del Asesino de Reyes",
            Format = BookFormat.Epub,
            Shelf = "Por leer"
        };
        var highlights = new[]
        {
            new TextHighlight { Quote = "Era una noche de silencio en tres partes.", ColorKey = "cyan", PageNumber = 3 }
        };
        var comments = new[]
        {
            new FragmentComment { Quote = "El silencio más grande era suyo.", Comment = "Inicio icónico de la novela.", PageNumber = 3 }
        };
        var bookmarks = new[]
        {
            new ExportableBookmark("Prólogo · 12% · «Era una noche…»", 1)
        };

        var md = BookNotesExporter.BuildMarkdown(book, highlights, comments, bookmarks,
            hl => $"Capítulo {hl.PageNumber}", note => $"Capítulo {note.PageNumber}",
            new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc));

        Assert.Contains("# El Nombre del Viento: Edición 1/2?", md);
        Assert.Contains("- **Autor:** Patrick Rothfuss", md);
        Assert.Contains("## Resaltados (1)", md);
        Assert.Contains("### Capítulo 3 · Celeste", md);
        Assert.Contains("> Era una noche de silencio en tres partes.", md);
        Assert.Contains("## Comentarios (1)", md);
        Assert.Contains("Inicio icónico de la novela.", md);
        Assert.Contains("## Marcadores (1)", md);
        Assert.Contains("- Prólogo · 12% · «Era una noche…»", md);

        var txt = BookNotesExporter.BuildPlainText(book, highlights, comments, bookmarks);
        Assert.DoesNotContain("**", txt);
        Assert.Contains("RESALTADOS (1)", txt);

        var fileName = BookNotesExporter.BuildSafeFileName(book.Title, ".md");
        Assert.EndsWith("-notas.md", fileName);
        Assert.DoesNotContain("/", fileName);
        Assert.DoesNotContain("?", fileName);
        Assert.DoesNotContain(":", fileName);
    }

    [Fact]
    public void TtsParagraphSplitter_SplitsNaturallyWithoutCuttingWords()
    {
        var longPara = string.Join(" ", Enumerable.Range(1, 25).Select(i => $"Esta es la oración número {i} del capítulo."));
        var input = $"Primer párrafo breve.\n\n{longPara}\n\n   Último párrafo.  ";

        var parts = TtsParagraphSplitter.SplitParagraphs(input, maxSegmentLength: 180);
        Assert.True(parts.Count >= 4);
        Assert.Equal("Primer párrafo breve.", parts[0]);
        Assert.Equal("Último párrafo.", parts[^1]);
        Assert.All(parts, p => Assert.True(p.Length <= 185, $"Segment too long: {p.Length}"));

        Assert.Equal("0.75×", TtsParagraphSplitter.FormatSpeed(0.75f));
        Assert.Equal("2×", TtsParagraphSplitter.FormatSpeed(2.0f));
    }

    [Fact]
    public void ReadingStatsServiceAndTracker_ComputeStreakActiveTimeIdleCapAndEtaAccurately()
    {
        var now = new DateTime(2026, 6, 15, 18, 0, 0, DateTimeKind.Local);
        var sessions = new[]
        {
            new ReadingSession { Id = "s1", BookId = "book1", StartedAtUtc = now.AddHours(-1).ToUniversalTime(), ActiveSeconds = 900, PagesRead = 10, ProgressDelta = 0.1 },
            new ReadingSession { Id = "s2", BookId = "book1", StartedAtUtc = now.AddDays(-1).ToUniversalTime(), ActiveSeconds = 600, PagesRead = 10, ProgressDelta = 0.1 },
            new ReadingSession { Id = "s3", BookId = "book2", StartedAtUtc = now.AddDays(-2).ToUniversalTime(), ActiveSeconds = 300, PagesRead = 5, ProgressDelta = 0.05 },
            // Día con gap antes de la racha (hace 5 días) sigue contando para los últimos 7 días pero no extiende racha consecutiva.
            new ReadingSession { Id = "s4", BookId = "book2", StartedAtUtc = now.AddDays(-5).ToUniversalTime(), ActiveSeconds = 1200, PagesRead = 20, ProgressDelta = 0.2 }
        };

        var summary = ReadingStatsService.ComputeSummary(sessions, now);
        Assert.Equal(3, summary.CurrentStreakDays);
        Assert.Equal(900, summary.TodayActiveSeconds);
        Assert.Equal(3000, summary.WeekActiveSeconds);
        Assert.Equal("3 días", summary.StreakFormatted);
        Assert.Equal("15 min", summary.TodayFormatted);
        Assert.Equal("50 min", summary.WeekFormatted);
        Assert.True(summary.AveragePagesPerHour > 50);

        // ETA específico del libro: 1500 s para 0.20 de progreso => 7500 s libro completo; queda 50% => ~3750 s (~63 min => ~1 h 3 min).
        var book = new BookItem { Id = "book1", Format = BookFormat.Pdf, CurrentPage = 50, TotalPages = 100 };
        var eta = ReadingStatsService.EstimateRemainingTime(book, sessions);
        Assert.NotNull(eta);
        Assert.InRange(eta.Value.TotalMinutes, 55, 70);
        Assert.Equal("~1 h 3 min restantes", ReadingStatsService.FormatRemainingTime(TimeSpan.FromMinutes(63)));

        // ReadingSessionTracker descarta inactividad > 120 s.
        var t0 = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var tracker = new ReadingSessionTracker("book1", 1, 0.01, t0);
        tracker.RecordActivity(2, 0.02, t0.AddSeconds(45));
        // Pausa de 10 minutos (inactividad) no se suma al tiempo activo.
        tracker.RecordActivity(3, 0.03, t0.AddMinutes(10).AddSeconds(45));
        tracker.RecordActivity(4, 0.04, t0.AddMinutes(11).AddSeconds(15));
        var built = tracker.BuildSession(t0.AddMinutes(11).AddSeconds(15));
        Assert.NotNull(built);
        Assert.Equal(75, built.ActiveSeconds); // 45s + 30s
        Assert.Equal(3, built.PagesRead);
    }

    [Fact]
    public void ReadersAndNotesPanel_WireOfflineTtsCleanupAndMarkdownExport()
    {
        var epub = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "EpubReaderPage.cs"));
        var pdfAdaptive = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "PdfAdaptiveReaderPage.cs"));
        var notesPanel = File.ReadAllText(Path.Combine(RepoRoot, "NebulaReader", "Views", "ReaderNotesPanel.cs"));

        Assert.Contains("BookNotesExporter.BuildMarkdown", notesPanel);
        Assert.Contains("SaveTextDocumentAsync", notesPanel);

        foreach (var src in new[] { epub, pdfAdaptive })
        {
            Assert.Contains("OfflineTtsBar", src);
            Assert.Contains("_ttsBar.StopAndHide()", src);
            Assert.Contains("SaveReadingSessionAsync", src);
            Assert.Contains("ReadingStatsService.EstimateRemainingTime", src);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        try { if (File.Exists(path + "-wal")) File.Delete(path + "-wal"); } catch { }
        try { if (File.Exists(path + "-shm")) File.Delete(path + "-shm"); } catch { }
    }
}
