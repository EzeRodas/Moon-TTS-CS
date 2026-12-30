using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Avalonia.ViewModels.Settings;

/* File Structure:
        - AudioSettingsViewModel(SettingsManager?, IAudioPlayer?, Action, Func<bool>, Action<Action>)
        - EnsureDefaultOutputDevice() : void
        - Load(AppConfig) : void
        - ApplyTo(AppConfig) : void
        - SyncLiveOutputs(AppConfig) : void
        - LoadAudioDevicesAsync(bool) : Task
        - Dispose() : void
*/

/* Manages primary and monitoring audio output device selection, toggles, and volumes */
public partial class AudioSettingsViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsManager? _settingsManager;
    private readonly IAudioPlayer? _audioPlayer;
    private readonly Action _autoSave;
    private readonly Func<bool> _isLoading;
    private readonly Action<Action> _runWhileLoading;
    private volatile bool _disposed;

    [ObservableProperty]
    private bool _enablePrimaryPlayback = true;

    [ObservableProperty]
    private AudioDeviceInfo? _selectedPrimaryDevice;

    [ObservableProperty]
    private int _primaryVolume = 100;

    [ObservableProperty]
    private bool _enableMonitorPlayback;

    [ObservableProperty]
    private AudioDeviceInfo? _selectedMonitorDevice;

    [ObservableProperty]
    private int _monitorVolume = 100;

    /* Available OS audio output devices including the localized default entry */
    public ObservableCollection<AudioDeviceInfo> AvailableOutputDevices { get; } = new();

    /* Initializes audio settings with manager, audio player, and coordinator callbacks */
    public AudioSettingsViewModel(
        SettingsManager? settingsManager,
        IAudioPlayer? audioPlayer,
        Action autoSave,
        Func<bool> isLoading,
        Action<Action> runWhileLoading)
    {
        _settingsManager = settingsManager;
        _audioPlayer = audioPlayer;
        _autoSave = autoSave;
        _isLoading = isLoading;
        _runWhileLoading = runWhileLoading;
    }

    /* Ensures at least the localized default device entry is present without blocking the UI thread */
    public void EnsureDefaultOutputDevice()
    {
        if (AvailableOutputDevices.All(d => d.DeviceId != "-1"))
        {
            AvailableOutputDevices.Insert(0, new AudioDeviceInfo
            {
                DeviceId = "-1",
                DeviceName = L.Strings.DefaultSystemDevice,
            });
        }
    }

    /* Hydrates audio channel toggles, device selections, and volume sliders from AppConfig */
    public void Load(AppConfig appConfig)
    {
        EnsureDefaultOutputDevice();

        EnablePrimaryPlayback = appConfig.EnablePrimaryPlayback;
        SelectedPrimaryDevice =
            AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == appConfig.PrimaryAudioDeviceId)
            ?? AvailableOutputDevices.FirstOrDefault();
        PrimaryVolume = appConfig.PrimaryVolume;

        EnableMonitorPlayback = appConfig.EnableMonitorPlayback;
        SelectedMonitorDevice =
            AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == appConfig.MonitorAudioDeviceId)
            ?? AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == "-1");
        MonitorVolume = appConfig.MonitorVolume;
    }

    /* Copies audio channel toggles, device IDs, and volumes onto the target AppConfig snapshot */
    public void ApplyTo(AppConfig appConfig)
    {
        appConfig.EnablePrimaryPlayback = EnablePrimaryPlayback;
        appConfig.PrimaryAudioDeviceId = SelectedPrimaryDevice?.DeviceId ?? "-1";
        appConfig.PrimaryVolume = PrimaryVolume;

        appConfig.EnableMonitorPlayback = EnableMonitorPlayback;
        appConfig.MonitorAudioDeviceId = SelectedMonitorDevice?.DeviceId ?? "-1";
        appConfig.MonitorVolume = MonitorVolume;
    }

    /* Pushes active output device routing and volumes directly to the live audio player */
    public void SyncLiveOutputs(AppConfig appConfig)
    {
        if (_audioPlayer == null)
            return;

        string? effectivePrimary = appConfig.EnablePrimaryPlayback ? appConfig.PrimaryAudioDeviceId : null;
        string? effectiveMonitor = appConfig.EnableMonitorPlayback ? appConfig.MonitorAudioDeviceId : null;
        _audioPlayer.SetOutputDevices(effectivePrimary, effectiveMonitor);
        _audioPlayer.SetVolume(appConfig.PrimaryVolume, appConfig.MonitorVolume);
    }

    /* Enumerates audio output devices on a background thread and applies them safely on the UI thread */
    public async Task LoadAudioDevicesAsync(bool preserveSelection = true)
    {
        string? primaryId = preserveSelection ? SelectedPrimaryDevice?.DeviceId : _settingsManager?.CurrentAppConfig.PrimaryAudioDeviceId;
        string? monitorId = preserveSelection ? SelectedMonitorDevice?.DeviceId : _settingsManager?.CurrentAppConfig.MonitorAudioDeviceId;

        var discovered = await Task.Run(() =>
        {
            if (_audioPlayer == null)
                return new List<AudioDeviceInfo>();

            var result = _audioPlayer.GetAvailableDevices();
            return result.IsSuccess ? result.Value : new List<AudioDeviceInfo>();
        });

        if (_disposed)
            return;

        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;

            _runWhileLoading(() =>
            {
                AvailableOutputDevices.Clear();
                foreach (var dev in discovered)
                {
                    if (AvailableOutputDevices.All(d => d.DeviceId != dev.DeviceId))
                    {
                        var localizedDev = dev.DeviceId == "-1"
                            ? new AudioDeviceInfo { DeviceId = dev.DeviceId, DeviceName = L.Strings.DefaultSystemDevice }
                            : dev;
                        AvailableOutputDevices.Add(localizedDev);
                    }
                }

                EnsureDefaultOutputDevice();
                SelectedPrimaryDevice = AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == primaryId)
                                        ?? AvailableOutputDevices.FirstOrDefault();
                SelectedMonitorDevice = AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == monitorId)
                                        ?? AvailableOutputDevices.FirstOrDefault(d => d.DeviceId == "-1");
            });
        });
    }

    partial void OnEnablePrimaryPlaybackChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnSelectedPrimaryDeviceChanged(AudioDeviceInfo? value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnPrimaryVolumeChanged(int value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnEnableMonitorPlaybackChanged(bool value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnSelectedMonitorDeviceChanged(AudioDeviceInfo? value)
    {
        if (!_isLoading())
            _autoSave();
    }

    partial void OnMonitorVolumeChanged(int value)
    {
        if (!_isLoading())
            _autoSave();
    }

    /* Marks this ViewModel disposed so in-flight device enumeration callbacks do not mutate state */
    public void Dispose()
    {
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
