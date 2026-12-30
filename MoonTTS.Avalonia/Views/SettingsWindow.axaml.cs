using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MoonTTS.Avalonia.ViewModels;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Avalonia.Views;

/* File Structure:
            - SettingsWindow
            - IsExiting : bool
            - LastDeactivatedTick : long
            - SettingsWindow()
            - SetOwnerWindow(MainWindow) : void
            - ResetToQuickView() : void
            - OnWindowDeactivated(object?, EventArgs) : void
            - OnModelRowPointerPressed(object?, PointerPressedEventArgs) : void
            - OnWindowPreviewKeyDown(object?, KeyEventArgs) : void
            - IsPureModifierKey(Key) : bool
            - ConvertKeyToStandardString(Key) : string?
            - OnClosing(WindowClosingEventArgs) : void
            - OnDataContextChanged(EventArgs) : void
            - OnViewModelPropertyChanged(object?, PropertyChangedEventArgs) : void
            - RepositionWindow(bool) : void
*/

public partial class SettingsWindow : Window
{
    public const double QuickWidth = 320;
    public const double QuickHeight = 520;
    public const double AdvancedWidth = 760;
    public const double AdvancedHeight = 540;

    private MainWindow? _mainWindow;
    private SettingsViewModel? _subscribedVm;
    
    /* Indicates whether the application is shutting down rather than hiding the settings window */
    public bool IsExiting { get; set; } = false;

    /* Monotonic tick recorded when the window auto-hides on deactivation so clicking the HUD settings button does not immediately reopen it */
    public long LastDeactivatedTick { get; set; }

    /* Initializes the settings popup dimensions and event handlers */
    public SettingsWindow()
    {
        InitializeComponent();

        Width = QuickWidth;
        Height = QuickHeight;

        Deactivated += OnWindowDeactivated;
        DataContextChanged += OnDataContextChanged;
        Closed += OnWindowClosed;
        AddHandler(KeyDownEvent, OnWindowPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    /* Links the main HUD window for absolute coordinate tracking */
    public void SetOwnerWindow(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    /* Resets window geometry and view-state back to compact Quick Settings */
    public void ResetToQuickView()
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.IsAdvancedView = false;
        }

        Width = QuickWidth;
        Height = QuickHeight;
        RepositionWindow(isAdvanced: false);
    }

    /* Automatically hides compact Quick Settings on focus loss while preserving open Advanced Settings or active hotkey capture */
    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.FlushPendingSave();

            if (vm.IsAdvancedView || vm.IsRecordingToggleHotkey || vm.IsRecordingPhraseHotkey)
                return;

            vm.CancelRecording();
        }
        LastDeactivatedTick = Environment.TickCount64;

