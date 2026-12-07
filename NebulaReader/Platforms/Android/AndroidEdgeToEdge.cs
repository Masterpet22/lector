using Android.Views;
using AndroidX.Core.View;

namespace NebulaReader.Services;

/// <summary>
/// Configuración moderna y retrocompatible de pantalla de borde a borde (Android 7–16 / API 24–36):
/// barras de sistema transparentes, iconos claros sobre fondo oscuro y cero llamadas a
/// <c>LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES</c> ni a APIs de color obsoletas en API 35+.
/// </summary>
internal static class AndroidEdgeToEdge
{
    public static void Apply(Android.Views.Window? window, Android.Graphics.Color canvasBackground)
    {
        if (window == null) return;

        WindowCompat.SetDecorFitsSystemWindows(window, false);
        window.DecorView.SetBackgroundColor(canvasBackground);

        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422
            window.SetStatusBarColor(Android.Graphics.Color.Transparent);
            window.SetNavigationBarColor(Android.Graphics.Color.Transparent);
#pragma warning restore CA1422

            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                window.StatusBarContrastEnforced = false;
                window.NavigationBarContrastEnforced = false;
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(30) && window.Attributes is { } attrs)
            {
                attrs.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.Always;
                window.Attributes = attrs;
            }
        }

        ApplyDarkSystemBarAppearance(window);
    }

    public static void ApplyDarkSystemBarAppearance(Android.Views.Window? window)
    {
        if (window == null) return;
        var controller = WindowCompat.GetInsetsController(window, window.DecorView);
        if (controller == null) return;
        controller.AppearanceLightStatusBars = false;
        controller.AppearanceLightNavigationBars = false;
    }
}
