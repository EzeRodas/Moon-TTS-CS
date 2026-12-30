using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MoonTTS.Avalonia.Services;
using MoonTTS.Avalonia.ViewModels.Settings;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Avalonia.ViewModels;

/* File Structure:
        - AdvancedTab (Enum)
        - SettingsViewModel(SettingsManager, IAudioPlayer, IWindowService, DownloadManager, ISpeechPipeline?, DictionaryManager?, HotkeyManager?, HistoryManager?, ITtsEngineProvider?, ProfileManager?, IOsShellService?, IThemeService?)
        - General : GeneralSettingsViewModel
        - Audio : AudioSettingsViewModel
        - Engine : EngineSettingsViewModel
        - Dictionary : DictionarySettingsViewModel
        - History : HistorySettingsViewModel
        - Hotkeys : HotkeysSettingsViewModel
        - EngineManagement : EngineManagementViewModel
        - IsRecordingToggleHotkey : bool
        - IsRecordingPhraseHotkey : bool
        - ApplyRecordedHotkey(string) : void
        - CancelRecording() : void
        - LoadSettings(bool) : void
        - RunWhileLoading(Action) : void
        - OnLanguageChanged() : void
        - ShowModelStatus(string) : void
        - ClearModelStatus() : void
        - AutoSave() : void
        - FlushPendingSave() : void
        - SwitchToAdvanced() : void
        - SwitchToQuick() : void
        - NavigateToEngineManagement() : void
        - SelectTab(AdvancedTab) : void
        - Close() : void
        - ExitApp() : void
        - Dispose() : void
*/

public enum AdvancedTab
{
    General,
    Audio,
    Dictionary,
    Engine,
    EngineManagement,
    Hotkeys,
    History,
}

