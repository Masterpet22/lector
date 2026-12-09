using System.Globalization;
using NebulaReader.Models;

namespace NebulaReader.Views;

public partial class LibraryPage
{
    private async Task<DocumentMetadataEdit?> ShowEditDocumentMetadataDialogAsync(BookItem book)
    {
        var form = new VerticalStackLayout { Spacing = 10 };

        Entry AddField(string label, string? value, string placeholder, int maxLength)
        {
            var entry = new Entry
            {
                Text = value ?? string.Empty,
                Placeholder = placeholder,
                MaxLength = maxLength,
                TextColor = NebulaTheme.TextPrimary,
                PlaceholderColor = NebulaTheme.Gray300,
                BackgroundColor = Colors.Transparent,
                HorizontalOptions = LayoutOptions.Fill
            };
            form.Children.Add(CreateMetadataSection(label, entry));
            return entry;
        }

        var title = AddField("Título", book.Title, "Título del documento", 255);
        var series = AddField("Serie", book.SeriesName, "Serie o saga", 255);
        var author = AddField("Autor", book.Author, "Nombre del autor", 255);
        var date = AddField("Fecha de publicación", book.PublicationDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "AAAA-MM-DD", 10);
        var publisher = AddField("Editorial", book.Publisher, "Nombre de la editorial", 255);
        var language = AddField("Idioma", book.Language, "Idioma del documento", 100);

        var description = new Editor
        {
            Text = book.Description ?? string.Empty,
            Placeholder = "Sinopsis o notas del documento",
            MaxLength = 4000,
            AutoSize = EditorAutoSizeOption.TextChanges,
            HeightRequest = 90,
            TextColor = NebulaTheme.TextPrimary,
            PlaceholderColor = NebulaTheme.Gray300,
            BackgroundColor = Colors.Transparent
        };
        form.Children.Add(CreateMetadataSection("Descripción", description));
        var tags = AddField("Etiquetas", book.Tags, "Separa las etiquetas con comas", 1000);

        (bool Accepted, DocumentMetadataEdit? Value, string? Error) ValidateMetadata()
        {
            DateTime? publicationDate = null;
            var titleText = (title.Text ?? string.Empty).Trim();
            var tagValues = (tags.Text ?? string.Empty)
                .Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var normalizedTags = string.Join(", ", tagValues);

            if (titleText.Length == 0)
                return (false, null, "Escribe un título para el documento.");

            if (!string.IsNullOrWhiteSpace(date.Text))
            {
                if (DateTime.TryParseExact(date.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsedDate))
                    publicationDate = parsedDate.Date;
                else
                    return (false, null, "La fecha debe tener el formato AAAA-MM-DD y ser válida.");
            }

            if (tagValues.Length > 32)
                return (false, null, "Puedes guardar hasta 32 etiquetas.");
            if (normalizedTags.Length > 1000)
                return (false, null, "Las etiquetas superan el límite de 1000 caracteres.");
            if (tagValues.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tagValues.Length)
                return (false, null, "Hay etiquetas repetidas. Quita las duplicadas.");

            var edit = new DocumentMetadataEdit(titleText, series.Text, author.Text,
                publicationDate, publisher.Text, language.Text, description.Text, normalizedTags);
            return (true, edit, null);
        }

        return await NebulaDialog.ShowCustomAsync<DocumentMetadataEdit?>(
            this,
            "EDITAR METADATOS",
            "Metadatos del documento",
            "Completa los campos que correspondan al documento.",
            buildBody: _ => form,
            acceptText: "Guardar",
            cancelText: "Cancelar",
            validateAccept: ValidateMetadata,
            isInputPrompt: true,
            maxCardWidth: 540);
    }

    private static Border CreateMetadataSection(string label, View field)
    {
        var content = new VerticalStackLayout { Spacing = 4 };
        content.Children.Add(new Label
        {
            Text = label,
            TextColor = NebulaTheme.NeonPurpleBright,
            FontFamily = "OpenSansSemibold",
            FontSize = 13
        });
        content.Children.Add(field);
        return new Border
        {
            BackgroundColor = NebulaTheme.Surface2,
            Stroke = NebulaTheme.SubtleBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(12, 8),
            Content = content
        };
    }

    private async Task<(bool Accepted, string? Shelf)> ShowEditShelvesDialogAsync(BookItem book)
    {
        var current = new HashSet<string>(Services.LibraryBrowseService.GetShelves(book), StringComparer.OrdinalIgnoreCase);
        var available = ViewModel.Books
            .SelectMany(Services.LibraryBrowseService.GetShelves)
            .Concat(Services.LibraryBrowseService.DefaultShelfPresets)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, Services.NaturalSortComparer.Instance)
            .ToArray();

        var selected = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
        var stack = new VerticalStackLayout { Spacing = 8 };
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var shelf in available)
        {
            var chip = new Button
            {
                Text = selected.Contains(shelf) ? $"✓ {shelf}" : shelf,
                FontSize = 13,
                Padding = new Thickness(12, 6),
                Margin = new Thickness(0, 0, 6, 6),
                MinimumHeightRequest = 40,
                CornerRadius = 12,
                BackgroundColor = selected.Contains(shelf) ? NebulaTheme.NeonPurpleDeep : NebulaTheme.Surface2,
                BorderColor = selected.Contains(shelf) ? NebulaTheme.SelectedBorder : NebulaTheme.SubtleBorder,
                BorderWidth = 1,
                TextColor = NebulaTheme.TextPrimary
            };
            chip.Clicked += (_, _) =>
            {
                if (!selected.Add(shelf)) selected.Remove(shelf);
                var active = selected.Contains(shelf);
                chip.Text = active ? $"✓ {shelf}" : shelf;
                chip.BackgroundColor = active ? NebulaTheme.NeonPurpleDeep : NebulaTheme.Surface2;
                chip.BorderColor = active ? NebulaTheme.SelectedBorder : NebulaTheme.SubtleBorder;
            };
            chips.Children.Add(chip);
        }
        stack.Children.Add(chips);

        var customEntry = new Entry
        {
            Placeholder = "Nueva estantería (opcional, separadas por coma)",
            TextColor = NebulaTheme.TextPrimary,
            PlaceholderColor = NebulaTheme.Gray300,
            BackgroundColor = Colors.Transparent,
            MaxLength = 200
        };
        stack.Children.Add(CreateMetadataSection("Añadir estantería personalizada", customEntry));

        var result = await NebulaDialog.ShowCustomAsync<(bool Accepted, string? Shelf)>(
            this,
            "ESTANTERÍAS",
            book.Title,
            "Elige una o varias colecciones personalizadas para organizar este documento.",
            buildBody: _ => stack,
            acceptText: "Guardar",
            cancelText: "Cancelar",
            validateAccept: () =>
            {
                var combined = selected.Concat(
                    string.IsNullOrWhiteSpace(customEntry.Text) ? Array.Empty<string>() : [customEntry.Text]);
                var normalized = Services.LibraryBrowseService.NormalizeShelves(combined);
                return (true, (true, normalized), null);
            },
            isInputPrompt: true,
            maxCardWidth: 500);

        return result;
    }
}
