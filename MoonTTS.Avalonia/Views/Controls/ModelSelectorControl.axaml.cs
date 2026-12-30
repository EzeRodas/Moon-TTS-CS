using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MoonTTS.Avalonia.ViewModels.Settings;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Avalonia.Views.Controls;

/* File Structure:
        - ModelSelectorControl (UserControl)
            - AccessibleNameProperty : StyledProperty<string?>
            - UnavailableTooltipProperty : StyledProperty<string?>
            - FocusComboBox() : void
            - OnModelRowPointerPressed(object?, PointerPressedEventArgs) : void
            - OnModelRowKeyDown(object?, KeyEventArgs) : void
*/

/* Reusable model selector ComboBox handling group separators and explicit activation of uninstalled models */
public partial class ModelSelectorControl : UserControl
{
    public static readonly StyledProperty<string?> AccessibleNameProperty =
        AvaloniaProperty.Register<ModelSelectorControl, string?>(nameof(AccessibleName));

    public static readonly StyledProperty<string?> UnavailableTooltipProperty =
        AvaloniaProperty.Register<ModelSelectorControl, string?>(nameof(UnavailableTooltip));

    /* Localized accessibility name forwarded to the inner ComboBox */
    public string? AccessibleName
    {
        get => GetValue(AccessibleNameProperty);
        set => SetValue(AccessibleNameProperty, value);
    }

    /* Localized tooltip shown on model dropdown rows */
    public string? UnavailableTooltip
    {
        get => GetValue(UnavailableTooltipProperty);
        set => SetValue(UnavailableTooltipProperty, value);
    }

    /* Initializes the model selector control */
    public ModelSelectorControl()
    {
        InitializeComponent();
    }

    /* Moves keyboard focus directly to the inner ComboBox */
    public void FocusComboBox() => SelectorCombo?.Focus();

    /* Intercepts clicks on uninstalled models before ComboBoxItem selects them and redirects to Engine Management */
    private void OnModelRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ModelMetadata { IsUnavailable: true } } row)
            return;

        e.Handled = true;
        if (row.FindAncestorOfType<ComboBox>() is { } comboBox)
            comboBox.IsDropDownOpen = false;

        if (DataContext is EngineSettingsViewModel vm)
            vm.ActivateUnavailableModel();
    }

    /* Allows keyboard users to press Enter or Space on an unavailable model row to open Engine Management */
    private void OnModelRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space)
            return;

        if (sender is not Control { DataContext: ModelMetadata { IsUnavailable: true } } row)
            return;

        e.Handled = true;
        if (row.FindAncestorOfType<ComboBox>() is { } comboBox)
            comboBox.IsDropDownOpen = false;

        if (DataContext is EngineSettingsViewModel vm)
            vm.ActivateUnavailableModel();
    }
}
