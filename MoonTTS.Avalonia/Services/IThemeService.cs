namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - IThemeService (Interface)
            - IsDarkTheme : bool
            - ApplyTheme(string?) : void
*/

/* Abstracts Avalonia application theme inspection and switching so ViewModels stay decoupled and testable */
public interface IThemeService
{
    /* Returns true when the currently active UI theme variant is Dark */
    bool IsDarkTheme { get; }

    /* Applies the requested theme mode ("System", "Light", or "Dark") to the running application */
    void ApplyTheme(string? themeMode);
}
