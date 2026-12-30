using Avalonia;
using Avalonia.Controls;

namespace MoonTTS.Avalonia.Views.Tabs;

/* File Structure:
        - EngineSettingsTab (UserControl)
            - StatusMessageProperty : StyledProperty<string?>
            - EngineSettingsTab()
*/

/* Advanced Settings tab view for active model selection, voice preset, speed, and custom model directory */
public partial class EngineSettingsTab : UserControl
{
    public static readonly StyledProperty<string?> StatusMessageProperty =
        AvaloniaProperty.Register<EngineSettingsTab, string?>(nameof(StatusMessage));

    /* Transient status or error message forwarded from SettingsViewModel */
    public string? StatusMessage
    {
        get => GetValue(StatusMessageProperty);
        set => SetValue(StatusMessageProperty, value);
    }

    /* Initializes the TTS Engine settings tab view */
    public EngineSettingsTab()
    {
        InitializeComponent();
    }
}
