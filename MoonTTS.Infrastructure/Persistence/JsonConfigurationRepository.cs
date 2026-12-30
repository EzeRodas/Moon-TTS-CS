using System.Collections.Concurrent;
using System.Text.Json;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Infrastructure.Persistence;

/* File Structure:
        - JsonConfigurationRepository(IPathProvider? pathProvider)
        - LoadAll() : void
        - SaveAppConfig(AppConfig config) : Result
        - SaveDictionary(IReadOnlyList<DictionaryEntry> entries) : Result
        - SaveProfileData(ProfileDataStore profile) : Result
        - SaveHotkeys(IReadOnlyList<HotkeyEntry> entries) : Result
        - SaveHistory(IReadOnlyList<HistoryEntry> entries) : Result
        - GetEngineConfig(ModelId model) : EngineConfig
        - SaveEngineConfig(ModelId model, EngineConfig config) : Result
        - GetEngineConfigPath(ModelId model) : string
        - LoadInternal<T>(string relativePath, JsonTypeInfo<T> typeInfo) : T?
        - SaveInternal<T>(string relativePath, T data, JsonTypeInfo<T> typeInfo) : Result
        - GetActiveProfileFolder(ProfileDataStore store) : string
        - SetActiveProfile(string profileName) : Result
*/

public class JsonConfigurationRepository : IConfigurationRepository
{
    private const int MaxLoadAttempts = 3;

    private readonly IPathProvider _pathProvider;
    private readonly Lock _processLock = new();

    public AppConfig AppConfig { get; private set; } = new();
    public IReadOnlyList<DictionaryEntry> DictionaryEntries { get; private set; } = new List<DictionaryEntry>();
    public ProfileDataStore ProfileData { get; private set; } = new();
    public IReadOnlyList<HotkeyEntry> Hotkeys { get; private set; } = new List<HotkeyEntry>();
    public IReadOnlyList<HistoryEntry> HistoryEntries { get; private set; } = new List<HistoryEntry>();

    private readonly ConcurrentDictionary<ModelId, EngineConfig> _engineConfigs = new();
    
    public event Action? AppConfigChanged;
    public event Action? EngineConfigChanged;
    public event Action? DictionaryChanged;
    public event Action? ProfilesChanged;
    public event Action? HotkeysChanged;
    public event Action? HistoryChanged;

    /* Initializes the repository with a dynamic path provider and loads persisted state */
    public JsonConfigurationRepository(IPathProvider? pathProvider = null)
    {
        _pathProvider = pathProvider ?? PlatformPathProvider.Default;
        LoadAll();
    }

    /* Loads all persisted configuration files from disk and notifies subscribers */
    public void LoadAll()
    {
        _engineConfigs.Clear();
        AppConfig = LoadInternal("settings.json", AppJsonContext.Default.AppConfig) ?? new AppConfig();
        DictionaryEntries = LoadInternal("dictionary.json", AppJsonContext.Default.ListDictionaryEntry)
                            ?? new List<DictionaryEntry>();
        
        string profilesPath = Path.Combine("audio", "profiles", "profiles.json");
        ProfileData = LoadInternal(profilesPath, AppJsonContext.Default.ProfileDataStore)
                            ?? new ProfileDataStore();

        if (ProfileData.Profiles == null || ProfileData.Profiles.Count == 0)
        {
            var defaultStore = new ProfileDataStore
            {
                ActiveProfileName = "Default",
                Profiles = new List<HotkeyProfile>
                {
                    new HotkeyProfile
                    {
                        Name = "Default",
                        FolderName = "Default"
                    }
                }
            };
            ProfileData = defaultStore;
            SaveProfileData(defaultStore);
        }
        
        string activeFolder = GetActiveProfileFolder(ProfileData);
        string hotkeysPath = Path.Combine("audio", "profiles", activeFolder, "hotkeys.json");
        Hotkeys = LoadInternal(hotkeysPath, AppJsonContext.Default.ListHotkeyEntry)
                      ?? new List<HotkeyEntry>();

        string historyPath = Path.Combine("audio", "history", "history.json");
        HistoryEntries = LoadInternal(historyPath, AppJsonContext.Default.ListHistoryEntry) ?? new List<HistoryEntry>();

        AppConfigChanged?.Invoke();
        EngineConfigChanged?.Invoke();
        DictionaryChanged?.Invoke();
        ProfilesChanged?.Invoke();
        HotkeysChanged?.Invoke();
        HistoryChanged?.Invoke();
    }

