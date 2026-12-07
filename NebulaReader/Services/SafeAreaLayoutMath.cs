namespace NebulaReader.Services;

public readonly record struct SafeAreaInsetsValues(
    double Left,
    double Top,
    double Right,
    double Bottom,
    double ImeBottom = 0);

public readonly record struct OverlayPaddingValues(
    double Left,
    double Top,
    double Right,
    double Bottom)
{
    public double Horizontal => Left + Right;
    public double Vertical => Top + Bottom;
}

/// <summary>
/// Cálculos puros de áreas seguras para diálogos y paneles superpuestos en modo borde a borde
/// (barra de estado, barra de navegación, muesca/cámara y teclado virtual).
/// </summary>
public static class SafeAreaLayoutMath
{
    public static OverlayPaddingValues ComputeDialogOverlayPadding(
        double basePadding,
        SafeAreaInsetsValues insets,
        bool pageHandlesContainerSafeArea,
        bool isInputPrompt)
    {
        var pad = Math.Max(0, basePadding);
        var leftInset = pageHandlesContainerSafeArea ? 0 : Math.Max(0, insets.Left);
        var topInset = pageHandlesContainerSafeArea ? 0 : Math.Max(0, insets.Top);
        var rightInset = pageHandlesContainerSafeArea ? 0 : Math.Max(0, insets.Right);
        var barBottomInset = pageHandlesContainerSafeArea ? 0 : Math.Max(0, insets.Bottom);
        var keyboardInset = isInputPrompt
            ? Math.Max(0, insets.ImeBottom - (pageHandlesContainerSafeArea ? Math.Max(0, insets.Bottom) : 0))
            : 0;
        var effectiveBottom = Math.Max(barBottomInset, keyboardInset);

        return new OverlayPaddingValues(
            Left: pad + leftInset,
            Top: pad + topInset,
            Right: pad + rightInset,
            Bottom: pad + effectiveBottom);
    }

    public static double ComputeDialogCardWidth(
        double viewportWidth,
        OverlayPaddingValues overlayPadding,
        double maxWidth = 520,
        double minWidth = 240)
    {
        var available = Math.Max(0, viewportWidth - overlayPadding.Horizontal);
        if (available <= 0) return minWidth;
        return Math.Min(maxWidth, Math.Max(Math.Min(minWidth, available), available));
    }

    public static double ComputeDialogBodyMaxHeight(
        double viewportHeight,
        OverlayPaddingValues overlayPadding,
        bool alignTopForKeyboard,
        bool compact)
    {
        var available = Math.Max(0, viewportHeight - overlayPadding.Vertical);
        if (alignTopForKeyboard)
            return Math.Max(96, Math.Min(210, available * 0.34));

        return Math.Max(110, Math.Min(360, available - (compact ? 190 : 220)));
    }
}
