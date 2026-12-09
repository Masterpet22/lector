using Microsoft.Maui.Controls.Shapes;
using NebulaReader.Services;

namespace NebulaReader.Views;

internal sealed record NebulaDialogOption(
    string Label,
    string? Value = null,
    string? Subtitle = null,
    string? Icon = null,
    bool IsDestructive = false,
    string? FontFamily = null)
{
    public string EffectiveValue => Value ?? Label;
}

/// <summary>
/// Sistema unificado de diálogos propios de Nebula Reader reutilizable en biblioteca, lectores y configuración.
/// Mantiene la paleta oscura, estados de foco, accesibilidad, cierre con Atrás/Escape y el estado subyacente del lector.
/// </summary>
internal static class NebulaDialog
{
    private static Color BackdropColor => NebulaTheme.BackdropOverlay;
    private static Color CardBg => NebulaTheme.Surface1;
    private static Color CardBorder => NebulaTheme.NeonBorder;
    private static Color Surface2 => NebulaTheme.Surface2;
    private static Color Surface3 => NebulaTheme.Surface3;
    private static Color SubtleBorder => NebulaTheme.SubtleBorder;
    private static Color NeonPurple => NebulaTheme.NeonPurple;
    private static Color NeonPurpleBright => NebulaTheme.NeonPurpleBright;
    private static Color NeonPurpleDeep => NebulaTheme.NeonPurpleDeep;
    private static Color TextPrimary => NebulaTheme.TextPrimary;
    private static Color TextSecondary => NebulaTheme.Gray200;
    private static Color TextMuted => NebulaTheme.Gray300;
    private static Color DestructiveBg => NebulaTheme.DestructiveBg;
    private static Color DestructiveHoverBg => NebulaTheme.DestructiveHoverBg;
    private static Color DestructiveBorder => NebulaTheme.DestructiveBorder;
    private static Color DestructiveAccent => NebulaTheme.DestructiveAccent;
    private static Color DestructiveText => NebulaTheme.DestructiveText;
    private static Color ErrorText => NebulaTheme.ErrorText;

    public static ModalDismissCoordinator DismissCoordinator { get; } = new();

    public static bool HasActive => DismissCoordinator.HasActive;

    public static bool TryDismissActive() => DismissCoordinator.TryDismissTop();

