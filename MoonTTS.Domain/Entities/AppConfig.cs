using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Domain.Entities;

/* File Structure:
        - AppConfig (Class)
            - Clone() : AppConfig
*/

public class AppConfig
{
    public string? CustomModelsDirectory { get; set; }
    public ModelId ActiveModel { get; set; } = ModelId.Unselected;
    public bool AlwaysOnTop { get; set; } = true; /* Keeps the HUD above other windows, including fullscreen / borderless apps */
    public bool HideOnSynth { get; set; } = false;
    public bool QueueSpeech { get; set; } = false; /* Queues consecutive utterances instead of interrupting active speech */
    public bool OpenOnStartup { get; set; } = false;
    public int DefaultMonitor { get; set; } = 0; /* Display monitor to start the app at */
    public bool RememberPosition { get; set; } = false;
    public int PosX { get; set; }
    public int PosY { get; set; }
    
    /* Hotkey for showing / hiding the app window */
    public string ToggleAppHotkey { get; set; } = "Ctrl+Alt+M";
    
    /* Virtual Mic (ONLY LINUX) */
    public bool CreateMicOnStartup { get; set; } = false;
    
    
    /* Primary audio output */
    public bool EnablePrimaryPlayback { get; set; } = true;
    public string? PrimaryAudioDeviceId { get; set; } = "-1"; /* -1 Is the default for an OS */
    public int PrimaryVolume { get; set; } = 100;
    
    /* Monitoring audio output */
    public bool EnableMonitorPlayback { get; set; } = false;
    public string? MonitorAudioDeviceId { get; set; } = null;
    public int MonitorVolume { get; set; } = 100;
    
    /* History */
    public bool SaveHistory { get; set; } = true;

    /* UI display language code (e.g. "en", "es") */
    public string Language { get; set; } = "en";

    /* UI theme preference: "System" follows OS default, "Light" or "Dark" overrides it */
    public string Theme { get; set; } = "System";

    /* Creates a shallow copy of this configuration so callers cannot mutate shared repository state */
    public AppConfig Clone() => new()
    {
        CustomModelsDirectory = CustomModelsDirectory,
        ActiveModel = ActiveModel,
        AlwaysOnTop = AlwaysOnTop,
        HideOnSynth = HideOnSynth,
        QueueSpeech = QueueSpeech,
        OpenOnStartup = OpenOnStartup,
        DefaultMonitor = DefaultMonitor,
        RememberPosition = RememberPosition,
        PosX = PosX,
        PosY = PosY,
        ToggleAppHotkey = ToggleAppHotkey,
        CreateMicOnStartup = CreateMicOnStartup,
        EnablePrimaryPlayback = EnablePrimaryPlayback,
        PrimaryAudioDeviceId = PrimaryAudioDeviceId,
        PrimaryVolume = PrimaryVolume,
        EnableMonitorPlayback = EnableMonitorPlayback,
        MonitorAudioDeviceId = MonitorAudioDeviceId,
        MonitorVolume = MonitorVolume,
        SaveHistory = SaveHistory,
        Language = Language,
        Theme = Theme
    };
}