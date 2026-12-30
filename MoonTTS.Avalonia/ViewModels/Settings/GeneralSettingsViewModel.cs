using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MoonTTS.Avalonia.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Entities;

namespace MoonTTS.Avalonia.ViewModels.Settings;

/* File Structure:
        - GeneralSettingsViewModel(IWindowService?, IOsShellService?, Action, Action<string>, Func<bool>, IThemeService?)
        - IsLinux : bool
        - LoadLanguages() : void
        - Load(AppConfig) : void
        - ApplyTo(AppConfig) : void
        - NormalizeThemePreference(string?) : string
        - OnIsDarkThemeChanged(bool) : void
        - OnSelectedLanguageChanged(LanguageOption?) : void
        - OnAlwaysOnTopChanged(bool) : void
        - OpenLogsFolder() : void
*/

/* Manages the General settings tab state, display language switching, window behavior, and log directory launch */
public partial class GeneralSettingsViewModel : ViewModelBase
{
    private readonly IWindowService? _windowService;
    private readonly IOsShellService? _osShellService;
    private readonly IThemeService? _themeService;
    private readonly Action _autoSave;
    private readonly Action<string> _showStatus;
    private readonly Func<bool> _isLoading;

    /* Tracks the persisted theme mode ("System", "Light", or "Dark") so editing unrelated settings preserves OS-default tracking */
    private string _themePreference = "System";

    [ObservableProperty]
    private int _selectedMonitorIndex;

    [ObservableProperty]
    private bool _alwaysOnTop = true;

    [ObservableProperty]
    private bool _openOnStartup;

    [ObservableProperty]
    private bool _hideOnSynth;

    [ObservableProperty]
    private bool _queueSpeech;

    [ObservableProperty]
    private bool _rememberPosition;

    [ObservableProperty]
    private bool _createMicOnStartup;

    /* True when Dark Mode is currently active or selected */
    [ObservableProperty]
    private bool _isDarkTheme;

    /* Selected UI display language */
    [ObservableProperty]
    private LanguageOption? _selectedLanguage;

    /* Available built-in and custom UI display languages */
    public ObservableCollection<LanguageOption> AvailableLanguages { get; } = new();

    /* True only on Linux, where PulseAudio / PipeWire null-sink virtual microphones can be created */
    public bool IsLinux => OperatingSystem.IsLinux();

    /* Initializes general settings with window, OS shell, theme, and coordinator callbacks */
    public GeneralSettingsViewModel(
        IWindowService? windowService,
        IOsShellService? osShellService,
        Action autoSave,
        Action<string> showStatus,
        Func<bool> isLoading,
        IThemeService? themeService = null)
    {
        _windowService = windowService;
        _osShellService = osShellService;
        _themeService = themeService;
        _autoSave = autoSave;
        _showStatus = showStatus;
        _isLoading = isLoading;
    }

    /* Populates the selectable UI languages from built-in and custom locale packs */
    public void LoadLanguages()
    {
        AvailableLanguages.Clear();
        foreach (var lang in LocalizationService.Instance.GetAvailableLanguages())
            AvailableLanguages.Add(lang);
    }

    /* Hydrates general setting properties from the given application configuration snapshot */
    public void Load(AppConfig appConfig)
    {
        LoadLanguages();
        SelectedLanguage = AvailableLanguages.FirstOrDefault(l =>
                string.Equals(l.Code, appConfig.Language, StringComparison.OrdinalIgnoreCase))
            ?? AvailableLanguages.FirstOrDefault();

        SelectedMonitorIndex = appConfig.DefaultMonitor;
        OpenOnStartup = appConfig.OpenOnStartup;
        AlwaysOnTop = appConfig.AlwaysOnTop;
        HideOnSynth = appConfig.HideOnSynth;
        QueueSpeech = appConfig.QueueSpeech;
        RememberPosition = appConfig.RememberPosition;
        CreateMicOnStartup = appConfig.CreateMicOnStartup;

        _themePreference = NormalizeThemePreference(appConfig.Theme);
        IsDarkTheme = _themePreference switch
        {
            "Dark" => true,
            "Light" => false,
            _ => _themeService?.IsDarkTheme ?? false
        };
    }

    /* Copies general setting values onto the target application configuration snapshot */
    public void ApplyTo(AppConfig appConfig)
    {
        appConfig.DefaultMonitor = SelectedMonitorIndex;
        appConfig.OpenOnStartup = OpenOnStartup;
        appConfig.AlwaysOnTop = AlwaysOnTop;
        appConfig.HideOnSynth = HideOnSynth;
        appConfig.QueueSpeech = QueueSpeech;
        appConfig.RememberPosition = RememberPosition;
        appConfig.CreateMicOnStartup = CreateMicOnStartup;
        appConfig.Language = SelectedLanguage?.Code ?? LocalizationService.Instance.CurrentLanguage;
        appConfig.Theme = _themePreference;
    }

    /* Normalizes any persisted theme string to canonical "System", "Light", or "Dark" */
    private static string NormalizeThemePreference(string? theme)
    {
        if (string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase))
            return "Dark";

        if (string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase))
            return "Light";

        return "System";
    }

    /* Switches and persists the user's explicit Light/Dark theme selection immediately */
    partial void OnIsDarkThemeChanged(bool value)
    {
        if (_isLoading())
            return;

        _themePreference = value ? "Dark" : "Light";
        _themeService?.ApplyTheme(_themePreference);
        _autoSave();
    }

    /* Applies and persists a newly selected UI display language immediately */
    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (_isLoading() || value == null)
            return;

        LocalizationService.Instance.SetLanguage(value.Code);
        _autoSave();
    }

    /* Applies the new on-top state to the open windows right away, then persists it */
    partial void OnAlwaysOnTopChanged(bool value)
    {
        if (_isLoading())
            return;

        _windowService?.ApplyAlwaysOnTop(value);
        _autoSave();
    }

    partial void OnSelectedMonitorIndexChanged(int value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnOpenOnStartupChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnHideOnSynthChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnQueueSpeechChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnRememberPositionChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnCreateMicOnStartupChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    /* Opens the rotating logs folder via the injected OS shell service */
    [RelayCommand]
    private void OpenLogsFolder()
    {
        if (_osShellService == null)
            return;

        var result = _osShellService.OpenDirectory(AppLogger.LogDirectory);
        if (result.IsFailure)
        {
            string error = result.ErrorMessage ?? "Failed to open logs folder.";
            AppLogger.Warning("GeneralSettingsViewModel", error);
            _showStatus(error);
        }
    }
}
