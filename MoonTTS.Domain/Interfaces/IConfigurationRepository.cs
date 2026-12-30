using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Domain.Interfaces;

public interface IConfigurationRepository
{
    void LoadAll();
    
    /* App Config */
    AppConfig AppConfig { get; }
    Result SaveAppConfig(AppConfig config);
    event Action? AppConfigChanged;
    
    /* Engine Config */
    EngineConfig GetEngineConfig(ModelId model);
    Result SaveEngineConfig(ModelId model, EngineConfig config);
    event Action? EngineConfigChanged;
    
    /* Dictionary */
    IReadOnlyList<DictionaryEntry> DictionaryEntries { get; }
    Result SaveDictionary(IReadOnlyList<DictionaryEntry> entries);
    event Action? DictionaryChanged;
    
    /* Profiles */
    ProfileDataStore ProfileData { get; }
    Result SaveProfileData(ProfileDataStore profile);
    Result SetActiveProfile(string profileName);
    event Action? ProfilesChanged;
    
    /* Hotkeys */
    IReadOnlyList<HotkeyEntry>  Hotkeys { get; }
    Result SaveHotkeys(IReadOnlyList<HotkeyEntry> entries);
    event Action? HotkeysChanged;
    
    /* History */
    IReadOnlyList<HistoryEntry> HistoryEntries { get; }
    Result SaveHistory(IReadOnlyList<HistoryEntry> entries);
    event Action? HistoryChanged;
}