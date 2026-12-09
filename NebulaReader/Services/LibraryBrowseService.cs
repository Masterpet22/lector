using NebulaReader.Models;

namespace NebulaReader.Services;

public enum LibraryGrouping { Series, Tags, Documents }

public enum LibrarySortOrder
{
    Title = 0,
    LastRead = 1,
    DateAdded = 2,
    Progress = 3,
    Author = 4,
    PageCount = 5
}

public sealed record TagFilterOption(string Label, string? Tag = null, bool WithoutTags = false);

public sealed record ShelfFilterOption(string Label, string? Shelf = null);

public sealed record LibraryBrowseResult(IReadOnlyList<LibraryGroupBucket<BookItem>> Groups, string? ActiveGroupKey);

/// <summary>Consultas de presentación, filtros, ordenación, favoritos y estanterías que conservan la identidad de los libros.</summary>
public static class LibraryBrowseService
{
    public static IReadOnlyList<string> DefaultShelfPresets { get; } = ["Por leer", "Estudio", "Terminados"];

    public static TagFilterOption AllTags { get; } = new("Todas las etiquetas");
    public static TagFilterOption Untagged { get; } = new("Sin etiquetas", WithoutTags: true);
    public static ShelfFilterOption AllShelves { get; } = new("Todas las estanterías");

    public static string GetSortLabel(LibrarySortOrder order) => order switch
    {
        LibrarySortOrder.LastRead => "Última lectura",
        LibrarySortOrder.DateAdded => "Añadidos recientemente",
        LibrarySortOrder.Progress => "Progreso (%)",
        LibrarySortOrder.Author => "Autor",
        LibrarySortOrder.PageCount => "Páginas",
        _ => "Título (A–Z)"
    };

    public static LibraryBrowseResult Browse(IEnumerable<BookItem> books, string? activeGroupKey = null,
        string? searchText = null, BookFormat? format = null, ReadingStatus? status = null,
        string? tag = null, bool withoutTags = false, LibraryGrouping grouping = LibraryGrouping.Series,
        bool favoritesOnly = false, string? shelf = null,
        LibrarySortOrder sortOrder = LibrarySortOrder.Title, bool sortDescending = false)
    {
        var source = books.ToArray();
        var visible = FilterGroups(source, searchText, format, status, tag, withoutTags, grouping,
            favoritesOnly, shelf, sortOrder, sortDescending);
        bool ContainsActiveGroup(IEnumerable<LibraryGroupBucket<BookItem>> groups) => groups.Any(group =>
            group.IsGroup && string.Equals(group.Key, activeGroupKey, StringComparison.OrdinalIgnoreCase));
        // Una búsqueda puede ocultar un grupo existente; una edición o eliminación puede deshacerlo.
        var activeExists = activeGroupKey != null && (ContainsActiveGroup(visible) ||
            ContainsActiveGroup(FilterGroups(source, grouping: grouping)));
        return new(visible, activeExists ? activeGroupKey : null);
    }

    public static IReadOnlyList<string> GetTags(BookItem book) => (book.Tags ?? string.Empty)
        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> GetShelves(BookItem book) => (book.Shelf ?? string.Empty)
        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string? NormalizeShelves(IEnumerable<string>? shelves)
    {
        if (shelves == null) return null;
        var clean = shelves
            .SelectMany(s => (s ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => DefaultShelfPresets.FirstOrDefault(p => string.Equals(p, s, StringComparison.OrdinalIgnoreCase)) ?? s)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, NaturalSortComparer.Instance)
            .ToArray();
        return clean.Length == 0 ? null : string.Join(", ", clean);
    }

