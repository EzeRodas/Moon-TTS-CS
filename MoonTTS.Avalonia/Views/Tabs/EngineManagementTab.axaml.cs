using Avalonia;
using Avalonia.Controls;

namespace MoonTTS.Avalonia.Views.Tabs;

/* File Structure:
        - EngineManagementTab (UserControl)
            - StatusMessageProperty : StyledProperty<string?>
            - EngineManagementTab()
*/

/* Advanced Settings tab view for downloading, deleting, and rescanning TTS engine models */
public partial class EngineManagementTab : UserControl
{
    public static readonly StyledProperty<string?> StatusMessageProperty =
        AvaloniaProperty.Register<EngineManagementTab, string?>(nameof(StatusMessage));

    /* Transient status or error message forwarded from SettingsViewModel */
    public string? StatusMessage
    {
        get => GetValue(StatusMessageProperty);
        set => SetValue(StatusMessageProperty, value);
    }

    /* Initializes the Engine Management tab view */
    public EngineManagementTab()
    {
        InitializeComponent();
    }
}