    public static bool IsDestructiveLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        return label.StartsWith("Quitar", StringComparison.OrdinalIgnoreCase)
            || label.StartsWith("Eliminar", StringComparison.OrdinalIgnoreCase)
            || label.StartsWith("Borrar", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task ShowAlertAsync(
        Page? owner,
        string title,
        string message,
        string acceptText = "Aceptar",
        string? eyebrow = null,
        string? icon = null)
    {
        var page = ResolveHostPage(owner);
        if (page == null)
        {
            if (owner != null) await owner.DisplayAlertAsync(title, message, acceptText);
            return;
        }

        await ShowCoreAsync<bool>(
            page,
            eyebrow ?? "NEBULA READER",
            title,
            message,
            icon,
            acceptText: acceptText,
            cancelText: null,
            isDestructiveAccept: false,
            buildBody: _ => null,
            resolveAccept: _ => (true, true, null));
    }

    public static async Task<bool> ShowConfirmAsync(
        Page? owner,
        string title,
        string message,
        string acceptText = "Aceptar",
        string cancelText = "Cancelar",
        bool? isDestructive = null,
        string? eyebrow = null,
        string? icon = null)
    {
        var destructive = isDestructive ?? IsDestructiveLabel(acceptText);
        var page = ResolveHostPage(owner);
        if (page == null)
        {
            return owner != null && await owner.DisplayAlertAsync(title, message, acceptText, cancelText);
        }

        return await ShowCoreAsync<bool>(
            page,
            eyebrow ?? (destructive ? "CONFIRMAR ACCIÓN" : "CONFIRMACIÓN"),
            title,
            message,
            icon ?? (destructive ? "nebula_trash.png" : null),
            acceptText: acceptText,
            cancelText: cancelText,
            isDestructiveAccept: destructive,
            buildBody: _ => null,
            resolveAccept: _ => (true, true, null));
    }

    public static Task<string?> ShowActionSheetAsync(
        Page? owner,
        string title,
        string? cancelText,
        string? destruction,
        params string[] buttons)
    {
        var list = new List<NebulaDialogOption>();
        if (!string.IsNullOrWhiteSpace(destruction))
            list.Add(new NebulaDialogOption(destruction, destruction, Icon: "nebula_trash.png", IsDestructive: true));
        foreach (var btn in buttons)
        {
            if (string.IsNullOrWhiteSpace(btn)) continue;
            var destructive = IsDestructiveLabel(btn);
            list.Add(new NebulaDialogOption(btn, btn, Icon: destructive ? "nebula_trash.png" : null, IsDestructive: destructive));
        }

        return ShowActionSheetAsync(owner, title, cancelText, list);
    }

    public static async Task<string?> ShowActionSheetAsync(
        Page? owner,
        string title,
        string? cancelText,
        IReadOnlyList<NebulaDialogOption> options,
        string? eyebrow = null,
        string? subtitle = null,
        string? activeValue = null,
        string? icon = null)
    {
        var page = ResolveHostPage(owner);
        if (page == null)
        {
            if (owner != null)
            {
                var labels = options.Select(o => o.Label).ToArray();
                var chosen = await owner.DisplayActionSheetAsync(title, cancelText ?? "Cancelar", null, labels);
                var match = options.FirstOrDefault(o => string.Equals(o.Label, chosen, StringComparison.Ordinal));
                return match?.EffectiveValue;
            }
            return null;
        }

        return await ShowCoreAsync<string?>(
            page,
            eyebrow ?? "ACCIONES",
            title,
            subtitle,
            icon,
            acceptText: null,
            cancelText: cancelText ?? "Cancelar",
            isDestructiveAccept: false,
            buildBody: complete =>
            {
                var stack = new VerticalStackLayout { Spacing = 8 };
                foreach (var option in options)
                {
                    var opt = option;
                    var isActive = activeValue != null &&
                        string.Equals(opt.EffectiveValue, activeValue, StringComparison.OrdinalIgnoreCase);
                    stack.Children.Add(CreateOptionCard(opt, isActive, () => complete(opt.EffectiveValue)));
                }
                return stack;
            },
            resolveAccept: _ => (false, null, null));
    }

    public static async Task OpenExternalWebLinkAsync(Page? owner, string rawUrl)
    {
        if (!DocumentLinkHelper.TryNormalizeWebUrl(rawUrl, out var normalized) ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            return;

        var confirmed = await ShowConfirmAsync(
            owner,
            "Abrir enlace web",
            $"¿Quieres abrir este enlace en el navegador?\n\n{normalized}",
            acceptText: "Abrir",
            cancelText: "Cancelar",
            isDestructive: false,
            eyebrow: "ENLACE EXTERNO",
            icon: "nebula_share.png");
        if (!confirmed) return;

        try
        {
            var opened = await Launcher.Default.OpenAsync(uri);
            if (!opened)
                throw new InvalidOperationException("El sistema no pudo abrir el navegador.");
        }
        catch
        {
            try { await Clipboard.Default.SetTextAsync(normalized); } catch { }
            await ShowAlertAsync(
                owner,
                "Enlace copiado",
                $"No se pudo abrir el navegador automáticamente. El enlace se copió al portapapeles:\n\n{normalized}",
                acceptText: "Cerrar",
                eyebrow: "ENLACE EXTERNO",
                icon: "nebula_share.png");
        }
    }

    public static async Task<string?> ShowOcrLanguagePickerAsync(Page? owner, string? activeLanguageCode)
    {
        var normalized = OcrLanguageCatalog.Normalize(activeLanguageCode);
        var options = OcrLanguageCatalog.Options
            .Select(opt => new NebulaDialogOption(opt.Label, opt.Code, opt.Description))
            .ToArray();

        return await ShowActionSheetAsync(
            owner,
            "Idioma del texto",
            "Cancelar",
            options,
            eyebrow: "RECONOCIMIENTO OCR",
            subtitle: $"Idioma activo: {OcrLanguageCatalog.GetLabel(normalized)}. Se aplicará de forma local sin subir el documento.",
            activeValue: normalized,
            icon: "nebula_ocr.png");
    }

    public static async Task<string?> ShowPromptAsync(
        Page? owner,
        string title,
        string? message,
        string acceptText = "Guardar",
        string cancelText = "Cancelar",
        string? placeholder = null,
        int maxLength = -1,
        string initialValue = "",
        bool multiline = false,
        string? eyebrow = null,
        string? icon = null,
        Func<string, string?>? validate = null)
    {
        var page = ResolveHostPage(owner);
        if (page == null)
        {
            return owner != null
                ? await owner.DisplayPromptAsync(title, message ?? string.Empty, acceptText, cancelText,
                    placeholder, maxLength, initialValue: initialValue)
                : null;
        }

        InputView? inputView = null;
        Border? inputBorder = null;

        var isInputPrompt = true;
        return await ShowCoreAsync<string?>(
            page,
            eyebrow ?? (multiline ? "COMENTARIO" : "EDITAR"),
            title,
            message,
            icon ?? (multiline ? "nebula_comment.png" : null),
            acceptText: acceptText,
            cancelText: cancelText,
            isDestructiveAccept: false,
            isInputPrompt: isInputPrompt,
            buildBody: complete =>
            {
                if (multiline)
                {
                    var editor = new Editor
                    {
                        Text = initialValue,
                        Placeholder = placeholder ?? "Escribe tu comentario…",
                        MaxLength = maxLength > 0 ? maxLength : int.MaxValue,
                        AutoSize = EditorAutoSizeOption.TextChanges,
                        MinimumHeightRequest = 104,
                        MaximumHeightRequest = 200,
                        TextColor = TextPrimary,
                        PlaceholderColor = TextMuted,
                        BackgroundColor = Colors.Transparent,
                        FontFamily = "OpenSansRegular",
                        FontSize = 14
                    };
                    SemanticProperties.SetDescription(editor, title);
                    inputView = editor;
                }
                else
                {
                    var entry = new Entry
                    {
                        Text = initialValue,
                        Placeholder = placeholder ?? string.Empty,
                        MaxLength = maxLength > 0 ? maxLength : int.MaxValue,
                        TextColor = TextPrimary,
                        PlaceholderColor = TextMuted,
                        BackgroundColor = Colors.Transparent,
                        FontFamily = "OpenSansRegular",
                        FontSize = 14,
                        MinimumHeightRequest = 44
                    };
                    SemanticProperties.SetDescription(entry, title);
                    entry.Completed += (_, _) =>
                    {
                        var text = entry.Text ?? string.Empty;
                        if (validate?.Invoke(text) == null) complete(text);
                    };
                    inputView = entry;
                }

                inputBorder = new Border
                {
                    BackgroundColor = Surface2,
                    Stroke = NeonPurple,
                    StrokeThickness = 1.2,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    Padding = new Thickness(12, multiline ? 8 : 4),
                    Content = inputView
                };
                inputView.Focused += (_, _) =>
                {
                    inputBorder.Stroke = NeonPurpleBright;
                    inputBorder.StrokeThickness = 1.8;
                };
                inputView.Unfocused += (_, _) =>
                {
                    inputBorder.Stroke = CardBorder;
                    inputBorder.StrokeThickness = 1.2;
                };
                return inputBorder;
            },
            resolveAccept: _ =>
            {
                var value = inputView?.Text ?? string.Empty;
                var error = validate?.Invoke(value);
                if (!string.IsNullOrWhiteSpace(error))
                    return (false, null, error);
                return (true, value, null);
            },
            onShown: () =>
            {
                if (inputView == null) return;
                inputView.Focus();
                if (inputView is Entry entry)
                {
                    entry.CursorPosition = (entry.Text ?? string.Empty).Length;
                    entry.SelectionLength = 0;
                }
                else if (inputView is Editor editor)
                {
                    editor.CursorPosition = (editor.Text ?? string.Empty).Length;
                    editor.SelectionLength = 0;
                }
            },
            onClosing: () =>
            {
                inputView?.Unfocus();
                DismissSoftKeyboard();
            });
    }

    private static void DismissSoftKeyboard()
    {
#if ANDROID
        try
        {
            var activity = Platform.CurrentActivity;
            var imm = activity?.GetSystemService(Android.Content.Context.InputMethodService) as Android.Views.InputMethods.InputMethodManager;
            var token = activity?.CurrentFocus?.WindowToken ?? activity?.Window?.DecorView?.WindowToken;
            if (imm != null && token != null)
                imm.HideSoftInputFromWindow(token, Android.Views.InputMethods.HideSoftInputFlags.None);
        }
        catch { /* Best-effort IME dismissal. */ }
#endif
    }

    private static ContentPage? ResolveHostPage(Page? owner)
    {
        if (owner is ContentPage contentPage && contentPage.Content != null)
            return contentPage;
        if (Shell.Current?.CurrentPage is ContentPage currentPage && currentPage.Content != null)
            return currentPage;
        return null;
    }

    private static Grid? EnsureRootGrid(ContentPage page)
    {
        if (page.Content is Grid grid) return grid;
        if (page.Content is not { } existing) return null;

        var wrapper = new Grid();
        page.Content = null;
        wrapper.Children.Add(existing);
        page.Content = wrapper;
        return wrapper;
    }

    private static View CreateOptionCard(NebulaDialogOption option, bool isActive, Action onSelected)
    {
        var baseBg = option.IsDestructive
            ? DestructiveBg
            : isActive ? Surface3 : Surface2;
        var baseBorder = option.IsDestructive
            ? DestructiveBorder
            : isActive ? CardBorder : SubtleBorder;
        var hoverBg = option.IsDestructive ? DestructiveHoverBg : Surface3;
        var hoverBorder = option.IsDestructive ? DestructiveAccent : NeonPurpleBright;
        var labelColor = option.IsDestructive ? DestructiveText : TextPrimary;

        var contentGrid = new Grid
        {
            ColumnSpacing = 10,
            VerticalOptions = LayoutOptions.Center
        };

        var hasLeading = !string.IsNullOrWhiteSpace(option.Icon) || isActive;
        if (hasLeading)
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(24)));
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        var col = 0;
        if (!string.IsNullOrWhiteSpace(option.Icon))
        {
            contentGrid.Add(new Image
            {
                Source = option.Icon,
                WidthRequest = 20,
                HeightRequest = 20,
                Aspect = Aspect.AspectFit,
                VerticalOptions = LayoutOptions.Center,
                InputTransparent = true
            }, col++, 0);
        }
        else if (isActive)
        {
            contentGrid.Add(new Label
            {
                Text = "◉",
                TextColor = NeonPurpleBright,
                FontSize = 18,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
                InputTransparent = true
            }, col++, 0);
        }

        var hasCustomFont = !string.IsNullOrWhiteSpace(option.FontFamily);
        var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, InputTransparent = true };
        var titleLabel = new Label
        {
            Text = option.Label,
            TextColor = labelColor,
            FontFamily = hasCustomFont ? option.FontFamily : "OpenSansSemibold",
            FontSize = hasCustomFont ? 15 : 14,
            LineBreakMode = LineBreakMode.WordWrap,
            InputTransparent = true
        };
        if (hasCustomFont)
            TextFontPicker.ApplySystemTypeface(titleLabel);
        textStack.Children.Add(titleLabel);
        if (!string.IsNullOrWhiteSpace(option.Subtitle))
        {
            textStack.Children.Add(new Label
            {
                Text = option.Subtitle,
                TextColor = option.IsDestructive ? ErrorText : TextSecondary,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap,
                InputTransparent = true
            });
        }
        contentGrid.Add(textStack, col++, 0);