    public static IReadOnlyList<TagFilterOption> GetTagOptions(IEnumerable<BookItem> books,
        TagFilterOption? selected = null)
    {
        var options = new List<TagFilterOption> { AllTags, Untagged };
        options.AddRange(books.SelectMany(GetTags).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, NaturalSortComparer.Instance)
            .Select(tag => selected?.Tag != null && string.Equals(selected.Tag, tag, StringComparison.OrdinalIgnoreCase)
                ? selected : new TagFilterOption($"Etiqueta: {tag}", tag)));
        // Conservar el filtro activo si una edición elimina su última coincidencia.
        if (selected?.Tag != null && !options.Contains(selected)) options.Add(selected);
        return options;
    }

    public static IReadOnlyList<ShelfFilterOption> GetShelfOptions(IEnumerable<BookItem> books,
        ShelfFilterOption? selected = null)
    {
        var options = new List<ShelfFilterOption> { AllShelves };
        var existing = books.SelectMany(GetShelves)
            .Concat(DefaultShelfPresets)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, NaturalSortComparer.Instance);
        foreach (var shelf in existing)
        {
            options.Add(selected?.Shelf != null && string.Equals(selected.Shelf, shelf, StringComparison.OrdinalIgnoreCase)
                ? selected
                : new ShelfFilterOption(shelf, shelf));
        }
        if (selected?.Shelf != null && !options.Contains(selected)) options.Add(selected);
        return options;
    }

    public static IReadOnlyList<LibraryGroupBucket<BookItem>> FilterGroups(
        IEnumerable<BookItem> books, string? searchText = null,
        BookFormat? format = null, ReadingStatus? status = null,
        string? tag = null, bool withoutTags = false, LibraryGrouping grouping = LibraryGrouping.Series,
        bool favoritesOnly = false, string? shelf = null,
        LibrarySortOrder sortOrder = LibrarySortOrder.Title, bool sortDescending = false)
    {
        var query = searchText?.Trim() ?? string.Empty;
        var shelfFilter = shelf?.Trim();
        // Agrupar antes de filtrar conserva la serie aunque solo coincida un volumen.
        var source = books.DistinctBy(book => book.Id).ToList();
        IReadOnlyList<LibraryGroupBucket<BookItem>> groups = grouping switch
        {
            LibraryGrouping.Tags => BuildTagGroups(source),
            LibraryGrouping.Documents => source.OrderBy(book => book.Title, NaturalSortComparer.Instance)
                .ThenBy(book => book.Id, StringComparer.Ordinal)
                .Select(book => new LibraryGroupBucket<BookItem>(false, book.Title, [book], GetTags(book))).ToList(),
            _ => BookMetadataExtractor.BuildLibraryGroups(source, b => b.Title, b => b.SeriesName, b => b.Tags)
        };

        var filtered = groups.Select(group => group with
        {
            Items = SortBooks(group.Items.Where(book =>
                (!format.HasValue || book.Format == format.Value) &&
                (!status.HasValue || book.Status == status.Value) &&
                (!favoritesOnly || book.IsFavorite) &&
                (string.IsNullOrWhiteSpace(shelfFilter) || GetShelves(book).Contains(shelfFilter, StringComparer.OrdinalIgnoreCase)) &&
                (!withoutTags || GetTags(book).Count == 0) &&
                (string.IsNullOrWhiteSpace(tag) || GetTags(book).Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase)) &&
                (query.Length == 0 || Contains(book.Title, query) ||
                    Contains(book.SeriesName, query) || Contains(book.Tags, query) ||
                    Contains(book.Author, query) || Contains(book.Shelf, query) ||
                    (group.IsGroup && Contains(group.DisplayName, query)))), sortOrder, sortDescending).ToList()
        })
        .Where(group => group.Items.Count > 0)
        .Select(group => group with
        {
            CommonTags = group.Items.SelectMany(GetTags)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList()
        }).ToList();

        return SortBuckets(filtered, sortOrder, sortDescending);
    }

    private static IEnumerable<BookItem> SortBooks(IEnumerable<BookItem> items, LibrarySortOrder order, bool descending)
    {
        IOrderedEnumerable<BookItem> ordered = order switch
        {
            LibrarySortOrder.LastRead => descending
                ? items.OrderByDescending(b => b.LastReadAtUtc ?? DateTime.MinValue)
                : items.OrderBy(b => b.LastReadAtUtc.HasValue ? 0 : 1).ThenBy(b => b.LastReadAtUtc ?? DateTime.MaxValue),
            LibrarySortOrder.DateAdded => descending
                ? items.OrderByDescending(b => b.AddedAtUtc)
                : items.OrderBy(b => b.AddedAtUtc),
            LibrarySortOrder.Progress => descending
                ? items.OrderByDescending(GetProgress)
                : items.OrderBy(GetProgress),
            LibrarySortOrder.Author => descending
                ? items.OrderBy(b => string.IsNullOrWhiteSpace(b.Author) ? 1 : 0)
                    .ThenByDescending(b => b.Author ?? string.Empty, NaturalSortComparer.Instance)
                : items.OrderBy(b => string.IsNullOrWhiteSpace(b.Author) ? 1 : 0)
                    .ThenBy(b => b.Author ?? string.Empty, NaturalSortComparer.Instance),
            LibrarySortOrder.PageCount => descending
                ? items.OrderByDescending(b => b.TotalPages)
                : items.OrderBy(b => b.TotalPages),
            _ => descending
                ? items.OrderByDescending(b => b.Title, NaturalSortComparer.Instance)
                : items.OrderBy(b => b.Title, NaturalSortComparer.Instance)
        };

        return ordered.ThenBy(b => b.Title, NaturalSortComparer.Instance).ThenBy(b => b.Id, StringComparer.Ordinal);
    }

    private static List<LibraryGroupBucket<BookItem>> SortBuckets(
        List<LibraryGroupBucket<BookItem>> buckets,
        LibrarySortOrder order,
        bool descending)
    {
        IOrderedEnumerable<LibraryGroupBucket<BookItem>> ordered = order switch
        {
            LibrarySortOrder.LastRead => descending
                ? buckets.OrderByDescending(g => g.Items.Max(b => b.LastReadAtUtc ?? DateTime.MinValue))
                : buckets.OrderBy(g => g.Items.Any(b => b.LastReadAtUtc.HasValue) ? 0 : 1)
                    .ThenBy(g => g.Items.Max(b => b.LastReadAtUtc ?? DateTime.MaxValue)),
            LibrarySortOrder.DateAdded => descending
                ? buckets.OrderByDescending(g => g.Items.Max(b => b.AddedAtUtc))
                : buckets.OrderBy(g => g.Items.Min(b => b.AddedAtUtc)),
            LibrarySortOrder.Progress => descending
                ? buckets.OrderByDescending(g => g.Items.Average(GetProgress))
                : buckets.OrderBy(g => g.Items.Average(GetProgress)),
            LibrarySortOrder.Author => descending
                ? buckets.OrderBy(g => string.IsNullOrWhiteSpace(GetGroupAuthor(g)) ? 1 : 0)
                    .ThenByDescending(GetGroupAuthor, NaturalSortComparer.Instance)
                : buckets.OrderBy(g => string.IsNullOrWhiteSpace(GetGroupAuthor(g)) ? 1 : 0)
                    .ThenBy(GetGroupAuthor, NaturalSortComparer.Instance),
            LibrarySortOrder.PageCount => descending
                ? buckets.OrderByDescending(g => g.Items.Sum(b => b.TotalPages))
                : buckets.OrderBy(g => g.Items.Sum(b => b.TotalPages)),
            _ => descending
                ? buckets.OrderByDescending(g => g.DisplayName, NaturalSortComparer.Instance)
                : buckets.OrderBy(g => g.DisplayName, NaturalSortComparer.Instance)
        };

        return ordered.ThenBy(g => g.DisplayName, NaturalSortComparer.Instance).ToList();
    }

    private static string GetGroupAuthor(LibraryGroupBucket<BookItem> group) =>
        group.Items.Select(b => b.Author).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty;

    private static IReadOnlyList<LibraryGroupBucket<BookItem>> BuildTagGroups(IEnumerable<BookItem> books)
    {
        var groups = new Dictionary<string, List<BookItem>>(StringComparer.OrdinalIgnoreCase);
        var untagged = new List<BookItem>();
        foreach (var book in books.OrderBy(book => book.Title, NaturalSortComparer.Instance)
                     .ThenBy(book => book.Id, StringComparer.Ordinal))
        {
            var tags = GetTags(book);
            if (tags.Count == 0) untagged.Add(book);
            foreach (var tag in tags)
            {
                if (!groups.TryGetValue(tag, out var items)) groups[tag] = items = new();
                items.Add(book);
            }
        }
        var buckets = groups.OrderBy(pair => pair.Key, NaturalSortComparer.Instance)
            .Select(pair => new LibraryGroupBucket<BookItem>(true, pair.Key, pair.Value, [pair.Key])
            { Key = $"tag:{pair.Key}" }).ToList();
        if (untagged.Count > 0)
            buckets.Add(new(true, "Sin etiquetas", untagged, []) { Key = "untagged:" });
        return buckets;
    }

    public static IReadOnlyList<BookItem> GetContinueReading(IEnumerable<BookItem> books) => books
        .Where(book => book.Status == ReadingStatus.Reading &&
            (book.Format == BookFormat.Epub || book.TotalPages <= 0 || book.CurrentPage < book.TotalPages))
        .OrderByDescending(book => book.LastReadAtUtc)
        .ThenBy(book => book.Title, NaturalSortComparer.Instance)
        .ThenBy(book => book.Id, StringComparer.Ordinal)
        .ToList();

    public static IReadOnlyList<BookItem> GetRecentlyAdded(IEnumerable<BookItem> books, int maxCount = 6) => books
        .OrderByDescending(book => book.AddedAtUtc)
        .ThenBy(book => book.Title, NaturalSortComparer.Instance)
        .ThenBy(book => book.Id, StringComparer.Ordinal)
        .Take(Math.Max(1, maxCount))
        .ToList();

    public static IReadOnlyList<BookItem> GetFavorites(IEnumerable<BookItem> books) => books
        .Where(book => book.IsFavorite)
        .OrderByDescending(book => book.LastReadAtUtc ?? DateTime.MinValue)
        .ThenBy(book => book.Title, NaturalSortComparer.Instance)
        .ThenBy(book => book.Id, StringComparer.Ordinal)
        .ToList();

    public static double GetProgress(BookItem book) => book.TotalPages > 0
        ? book.Format == BookFormat.Epub
            ? Math.Clamp((Math.Clamp(book.CurrentPage, 1, book.TotalPages) - 1 +
                Math.Clamp(book.EpubScrollFraction, 0, 1)) / book.TotalPages, 0, 1)
            : Math.Clamp((double)book.CurrentPage / book.TotalPages, 0, 1)
        : 0;

    public static string GetProgressText(BookItem book) => book.TotalPages > 0
        ? $"{(book.Format == BookFormat.Epub ? "Cap." : "Pág.")} {Math.Clamp(book.CurrentPage, 1, book.TotalPages)}/{book.TotalPages} · {GetProgress(book):P0}"
        : $"{(book.Format == BookFormat.Epub ? "Cap." : "Pág.")} {Math.Max(1, book.CurrentPage)} · Total desconocido";

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}
