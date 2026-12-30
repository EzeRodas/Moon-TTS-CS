using System;
using Avalonia;
using Avalonia.Styling;

namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - ThemeService (Class)
            - IsDarkTheme : bool
            - ApplyTheme(string?) : void
            - ResolveVariant(string?) : ThemeVariant
*/

/* Manages the active Avalonia RequestedThemeVariant while preserving OS-default fallback */
public sealed class ThemeService : IThemeService
{
    /* Returns true when Avalonia's resolved theme variant is currently Dark */
    public bool IsDarkTheme => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    /* Applies the requested theme mode ("Dark", "Light", or "System"/default) to the Avalonia application */
    public void ApplyTheme(string? themeMode)
    {
        if (Application.Current == null)
            return;

        Application.Current.RequestedThemeVariant = ResolveVariant(themeMode);
    }

    /* Maps a persisted theme preference string onto the corresponding Avalonia ThemeVariant */
    internal static ThemeVariant ResolveVariant(string? themeMode)
    {
        if (string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase))
            return ThemeVariant.Dark;

        if (string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase))
            return ThemeVariant.Light;

        return ThemeVariant.Default;
    }
}
