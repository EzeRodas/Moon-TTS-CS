using Avalonia;
using Avalonia.Controls;

namespace MoonTTS.Avalonia.Views.Tabs;

/* File Structure:
        - HotkeysSettingsTab (UserControl)
            - StatusMessageProperty : StyledProperty<string?>
            - HotkeysSettingsTab()
*/

/* Advanced Settings tab view for global toggle shortcuts, profiles, and phrase hotkeys */
public partial class HotkeysSettingsTab : UserControl
{
    public static readonly StyledProperty<string?> StatusMessageProperty =
        AvaloniaProperty.Register<HotkeysSettingsTab, string?>(nameof(StatusMessage));

    /* Transient status or error message forwarded from SettingsViewModel */
    public string? StatusMessage
    {
        get => GetValue(StatusMessageProperty);
        set => SetValue(StatusMessageProperty, value);
    }

    /* Initializes the Hotkeys settings tab view */
    public HotkeysSettingsTab()
    {
        InitializeComponent();
    }
}
