using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.Input;
using NebulaReader.Services;
using SkiaSharp;

namespace NebulaReader.ViewModels;

/// <summary>
/// Navegación auxiliar del lector: marcadores de página y cuadrícula de miniaturas con caché LRU por sesión.
/// </summary>
public partial class ReaderViewModel
{
    private const int ThumbnailMaxDimensionPx = 240;

    private readonly HashSet<int> _bookmarkedPages = new();
    private readonly SemaphoreSlim _thumbnailGate = new(2, 2);
    private readonly ThumbnailLruCache _thumbnailCache = new();
    private readonly ConcurrentDictionary<long, Task<Stream>> _thumbnailTasks = new();
    private CancellationTokenSource? _thumbnailCts;
    private long _nextThumbnailTaskId;
    private int _lastNavigationPage;

    [RelayCommand]
    private async Task ToggleCurrentPageBookmarkAsync()
    {
        var book = CurrentBook;
        if (book == null || TotalPages <= 0) return;
        var page = CurrentPageIndex + 1;
        var add = !_bookmarkedPages.Contains(page);
        await _libraryService.SetBookmarkAsync(book.Id, page, add);
        if (CurrentBook?.Id != book.Id) return;
        if (add) _bookmarkedPages.Add(page);
        else _bookmarkedPages.Remove(page);
        RefreshBookmarkItems();
        UpdateNavigationSelection();
    }

    [RelayCommand]
    private void ShowBookmarks()
    {
        CloseReadingOptions();
        CloseNavigationOverlay();
        IsBookmarkListVisible = true;
        IsNavigationOverlayVisible = true;
    }

    [RelayCommand]
    private void ShowOutline()
    {
        if (!HasPdfOutline) return;
        CloseReadingOptions();
        CloseNavigationOverlay();
        IsOutlineListVisible = true;
        IsNavigationOverlayVisible = true;
    }

    [RelayCommand]
    private void ShowThumbnails()
    {
        if (CurrentBook == null || _bookSource == null || TotalPages <= 0) return;
        CloseReadingOptions();
        CloseNavigationOverlay();
        var source = _bookSource;
        var session = new CancellationTokenSource();
        _thumbnailCts = session;
        for (var page = 1; page <= TotalPages; page++)
        {
            var pageIndex = page - 1;
            ThumbnailPages.Add(new PageNavigationItem
            {
                PageNumber = page,
                IsCurrent = pageIndex == CurrentPageIndex,
                IsBookmarked = _bookmarkedPages.Contains(page),
                ThumbnailSource = ImageSource.FromStream(ct => TrackThumbnailAsync(source, pageIndex, session.Token, ct))
            });
        }
        IsThumbnailGridVisible = true;
        IsNavigationOverlayVisible = true;
    }

    [RelayCommand]
    private void CloseNavigationOverlay()
    {
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
        IsNavigationOverlayVisible = false;
        IsThumbnailGridVisible = false;
        IsBookmarkListVisible = false;
        IsOutlineListVisible = false;
        ThumbnailPages.Clear();
    }

    private async Task CloseNavigationOverlayAsync()
    {
        CloseNavigationOverlay();
        await Task.WhenAll(_thumbnailTasks.Values.ToArray());
    }

    private Task<Stream> TrackThumbnailAsync(IBookSource source, int pageIndex, CancellationToken sessionToken, CancellationToken imageToken)
    {
        var id = Interlocked.Increment(ref _nextThumbnailTaskId);
        var task = GenerateThumbnailAsync(source, pageIndex, sessionToken, imageToken);
        _thumbnailTasks[id] = task;
        _ = task.ContinueWith(completed => { _thumbnailTasks.TryRemove(id, out var ignored); }, TaskScheduler.Default);
        return task;
    }

    private async Task<Stream> GenerateThumbnailAsync(IBookSource source, int pageIndex, CancellationToken sessionToken, CancellationToken imageToken)
    {
        if (_thumbnailCache.TryGet(pageIndex, out var cachedBytes))
        {
            return new MemoryStream(cachedBytes, writable: false);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, imageToken);
        var ct = linked.Token;
        var entered = false;
        try
        {
            await _thumbnailGate.WaitAsync(ct);
            entered = true;
            ct.ThrowIfCancellationRequested();
            if (_thumbnailCache.TryGet(pageIndex, out cachedBytes))
            {
                return new MemoryStream(cachedBytes, writable: false);
            }
            SKBitmap? bitmap;
            if (source is ISkiaBookSource skiaSource)
                bitmap = await skiaSource.GetPageBitmapAsync(pageIndex, ThumbnailMaxDimensionPx, ct);
            else
            {
                await using var stream = await source.GetPageStreamAsync(pageIndex, ct);
                bitmap = await Task.Run(() => DecodeAndScaleSafe(stream, ThumbnailMaxDimensionPx), ct);
            }
            using (bitmap)
            {
                ct.ThrowIfCancellationRequested();
                if (bitmap == null) return new MemoryStream();
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, 75);
                if (data == null) return new MemoryStream();
                var bytes = data.ToArray();
                _thumbnailCache.Set(pageIndex, bytes);
                return new MemoryStream(bytes, writable: false);
            }
        }
        catch (OperationCanceledException)
        {
            return new MemoryStream();
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
            return new MemoryStream();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"No se pudo generar la miniatura de la página {pageIndex + 1}: {ex}");
            return new MemoryStream();
        }
        finally
        {
            if (entered) _thumbnailGate.Release();
        }
    }

    public void RemoveBookmarkFromState(int pageNumber)
    {
        if (_bookmarkedPages.Remove(pageNumber))
        {
            RefreshBookmarkItems();
            UpdateNavigationSelection();
        }
    }

    private async Task LoadPdfOutlineInBackgroundAsync(Models.BookItem book, CancellationToken ct)
    {
        try
        {
            var items = await PdfTextExtractor.ExtractOutlineAsync(book.FilePath, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || AppLifetime.IsShuttingDown || CurrentBook?.Id != book.Id) return;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (ct.IsCancellationRequested || AppLifetime.IsShuttingDown || CurrentBook?.Id != book.Id) return;
                OutlineItems.Clear();
                foreach (var item in items)
                {
                    OutlineItems.Add(item);
                }
                OnPropertyChanged(nameof(HasPdfOutline));
            });
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void RefreshBookmarkItems()
    {
        BookmarkPages.Clear();
        foreach (var page in _bookmarkedPages.Order())
            BookmarkPages.Add(new PageNavigationItem { PageNumber = page, IsCurrent = page == CurrentPageIndex + 1, IsBookmarked = true });
        OnPropertyChanged(nameof(HasBookmarks));
        UpdateNavigationSelection();
    }

    private void UpdateNavigationSelection()
    {
        var page = CurrentPageIndex + 1;
        IsCurrentPageBookmarked = _bookmarkedPages.Contains(page);
        OnPropertyChanged(nameof(BookmarkButtonLabel));
        if (_lastNavigationPage > 0 && _lastNavigationPage <= ThumbnailPages.Count)
            ThumbnailPages[_lastNavigationPage - 1].IsCurrent = false;
        if (page > 0 && page <= ThumbnailPages.Count)
        {
            ThumbnailPages[page - 1].IsCurrent = true;
            ThumbnailPages[page - 1].IsBookmarked = IsCurrentPageBookmarked;
        }
        _lastNavigationPage = page;
        foreach (var item in BookmarkPages)
            item.IsCurrent = item.PageNumber == page;
    }
}
