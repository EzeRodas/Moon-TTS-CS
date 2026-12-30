using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MoonTTS.Core.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Avalonia.ViewModels.Settings;

/* File Structure:
        - EngineSettingsViewModel(SettingsManager?, DownloadManager?, ITtsEngineProvider?, Action, Action<string>, Action, Action, Func<bool>, Action<Action>)
        - VoicePlaceholderText : string
        - LoadTtsEngines() : void
        - OnEnginesRescanned() : void
        - UpdateAvailableModelDownloadState(ModelId, bool) : void
        - EnsureModelUnloadedBeforeDeleteAsync(ModelId) : Task
        - RefreshVoicesAsync(CancellationToken) : Task
        - SelectVoiceFromConfig() : void
        - Load(AppConfig, EngineConfig) : void
        - ApplyTo(AppConfig, out ModelId?, out EngineConfig?) : void
        - ActivateUnavailableModel() : void
        - RefreshLocalizedProperties() : void
        - SwitchModelAsync(ModelMetadata) : Task
        - RevertModelSelectionAsync(bool) : Task
        - OpenEngineManagement() : void
        - Dispose() : void
*/

/* Manages active model selection, serialized model switching, voice loading, speed, and custom models path */
public partial class EngineSettingsViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsManager? _settingsManager;
    private readonly DownloadManager? _downloadManager;
    private readonly ITtsEngineProvider? _engineProvider;
    private readonly Action _autoSave;
    private readonly Action<string> _showStatus;
    private readonly Action _clearStatus;
    private readonly Action _navigateToEngineManagement;
    private readonly Func<bool> _isLoading;
    private readonly Action<Action> _runWhileLoading;

    private readonly Lock _switchLock = new();
    private CancellationTokenSource? _modelSwitchCts;
    private long _modelSwitchVersion;
    private volatile bool _disposed;

    /* True while the engine worker is starting up or switching models and voices are not yet ready */
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoicePlaceholderText))]
    private bool _isLoadingVoices;

    /* Displays a localized loading placeholder in the voice selector while voices are loading */
    public string VoicePlaceholderText => IsLoadingVoices ? L.Strings.LoadingVoices : string.Empty;

    [ObservableProperty]
    private ModelMetadata? _selectedModel;

    [ObservableProperty]
    private VoiceInfo? _selectedVoice;

    [ObservableProperty]
    private float _speechSpeed = 1.0f;

    [ObservableProperty]
    private string _customModelsDirectory = string.Empty;

    /* Available models grouped by engine with visual separator entries */
    public ObservableCollection<ModelMetadata> AvailableModels { get; } = new();

    /* Voices reported by the active TTS engine */
    public ObservableCollection<VoiceInfo> AvailableVoices { get; } = new();

    /* Initializes engine settings with managers and coordinator callbacks */
    public EngineSettingsViewModel(
        SettingsManager? settingsManager,
        DownloadManager? downloadManager,
        ITtsEngineProvider? engineProvider,
        Action autoSave,
        Action<string> showStatus,
        Action clearStatus,
        Action navigateToEngineManagement,
        Func<bool> isLoading,
        Action<Action> runWhileLoading)
    {
        _settingsManager = settingsManager;
        _downloadManager = downloadManager;
        _engineProvider = engineProvider;
        _autoSave = autoSave;
        _showStatus = showStatus;
        _clearStatus = clearStatus;
        _navigateToEngineManagement = navigateToEngineManagement;
        _isLoading = isLoading;
        _runWhileLoading = runWhileLoading;
    }

    /* Populates every model offered by the installed engines grouped by engine with separators */
    public void LoadTtsEngines()
    {
        AvailableModels.Clear();
        AvailableModels.Add(ModelMetadata.Unselected with { DisplayName = L.Strings.UnselectedModel });
        if (_downloadManager == null)
            return;

        foreach (var engine in _downloadManager.GetEngines())
        {
            if (engine.Models.Count == 0)
                continue;

            string engineTitle = !string.IsNullOrWhiteSpace(engine.DisplayName) ? engine.DisplayName : engine.Id;
            AvailableModels.Add(ModelMetadata.CreateSeparator(engineTitle));

            foreach (var model in engine.Models)
            {
                bool isDownloaded = _downloadManager.IsModelDownloaded(model.Id);
                AvailableModels.Add(model with { IsDownloaded = isDownloaded });
            }
        }
    }

    /* Refreshes model dropdowns after EngineCatalog rescans disk */
    public void OnEnginesRescanned()
    {
        _runWhileLoading(() =>
        {
            ModelId active = _settingsManager?.CurrentAppConfig.ActiveModel ?? ModelId.Unselected;
            LoadTtsEngines();
            SelectedModel = AvailableModels.FirstOrDefault(m => m.Id == active)
                ?? AvailableModels.FirstOrDefault(m => m.IsUnselected)
                ?? ModelMetadata.Unselected;
        });
    }

    /* Synchronizes the download status of an entry in AvailableModels so model dropdowns update live */
    public void UpdateAvailableModelDownloadState(ModelId modelId, bool isDownloaded)
    {
        for (int i = 0; i < AvailableModels.Count; i++)
        {
            var model = AvailableModels[i];
            if (model.Id == modelId && !model.IsSeparator)
            {
                AvailableModels[i] = model with { IsDownloaded = isDownloaded };
                break;
            }
        }

        if (!isDownloaded && SelectedModel != null && SelectedModel.Id == modelId)
        {
            _runWhileLoading(() =>
            {
                SelectedModel = AvailableModels.FirstOrDefault(m => m.IsUnselected) ?? ModelMetadata.Unselected;
            });
        }
    }

    /* Unloads the model worker before deleting its files on disk to avoid OS file-lock failures on Windows */
    public async Task EnsureModelUnloadedBeforeDeleteAsync(ModelId modelId)
    {
        bool isCurrentSelected = SelectedModel != null && SelectedModel.Id == modelId;
        bool isLoaded = _engineProvider != null && _engineProvider.CurrentModel == modelId;

        if (!isCurrentSelected && !isLoaded)
            return;

        if (_engineProvider != null)
            await _engineProvider.SwitchModelAsync(ModelId.Unselected);

        _runWhileLoading(() =>
        {
            SelectedModel = AvailableModels.FirstOrDefault(m => m.IsUnselected) ?? ModelMetadata.Unselected;
            AvailableVoices.Clear();
            SelectedVoice = null;
        });
    }

    /* Populates the voices reported by the active engine and selects the configured one */
    public async Task RefreshVoicesAsync(CancellationToken externalToken = default)
    {
        if (_engineProvider == null || _disposed)
            return;

        bool showLoading = SelectedModel != null && !SelectedModel.IsUnselected;
        if (showLoading)
        {
            IsLoadingVoices = true;
            _runWhileLoading(() =>
            {
                AvailableVoices.Clear();
                SelectedVoice = null;
            });
        }

        try
        {
            var engine = await _engineProvider.GetEngineAsync(externalToken);
            if (externalToken.IsCancellationRequested || _disposed)
                return;

            _runWhileLoading(() =>
            {
                AvailableVoices.Clear();
                foreach (var voice in engine.ListVoices())
                    AvailableVoices.Add(voice);
                SelectVoiceFromConfig();
            });
        }
        catch (OperationCanceledException)
        {
            /* Superseded by newer model switch */
        }
        finally
        {
            if (!externalToken.IsCancellationRequested)
                IsLoadingVoices = false;
        }
    }

    /* Selects the voice saved for the selected model, falling back to the model's first voice */
    public void SelectVoiceFromConfig()
    {
        if (_settingsManager == null || SelectedModel == null || SelectedModel.IsUnselected)
        {
            SelectedVoice = AvailableVoices.FirstOrDefault();
            return;
        }

        string configuredVoice = _settingsManager.GetEngineConfig(SelectedModel.Id).VoiceId;
        SelectedVoice = AvailableVoices.FirstOrDefault(v => v.Id == configuredVoice) ?? AvailableVoices.FirstOrDefault();
    }

    /* Hydrates model selection, voice preset, speech speed, and custom directory from config snapshots */
    public void Load(AppConfig appConfig, EngineConfig engineConfig)
    {
        SelectedModel = AvailableModels.FirstOrDefault(m => m.Id == appConfig.ActiveModel)
            ?? AvailableModels.FirstOrDefault(m => m.IsUnselected)
            ?? ModelMetadata.Unselected;
        SelectVoiceFromConfig();

        SpeechSpeed = engineConfig.Speed > 0 ? engineConfig.Speed : 1.0f;
        CustomModelsDirectory = appConfig.CustomModelsDirectory ?? string.Empty;
    }

    /* Writes active model and custom models directory to AppConfig and optionally produces an updated EngineConfig */
    public void ApplyTo(AppConfig appConfig, out ModelId? dirtyEngineModel, out EngineConfig? dirtyEngineConfig)
    {
        dirtyEngineModel = null;
        dirtyEngineConfig = null;

        bool selectedDownloaded = SelectedModel != null
            && !SelectedModel.IsUnselected
            && (_downloadManager == null || _downloadManager.IsModelDownloaded(SelectedModel.Id));

        appConfig.ActiveModel = selectedDownloaded
            ? SelectedModel!.Id
            : (SelectedModel?.IsUnselected == true ? ModelId.Unselected : appConfig.ActiveModel);
        appConfig.CustomModelsDirectory = string.IsNullOrWhiteSpace(CustomModelsDirectory)
            ? null
            : CustomModelsDirectory.Trim();

        if (selectedDownloaded && _settingsManager != null)
        {
            var engineConfig = _settingsManager.GetEngineConfig(SelectedModel!.Id);
            engineConfig.VoiceId = SelectedVoice?.Id ?? engineConfig.VoiceId;
            engineConfig.Speed = SpeechSpeed;
            dirtyEngineModel = SelectedModel.Id;
            dirtyEngineConfig = engineConfig;
        }
    }

    /* Refreshes localized placeholder text and unselected model label after a live language switch */
    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(VoicePlaceholderText));
        _runWhileLoading(() =>
        {
            if (AvailableModels.Count > 0 && AvailableModels[0].IsUnselected)
            {
                bool wasUnselected = SelectedModel is { IsUnselected: true };
                var localizedUnselected = ModelMetadata.Unselected with { DisplayName = L.Strings.UnselectedModel };
                AvailableModels[0] = localizedUnselected;
                if (wasUnselected)
                    SelectedModel = localizedUnselected;
            }
        });
    }

    /* Redirects to Engine Management when the user explicitly activates an uninstalled model */
    public void ActivateUnavailableModel() =>
        _ = RevertModelSelectionAsync(navigateToEngineManagement: true);

    /* Navigates to the Engine Management tab via the parent coordinator */
    [RelayCommand]
    private void OpenEngineManagement() => _navigateToEngineManagement();

    /* Handles selection of downloaded models without hijacking keyboard arrow-key navigation over uninstalled items */
    partial void OnSelectedModelChanged(ModelMetadata? value)
    {
        if (_isLoading() || value == null || value.IsSeparator)
            return;

        if (!value.IsUnselected && _downloadManager != null && !_downloadManager.IsModelDownloaded(value.Id))
        {
            /* Surface a non-disruptive hint instead of trapping keyboard navigation by force-switching views */
            _showStatus(L.Strings.ModelNotInstalled);
            return;
        }

        _clearStatus();
        if (_engineProvider != null && _engineProvider.CurrentModel != value.Id)
        {
            _ = SwitchModelAsync(value);
        }
        else
        {
            _autoSave();
        }
    }

    partial void OnSelectedVoiceChanged(VoiceInfo? value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnSpeechSpeedChanged(float value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnCustomModelsDirectoryChanged(string value)
    {
        if (!_isLoading())
            _autoSave();
    }

    /* Serializes model switching with cancellation so rapid selection changes never race or corrupt state */
    private async Task SwitchModelAsync(ModelMetadata model)
    {
        if (_engineProvider == null || _disposed)
            return;

        CancellationTokenSource switchCts;
        long version = Interlocked.Increment(ref _modelSwitchVersion);
        lock (_switchLock)
        {
            _modelSwitchCts?.Cancel();
            switchCts = new CancellationTokenSource();
            _modelSwitchCts = switchCts;
        }

        var token = switchCts.Token;

        if (!model.IsUnselected)
        {
            IsLoadingVoices = true;
            _runWhileLoading(() =>
            {
                AvailableVoices.Clear();
                SelectedVoice = null;
            });
        }

        try
        {
            var switchResult = await _engineProvider.SwitchModelAsync(model.Id, token);
            if (token.IsCancellationRequested || version != Volatile.Read(ref _modelSwitchVersion) || _disposed)
                return;

            if (switchResult.IsSuccess)
            {
                await RefreshVoicesAsync(token);
                if (token.IsCancellationRequested || version != Volatile.Read(ref _modelSwitchVersion) || _disposed)
                    return;

                if (_settingsManager != null && !model.IsUnselected)
                {
                    _runWhileLoading(() =>
                    {
                        float speed = _settingsManager.GetEngineConfig(model.Id).Speed;
                        SpeechSpeed = speed > 0 ? speed : 1.0f;
                    });
                }
                _autoSave();
            }
            else
            {
                AppLogger.Error("EngineSettingsViewModel", $"Model switch failed: {switchResult.ErrorMessage}", switchResult.Exception);
                _showStatus(switchResult.ErrorMessage ?? L.Strings.ModelSwitchFailed);
                await RevertModelSelectionAsync();
                await RefreshVoicesAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
            /* Superseded by newer model switch */
        }
        finally
        {
            lock (_switchLock)
            {
                if (ReferenceEquals(_modelSwitchCts, switchCts))
                    _modelSwitchCts = null;
            }
            switchCts.Dispose();

            if (version == Volatile.Read(ref _modelSwitchVersion))
                IsLoadingVoices = false;
        }
    }

    /* Restores the dropdown to the saved active model without saving */
    private async Task RevertModelSelectionAsync(bool navigateToEngineManagement = false)
    {
        await Task.Yield();

        var activeModel = _settingsManager?.CurrentAppConfig.ActiveModel ?? ModelId.Unselected;
        _runWhileLoading(() =>
        {
            SelectedModel = null;
            SelectedModel = AvailableModels.FirstOrDefault(m => m.Id == activeModel)
                ?? AvailableModels.FirstOrDefault(m => m.IsUnselected)
                ?? ModelMetadata.Unselected;
        });

        if (navigateToEngineManagement)
            _navigateToEngineManagement();
    }

    /* Cancels any in-flight model switch when the coordinator is disposed */
    public void Dispose()
    {
        _disposed = true;
        lock (_switchLock)
        {
            _modelSwitchCts?.Cancel();
            _modelSwitchCts = null;
        }
        GC.SuppressFinalize(this);
    }
}