/* Slim coordinator composing per-tab settings ViewModels, debounced persistence, and transient status banners */
public partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsManager? _settingsManager;
    private readonly IWindowService? _windowService;

    private bool _isLoading;
    private bool _disposed;
    private readonly Lock _saveLock = new();
    private CancellationTokenSource? _saveDebounceCts;
    private readonly TransientStatusBanner _statusBanner;
    private bool _hasPendingSave;
    private AppConfig? _pendingAppConfig;
    private ModelId? _pendingEngineModel;
    private EngineConfig? _pendingEngineConfig;

    /* Composed per-tab child ViewModels */
    public GeneralSettingsViewModel General { get; }
    public AudioSettingsViewModel Audio { get; }
    public EngineSettingsViewModel Engine { get; }
    public DictionarySettingsViewModel Dictionary { get; }
    public HistorySettingsViewModel History { get; }
    public HotkeysSettingsViewModel Hotkeys { get; }
    public EngineManagementViewModel EngineManagement { get; }

    /* View Mode & Active Tab */
    [ObservableProperty]
    private bool _isAdvancedView;

    [ObservableProperty]
    private AdvancedTab _selectedTab = AdvancedTab.General;

    /* Feedback shown under the model selectors or on Engine Management / Hotkeys tabs */
    [ObservableProperty]
    private string? _modelStatusMessage;

    /* Forwarding properties/methods used by SettingsWindow keyboard-capture code-behind */
    public bool IsRecordingToggleHotkey => Hotkeys.IsRecordingToggleHotkey;
    public bool IsRecordingPhraseHotkey => Hotkeys.IsRecordingPhraseHotkey;
    public void ApplyRecordedHotkey(string shortcut) => Hotkeys.ApplyRecordedHotkey(shortcut);
    public void CancelRecording() => Hotkeys.CancelRecording();

    /* Design-time constructor for Avalonia previewer */
    protected SettingsViewModel()
        : this(null!, null!, null!, null!, null, null, null, null, null, null, null, null) { }

    /* Main DI constructor */
    public SettingsViewModel(
        SettingsManager settingsManager,
        IAudioPlayer audioPlayer,
        IWindowService windowService,
        DownloadManager downloadManager,
        ISpeechPipeline? speechPipeline = null,
        DictionaryManager? dictManager = null,
        HotkeyManager? hotkeyManager = null,
        HistoryManager? historyManager = null,
        ITtsEngineProvider? engineProvider = null,
        ProfileManager? profileManager = null,
        IOsShellService? osShellService = null,
        IThemeService? themeService = null)
    {
        _settingsManager = settingsManager;
        _windowService = windowService;
        _statusBanner = new TransientStatusBanner(msg => ModelStatusMessage = msg);

        General = new GeneralSettingsViewModel(
            windowService,
            osShellService ?? new OsShellService(),
            AutoSave,
            ShowModelStatus,
            () => _isLoading,
            themeService);
        Audio = new AudioSettingsViewModel(
            settingsManager,
            audioPlayer,
            AutoSave,
            () => _isLoading,
            RunWhileLoading);
        Engine = new EngineSettingsViewModel(
            settingsManager,
            downloadManager,
            engineProvider,
            AutoSave,
            ShowModelStatus,
            () => ModelStatusMessage = null,
            NavigateToEngineManagement,
            () => _isLoading,
            RunWhileLoading);
        Dictionary = new DictionarySettingsViewModel(dictManager, ShowModelStatus);
        History = new HistorySettingsViewModel(historyManager, speechPipeline, ShowModelStatus);
        Hotkeys = new HotkeysSettingsViewModel(settingsManager, hotkeyManager, profileManager, AutoSave, ShowModelStatus);
        EngineManagement = new EngineManagementViewModel(
            downloadManager,
            Engine.UpdateAvailableModelDownloadState,
            Engine.EnsureModelUnloadedBeforeDeleteAsync,
            () => Engine.RefreshVoicesAsync(),
            Engine.OnEnginesRescanned,
            ShowModelStatus);

        if (_settingsManager != null && audioPlayer != null)
        {
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            Engine.LoadTtsEngines();
            EngineManagement.Load();
            General.LoadLanguages();
            LoadSettings(refreshDevices: false);

            /* Enumerate audio devices off the UI thread so opening Settings never blocks on OS subprocesses */
            _ = Audio.LoadAudioDevicesAsync();

            /* Voices come from the engine worker, so they are filled in once the engine finishes loading */
            _ = Engine.RefreshVoicesAsync();
        }
    }

    /* Executes a state hydration delegate while suppressing AutoSave notifications */
    private void RunWhileLoading(Action action)
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            action();
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    /* Refreshes localized dynamic text items and formatted tags after a live language switch */
    private void OnLanguageChanged()
    {
        Hotkeys.RefreshLocalizedProperties();
        Engine.RefreshLocalizedProperties();
        _ = Audio.LoadAudioDevicesAsync(preserveSelection: true);
        EngineManagement.Load();
    }

    /* Loads configuration values into all child ViewModels and optionally triggers an async device refresh */
    public void LoadSettings(bool refreshDevices = true)
    {
        if (_settingsManager == null)
            return;

        RunWhileLoading(() =>
        {
            var appConfig = _settingsManager.CurrentAppConfig;
            General.Load(appConfig);
            Audio.Load(appConfig);

            var activeModel = appConfig.ActiveModel;
            var engineConfig = !activeModel.IsUnselected
                ? _settingsManager.GetEngineConfig(activeModel)
                : new EngineConfig();
            Engine.Load(appConfig, engineConfig);

            Dictionary.Load();
            Hotkeys.Load();
            History.Load();
        });

        if (refreshDevices)
            _ = Audio.LoadAudioDevicesAsync(preserveSelection: false);
    }

    /* Shows a transient status message for 5 seconds, cancelling any earlier timer cleanly */
    private void ShowModelStatus(string message) => _statusBanner.Show(message);

    /* Clears any active model status banner immediately */
    [RelayCommand]
    public void ClearModelStatus() => _statusBanner.Clear();

    /* Applies changes immediately to audio output while debouncing cloned config persistence by 250ms */
    private void AutoSave()
    {
        if (_isLoading || _settingsManager == null)
            return;

        ModelId? dirtyEngineModel;
        EngineConfig? dirtyEngineConfig;
        CancellationTokenSource cts;
        CancellationToken token;

        lock (_saveLock)
        {
            var appConfig = _settingsManager.CurrentAppConfig.Clone();
            General.ApplyTo(appConfig);
            Audio.ApplyTo(appConfig);
            Engine.ApplyTo(appConfig, out dirtyEngineModel, out dirtyEngineConfig);
            Audio.SyncLiveOutputs(appConfig);

            _pendingAppConfig = appConfig;
            _hasPendingSave = true;
            if (dirtyEngineModel.HasValue)
            {
                _pendingEngineModel = dirtyEngineModel;
                _pendingEngineConfig = dirtyEngineConfig;
            }

            /* Cancel-only on superseded debounce; each task owns and disposes its own CTS in finally */
            _saveDebounceCts?.Cancel();
            cts = new CancellationTokenSource();
            _saveDebounceCts = cts;
            token = cts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, token);
                if (!token.IsCancellationRequested)
                    FlushPendingSave();
            }
            catch (OperationCanceledException)
            {
                /* Superseded by newer slider tick or explicit flush */
            }
            finally
            {
                lock (_saveLock)
                {
                    if (ReferenceEquals(_saveDebounceCts, cts))
                        _saveDebounceCts = null;
                }
                cts.Dispose();
            }
        });
    }

    /* Immediately persists any debounced cloned application and engine configuration snapshots to disk */
    public void FlushPendingSave()
    {
        if (_settingsManager == null)
            return;

        AppConfig? appToSave;
        ModelId? modelToSave;
        EngineConfig? engineToSave;
        lock (_saveLock)
        {
            if (!_hasPendingSave)
                return;

            _hasPendingSave = false;
            appToSave = _pendingAppConfig;
            _pendingAppConfig = null;
            modelToSave = _pendingEngineModel;
            _pendingEngineModel = null;
            engineToSave = _pendingEngineConfig;
            _pendingEngineConfig = null;
            _saveDebounceCts?.Cancel();
            _saveDebounceCts = null;
        }

        if (appToSave != null)
            _settingsManager.SaveAppConfig(appToSave);

        if (modelToSave.HasValue && !modelToSave.Value.IsUnselected && engineToSave != null)
            _settingsManager.SaveEngineConfig(modelToSave.Value, engineToSave);
    }

    /* View Switchers (skip redundant full config/device reload when toggling Quick <-> Advanced) */
    [RelayCommand]
    private void SwitchToAdvanced() => IsAdvancedView = true;

    [RelayCommand]
    private void SwitchToQuick() => IsAdvancedView = false;

    /* Navigates directly to the Engine Management tab in Advanced View */
    [RelayCommand]
    private void NavigateToEngineManagement()
    {
        SelectedTab = AdvancedTab.EngineManagement;
        IsAdvancedView = true;
    }

    [RelayCommand]
    private void SelectTab(AdvancedTab tab) => SelectedTab = tab;

    [RelayCommand]
    private void Close() => _windowService?.HideSettingsWindow();

    [RelayCommand]
    private void ExitApp() => _windowService?.ExitApplication();

    /* Unsubscribes static localization events and cancels any active background timers/downloads */
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        lock (_saveLock)
        {
            _saveDebounceCts?.Cancel();
            _saveDebounceCts = null;
        }
        Audio.Dispose();
        Engine.Dispose();
        _statusBanner.Dispose();
        EngineManagement.CancelAllDownloads();
        GC.SuppressFinalize(this);
    }
}
