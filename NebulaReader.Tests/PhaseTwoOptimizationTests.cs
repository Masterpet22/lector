using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PhaseTwoOptimizationTests
{
    [Fact]
    public async Task SqliteEnablesWalModeAndDeletesBookAtomicallyWithAllRelations()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"nebula_wal_{Guid.NewGuid():N}.db3");
        var db = new LibraryDatabase(dbPath);
        try
        {
            var mode = await db.GetJournalModeAsync();
            Assert.Equal("wal", mode, ignoreCase: true);

            var pdf = new BookItem { Title = "Guía", FilePath = "guia.pdf", Format = BookFormat.Pdf, TotalPages = 20 };
            await db.SaveBookAsync(pdf);
            await db.SetBookmarkAsync(pdf.Id, 3, true);
            await db.SaveFragmentCommentAsync(new FragmentComment
            {
                Id = "c1", BookId = pdf.Id, Format = BookFormat.Pdf, PageNumber = 3,
                TextOffset = 5, Quote = "hola", AnchorText = "hola", Comment = "nota"
            });
            await db.SaveTextHighlightAsync(new TextHighlight
            {
                Id = "h1", BookId = pdf.Id, Format = BookFormat.Pdf, PageNumber = 3,
                TextOffset = 5, Quote = "hola", AnchorText = "hola", ColorKey = "yellow"
            });
            await db.SavePdfPageDrawingAsync(new PdfPageDrawing
            {
                BookId = pdf.Id, PageNumber = 3, PageWidth = 595, PageHeight = 842,
                StrokesJson = PdfDrawingEngine.SerializeStrokes([new PdfInkStroke("red", 3f, [new(10, 20), new(50, 60)])])
            });
            await db.SaveReaderPreferencesAsync(new BookReaderPreferences { BookId = pdf.Id, TextNightMode = true });

            await db.DeleteBookAsync(pdf.Id);

            Assert.Null(await db.GetBookByIdAsync(pdf.Id));
            Assert.Empty(await db.GetBookmarkedPagesAsync(pdf.Id));
            Assert.Empty(await db.GetFragmentCommentsAsync(pdf.Id));
            Assert.Empty(await db.GetTextHighlightsAsync(pdf.Id));
            Assert.Empty(await db.GetPdfDrawingsAsync(pdf.Id));
            Assert.Null(await db.GetReaderPreferencesAsync(pdf.Id));
        }
        finally
        {
            await db.CloseAsync();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var p = dbPath + suffix;
                if (File.Exists(p)) File.Delete(p);
            }
        }
    }

    [Fact]
    public async Task BackupExportUsesBulkQueriesWithoutPerBookNPlusOne()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"nebula_bulk_src_{Guid.NewGuid():N}.db3");
        var targetPath = Path.Combine(Path.GetTempPath(), $"nebula_bulk_dst_{Guid.NewGuid():N}.db3");
        var sourceDb = new LibraryDatabase(sourcePath);
        var targetDb = new LibraryDatabase(targetPath);
        try
        {
            for (var i = 1; i <= 15; i++)
            {
                var book = new BookItem
                {
                    Title = $"Libro {i}",
                    FilePath = $"libro_{i}.pdf",
                    Format = BookFormat.Pdf,
                    TotalPages = 50,
                    CurrentPage = i
                };
                await sourceDb.SaveBookAsync(book);
                await sourceDb.SetBookmarkAsync(book.Id, i, true);
                await sourceDb.SaveReaderPreferencesAsync(new BookReaderPreferences
                {
                    BookId = book.Id,
                    TextFontPercent = 100 + i
                });
                await sourceDb.SavePdfPageDrawingAsync(new PdfPageDrawing
                {
                    BookId = book.Id, PageNumber = 1, PageWidth = 595, PageHeight = 842,
                    StrokesJson = PdfDrawingEngine.SerializeStrokes([new PdfInkStroke("blue", 3f, [new(10, 10), new(90, 90)])])
                });
            }

            var spy = new CountingDatabaseProxy(sourceDb);
            var backupService = new LibraryBackupService(spy);
            using var stream = new MemoryStream();
            var exportedCount = await backupService.ExportAsync(stream);

            Assert.Equal(15, exportedCount);
            Assert.Equal(0, spy.PerBookChildQueryCount);
            Assert.Equal(6, spy.BulkChildQueryCount);

            // Round-trip import into clean database verifies all child records preserved.
            stream.Position = 0;
            var importResult = await new LibraryBackupService(targetDb).ImportAsync(stream);
            Assert.Equal(15, importResult.Added);
            var importedBooks = await targetDb.GetBooksAsync();
            Assert.Equal(15, importedBooks.Count);
            Assert.Equal(15, (await targetDb.GetAllBookBookmarksAsync()).Count);
            Assert.Equal(15, (await targetDb.GetAllPdfDrawingsAsync()).Count);
            Assert.Equal(15, (await targetDb.GetAllReaderPreferencesAsync()).Count);
        }
        finally
        {
            await sourceDb.CloseAsync();
            await targetDb.CloseAsync();
            foreach (var basePath in new[] { sourcePath, targetPath })
            {
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var p = basePath + suffix;
                    if (File.Exists(p)) File.Delete(p);
                }
            }
        }
    }

    [Fact]
    public async Task CoverThumbnailServiceReusesOpenSourceWithoutReopeningFactory()
    {
        var coverDir = Path.Combine(Path.GetTempPath(), $"nebula_cov_reuse_{Guid.NewGuid():N}");
        try
        {
            var factory = new ThrowingFactory();
            var service = new CoverThumbnailService(factory, coverDir);
            using var fakeSource = new InMemoryPngBookSource(pageCount: 12);

            var (path, pages) = await service.GenerateCoverFromSourceAsync("book-reuse-1", fakeSource);
            Assert.Equal(12, pages);
            Assert.False(string.IsNullOrWhiteSpace(path));
            Assert.True(File.Exists(path));
            Assert.True(new FileInfo(path!).Length > 0);
            Assert.Equal(0, factory.CreateCalls);
        }
        finally
        {
            if (Directory.Exists(coverDir)) Directory.Delete(coverDir, recursive: true);
        }
    }

    private sealed class ThrowingFactory : IBookSourceFactory
    {
        public int CreateCalls { get; private set; }
        public Task<IBookSource> CreateAsync(string filePathOrUri, CancellationToken ct = default)
        {
            CreateCalls++;
            throw new InvalidOperationException("Factory should not be called when reusing open source.");
        }
        public Task<BookFormat> DetectFormatAsync(string filePathOrUri, CancellationToken ct = default) =>
            Task.FromResult(BookFormat.Cbz);
        public Task<BookMetadata> ExtractMetadataAsync(string filePathOrUri, CancellationToken ct = default) =>
            Task.FromResult(new BookMetadata(null, [], null));
        public BookFormat DetectFormat(ReadOnlySpan<byte> headerBytes, string? fileNameOrExtension = null) => BookFormat.Cbz;
    }

    private sealed class InMemoryPngBookSource(int pageCount) : IBookSource
    {
        public string Title => "Fake";
        public int PageCount => pageCount;

        public Task<Stream> GetPageStreamAsync(int pageIndex, CancellationToken ct = default)
        {
            using var bitmap = new SKBitmap(600, 900);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.MediumPurple);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return Task.FromResult<Stream>(new MemoryStream(data.ToArray()));
        }

        public Task<Stream> GetCoverThumbnailAsync() => GetPageStreamAsync(0);
        public void Dispose() { }
    }

    private sealed class CountingDatabaseProxy(ILibraryDatabase inner) : ILibraryDatabase
    {
        public int PerBookChildQueryCount { get; private set; }
        public int BulkChildQueryCount { get; private set; }

        public Task<IReadOnlyList<BookItem>> GetBooksAsync(CancellationToken ct = default) => inner.GetBooksAsync(ct);
        public Task<BookItem?> GetBookByPathAsync(string filePath, CancellationToken ct = default) => inner.GetBookByPathAsync(filePath, ct);
        public Task SaveBookAsync(BookItem book, CancellationToken ct = default) => inner.SaveBookAsync(book, ct);
        public Task UpdateBookMetadataAsync(BookItem book, CancellationToken ct = default) => inner.UpdateBookMetadataAsync(book, ct);
        public Task ClearCoverCacheReferencesAsync(CancellationToken ct = default) => inner.ClearCoverCacheReferencesAsync(ct);
        public Task UpdateProgressAsync(ReadingProgress progress, CancellationToken ct = default) => inner.UpdateProgressAsync(progress, ct);
        public Task<IReadOnlyList<int>> GetBookmarkedPagesAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetBookmarkedPagesAsync(bookId, ct); }
        public Task SetBookmarkAsync(string bookId, int pageNumber, bool bookmarked, CancellationToken ct = default) => inner.SetBookmarkAsync(bookId, pageNumber, bookmarked, ct);
        public Task<IReadOnlyList<EpubBookmark>> GetEpubBookmarksAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetEpubBookmarksAsync(bookId, ct); }
        public Task SetEpubBookmarkAsync(EpubBookmark bookmark, bool bookmarked, CancellationToken ct = default) => inner.SetEpubBookmarkAsync(bookmark, bookmarked, ct);
        public Task<IReadOnlyList<FragmentComment>> GetFragmentCommentsAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetFragmentCommentsAsync(bookId, ct); }
        public Task SaveFragmentCommentAsync(FragmentComment comment, CancellationToken ct = default) => inner.SaveFragmentCommentAsync(comment, ct);
        public Task DeleteFragmentCommentAsync(string bookId, string commentId, CancellationToken ct = default) => inner.DeleteFragmentCommentAsync(bookId, commentId, ct);
        public Task<IReadOnlyList<TextHighlight>> GetTextHighlightsAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetTextHighlightsAsync(bookId, ct); }
        public Task SaveTextHighlightAsync(TextHighlight highlight, CancellationToken ct = default) => inner.SaveTextHighlightAsync(highlight, ct);
        public Task DeleteTextHighlightAsync(string bookId, string highlightId, CancellationToken ct = default) => inner.DeleteTextHighlightAsync(bookId, highlightId, ct);
        public Task<IReadOnlyList<PdfPageDrawing>> GetPdfDrawingsAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetPdfDrawingsAsync(bookId, ct); }
        public Task<PdfPageDrawing?> GetPdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default) => inner.GetPdfPageDrawingAsync(bookId, pageNumber, ct);
        public Task SavePdfPageDrawingAsync(PdfPageDrawing drawing, CancellationToken ct = default) => inner.SavePdfPageDrawingAsync(drawing, ct);
        public Task DeletePdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default) => inner.DeletePdfPageDrawingAsync(bookId, pageNumber, ct);
        public Task<BookReaderPreferences?> GetReaderPreferencesAsync(string bookId, CancellationToken ct = default) { PerBookChildQueryCount++; return inner.GetReaderPreferencesAsync(bookId, ct); }
        public Task SaveReaderPreferencesAsync(BookReaderPreferences preferences, CancellationToken ct = default) => inner.SaveReaderPreferencesAsync(preferences, ct);
        public Task DeleteReaderPreferencesAsync(string bookId, CancellationToken ct = default) => inner.DeleteReaderPreferencesAsync(bookId, ct);
        public Task<BackupImportResult> MergeBackupAsync(LibraryBackup backup, CancellationToken ct = default) => inner.MergeBackupAsync(backup, ct);
        public Task DeleteBookAsync(string bookId, CancellationToken ct = default) => inner.DeleteBookAsync(bookId, ct);
        public Task<BookItem?> GetBookByIdAsync(string bookId, CancellationToken ct = default) => inner.GetBookByIdAsync(bookId, ct);
        public Task UpdateDetailsAsync(string bookId, string title, string? series, bool titleEdited, bool seriesEdited, CancellationToken ct = default) => inner.UpdateDetailsAsync(bookId, title, series, titleEdited, seriesEdited, ct);
        public Task UpdateSeriesAsync(IReadOnlyCollection<string> bookIds, string? series, CancellationToken ct = default) => inner.UpdateSeriesAsync(bookIds, series, ct);
        public Task UpdateTagsAsync(string bookId, string? tags, bool editedManually, CancellationToken ct = default) => inner.UpdateTagsAsync(bookId, tags, editedManually, ct);
        public Task UpdateDocumentMetadataAsync(string bookId, DocumentMetadataEdit metadata, CancellationToken ct = default) => inner.UpdateDocumentMetadataAsync(bookId, metadata, ct);
        public Task SetReadingStatusAsync(string bookId, ReadingStatus status, int page, CancellationToken ct = default) => inner.SetReadingStatusAsync(bookId, status, page, ct);
        public Task RelocateBookAsync(string bookId, string filePath, CancellationToken ct = default) => inner.RelocateBookAsync(bookId, filePath, ct);
        public Task UpdateCoverResultAsync(string bookId, string? coverPath, int pageCount, string? error, string? expectedPath = null, CancellationToken ct = default) => inner.UpdateCoverResultAsync(bookId, coverPath, pageCount, error, expectedPath, ct);
        public Task UpdateFingerprintAsync(string bookId, string fingerprint, string expectedPath, CancellationToken ct = default) => inner.UpdateFingerprintAsync(bookId, fingerprint, expectedPath, ct);

        public Task<IReadOnlyList<BookBookmark>> GetAllBookBookmarksAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllBookBookmarksAsync(ct); }
        public Task<IReadOnlyList<EpubBookmark>> GetAllEpubBookmarksAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllEpubBookmarksAsync(ct); }
        public Task<IReadOnlyList<FragmentComment>> GetAllFragmentCommentsAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllFragmentCommentsAsync(ct); }
        public Task<IReadOnlyList<TextHighlight>> GetAllTextHighlightsAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllTextHighlightsAsync(ct); }
        public Task<IReadOnlyList<PdfPageDrawing>> GetAllPdfDrawingsAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllPdfDrawingsAsync(ct); }
        public Task<IReadOnlyList<BookReaderPreferences>> GetAllReaderPreferencesAsync(CancellationToken ct = default) { BulkChildQueryCount++; return inner.GetAllReaderPreferencesAsync(ct); }
    }
}
