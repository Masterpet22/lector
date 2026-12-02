using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class EpubPersistenceTests
{
    [Fact]
    public async Task LocationAndBookmarksSurviveBackupRestore()
    {
        var firstPath = Path.Combine(Path.GetTempPath(), $"nebula_epub_{Guid.NewGuid():N}.db3");
        var secondPath = Path.Combine(Path.GetTempPath(), $"nebula_epub_{Guid.NewGuid():N}.db3");
        try
        {
            var database = new LibraryDatabase(firstPath);
            var book = new BookItem { Title = "Novela", FilePath = "novela.epub", Format = BookFormat.Epub,
                TotalPages = 3 };
            await database.SaveBookAsync(book);
            await database.UpdateProgressAsync(new ReadingProgress { BookId = book.Id, CurrentPage = 2,
                TotalPages = 3, EpubSpinePath = "OEBPS/chapter2.xhtml", EpubTextOffset = 512,
                EpubScrollFraction = .41 });
            var mark = new EpubBookmark { BookId = book.Id, SpinePath = "OEBPS/chapter2.xhtml",
                TextOffset = 400, ScrollFraction = .32 };
            mark.Id = EpubBookmark.CreateId(mark.BookId, mark.SpinePath, mark.TextOffset);
            await database.SetEpubBookmarkAsync(mark, true);

            using var backup = new MemoryStream();
            await new LibraryBackupService(database).ExportAsync(backup);
            backup.Position = 0;
            var restored = new LibraryDatabase(secondPath);
            await new LibraryBackupService(restored).ImportAsync(backup);
            var saved = await restored.GetBookByIdAsync(book.Id);
            Assert.NotNull(saved);
            Assert.Equal(BookFormat.Epub, saved.Format);
            Assert.Equal("OEBPS/chapter2.xhtml", saved.EpubSpinePath);
            Assert.Equal(512, saved.EpubTextOffset);
            Assert.Equal(.41, saved.EpubScrollFraction);
            var savedMark = Assert.Single(await restored.GetEpubBookmarksAsync(book.Id));
            Assert.Equal(400, savedMark.TextOffset);
        }
        finally
        {
            try { File.Delete(firstPath); } catch (IOException) { }
            try { File.Delete(secondPath); } catch (IOException) { }
        }
    }
}