        bool keepMainFocused = _mainWindow != null && (_mainWindow.IsActive || _mainWindow.IsPointerOver);
        Dispatcher.UIThread.Post(() =>
        {
            /* The settings window was re-activated before the deferred hide ran */
            if (IsActive)
                return;

            ResetToQuickView();
            Hide();

            if (keepMainFocused && _mainWindow is { IsVisible: true })
                _mainWindow.Activate();
        }, DispatcherPriority.Input);
    }

    /* Intercepts clicks on uninstalled models in the dropdown before ComboBoxItem selects them,
       closing the dropdown and redirecting to the Engine Management tab instead */
    private void OnModelRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: ModelMetadata { IsUnavailable: true } } row)
            return;

        e.Handled = true;

        if (row.FindAncestorOfType<ComboBox>() is { } comboBox)
            comboBox.IsDropDownOpen = false;

        if (DataContext is SettingsViewModel vm)
            vm.ActivateUnavailableModel();
    }

    /* Intercepts hotkey recording keys and handles contextual Escape dismissal across modes */
    private void OnWindowPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        if (vm.IsRecordingToggleHotkey || vm.IsRecordingPhraseHotkey)
        {
            if (e.Key == Key.Escape)
            {
                vm.CancelRecording();
                e.Handled = true;
                return;
            }

            if (IsPureModifierKey(e.Key))
            {
                e.Handled = true;
                return;
            }

            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            bool win = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            bool isFunctionKey = e.Key is >= Key.F1 and <= Key.F24;

            if (!ctrl && !alt && !shift && !win && !isFunctionKey)
            {
                vm.CancelRecording();
                e.Handled = true;
                return;
            }

            string? keyName = ConvertKeyToStandardString(e.Key);
            if (!string.IsNullOrEmpty(keyName))
            {
                try
                {
                    var combo = new ShortcutCombo(ctrl, alt, shift, win, keyName);
                    vm.ApplyRecordedHotkey(combo.ToString());
                }
                catch
                {
                    vm.CancelRecording();
                }
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (vm.Hotkeys.IsEditingProfile)
            {
                vm.Hotkeys.CancelAddProfileCommand.Execute(null);
                e.Handled = true;
            }
            else if (!string.IsNullOrEmpty(vm.ModelStatusMessage))
            {
                vm.ClearModelStatus();
                e.Handled = true;
            }
            else if (vm.IsAdvancedView)
            {
                vm.IsAdvancedView = false;
                e.Handled = true;
            }
        }
    }

    /* Allows keyboard users on a model ComboBox to press Enter on an unavailable model to open Engine Management */
    private void OnModelRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space)
            return;

        if (sender is not Control { DataContext: ModelMetadata { IsUnavailable: true } } row)
            return;

        e.Handled = true;
        if (row.FindAncestorOfType<ComboBox>() is { } comboBox)
            comboBox.IsDropDownOpen = false;

        if (DataContext is SettingsViewModel vm)
            vm.ActivateUnavailableModel();
    }

    /* Checks if the key is purely a modifier or system/lock key that should not terminate recording */
    private static bool IsPureModifierKey(Key key) =>
        key
            is Key.LeftCtrl
                or Key.RightCtrl
                or Key.LeftAlt
                or Key.RightAlt
                or Key.LeftShift
                or Key.RightShift
                or Key.LWin
                or Key.RWin
                or Key.System
                or Key.None
                or Key.CapsLock
                or Key.NumLock;

    /* Formats the pressed key to match ShortcutCombo standard names */
    private static string? ConvertKeyToStandardString(Key key)
    {
        if (key >= Key.A && key <= Key.Z)
            return key.ToString();

        if (key >= Key.D0 && key <= Key.D9)
            return ((int)key - (int)Key.D0).ToString();

        if (key >= Key.NumPad0 && key <= Key.NumPad9)
            return ((int)key - (int)Key.NumPad0).ToString();

        if (key >= Key.F1 && key <= Key.F24)
            return key.ToString();

        return key switch
        {
            Key.Space => "Space",
            Key.Enter => "Return",
            Key.Tab => "Tab",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null,
        };
    }

    /* Intercepts close to hide window, flush pending saves, and reset state instead of destroying window handle */
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.FlushPendingSave();

        if (!IsExiting)
        {
            e.Cancel = true;
            ResetToQuickView();
            Hide();
        }
        base.OnClosing(e);
    }

    /* Detaches previous ViewModel subscriptions to prevent leaks when DataContext swaps or window closes */
    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm != null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }

        if (DataContext is SettingsViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    /* Ensures PropertyChanged subscriptions are released when the window is closed */
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_subscribedVm != null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }
    }

    /* Responds to IsAdvancedView toggles and moves keyboard focus to the first control of the target view */
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            e.PropertyName == nameof(SettingsViewModel.IsAdvancedView)
            && DataContext is SettingsViewModel vm
        )
        {
            RepositionWindow(vm.IsAdvancedView);
            Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsAdvancedView)
                    AdvGeneralNavBtn?.Focus();
                else
                    QuickModelCombo?.Focus();
            }, DispatcherPriority.Input);
        }
    }

    /* Calculates absolute coordinates: Quick anchors above Settings button; Advanced centers horizontally */
    private void RepositionWindow(bool isAdvanced)
    {
        if (_mainWindow == null)
            return;

        double targetWidth = isAdvanced ? AdvancedWidth : QuickWidth;
        double targetHeight = isAdvanced ? AdvancedHeight : QuickHeight;
        var screen =
            _mainWindow.Screens.ScreenFromWindow(_mainWindow) ?? _mainWindow.Screens.Primary;
        double scaling = screen is { Scaling: > 0 } ? screen.Scaling : (_mainWindow.RenderScaling > 0 ? _mainWindow.RenderScaling : 1.0);

        Width = targetWidth;
        Height = targetHeight;

        int targetX;
        if (!isAdvanced)
        {
            /* Quick Settings: Anchor directly above the Settings button (offset 120px) */
            targetX = _mainWindow.Position.X + (int)Math.Round(120 * scaling);
        }
        else
        {
            /* Advanced Settings: Horizontally centered with MainWindow */
            int mainCenterX =
                _mainWindow.Position.X + (int)Math.Round((_mainWindow.Width / 2.0) * scaling);
            targetX = mainCenterX - (int)Math.Round((targetWidth / 2.0) * scaling);
        }

        /* Y sits directly above the HUD */
        int targetY = _mainWindow.Position.Y - (int)Math.Round((targetHeight + 8) * scaling);

        /* Clamping within active monitor working area */
        if (screen != null)
        {
            var wa = screen.WorkingArea;
            int winWidthPx = (int)Math.Round(targetWidth * scaling);
            int winHeightPx = (int)Math.Round(targetHeight * scaling);

            if (targetX + winWidthPx > wa.Right)
                targetX = wa.Right - winWidthPx - (int)Math.Round(12 * scaling);
            if (targetX < wa.X)
                targetX = wa.X + (int)Math.Round(12 * scaling);

            /* If not enough room above HUD, flip to below HUD and clamp vertically */
            if (targetY < wa.Y)
                targetY = _mainWindow.Position.Y + (int)Math.Round((_mainWindow.Height + 8) * scaling);
            if (targetY + winHeightPx > wa.Bottom)
                targetY = Math.Max(wa.Y, wa.Bottom - winHeightPx - (int)Math.Round(12 * scaling));
        }

        Position = new PixelPoint(targetX, targetY);
    }
}
