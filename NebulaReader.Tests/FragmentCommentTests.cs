using System.Text.Json.Nodes;
using NebulaReader.Models;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public class FragmentCommentTests
{
    [Fact]
    public async Task TwoNotesPerLocationSurviveBackupEditDeleteAndLegacyImport()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"nebula_notes_{Guid.NewGuid():N}.db3");
        var targetPath = Path.Combine(Path.GetTempPath(), $"nebula_notes_{Guid.NewGuid():N}.db3");
        var oldPath = Path.Combine(Path.GetTempPath(), $"nebula_notes_{Guid.NewGuid():N}.db3");
        LibraryDatabase? source = null;
        LibraryDatabase? target = null;
        LibraryDatabase? old = null;
        try
        {
            source = new LibraryDatabase(sourcePath);
            var epub = new BookItem { Title = "Libro", FilePath = "book.epub", Format = BookFormat.Epub,
                TotalPages = 2 };
            var pdf = new BookItem { Title = "PDF", FilePath = "book.pdf", Format = BookFormat.Pdf,
                TotalPages = 3 };
            await source.SaveBookAsync(epub);
            await source.SaveBookAsync(pdf);
            await source.SetEpubBookmarkAsync(new EpubBookmark { Id = EpubBookmark.CreateId(epub.Id, "one.xhtml", 4),
                BookId = epub.Id, SpinePath = "one.xhtml", TextOffset = 4 }, true);
            await source.SetBookmarkAsync(pdf.Id, 2, true);

            var first = new FragmentComment { BookId = epub.Id, Format = BookFormat.Epub,
                SpinePath = "one.xhtml", PageNumber = 1, TextOffset = 4,
                Quote = "primera", AnchorText = "primera", Prefix = "La ", Suffix = " línea",
                Comment = "Nota 1" };
            var second = new FragmentComment { BookId = epub.Id, Format = BookFormat.Epub,
                SpinePath = "one.xhtml", PageNumber = 1, TextOffset = 4,
                Quote = "primera", AnchorText = "primera", Comment = "Nota 2" };
            var pdfNote = new FragmentComment { BookId = pdf.Id, Format = BookFormat.Pdf,
                PageNumber = 2, TextOffset = 10, Quote = "color", AnchorText = "color",
                Comment = "Ver imagen", PdfLeft = 10, PdfBottom = 20, PdfRight = 90, PdfTop = 40 };
            await source.SaveFragmentCommentAsync(first);
            await source.SaveFragmentCommentAsync(second);
            await source.SaveFragmentCommentAsync(pdfNote);
            first.Comment = "Editada";
            await source.SaveFragmentCommentAsync(first);
            Assert.Equal(2, (await source.GetFragmentCommentsAsync(epub.Id)).Count);

            using var stream = new MemoryStream();
            await new LibraryBackupService(source).ExportAsync(stream);
            stream.Position = 0;
            target = new LibraryDatabase(targetPath);
            await new LibraryBackupService(target).ImportAsync(stream);
            Assert.Equal(2, (await target.GetFragmentCommentsAsync(epub.Id)).Count);
            Assert.Equal("Editada", (await target.GetFragmentCommentsAsync(epub.Id))
                .Single(note => note.Id == first.Id).Comment);
            Assert.Equal(10, (await target.GetFragmentCommentsAsync(pdf.Id)).Single().PdfLeft);
            Assert.Single(await target.GetEpubBookmarksAsync(epub.Id));
            Assert.Equal([2], await target.GetBookmarkedPagesAsync(pdf.Id));
            stream.Position = 0;
            await new LibraryBackupService(target).ImportAsync(stream);
            Assert.Equal(2, (await target.GetFragmentCommentsAsync(epub.Id)).Count);

            await target.DeleteFragmentCommentAsync(epub.Id, first.Id);
            Assert.Single(await target.GetFragmentCommentsAsync(epub.Id));
            await target.DeleteBookAsync(epub.Id);
            Assert.Empty(await target.GetFragmentCommentsAsync(epub.Id));
            Assert.Single(await target.GetFragmentCommentsAsync(pdf.Id));

            stream.Position = 0;
            var legacy = JsonNode.Parse(stream)!.AsObject();
            foreach (var book in legacy["books"]!.AsArray()) book!.AsObject().Remove("fragmentComments");
            using var legacyStream = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy));
            old = new LibraryDatabase(oldPath);
            await new LibraryBackupService(old).ImportAsync(legacyStream);
            Assert.Empty(await old.GetFragmentCommentsAsync(epub.Id));
            Assert.Single(await old.GetEpubBookmarksAsync(epub.Id));
            Assert.Equal([2], await old.GetBookmarkedPagesAsync(pdf.Id));
        }
        finally
        {
            if (source != null) await source.CloseAsync();
            if (target != null) await target.CloseAsync();
            if (old != null) await old.CloseAsync();
            File.Delete(sourcePath); File.Delete(targetPath); File.Delete(oldPath);
        }
    }

    [Fact]
    public void AnchorFindsMovedQuoteAndRejectsAmbiguousOrMissingText()
    {
        var note = new FragmentComment { TextOffset = 4, Quote = "pasaje", AnchorText = "pasaje",
            Prefix = "uno ", Suffix = " final" };
        Assert.Equal(4, FragmentCommentAnchor.Locate("uno pasaje final", note));
        Assert.Equal(13, FragmentCommentAnchor.Locate("prefacio uno pasaje final", note));
        Assert.Null(FragmentCommentAnchor.Locate("pasaje / pasaje", new FragmentComment
        { TextOffset = 99, Quote = "pasaje", AnchorText = "pasaje" }));
        Assert.Null(FragmentCommentAnchor.Locate("texto cambiado", note));
    }
}