        contentGrid.Add(new Label
        {
            Text = isActive ? "Activa" : "›",
            TextColor = isActive ? NeonPurpleBright : hoverBorder,
            FontFamily = "OpenSansSemibold",
            FontSize = isActive ? 11.5 : 18,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center,
            InputTransparent = true
        }, col, 0);

        var card = new Border
        {
            BackgroundColor = baseBg,
            Stroke = baseBorder,
            StrokeThickness = isActive ? 1.5 : 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(14, 10),
            MinimumHeightRequest = 48
        };

        // Botón transparente que cubre la tarjeta para garantizar foco por teclado, tamaño táctil y accesibilidad.
        var hitButton = new Button
        {
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            Padding = 0,
            Margin = new Thickness(-14, -10),
            MinimumHeightRequest = 48,
            CornerRadius = 12
        };
        var semantic = option.Label;
        if (isActive) semantic += ", opción activa";
        if (!string.IsNullOrWhiteSpace(option.Subtitle)) semantic += $". {option.Subtitle}";
        SemanticProperties.SetDescription(hitButton, semantic);
        hitButton.Clicked += (_, _) => onSelected();
        hitButton.Focused += (_, _) =>
        {
            card.BackgroundColor = hoverBg;
            card.Stroke = hoverBorder;
            card.StrokeThickness = 2;
        };
        hitButton.Unfocused += (_, _) =>
        {
            card.BackgroundColor = baseBg;
            card.Stroke = baseBorder;
            card.StrokeThickness = isActive ? 1.5 : 1;
        };

        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) =>
        {
            card.BackgroundColor = hoverBg;
            card.Stroke = hoverBorder;
        };
        pointer.PointerExited += (_, _) =>
        {
            if (!hitButton.IsFocused)
            {
                card.BackgroundColor = baseBg;
                card.Stroke = baseBorder;
            }
        };
        card.GestureRecognizers.Add(pointer);

        Grid.SetColumnSpan(hitButton, contentGrid.ColumnDefinitions.Count);
        contentGrid.Children.Add(hitButton);
        card.Content = contentGrid;
        return card;
    }

    private static Button CreateFooterButton(string text, bool isPrimary, bool isDestructive, Action onClick)
    {
        var bg = isDestructive
            ? DestructiveBorder
            : isPrimary ? NeonPurple : Surface2;
        var border = isDestructive
            ? DestructiveAccent
            : isPrimary ? NeonPurpleBright : SubtleBorder;
        var hoverBg = isDestructive
            ? DestructiveAccent
            : isPrimary ? NeonPurpleDeep : Surface3;

        var button = new Button
        {
            Text = text,
            TextColor = Colors.White,
            BackgroundColor = bg,
            BorderColor = border,
            BorderWidth = 1.2,
            FontFamily = "OpenSansSemibold",
            FontSize = 13.5,
            CornerRadius = 12,
            Padding = new Thickness(16, 10),
            MinimumHeightRequest = 44,
            MinimumWidthRequest = 92
        };
        SemanticProperties.SetDescription(button, text);
        button.Clicked += (_, _) => onClick();
        button.Focused += (_, _) =>
        {
            button.BorderColor = Colors.White;
            button.BorderWidth = 2;
        };
        button.Unfocused += (_, _) =>
        {
            button.BorderColor = border;
            button.BorderWidth = 1.2;
        };
#if WINDOWS
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) =>
        {
            button.BackgroundColor = hoverBg;
            button.BorderColor = isDestructive ? DestructiveText : NeonPurpleBright;
        };
        pointer.PointerExited += (_, _) =>
        {
            button.BackgroundColor = bg;
            if (!button.IsFocused) button.BorderColor = border;
        };
        button.GestureRecognizers.Add(pointer);
