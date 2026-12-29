using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - InMemoryConfigurationRepository (Class)
            - AppConfig, DictionaryEntries, ProfileData, Hotkeys, HistoryEntries
            - LoadAllCount, SaveHistoryCount, SaveHotkeysCount, SaveProfileDataCount, SaveDictionaryCount
            - LoadAll() : void
            - SaveAppConfig(AppConfig config) : void
            - GetEngineConfig(ModelId model) : EngineConfig
            - SaveEngineConfig(ModelId model, EngineConfig config) : void
            - SaveDictionary(IReadOnlyList<DictionaryEntry> entries) : void
            - SaveProfileData(ProfileDataStore profile) : void
            - SetActiveProfile(string profileName) : void
            - SaveHotkeys(IReadOnlyList<HotkeyEntry> entries) : void
            - SaveHistory(IReadOnlyList<HistoryEntry> entries) : void
*/

/* In-memory IConfigurationRepository fake that raises change events exactly like the JSON repository does */
public sealed class InMemoryConfigurationRepository : IConfigurationRepository
{
    private readonly Dictionary<ModelId, EngineConfig> _engineConfigs = new();

    /* Current application settings */
    public AppConfig AppConfig { get; set; } = new();

    /* Current dictionary entries */
    public IReadOnlyList<DictionaryEntry> DictionaryEntries { get; set; } = new List<DictionaryEntry>();

    /* Profile store seeded with a single active "Default" profile */
    public ProfileDataStore ProfileData { get; set; } = new()
    {
        ActiveProfileName = "Default",
        Profiles = new List<HotkeyProfile> { new() { Name = "Default", FolderName = "Default" } }
    };

    /* Current hotkey entries of the active profile */
    public IReadOnlyList<HotkeyEntry> Hotkeys { get; set; } = new List<HotkeyEntry>();

    /* Current history entries, newest first */
    public IReadOnlyList<HistoryEntry> HistoryEntries { get; set; } = new List<HistoryEntry>();

    /* Number of LoadAll invocations */
    public int LoadAllCount { get; private set; }

    /* Number of SaveHistory invocations */
    public int SaveHistoryCount { get; private set; }

    /* Number of SaveHotkeys invocations */
    public int SaveHotkeysCount { get; private set; }

    /* Number of SaveProfileData invocations */
    public int SaveProfileDataCount { get; private set; }

    /* Number of SaveDictionary invocations */
    public int SaveDictionaryCount { get; private set; }

    public event Action? AppConfigChanged;
    public event Action? EngineConfigChanged;
    public event Action? DictionaryChanged;
    public event Action? ProfilesChanged;
    public event Action? HotkeysChanged;
    public event Action? HistoryChanged;

    /* Records the reload request */
    public void LoadAll() => LoadAllCount++;

    /* Replaces the app config and notifies listeners */
    public void SaveAppConfig(AppConfig config)
    {
        AppConfig = config;
        AppConfigChanged?.Invoke();
    }

    /* Returns the stored per-model config or a fresh default */
    public EngineConfig GetEngineConfig(ModelId model)
    {
        if (!_engineConfigs.TryGetValue(model, out var config))
        {
            config = new EngineConfig();
            _engineConfigs[model] = config;
        }
        return config;
    }

    /* Stores the per-model config and notifies listeners */
    public void SaveEngineConfig(ModelId model, EngineConfig config)
    {
        _engineConfigs[model] = config;
        EngineConfigChanged?.Invoke();
    }

    /* Stores a copy of the dictionary entries and notifies listeners */
    public void SaveDictionary(IReadOnlyList<DictionaryEntry> entries)
    {
        SaveDictionaryCount++;
        DictionaryEntries = entries.ToList();
        DictionaryChanged?.Invoke();
    }

    /* Stores the profile store and notifies listeners */
    public void SaveProfileData(ProfileDataStore profile)
    {
        SaveProfileDataCount++;
        ProfileData = profile;
        ProfilesChanged?.Invoke();
    }

    /* Switches the active profile name and notifies profile and hotkey listeners */
    public void SetActiveProfile(string profileName)
    {
        ProfileData.ActiveProfileName = profileName;
        ProfilesChanged?.Invoke();
        HotkeysChanged?.Invoke();
    }

    /* Stores a copy of the hotkey entries and notifies listeners */
    public void SaveHotkeys(IReadOnlyList<HotkeyEntry> entries)
    {
        SaveHotkeysCount++;
        Hotkeys = entries.ToList();
        HotkeysChanged?.Invoke();
    }

    /* Stores a copy of the history entries and notifies listeners */
    public void SaveHistory(IReadOnlyList<HistoryEntry> entries)
    {
        SaveHistoryCount++;
        HistoryEntries = entries.ToList();
        HistoryChanged?.Invoke();
    }
}