    /* Atomically persists a cloned AppConfig and updates in-memory state only on success */
    public Result SaveAppConfig(AppConfig config)
    {
        AppConfig snapshot = config.Clone();
        var saveResult = SaveInternal("settings.json", snapshot, AppJsonContext.Default.AppConfig);
        if (saveResult.IsFailure)
            return saveResult;

        AppConfig = snapshot;
        AppConfigChanged?.Invoke();
        return Result.Success();
    }

    /* Atomically persists dictionary entries and updates in-memory state only on success */
    public Result SaveDictionary(IReadOnlyList<DictionaryEntry> entries)
    {
        List<DictionaryEntry> entriesList = entries.ToList();
        var saveResult = SaveInternal("dictionary.json", entriesList, AppJsonContext.Default.ListDictionaryEntry);
        if (saveResult.IsFailure)
            return saveResult;

        DictionaryEntries = entriesList;
        DictionaryChanged?.Invoke();
        return Result.Success();
    }

    /* Atomically persists profile metadata and updates in-memory state only on success */
    public Result SaveProfileData(ProfileDataStore profile)
    {
        string path = Path.Combine("audio", "profiles", "profiles.json");
        var saveResult = SaveInternal(path, profile, AppJsonContext.Default.ProfileDataStore);
        if (saveResult.IsFailure)
            return saveResult;

        ProfileData = profile;
        ProfilesChanged?.Invoke();
        return Result.Success();
    }

    /* Atomically persists hotkeys for the active profile and updates in-memory state only on success */
    public Result SaveHotkeys(IReadOnlyList<HotkeyEntry> entries)
    {
        List<HotkeyEntry> entriesList = entries.ToList();

        /* Saves to the currently active subfolder */
        string activeFolder = GetActiveProfileFolder(ProfileData);
        string path = Path.Combine("audio", "profiles", activeFolder, "hotkeys.json");

        var saveResult = SaveInternal(path, entriesList, AppJsonContext.Default.ListHotkeyEntry);
        if (saveResult.IsFailure)
            return saveResult;

        Hotkeys = entriesList;
        HotkeysChanged?.Invoke();
        return Result.Success();
    }

    /* Atomically persists history entries and updates in-memory state only on success */
    public Result SaveHistory(IReadOnlyList<HistoryEntry> entries)
    {
        List<HistoryEntry> entriesList = entries.ToList();

        string path = Path.Combine("audio", "history", "history.json");
        var saveResult = SaveInternal(path, entriesList, AppJsonContext.Default.ListHistoryEntry);
        if (saveResult.IsFailure)
            return saveResult;

        HistoryEntries = entriesList;
        HistoryChanged?.Invoke();
        return Result.Success();
    }

    /* Returns a clone of the cached per-model preferences, loading them from disk the first time */
    public EngineConfig GetEngineConfig(ModelId model)
    {
        var cached = _engineConfigs.GetOrAdd(model, m =>
            LoadInternal(GetEngineConfigPath(m), AppJsonContext.Default.EngineConfig) ?? new EngineConfig());
        return cached.Clone();
    }

    /* Atomically persists a clone of the per-model preferences and notifies listeners only on success */
    public Result SaveEngineConfig(ModelId model, EngineConfig config)
    {
        EngineConfig snapshot = config.Clone();
        var saveResult = SaveInternal(GetEngineConfigPath(model), snapshot, AppJsonContext.Default.EngineConfig);
        if (saveResult.IsFailure)
            return saveResult;

        _engineConfigs[model] = snapshot;
        EngineConfigChanged?.Invoke();
        return Result.Success();
    }

    /* Builds "engine configurations/<engine>/<model>.json" with names made safe for every OS */
    private static string GetEngineConfigPath(ModelId model)
    {
        string engineFolder = model.IsUnselected ? "unselected" : PathSanitizer.SanitizeFolderName(model.EngineId);
        string modelFile = model.IsUnselected ? "unselected" : PathSanitizer.SanitizeFolderName(model.ModelName);
        return Path.Combine("engine configurations", engineFolder, $"{modelFile}.json");
    }