#endif
        return button;
    }

    public static async Task<TResult> ShowCustomAsync<TResult>(
        Page? owner,
        string eyebrow,
        string title,
        string? message,
        Func<Action<TResult>, View?> buildBody,
        string? acceptText = "Aceptar",
        string? cancelText = "Cancelar",
        string? secondaryText = null,
        Func<TResult>? secondaryResult = null,
        Func<(bool Accepted, TResult? Value, string? Error)>? validateAccept = null,
        bool isDestructiveAccept = false,
        bool isInputPrompt = false,
        string? icon = null,
        double maxCardWidth = 520,
        CancellationToken cancellationToken = default)
    {
        var page = ResolveHostPage(owner);
        if (page == null) return default!;

        return await ShowCoreAsync<TResult>(
            page,
            eyebrow,
            title,
            message,
            icon,
            acceptText: acceptText,
            cancelText: cancelText,
            isDestructiveAccept: isDestructiveAccept,
            buildBody: buildBody,
            resolveAccept: _ => validateAccept != null ? validateAccept() : (true, default!, null),
            isInputPrompt: isInputPrompt,
            secondaryText: secondaryText,
            secondaryResult: secondaryResult,
            maxCardWidth: maxCardWidth,
            cancellationToken: cancellationToken,
            onClosing: isInputPrompt ? DismissSoftKeyboard : null);
    }

    private static async Task<TResult> ShowCoreAsync<TResult>(
        ContentPage page,
        string eyebrow,
        string title,
        string? message,
        string? icon,
        string? acceptText,
        string? cancelText,
        bool isDestructiveAccept,
        Func<Action<TResult>, View?> buildBody,
        Func<Action<TResult>, (bool accepted, TResult? value, string? error)> resolveAccept,
        bool isInputPrompt = false,
        Action? onShown = null,
        Action? onClosing = null,
        string? secondaryText = null,
        Func<TResult>? secondaryResult = null,
        double maxCardWidth = 520,
        CancellationToken cancellationToken = default)
    {
        var root = EnsureRootGrid(page);
        if (root == null) return default!;

        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var eyebrowLabel = new Label
        {
            Text = eyebrow.ToUpperInvariant(),
            TextColor = NeonPurpleBright,
            FontFamily = "OpenSansSemibold",
            FontSize = 11,
            CharacterSpacing = 1.8
        };
        var titleLabel = new Label
        {
            Text = title,
            TextColor = TextPrimary,
            FontFamily = "OpenSansSemibold",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        };
        SemanticProperties.SetHeadingLevel(titleLabel, SemanticHeadingLevel.Level1);

        var titleStack = new VerticalStackLayout { Spacing = 3 };
        titleStack.Children.Add(eyebrowLabel);
        titleStack.Children.Add(titleLabel);

        View headerView;
        if (!string.IsNullOrWhiteSpace(icon))
        {
            var iconChip = new Border
            {
                WidthRequest = 38,
                HeightRequest = 38,
                BackgroundColor = Surface2,
                Stroke = CardBorder,
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 11 },
                Padding = 8,
                VerticalOptions = LayoutOptions.Start,
                Content = new Image
                {
                    Source = icon,
                    WidthRequest = 20,
                    HeightRequest = 20,
                    Aspect = Aspect.AspectFit
                }
            };
            var headerGrid = new Grid
            {
                ColumnDefinitions =
                [
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star)
                ],
                ColumnSpacing = 12
            };
            headerGrid.Add(iconChip, 0, 0);
            headerGrid.Add(titleStack, 1, 0);
            headerView = headerGrid;
        }
        else
        {
            headerView = titleStack;
        }

        var headerSection = new VerticalStackLayout { Spacing = 6 };
        headerSection.Children.Add(headerView);

        if (!string.IsNullOrWhiteSpace(message))
        {
            headerSection.Children.Add(new Label
            {
                Text = message,
                TextColor = TextSecondary,
                FontSize = 13.5,
                LineBreakMode = LineBreakMode.WordWrap
            });
        }

        var errorLabel = new Label
        {
            IsVisible = false,
            TextColor = ErrorText,
            FontFamily = "OpenSansSemibold",
            FontSize = 12.5,
            LineBreakMode = LineBreakMode.WordWrap
        };
        headerSection.Children.Add(errorLabel);

        var overlay = new Grid
        {
            ZIndex = 40,
            BackgroundColor = BackdropColor,
            Padding = new Thickness(16),
            VerticalOptions = LayoutOptions.Fill,
            HorizontalOptions = LayoutOptions.Fill
        };
        Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, root.ColumnDefinitions.Count));

        IDisposable? dismissReg = null;
        void Finish(TResult value)
        {
            dismissReg?.Dispose();
            dismissReg = null;
            if (tcs.TrySetResult(value))
            {
                onClosing?.Invoke();
                root.Children.Remove(overlay);
            }
        }

        var bodyContent = buildBody(Finish);
        var bodyScroll = new ScrollView
        {
            IsVisible = bodyContent != null,
            MaximumHeightRequest = 340,
            Content = bodyContent
        };

        var footer = new FlexLayout
        {
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = !string.IsNullOrWhiteSpace(secondaryText)
                ? Microsoft.Maui.Layouts.FlexJustify.SpaceBetween
                : Microsoft.Maui.Layouts.FlexJustify.End,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        Button? defaultFocusButton = null;
        if (!string.IsNullOrWhiteSpace(secondaryText))
        {
            var secondaryButton = CreateFooterButton(secondaryText, isPrimary: false, isDestructive: false,
                () => Finish(secondaryResult != null ? secondaryResult() : default!));
            secondaryButton.Margin = new Thickness(0, 0, 10, 0);
            footer.Children.Add(secondaryButton);
        }
        var rightButtons = new HorizontalStackLayout
        {
            Spacing = 10,
            HorizontalOptions = LayoutOptions.End
        };
        if (!string.IsNullOrWhiteSpace(cancelText))
        {
            var cancelButton = CreateFooterButton(cancelText, isPrimary: false, isDestructive: false, () => Finish(default!));
            rightButtons.Children.Add(cancelButton);
            defaultFocusButton ??= cancelButton;
        }
        if (!string.IsNullOrWhiteSpace(acceptText))
        {
            var acceptButton = CreateFooterButton(acceptText, isPrimary: true, isDestructive: isDestructiveAccept, () =>
            {
                var (accepted, value, error) = resolveAccept(Finish);
                if (!accepted)
                {
                    errorLabel.Text = error ?? string.Empty;
                    errorLabel.IsVisible = !string.IsNullOrWhiteSpace(error);
                    return;
                }
                Finish(value!);
            });
            rightButtons.Children.Add(acceptButton);
            defaultFocusButton = acceptButton;
        }
        footer.Children.Add(rightButtons);

        var cardGrid = new Grid
        {
            RowDefinitions =
            [
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            ],
            RowSpacing = 14
        };
        cardGrid.Add(headerSection, 0, 0);
        if (bodyContent != null) cardGrid.Add(bodyScroll, 0, 1);
        cardGrid.Add(footer, 0, 2);

        var alignTopForKeyboard = isInputPrompt && OperatingSystem.IsAndroid();
        var card = new Border
        {
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = alignTopForKeyboard ? LayoutOptions.Start : LayoutOptions.Center,
            Margin = alignTopForKeyboard ? new Thickness(0, 16, 0, 12) : Thickness.Zero,
            MaximumWidthRequest = maxCardWidth,
            BackgroundColor = CardBg,
            Stroke = CardBorder,
            StrokeThickness = 1.5,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            Padding = new Thickness(20, 18),
            Shadow = new Shadow { Brush = NeonPurple, Offset = new Point(0, 8), Radius = 24, Opacity = 0.32f },
            Content = cardGrid
        };
        // Absorbe toques dentro de la tarjeta para no cerrar el diálogo accidentalmente.
        card.GestureRecognizers.Add(new TapGestureRecognizer());

        var backdrop = new ContentView { BackgroundColor = Colors.Transparent };
        var backdropTap = new TapGestureRecognizer();
        backdropTap.Tapped += (_, _) => Finish(default!);
        backdrop.GestureRecognizers.Add(backdropTap);
        overlay.Children.Add(backdrop);
        overlay.Children.Add(card);

        void SyncResponsiveSize()
        {
            var w = overlay.Width > 0 ? overlay.Width : page.Width;
            var h = overlay.Height > 0 ? overlay.Height : page.Height;
            if (w <= 0 || h <= 0) return;
            var compact = w < 480 || h < 500;
            var basePad = compact ? 12.0 : 20.0;
#if ANDROID
            var rawInsets = AndroidSafeArea.Current;
            var insets = new SafeAreaInsetsValues(
                rawInsets.Left,
                rawInsets.Top,
                rawInsets.Right,
                rawInsets.Bottom,
                rawInsets.ImeBottom);
            var pageHandlesSafeArea = page.SafeAreaEdges != Microsoft.Maui.SafeAreaEdges.None;
#else
            var insets = default(SafeAreaInsetsValues);
            const bool pageHandlesSafeArea = true;
#endif
            var pad = SafeAreaLayoutMath.ComputeDialogOverlayPadding(
                basePad,
                insets,
                pageHandlesSafeArea,
                alignTopForKeyboard);

            overlay.Padding = new Thickness(pad.Left, pad.Top, pad.Right, pad.Bottom);
            card.Padding = compact ? new Thickness(16, 14) : new Thickness(20, 18);
            card.WidthRequest = Math.Min(maxCardWidth, SafeAreaLayoutMath.ComputeDialogCardWidth(w, pad, maxCardWidth));
            bodyScroll.MaximumHeightRequest = SafeAreaLayoutMath.ComputeDialogBodyMaxHeight(
                h,
                pad,
                alignTopForKeyboard,
                compact);
        }

        overlay.SizeChanged += (_, _) => SyncResponsiveSize();
#if ANDROID
        void OnSafeAreaChanged(AndroidSafeInsets _) =>
            MainThread.BeginInvokeOnMainThread(SyncResponsiveSize);
        AndroidSafeArea.Changed += OnSafeAreaChanged;
#endif

        void OnPageDisappearing(object? sender, EventArgs args) => Finish(default!);
        page.Disappearing += OnPageDisappearing;
        dismissReg = DismissCoordinator.Push(() => MainThread.BeginInvokeOnMainThread(() => Finish(default!)));
        using var cancelReg = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() => MainThread.BeginInvokeOnMainThread(() =>
            {
                dismissReg?.Dispose();
                dismissReg = null;
                if (tcs.TrySetCanceled(cancellationToken))
                {
                    onClosing?.Invoke();
                    root.Children.Remove(overlay);
                }
            }))
            : default;

        root.Children.Add(overlay);
        SyncResponsiveSize();

        page.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(45), () =>
        {
            if (!tcs.Task.IsCompleted)
            {
                if (onShown != null) onShown();
                else defaultFocusButton?.Focus();
            }
        });

        try
        {
            return await tcs.Task;
        }
        finally
        {
#if ANDROID
            AndroidSafeArea.Changed -= OnSafeAreaChanged;
#endif
            page.Disappearing -= OnPageDisappearing;
            dismissReg?.Dispose();
            dismissReg = null;
        }
    }
}
