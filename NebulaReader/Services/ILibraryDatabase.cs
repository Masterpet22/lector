using NebulaReader.Models;

namespace NebulaReader.Services;

/// <summary>
/// Contrato de persistencia SQLite para la biblioteca local y el progreso de lectura.
/// </summary>
public interface ILibraryDatabase
{
    Task<IReadOnlyList<BookItem>> GetBooksAsync(CancellationToken ct = default);
    Task<BookItem?> GetBookByPathAsync(string filePath, CancellationToken ct = default);
    Task SaveBookAsync(BookItem book, CancellationToken ct = default);
    Task UpdateBookMetadataAsync(BookItem book, CancellationToken ct = default);
    Task ClearCoverCacheReferencesAsync(CancellationToken ct = default);
    Task UpdateProgressAsync(ReadingProgress progress, CancellationToken ct = default);
    void UpdateProgressSynchronously(ReadingProgress progress) => UpdateProgressAsync(progress).GetAwaiter().GetResult();
    Task<IReadOnlyList<int>> GetBookmarkedPagesAsync(string bookId, CancellationToken ct = default);
    Task SetBookmarkAsync(string bookId, int pageNumber, bool bookmarked, CancellationToken ct = default);
    Task<IReadOnlyList<EpubBookmark>> GetEpubBookmarksAsync(string bookId, CancellationToken ct = default);
    Task SetEpubBookmarkAsync(EpubBookmark bookmark, bool bookmarked, CancellationToken ct = default);
    Task<IReadOnlyList<FragmentComment>> GetFragmentCommentsAsync(string bookId, CancellationToken ct = default);
    Task SaveFragmentCommentAsync(FragmentComment comment, CancellationToken ct = default);
    Task DeleteFragmentCommentAsync(string bookId, string commentId, CancellationToken ct = default);
    Task<IReadOnlyList<TextHighlight>> GetTextHighlightsAsync(string bookId, CancellationToken ct = default);
    Task SaveTextHighlightAsync(TextHighlight highlight, CancellationToken ct = default);
    Task DeleteTextHighlightAsync(string bookId, string highlightId, CancellationToken ct = default);
    Task<IReadOnlyList<PdfPageDrawing>> GetPdfDrawingsAsync(string bookId, CancellationToken ct = default);
    Task<PdfPageDrawing?> GetPdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default);
    Task SavePdfPageDrawingAsync(PdfPageDrawing drawing, CancellationToken ct = default);
    Task DeletePdfPageDrawingAsync(string bookId, int pageNumber, CancellationToken ct = default);
    Task<BookReaderPreferences?> GetReaderPreferencesAsync(string bookId, CancellationToken ct = default);
    Task SaveReaderPreferencesAsync(BookReaderPreferences preferences, CancellationToken ct = default);
    Task DeleteReaderPreferencesAsync(string bookId, CancellationToken ct = default);
    Task<BackupImportResult> MergeBackupAsync(LibraryBackup backup, CancellationToken ct = default);
    Task DeleteBookAsync(string bookId, CancellationToken ct = default);
    Task<BookItem?> GetBookByIdAsync(string bookId, CancellationToken ct = default);
    Task UpdateDetailsAsync(string bookId, string title, string? series, bool titleEdited, bool seriesEdited, CancellationToken ct = default);
    Task UpdateSeriesAsync(IReadOnlyCollection<string> bookIds, string? series, CancellationToken ct = default);
    Task UpdateTagsAsync(string bookId, string? tags, bool editedManually, CancellationToken ct = default);
    Task SetFavoriteAsync(string bookId, bool isFavorite, CancellationToken ct = default) => Task.CompletedTask;
    Task UpdateShelfAsync(string bookId, string? shelf, CancellationToken ct = default) => Task.CompletedTask;
    Task SaveReadingSessionAsync(ReadingSession session, CancellationToken ct = default) => Task.CompletedTask;
    Task<IReadOnlyList<ReadingSession>> GetReadingSessionsAsync(string? bookId = null, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ReadingSession>>(Array.Empty<ReadingSession>());
    Task UpdateDocumentMetadataAsync(string bookId, DocumentMetadataEdit metadata, CancellationToken ct = default);
    Task SetReadingStatusAsync(string bookId, ReadingStatus status, int page, CancellationToken ct = default);
    Task RelocateBookAsync(string bookId, string filePath, CancellationToken ct = default);
    Task UpdateCoverResultAsync(string bookId, string? coverPath, int pageCount, string? error, string? expectedPath = null, CancellationToken ct = default);
    Task UpdateFingerprintAsync(string bookId, string fingerprint, string expectedPath, CancellationToken ct = default);
    Task<IReadOnlyList<BookBookmark>> GetAllBookBookmarksAsync(CancellationToken ct = default);
    Task<IReadOnlyList<EpubBookmark>> GetAllEpubBookmarksAsync(CancellationToken ct = default);
    Task<IReadOnlyList<FragmentComment>> GetAllFragmentCommentsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<TextHighlight>> GetAllTextHighlightsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<PdfPageDrawing>> GetAllPdfDrawingsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<BookReaderPreferences>> GetAllReaderPreferencesAsync(CancellationToken ct = default);
}