    /* Deserializes a JSON config file, retrying transient IO failures and quarantining only malformed JSON */
    private T? LoadInternal<T>(string relativePath, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        var dirResult = _pathProvider.GetConfigDirectory();
        if (dirResult.IsFailure)
        {
            AppLogger.Error("JsonConfigurationRepository", $"Failed to resolve config directory when loading '{relativePath}': {dirResult.ErrorMessage}", dirResult.Exception);
            return default;
        }

        string fullPath = Path.Combine(dirResult.Value, relativePath);
        if (!File.Exists(fullPath)) return default;

        for (int attempt = 1; attempt <= MaxLoadAttempts; attempt++)
        {
            try
            {
                lock (_processLock)
                {
                    using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    return JsonSerializer.Deserialize(fs, typeInfo);
                }
            }
            catch (JsonException ex)
            {
                AppLogger.Error("JsonConfigurationRepository", $"Malformed JSON in '{relativePath}'; backing up corrupted file", ex);
                try
                {
                    string backupPath = $"{fullPath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
                    File.Copy(fullPath, backupPath, overwrite: true);
                }
                catch
                {
                    /* Ignore backup failure */
                }
                return default;
            }
            catch (IOException ex)
            {
                if (attempt == MaxLoadAttempts)
                {
                    AppLogger.Error("JsonConfigurationRepository", $"Failed to read '{relativePath}' after {MaxLoadAttempts} attempts due to IO error", ex);
                    return default;
                }

                Thread.Sleep(attempt * 15);
            }
            catch (Exception ex)
            {
                AppLogger.Error("JsonConfigurationRepository", $"Unexpected error loading '{relativePath}'", ex);
                return default;
            }
        }

        return default;
    }

    /* Atomically writes JSON via AtomicFileWriter and returns a Result instead of throwing across boundaries */
    private Result SaveInternal<T>(string relativePath, T data, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        var dirResult = _pathProvider.GetConfigDirectory();
        if (dirResult.IsFailure)
        {
            AppLogger.Error("JsonConfigurationRepository", $"Failed to resolve config directory when saving '{relativePath}': {dirResult.ErrorMessage}", dirResult.Exception);
            return Result.Failure(dirResult.ErrorMessage ?? "Failed to resolve config directory.", dirResult.Exception);
        }

        string fullPath = Path.Combine(dirResult.Value, relativePath);
        lock (_processLock)
        {
            try
            {
                AtomicFileWriter.WriteAtomic(fullPath, fs => JsonSerializer.Serialize(fs, data, typeInfo));
                return Result.Success();
            }
            catch (Exception ex)
            {
                AppLogger.Error("JsonConfigurationRepository", $"Failed to save '{relativePath}'", ex);
                return Result.Failure($"Failed to save '{relativePath}': {ex.Message}", ex);
            }
        }
    }

    /* Resolves and sanitizes the active profile folder name so it stays confined inside audio/profiles/ */
    private static string GetActiveProfileFolder(ProfileDataStore store)
    {
        /* If no profiles available returns default */
        if (store.Profiles == null || store.Profiles.Count == 0)
            return "Default";

        /* Retrieves the profile with the matching name (case-insensitive) */
        var activeProfile = store.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, store.ActiveProfileName, StringComparison.OrdinalIgnoreCase));

        /* Returns its sanitized folder name, or falls back to the first profile's sanitized folder. */
        string folderName = activeProfile?.FolderName ?? store.Profiles[0].FolderName;
        return PathSanitizer.SanitizeFolderName(folderName);
    }

    /* Persists the newly active profile name and swaps hotkeys in memory only when persistence succeeds */
    public Result SetActiveProfile(string profileName)
    {
        var updatedStore = new ProfileDataStore
        {
            ActiveProfileName = profileName,
            Profiles = ProfileData.Profiles.ToList()
        };

        /* Saves profiles.json to remember the newly active profile */
        string profilesPath = Path.Combine("audio", "profiles", "profiles.json");
        var saveResult = SaveInternal(profilesPath, updatedStore, AppJsonContext.Default.ProfileDataStore);
        if (saveResult.IsFailure)
            return saveResult;

        ProfileData = updatedStore;
        ProfilesChanged?.Invoke();
        
        /* Swaps the hotkeys in memory to match the new profile */
        string activeFolder = GetActiveProfileFolder(ProfileData);
        string hotkeysPath = Path.Combine("audio", "profiles", activeFolder, "hotkeys.json");
        Hotkeys = LoadInternal(hotkeysPath, AppJsonContext.Default.ListHotkeyEntry) ?? new List<HotkeyEntry>();
        
        HotkeysChanged?.Invoke();
        return Result.Success();
    }
}