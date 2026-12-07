using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class SafeAreaLayoutMathTests
{
    [Fact]
    public void ComputeDialogOverlayPadding_EdgeToEdgePage_AppliesSystemBarsCutoutAndIme()
    {
        var insets = new SafeAreaInsetsValues(Left: 32, Top: 48, Right: 16, Bottom: 24, ImeBottom: 280);

        // Sobre ReaderPage (SafeAreaEdges.None): añade barra de estado, muescas laterales y barra de gestos
        var normalDialog = SafeAreaLayoutMath.ComputeDialogOverlayPadding(
            basePadding: 12,
            insets,
            pageHandlesContainerSafeArea: false,
            isInputPrompt: false);

        Assert.Equal(44, normalDialog.Left);
        Assert.Equal(60, normalDialog.Top);
        Assert.Equal(28, normalDialog.Right);
        Assert.Equal(36, normalDialog.Bottom);

        // Con teclado virtual en prompt de texto: respeta altura de IME sin perder área superior/lateral
        var promptDialog = SafeAreaLayoutMath.ComputeDialogOverlayPadding(
            basePadding: 12,
            insets,
            pageHandlesContainerSafeArea: false,
            isInputPrompt: true);

        Assert.Equal(44, promptDialog.Left);
        Assert.Equal(60, promptDialog.Top);
        Assert.Equal(28, promptDialog.Right);
        Assert.Equal(292, promptDialog.Bottom);
    }

    [Fact]
    public void ComputeDialogOverlayPadding_ContainerSafeAreaPage_AvoidsDoubleSystemBarPadding()
    {
        var insets = new SafeAreaInsetsValues(Left: 0, Top: 44, Right: 0, Bottom: 24, ImeBottom: 260);

        var normalOnLibrary = SafeAreaLayoutMath.ComputeDialogOverlayPadding(
            basePadding: 16,
            insets,
            pageHandlesContainerSafeArea: true,
            isInputPrompt: false);

        Assert.Equal(16, normalOnLibrary.Left);
        Assert.Equal(16, normalOnLibrary.Top);
        Assert.Equal(16, normalOnLibrary.Right);
        Assert.Equal(16, normalOnLibrary.Bottom);

        // Cuando aparece el teclado sobre una página con SafeArea Container, solo añade el exceso del IME sobre la barra inferior
        var promptOnLibrary = SafeAreaLayoutMath.ComputeDialogOverlayPadding(
            basePadding: 16,
            insets,
            pageHandlesContainerSafeArea: true,
            isInputPrompt: true);

        Assert.Equal(16, promptOnLibrary.Top);
        Assert.Equal(16 + (260 - 24), promptOnLibrary.Bottom);
    }

    [Fact]
    public void ComputeDialogCardWidthAndHeight_StayWithinSafeViewportBounds()
    {
        var pad = new OverlayPaddingValues(44, 60, 28, 36);
        var landscapeWidth = SafeAreaLayoutMath.ComputeDialogCardWidth(viewportWidth: 800, pad);
        Assert.Equal(520, landscapeWidth);

        var narrowPhoneWidth = SafeAreaLayoutMath.ComputeDialogCardWidth(viewportWidth: 360, pad);
        Assert.Equal(288, narrowPhoneWidth);

        var bodyHeight = SafeAreaLayoutMath.ComputeDialogBodyMaxHeight(
            viewportHeight: 400,
            pad,
            alignTopForKeyboard: false,
            compact: true);
        Assert.InRange(bodyHeight, 110, 360);
    }
}
