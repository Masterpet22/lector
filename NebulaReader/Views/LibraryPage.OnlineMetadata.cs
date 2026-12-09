using NebulaReader.Models;
using NebulaReader.Services;

namespace NebulaReader.Views;

/// <summary>
/// Selectores de filtros/vista, acciones sobre libros/series y descarga de metadatos/etiquetas online.
/// </summary>
public partial class LibraryPage
{
    private enum LibraryChoiceKind { Format, Status, Tag, Shelf, Grouping, Sort, ViewMode }

    private async void OnFormatFilterClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Format);
    private async void OnStatusFilterClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Status);
    private async void OnTagFilterClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Tag);
    private async void OnShelfFilterClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Shelf);
    private async void OnGroupingClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Grouping);
    private async void OnSortClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.Sort);
    private async void OnLibraryViewClicked(object? sender, EventArgs e) => await ShowLibraryChoicesAsync(LibraryChoiceKind.ViewMode);

    private async Task ShowLibraryChoicesAsync(LibraryChoiceKind kind)
    {
        var title = kind switch
        {
            LibraryChoiceKind.Format => "Formato",
            LibraryChoiceKind.Status => "Estado",
            LibraryChoiceKind.Tag => "Etiqueta",
            LibraryChoiceKind.Shelf => "Estantería",
            LibraryChoiceKind.Grouping => "Organizar por",
            LibraryChoiceKind.Sort => "Ordenar por",
            _ => "Vista de la biblioteca"
        };
        var eyebrow = kind == LibraryChoiceKind.ViewMode ? "COLECCIÓN"
            : kind == LibraryChoiceKind.Sort ? "ORDENACIÓN"
            : "FILTRAR BIBLIOTECA";
        var options = kind switch
        {
            LibraryChoiceKind.Format => ViewModel.FormatOptions,
            LibraryChoiceKind.Status => ViewModel.StatusOptions,
            LibraryChoiceKind.Tag => ViewModel.TagOptions.Select(option => option.Label).ToArray(),
            LibraryChoiceKind.Shelf => ViewModel.ShelfOptions.Select(option => option.Label).ToArray(),
            LibraryChoiceKind.Grouping => ViewModel.GroupingOptions,
            LibraryChoiceKind.Sort => ViewModel.SortOptions,
            _ => LibraryViewModeCatalog.Options
        };
        var selectedIndex = kind switch
        {
            LibraryChoiceKind.Format => ViewModel.SelectedFormatIndex,
            LibraryChoiceKind.Status => ViewModel.SelectedStatusIndex,
            LibraryChoiceKind.Tag => ViewModel.TagOptions.ToList().IndexOf(ViewModel.SelectedTagFilter ?? LibraryBrowseService.AllTags),
            LibraryChoiceKind.Shelf => ViewModel.ShelfOptions.ToList().IndexOf(ViewModel.SelectedShelfFilter ?? LibraryBrowseService.AllShelves),
            LibraryChoiceKind.Grouping => ViewModel.SelectedGroupingIndex,
            LibraryChoiceKind.Sort => ViewModel.SelectedSortIndex,
            _ => _libraryViewMode
        };

        var dialogOptions = options
            .Select((label, index) => new NebulaDialogOption(label, index.ToString()))
            .ToArray();
        var chosen = await NebulaDialog.ShowActionSheetAsync(
            this,
            title,
            "Cancelar",
            dialogOptions,
            eyebrow: eyebrow,
            activeValue: selectedIndex >= 0 ? selectedIndex.ToString() : null);

        if (!int.TryParse(chosen, out var index) || index < 0 || index >= options.Count)
            return;

        switch (kind)
        {
            case LibraryChoiceKind.Format:
                ViewModel.SelectedFormatIndex = index;
                break;
            case LibraryChoiceKind.Status:
                ViewModel.SelectedStatusIndex = index;
                break;
            case LibraryChoiceKind.Tag:
                ViewModel.SelectedTagFilter = ViewModel.TagOptions[index];
                break;
            case LibraryChoiceKind.Shelf:
                ViewModel.SelectedShelfFilter = ViewModel.ShelfOptions[index];
                break;
            case LibraryChoiceKind.Grouping:
                ViewModel.SelectedGroupingIndex = index;
                break;
            case LibraryChoiceKind.Sort:
                ViewModel.SelectedSortIndex = index;
                break;
            case LibraryChoiceKind.ViewMode:
                ApplyLibraryViewMode(index);
                break;
        }
    }

    private async void OnGroupSeriesClicked(object sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: LibraryDisplayItem { CanEditSeriesGroup: true } group }) return;
        var name = await NebulaDialog.ShowPromptAsync(this, "Editar serie del grupo",
            "Nuevo nombre para todos los documentos del grupo (vacío para quitar la serie).",
            acceptText: "Guardar", cancelText: "Cancelar",
            initialValue: group.Title, maxLength: 255, eyebrow: "EDITAR METADATOS");
        if (name == null) return;
        try { await ViewModel.EditGroupSeriesAsync(group, name); }
        catch (Exception ex) { await NebulaDialog.ShowAlertAsync(this, "No se pudo editar la serie", ex.Message, "Cerrar"); }
    }

    private async void OnBookActionsClicked(object sender, EventArgs e)
    {
        if (ViewModel.IsDownloadingTags) return;
        if (sender is not Button { BindingContext: LibraryDisplayItem { Book: { } book } }) return;
        try
        {
            var favoriteAction = book.IsFavorite ? "★ Quitar de favoritos" : "☆ Añadir a favoritos";
            var action = await NebulaDialog.ShowActionSheetAsync(this, book.Title, "Cancelar", null,
                favoriteAction, "Estanterías / Colecciones",
                "Editar metadatos", "Buscar metadatos", "Marcar como leído", "Marcar como no leído",
                "Volver a localizar / Conceder acceso", "Reintentar portada", "Quitar de la biblioteca");
            switch (action)
            {
                case "★ Quitar de favoritos":
                case "☆ Añadir a favoritos":
                    var nextFavorite = !book.IsFavorite;
                    await ViewModel.ToggleFavoriteAsync(book);
                    ShowSyncNotification(nextFavorite ? "Añadido a favoritos." : "Quitado de favoritos.");
                    break;
                case "Estanterías / Colecciones":
                    var shelfResult = await ShowEditShelvesDialogAsync(book);
                    if (!shelfResult.Accepted) return;
                    await ViewModel.UpdateShelfAsync(book, shelfResult.Shelf);
                    ShowSyncNotification(string.IsNullOrWhiteSpace(shelfResult.Shelf)
                        ? "Estanterías limpiadas."
                        : $"Estanterías guardadas: {shelfResult.Shelf}");
                    break;
                case "Editar metadatos":
                    var metadata = await ShowEditDocumentMetadataDialogAsync(book);
                    if (metadata == null) return;
                    await ViewModel.EditDocumentMetadataAsync(book, metadata);
                    break;
                case "Buscar metadatos":
                    var seriesBucket = LibraryBrowseService.FilterGroups(ViewModel.Books, grouping: LibraryGrouping.Series)
                        .FirstOrDefault(bucket => bucket.IsGroup && bucket.Items.Any(item => item.Id == book.Id));
                    if (seriesBucket is { Items.Count: > 1 })
                        await DownloadTagsAsync(seriesBucket.Items, seriesBucket.DisplayName);
                    else
                        await DownloadTagsAsync([book], book.Title);
                    break;
                case "Marcar como leído":
                    if (await NebulaDialog.ShowConfirmAsync(this, "Marcar como leído", "Se guardará la última página como progreso. ¿Continuar?", "Sí", "Cancelar"))
                        await ViewModel.SetStatusAsync(book, ReadingStatus.Completed);
                    break;
                case "Marcar como no leído":
                    if (await NebulaDialog.ShowConfirmAsync(this, "Marcar como no leído", "El progreso volverá a la página 1. ¿Continuar?", "Sí", "Cancelar"))
                        await ViewModel.SetStatusAsync(book, ReadingStatus.Unread);
                    break;
                case "Volver a localizar / Conceder acceso":
                    await ViewModel.RecoverBookAsync(book);
                    break;
                case "Reintentar portada":
                    await ViewModel.RetryCoverAsync(book);
                    break;
                case "Quitar de la biblioteca":
                    if (await NebulaDialog.ShowConfirmAsync(this, "Quitar documento", "Se quitará la entrada y su progreso de la biblioteca. El archivo original se conservará. ¿Continuar?", "Quitar", "Cancelar"))
                        await ViewModel.RemoveBookAsync(book);
                    break;
            }
        }
        catch (Exception ex)
        {
            await NebulaDialog.ShowAlertAsync(this, "No se pudo completar la acción", ex.Message, "Cerrar");
        }
    }

    private static string TagSourceName(OnlineTagSource source) => source switch
    {
        OnlineTagSource.ComicVine => "Comic Vine",
        OnlineTagSource.OpenLibrary => "Open Library",
        OnlineTagSource.GoogleBooks => "Google Books",
        _ => source.ToString()
    };

    private static (Color Background, Color Border, Color Text) GetSourceBadgeColors(OnlineTagSource source) => source switch
    {
        OnlineTagSource.AniList => (Color.FromArgb("#3B1B68"), NebulaTheme.NeonPurple, Color.FromArgb("#F2D9FF")),
        OnlineTagSource.OpenLibrary => (Color.FromArgb("#16324F"), Color.FromArgb("#38BDF8"), Color.FromArgb("#E0F2FE")),
        OnlineTagSource.Crossref => (Color.FromArgb("#1A3A32"), Color.FromArgb("#34D399"), Color.FromArgb("#D1FAE5")),
        OnlineTagSource.ComicVine => (Color.FromArgb("#4A213B"), Color.FromArgb("#F472B6"), Color.FromArgb("#FCE7F3")),
        OnlineTagSource.Metron => (Color.FromArgb("#3F2A14"), Color.FromArgb("#FBBF24"), Color.FromArgb("#FEF3C7")),
        OnlineTagSource.GoogleBooks => (Color.FromArgb("#1E294B"), Color.FromArgb("#818CF8"), Color.FromArgb("#E0E7FF")),
        _ => (NebulaTheme.Surface3, NebulaTheme.NeonBorder, NebulaTheme.TextPrimary)
    };

    private async Task<(OnlineTagSuggestion? Suggestion, bool StopRequested)> ShowStyledTagPickerAsync(
        string title,
        IReadOnlyList<(OnlineTagSource Source, OnlineTagSuggestion Suggestion)> suggestions,
        string cancelText,
        string? stopText,
        CancellationToken ct)
    {
        var surface2 = NebulaTheme.Surface2;
        var surface3 = NebulaTheme.Surface3;
        var subtleBorder = NebulaTheme.SubtleBorder;
        var neonBright = NebulaTheme.NeonPurpleBright;
        var textPrimary = NebulaTheme.TextPrimary;
        var textSecondary = NebulaTheme.TextSecondary;

        return await NebulaDialog.ShowCustomAsync<(OnlineTagSuggestion? Suggestion, bool StopRequested)>(
            this,
            "METADATOS Y ETIQUETAS ONLINE",
            title,
            $"{suggestions.Count} resultado(s) encontrados en todas las fuentes disponibles. Haz clic en uno para aplicarlo.",
            buildBody: complete =>
            {
                var itemsLayout = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(0, 2, 10, 2) };
                foreach (var entry in suggestions)
                {
                    var (badgeBg, badgeBorder, badgeText) = GetSourceBadgeColors(entry.Source);
                    var card = new Border
                    {
                        BackgroundColor = surface2,
                        Stroke = subtleBorder,
                        StrokeThickness = 1,
                        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
                        Padding = new Thickness(14, 11)
                    };

                    var topRow = new Grid
                    {
                        ColumnDefinitions =
                        [
                            new ColumnDefinition(GridLength.Auto),
                            new ColumnDefinition(GridLength.Star)
                        ],
                        ColumnSpacing = 10
                    };

                    var badge = new Border
                    {
                        BackgroundColor = badgeBg,
                        Stroke = badgeBorder,
                        StrokeThickness = 1,
                        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                        Padding = new Thickness(8, 2),
                        VerticalOptions = LayoutOptions.Center,
                        Content = new Label
                        {
                            Text = TagSourceName(entry.Source),
                            TextColor = badgeText,
                            FontFamily = "OpenSansSemibold",
                            FontSize = 11,
                            FontAttributes = FontAttributes.Bold
                        }
                    };

                    var titleLabel = new Label
                    {
                        Text = entry.Suggestion.Title,
                        TextColor = textPrimary,
                        FontFamily = "OpenSansSemibold",
                        FontSize = 14,
                        FontAttributes = FontAttributes.Bold,
                        VerticalOptions = LayoutOptions.Center,
                        LineBreakMode = LineBreakMode.WordWrap
                    };

                    topRow.Add(badge, 0, 0);
                    topRow.Add(titleLabel, 1, 0);

                    var contentStack = new VerticalStackLayout { Spacing = 5 };
                    contentStack.Children.Add(topRow);

                    if (!string.IsNullOrWhiteSpace(entry.Suggestion.Author))
                    {
                        contentStack.Children.Add(new Label
                        {
                            Text = $"Autor: {entry.Suggestion.Author}",
                            TextColor = textSecondary,
                            FontSize = 12,
                            LineBreakMode = LineBreakMode.TailTruncation
                        });
                    }

                    var suggestedDetails = new[]
                    {
                        string.IsNullOrWhiteSpace(entry.Suggestion.Publisher) ? null : $"Editorial: {entry.Suggestion.Publisher}",
                        entry.Suggestion.PublicationDate is { } date ? $"Fecha: {date:yyyy-MM-dd}" : null,
                        string.IsNullOrWhiteSpace(entry.Suggestion.Language) ? null : $"Idioma: {entry.Suggestion.Language}"
                    }.Where(detail => detail != null);
                    var detailsText = string.Join(" · ", suggestedDetails);
                    if (detailsText.Length > 0)
                        contentStack.Children.Add(new Label
                        {
                            Text = detailsText,
                            TextColor = textSecondary,
                            FontSize = 11,
                            MaxLines = 2,
                            LineBreakMode = LineBreakMode.TailTruncation
                        });

                    if (!string.IsNullOrWhiteSpace(entry.Suggestion.Description))
                        contentStack.Children.Add(new Label
                        {
                            Text = entry.Suggestion.Description,
                            TextColor = textSecondary,
                            FontSize = 11,
                            MaxLines = 2,
                            LineBreakMode = LineBreakMode.TailTruncation
                        });

                    if (entry.Suggestion.Tags.Count > 0)
                    {
                        var previewTags = string.Join(" · ", entry.Suggestion.Tags.Take(8));
                        if (entry.Suggestion.Tags.Count > 8)
                            previewTags += $" (+{entry.Suggestion.Tags.Count - 8})";

                        contentStack.Children.Add(new Label
                        {
                            Text = previewTags,
                            TextColor = neonBright,
                            FontSize = 11,
                            MaxLines = 2,
                            LineBreakMode = LineBreakMode.TailTruncation
                        });
                    }

                    card.Content = contentStack;

                    var tap = new TapGestureRecognizer();
                    var captured = entry.Suggestion;
                    tap.Tapped += (_, _) => complete((captured, false));
                    card.GestureRecognizers.Add(tap);

                    var pointer = new PointerGestureRecognizer();
                    pointer.PointerEntered += (_, _) =>
                    {
                        card.BackgroundColor = surface3;
                        card.Stroke = neonBright;
                    };
                    pointer.PointerExited += (_, _) =>
                    {
                        card.BackgroundColor = surface2;
                        card.Stroke = subtleBorder;
                    };
                    card.GestureRecognizers.Add(pointer);

                    itemsLayout.Children.Add(card);
                }
                return itemsLayout;
            },
            acceptText: null,
            cancelText: cancelText,
            secondaryText: stopText,
            secondaryResult: () => (null, true),
            maxCardWidth: 640,
            cancellationToken: ct);
    }

    private void OnStopTagDownloadClicked(object sender, EventArgs e) => _tagDownloadCts?.Cancel();

    private async void OnSelectedDownloadTagsClicked(object sender, EventArgs e)
    {
        if (ViewModel.IsDownloadingTags) return;
        var books = ViewModel.GetSelectedBooks();
        if (books.Count == 0) return;

        // Agrupar los documentos seleccionados por serie/saga para preguntar una sola vez por manga
        // y aplicar las etiquetas elegidas a todos sus tomos/volúmenes automáticamente.
        var groups = LibraryBrowseService.FilterGroups(books, grouping: LibraryGrouping.Series);
        if (groups.Count == 0) return;

        using var cts = new CancellationTokenSource();
        _tagDownloadCts = cts;
        ViewModel.IsDownloadingTags = true;
        var saved = 0;
        var skipped = 0;
        var failures = new List<string>();
        var processedBooks = 0;
        try
        {
            var commonSources = (await ViewModel.GetAvailableTagSourcesAsync(cts.Token)).ToArray();
            if (commonSources.Length == 0)
            {
                await NebulaDialog.ShowAlertAsync(this, "Sin fuentes disponibles", "Revisa las fuentes de etiquetas en Configuración.", "Aceptar");
                return;
            }

            for (var i = 0; i < groups.Count; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var group = groups[i];
                var groupLabel = group.Items.Count > 1
                    ? $"{group.DisplayName} ({group.Items.Count} tomos)"
                    : group.DisplayName;
                ViewModel.TagDownloadProgress = $"Serie/documento {i + 1} de {groups.Count}: {groupLabel}";
                try
                {
                    if (await DownloadTagsAsync(group.Items, group.DisplayName, commonSources, cts.Token,
                        $"{i + 1}/{groups.Count} · {groupLabel}"))
                        saved += group.Items.Count;
                    else
                        skipped += group.Items.Count;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                catch (Exception ex) { failures.Add($"{group.DisplayName}: {ex.Message}"); }
                processedBooks += group.Items.Count;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { failures.Add(ex.Message); }
        finally
        {
            _tagDownloadCts = null;
            ViewModel.IsDownloadingTags = false;
            ViewModel.TagDownloadProgress = string.Empty;
        }
        await ShowTagDownloadSummaryAsync(cts.IsCancellationRequested, saved, skipped, books.Count - processedBooks, failures);
    }

    private async Task ShowTagDownloadSummaryAsync(bool stopped, int saved, int skipped, int pending, IReadOnlyList<string> failures)
    {
        var statsGrid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            ],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            ColumnSpacing = 8,
            RowSpacing = 8
        };

        static Border CreateStatChip(string label, int count, Color bg, Color border, Color valueColor) => new()
        {
            BackgroundColor = bg,
            Stroke = border,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(8, 10),
            Content = new VerticalStackLayout
            {
                Spacing = 2,
                HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label
                    {
                        Text = count.ToString(),
                        TextColor = valueColor,
                        FontFamily = "OpenSansSemibold",
                        FontSize = 18,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalTextAlignment = TextAlignment.Center
                    },
                    new Label
                    {
                        Text = label,
                        TextColor = NebulaTheme.TextSecondary,
                        FontSize = 11,
                        HorizontalTextAlignment = TextAlignment.Center
                    }
                }
            }
        };

        statsGrid.Add(CreateStatChip("Guardados", saved, NebulaTheme.Surface3, NebulaTheme.NeonPurple, NebulaTheme.NeonPurpleBright), 0, 0);
        statsGrid.Add(CreateStatChip("Omitidos", skipped, NebulaTheme.Surface2, NebulaTheme.Gray600, NebulaTheme.Gray100), 1, 0);
        statsGrid.Add(CreateStatChip(
            "Errores",
            failures.Count,
            failures.Count > 0 ? NebulaTheme.DestructiveBg : NebulaTheme.Surface2,
            failures.Count > 0 ? NebulaTheme.DestructiveAccent : NebulaTheme.SubtleBorder,
            failures.Count > 0 ? NebulaTheme.ErrorText : NebulaTheme.Gray300), 0, 1);
        statsGrid.Add(CreateStatChip("Pendientes", pending, NebulaTheme.Surface2, NebulaTheme.SubtleBorder, NebulaTheme.Gray300), 1, 1);

        var bodyStack = new VerticalStackLayout { Spacing = 8 };
        bodyStack.Children.Add(statsGrid);
        foreach (var failure in failures)
        {
            bodyStack.Children.Add(new Border
            {
                BackgroundColor = NebulaTheme.DestructiveBg,
                Stroke = NebulaTheme.DestructiveBorder,
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(12, 8),
                Content = new Label
                {
                    Text = failure,
                    TextColor = NebulaTheme.DestructiveText,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }
            });
        }

        await NebulaDialog.ShowCustomAsync<bool>(
            this,
            "RESUMEN DE METADATOS",
            stopped ? "Descarga detenida" : "Búsqueda de metadatos",
            null,
            buildBody: _ => bodyStack,
            acceptText: "Aceptar",
            cancelText: null,
            validateAccept: () => (true, true, null),
            maxCardWidth: 540);
    }

    private async Task<bool> DownloadTagsAsync(IReadOnlyList<BookItem> targetBooks, string displayTitle,
        IReadOnlyList<OnlineTagSource>? availableSources = null, CancellationToken ct = default, string? batchContext = null)
    {
        if (targetBooks.Count == 0) return false;

        var integrityCheck = await _integrityRemediation.EnsureScopeWithRemediationAsync(
            this,
            PlayIntegrityProtectedScope.OnlineMetadata,
            "online-tags-download",
            cancellationToken: ct);
        if (!integrityCheck.IsScopeAllowed)
            return false;
        var targetLabel = targetBooks.Count > 1
            ? $"{displayTitle} ({targetBooks.Count} tomos)"
            : displayTitle;
        var cancel = batchContext == null ? "Cancelar" : (targetBooks.Count > 1 ? "Omitir serie" : "Omitir documento");
        var stop = batchContext == null ? null : "Detener descarga";

        var sources = availableSources ?? await ViewModel.GetAvailableTagSourcesAsync(ct);
        if (sources.Count == 0)
        {
            await NebulaDialog.ShowAlertAsync(this, "Sin fuentes disponibles", "Revisa las fuentes de etiquetas en Configuración.", "Aceptar");
            return false;
        }

        var firstBook = targetBooks[0];
        var probeBook = targetBooks.Count > 1 && string.IsNullOrWhiteSpace(firstBook.SeriesName)
            ? new BookItem
            {
                Id = firstBook.Id,
                Title = firstBook.Title,
                SeriesName = displayTitle,
                Format = firstBook.Format
            }
            : firstBook;

        var searchTasks = sources.Select(async source =>
        {
            try
            {
                var items = await ViewModel.SearchTagsAsync(probeBook, source, ct);
                return (Source: source, Items: items, Error: (Exception?)null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (Source: source, Items: (IReadOnlyList<OnlineTagSuggestion>)[], Error: ex);
            }
        }).ToArray();

        var searchResults = await Task.WhenAll(searchTasks);
        ct.ThrowIfCancellationRequested();

        var suggestions = searchResults
            .SelectMany(result => result.Items.Select(item => (result.Source, Suggestion: item)))
            .ToList();

        if (suggestions.Count == 0)
        {
            var firstError = searchResults.Select(r => r.Error).FirstOrDefault(e => e != null);
            if (firstError != null && searchResults.All(r => r.Error != null))
                throw firstError;

            var sourceNames = string.Join(", ", sources.Select(TagSourceName));
            await NebulaDialog.ShowAlertAsync(this, "Sin resultados", $"No se encontraron metadatos para «{displayTitle}» en las fuentes disponibles ({sourceNames}).", "Aceptar");
            return false;
        }

        var (suggestion, stopRequested) = await ShowStyledTagPickerAsync(
            batchContext ?? targetLabel,
            suggestions,
            cancel,
            stop,
            ct);
        if (stopRequested && stop != null) _tagDownloadCts?.Cancel();
        ct.ThrowIfCancellationRequested();
        if (suggestion == null) return false;

        // Traducir/localizar las etiquetas sugeridas una sola vez para toda la serie
        // y combinarlas con las etiquetas previas de cada tomo.
        var localizedSuggestionTags = await ViewModel.LocalizeTagsAsync(suggestion.Tags, ct);
        ct.ThrowIfCancellationRequested();

        var chosenTitle = suggestion.Title.Trim();
        var cleanSeriesName = LibraryTitlePresentation.Split(chosenTitle).Name;
        if (string.IsNullOrWhiteSpace(cleanSeriesName))
            cleanSeriesName = chosenTitle;
        if (cleanSeriesName.Length > 255)
            cleanSeriesName = cleanSeriesName[..255].Trim();

        // Una sugerencia elegida para una serie no identifica la fecha ni los créditos de cada tomo.
        var documentSuggestion = targetBooks.Count == 1 ? suggestion : suggestion with
        {
            Author = null, Publisher = null, PublicationDate = null, Language = null, Description = null
        };
        foreach (var book in targetBooks)
        {
            ct.ThrowIfCancellationRequested();
            var existingTags = (book.Tags ?? string.Empty)
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var mergedTags = existingTags
                .Concat(localizedSuggestionTags)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(32);

            var boundedTags = new List<string>();
            var totalLength = 0;
            foreach (var tag in mergedTags)
            {
                var nextLength = boundedTags.Count == 0 ? tag.Length : totalLength + 2 + tag.Length;
                if (nextLength > 1000) break;
                boundedTags.Add(tag);
                totalLength = nextLength;
            }
            var proposedTags = string.Join(", ", boundedTags);

            var hasVolumeNumber = LibraryTitlePresentation.Split(book.Title).Number != null;
            var newTitle = LibraryTitlePresentation.ReplaceName(book.Title, chosenTitle);
            var newSeries = (targetBooks.Count > 1 || hasVolumeNumber || !string.IsNullOrWhiteSpace(book.SeriesName))
                ? cleanSeriesName
                : book.SeriesName;

            await ViewModel.ApplyOnlineMetadataAsync(book, newTitle, newSeries, proposedTags, documentSuggestion);
        }

        if (batchContext == null)
        {
            ShowSyncNotification(targetBooks.Count > 1
                ? $"Título y etiquetas aplicados a «{cleanSeriesName}» ({targetBooks.Count} tomos)."
                : $"Título y etiquetas aplicados a «{chosenTitle}».");
        }
        return true;
    }
}
