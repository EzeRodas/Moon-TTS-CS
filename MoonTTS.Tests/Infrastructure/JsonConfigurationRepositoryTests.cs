using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Persistence;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - JsonConfigurationRepositoryTests (Class)
            - _pathProvider
            - JsonConfigurationRepositoryTests()
            - Dispose()
            - GetConfigDir()
            - GetProfilesDir()
            - LoadAll_OnEmptyConfigDirectory_SeedsDefaultsAndPersistsDefaultProfile()
            - SaveAndReload_AcrossAllConfigTypes_PreservesAllState()
            - SaveOperations_AfterAllWrites_LeaveZeroTempFilesBehind()
            - LoadAll_WithCorruptSettingsJson_CreatesBackupAndFallsBackToDefaults()
            - SetActiveProfile_WithValidProfile_UpdatesActiveNamePersistsReloadsHotkeysAndFiresEvents()
            - LoadAndSave_WhenPathProviderFails_DoNotThrowAndPreserveDefaults()
            - SetActiveProfile_WhenProfileNameDiffersOnlyInCase_LoadsMatchingProfileHotkeys()
            - SaveHotkeys_WithTraversalActiveProfileFolderName_DoesNotWriteOutsideProfilesDirectory()
            - LoadAll_ClearsCachedEngineConfigsAndReloadsFromDisk()
            - SaveMethods_FireOnlyMatchingChangeEvent()
            - SaveAndGetEngineConfig_WritesToExpectedModelAndUnselectedPaths()
            - LoadAll_WithCorruptSettingsJsonAndExistingBackup_OverwritesBackupFile()
            - SaveAppConfig_WhenTargetPathIsDirectory_ReturnsFailureAndDeletesTempFile()
            - LoadAll_WhenFileLockedWithIoException_DoesNotCreateCorruptBackup()
            - SaveAppConfig_AndGetEngineConfig_CloneReturnedInstances()
            - SaveAndLoadHotkeys_WhenProfilesEmptyOrActiveProfileMissing_UseDefaultAndFirstProfileFallbacks()
*/

/* Unit tests for JsonConfigurationRepository persistence, atomic writes, corruption recovery, and profile hotkeys */
public sealed class JsonConfigurationRepositoryTests : IDisposable
{
    /* Isolated temporary directory provider for each test instance */
    private readonly TestPathProvider _pathProvider;

    /* Initializes an isolated temporary root directory */
    public JsonConfigurationRepositoryTests()
    {
        _pathProvider = new TestPathProvider();
    }

    /* Deletes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Resolves the active temporary config directory path */
    private string GetConfigDir()
    {
        var result = _pathProvider.GetConfigDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    /* Resolves the active temporary profiles directory path */
    private string GetProfilesDir()
    {
        var result = _pathProvider.GetProfilesDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    /* Verifies initial LoadAll seeds default AppConfig, empty collections, and a persisted Default profile */
    [Fact]
    public void LoadAll_OnEmptyConfigDirectory_SeedsDefaultsAndPersistsDefaultProfile()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);

        // Assert initial state seeded by constructor LoadAll()
        Assert.Equal(ModelId.Unselected, sut.AppConfig.ActiveModel);
        Assert.True(sut.AppConfig.AlwaysOnTop);
        Assert.Equal("en", sut.AppConfig.Language);
        Assert.Equal(100, sut.AppConfig.PrimaryVolume);
        Assert.True(sut.AppConfig.SaveHistory);
        Assert.Equal("Ctrl+Alt+M", sut.AppConfig.ToggleAppHotkey);

        Assert.Empty(sut.DictionaryEntries);
        Assert.Empty(sut.Hotkeys);
        Assert.Empty(sut.HistoryEntries);

        Assert.Equal("Default", sut.ProfileData.ActiveProfileName);
        var defaultProfile = Assert.Single(sut.ProfileData.Profiles);
        Assert.Equal("Default", defaultProfile.Name);
        Assert.Equal("Default", defaultProfile.FolderName);
        Assert.True(File.Exists(Path.Combine(GetProfilesDir(), "profiles.json")));

        // Act - verify explicit LoadAll fires all change notifications
        int appConfigEvents = 0;
        int engineConfigEvents = 0;
        int dictionaryEvents = 0;
        int profileEvents = 0;
        int hotkeyEvents = 0;
        int historyEvents = 0;

        sut.AppConfigChanged += () => appConfigEvents++;
        sut.EngineConfigChanged += () => engineConfigEvents++;
        sut.DictionaryChanged += () => dictionaryEvents++;
        sut.ProfilesChanged += () => profileEvents++;
        sut.HotkeysChanged += () => hotkeyEvents++;
        sut.HistoryChanged += () => historyEvents++;

        sut.LoadAll();

        // Assert
        Assert.Equal(1, appConfigEvents);
        Assert.Equal(1, engineConfigEvents);
        Assert.Equal(1, dictionaryEvents);
        Assert.Equal(1, profileEvents);
        Assert.Equal(1, hotkeyEvents);
        Assert.Equal(1, historyEvents);
    }

    /* Verifies saving all config types and reloading into a fresh repository preserves every field including ModelId.Unselected */
    [Fact]
    public void SaveAndReload_AcrossAllConfigTypes_PreservesAllState()
    {
        // Arrange
        var writer = new JsonConfigurationRepository(_pathProvider);
        var activeModel = new ModelId("kokoro", "v1.0");
        var dictionaryId = Guid.NewGuid();
        var hotkeyId = Guid.NewGuid();
        var historyId = Guid.NewGuid();
        var createdAt = new DateTime(2026, 5, 10, 14, 30, 0, DateTimeKind.Utc);

        var appConfig = new AppConfig
        {
            CustomModelsDirectory = "/custom/models",
            ActiveModel = activeModel,
            AlwaysOnTop = false,
            HideOnSynth = true,
            QueueSpeech = true,
            OpenOnStartup = true,
            DefaultMonitor = 2,
            RememberPosition = true,
            PosX = 120,
            PosY = 240,
            ToggleAppHotkey = "Ctrl+Shift+T",
            CreateMicOnStartup = true,
            EnablePrimaryPlayback = false,
            PrimaryAudioDeviceId = "device-1",
            PrimaryVolume = 72,
            EnableMonitorPlayback = true,
            MonitorAudioDeviceId = "device-2",
            MonitorVolume = 45,
            SaveHistory = false,
            Language = "es"
        };

        var dictionary = new List<DictionaryEntry>
        {
            new()
            {
                Id = dictionaryId,
                Original = "TTS",
                Spelling = "Text To Speech",
                CaseSensitive = true
            }
        };

        var profiles = new ProfileDataStore
        {
            ActiveProfileName = "Work",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Work", FolderName = "Work" }
            }
        };

        var hotkeys = new List<HotkeyEntry>
        {
            new()
            {
                Id = hotkeyId,
                Text = "Meeting starting soon",
                Hotkey = "Ctrl+Alt+1"
            }
        };

        var history = new List<HistoryEntry>
        {
            new()
            {
                Id = historyId,
                Text = "Hello TTS",
                CreatedAt = createdAt,
                WavFileName = "clip-001.wav",
                Model = activeModel,
                Voice = "af_heart",
                ProcessedText = "Hello Text To Speech",
                Speed = 1.25f
            }
        };

        var modelEngineConfig = new EngineConfig { VoiceId = "af_sky", Speed = 1.35f };
        var unselectedEngineConfig = new EngineConfig { VoiceId = "fallback_voice", Speed = 0.85f };

        // Act
        writer.SaveAppConfig(appConfig);
        writer.SaveDictionary(dictionary);
        writer.SaveProfileData(profiles);
        writer.SaveHotkeys(hotkeys);
        writer.SaveHistory(history);
        writer.SaveEngineConfig(activeModel, modelEngineConfig);
        writer.SaveEngineConfig(ModelId.Unselected, unselectedEngineConfig);

        var reader = new JsonConfigurationRepository(_pathProvider);
        var reloadedModelConfig = reader.GetEngineConfig(activeModel);
        var reloadedUnselectedConfig = reader.GetEngineConfig(ModelId.Unselected);

        // Assert
        Assert.Equal("/custom/models", reader.AppConfig.CustomModelsDirectory);
        Assert.Equal(activeModel, reader.AppConfig.ActiveModel);
        Assert.False(reader.AppConfig.AlwaysOnTop);
        Assert.True(reader.AppConfig.HideOnSynth);
        Assert.True(reader.AppConfig.QueueSpeech);
        Assert.True(reader.AppConfig.OpenOnStartup);
        Assert.Equal(2, reader.AppConfig.DefaultMonitor);
        Assert.True(reader.AppConfig.RememberPosition);
        Assert.Equal(120, reader.AppConfig.PosX);
        Assert.Equal(240, reader.AppConfig.PosY);
        Assert.Equal("Ctrl+Shift+T", reader.AppConfig.ToggleAppHotkey);
        Assert.True(reader.AppConfig.CreateMicOnStartup);
        Assert.False(reader.AppConfig.EnablePrimaryPlayback);
        Assert.Equal("device-1", reader.AppConfig.PrimaryAudioDeviceId);
        Assert.Equal(72, reader.AppConfig.PrimaryVolume);
        Assert.True(reader.AppConfig.EnableMonitorPlayback);
        Assert.Equal("device-2", reader.AppConfig.MonitorAudioDeviceId);
        Assert.Equal(45, reader.AppConfig.MonitorVolume);
        Assert.False(reader.AppConfig.SaveHistory);
        Assert.Equal("es", reader.AppConfig.Language);

        var dictEntry = Assert.Single(reader.DictionaryEntries);
        Assert.Equal(dictionaryId, dictEntry.Id);
        Assert.Equal("TTS", dictEntry.Original);
        Assert.Equal("Text To Speech", dictEntry.Spelling);
        Assert.True(dictEntry.CaseSensitive);

        Assert.Equal("Work", reader.ProfileData.ActiveProfileName);
        Assert.Equal(2, reader.ProfileData.Profiles.Count);
        Assert.Equal("Work", reader.ProfileData.Profiles[1].Name);
        Assert.Equal("Work", reader.ProfileData.Profiles[1].FolderName);

        var hotkeyEntry = Assert.Single(reader.Hotkeys);
        Assert.Equal(hotkeyId, hotkeyEntry.Id);
        Assert.Equal("Meeting starting soon", hotkeyEntry.Text);
        Assert.Equal("Ctrl+Alt+1", hotkeyEntry.Hotkey);

        var historyEntry = Assert.Single(reader.HistoryEntries);
        Assert.Equal(historyId, historyEntry.Id);
        Assert.Equal("Hello TTS", historyEntry.Text);
        Assert.Equal(createdAt, historyEntry.CreatedAt);
        Assert.Equal("clip-001.wav", historyEntry.WavFileName);
        Assert.Equal(activeModel, historyEntry.Model);
        Assert.Equal("af_heart", historyEntry.Voice);
        Assert.Equal("Hello Text To Speech", historyEntry.ProcessedText);
        Assert.Equal(1.25f, historyEntry.Speed);

        Assert.Equal("af_sky", reloadedModelConfig.VoiceId);
        Assert.Equal(1.35f, reloadedModelConfig.Speed);
        Assert.Equal("fallback_voice", reloadedUnselectedConfig.VoiceId);
        Assert.Equal(0.85f, reloadedUnselectedConfig.Speed);
    }

    /* Verifies atomic writes leave zero .tmp files behind in any config subdirectory */
    [Fact]
    public void SaveOperations_AfterAllWrites_LeaveZeroTempFilesBehind()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);

        // Act
        sut.SaveAppConfig(new AppConfig { Language = "de" });
        sut.SaveDictionary(new List<DictionaryEntry> { new() { Original = "a", Spelling = "b" } });
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile> { new() { Name = "Default", FolderName = "Default" } }
        });
        sut.SaveHotkeys(new List<HotkeyEntry> { new() { Id = Guid.NewGuid(), Text = "hi", Hotkey = "Ctrl+1" } });
        sut.SaveHistory(new List<HistoryEntry>
        {
            new()
            {
                Id = Guid.NewGuid(),
                Text = "hi",
                CreatedAt = DateTime.UtcNow,
                WavFileName = "a.wav"
            }
        });
        sut.SaveEngineConfig(new ModelId("piper", "en_US"), new EngineConfig { VoiceId = "amy", Speed = 1.1f });
        sut.SaveEngineConfig(ModelId.Unselected, new EngineConfig { VoiceId = "none", Speed = 1.0f });

        // Assert
        string[] tmpFiles = Directory.GetFiles(_pathProvider.RootDirectory, "*.tmp", SearchOption.AllDirectories);
        Assert.Empty(tmpFiles);
    }

    /* Verifies corrupt JSON in settings.json creates a .corrupt.*.bak backup and falls back cleanly to default AppConfig */
    [Fact]
    public void LoadAll_WithCorruptSettingsJson_CreatesBackupAndFallsBackToDefaults()
    {
        // Arrange
        string configDir = GetConfigDir();
        Directory.CreateDirectory(configDir);
        string settingsPath = Path.Combine(configDir, "settings.json");
        const string corruptPayload = "{ not valid json !!!";
        File.WriteAllText(settingsPath, corruptPayload);

        // Act
        var sut = new JsonConfigurationRepository(_pathProvider);

        // Assert
        Assert.Equal(ModelId.Unselected, sut.AppConfig.ActiveModel);
        Assert.True(sut.AppConfig.AlwaysOnTop);
        Assert.Equal("en", sut.AppConfig.Language);
        Assert.Equal(100, sut.AppConfig.PrimaryVolume);

        string[] backups = Directory.GetFiles(configDir, "settings.json.corrupt.*.bak");
        string backupFile = Assert.Single(backups);
        Assert.Equal(corruptPayload, File.ReadAllText(backupFile));
    }

    /* Verifies SetActiveProfile updates ActiveProfileName, persists profiles.json, reloads Hotkeys, and fires events */
    [Fact]
    public void SetActiveProfile_WithValidProfile_UpdatesActiveNamePersistsReloadsHotkeysAndFiresEvents()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        });

        var gamingHotkeyId = Guid.NewGuid();
        sut.SetActiveProfile("Gaming");
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = gamingHotkeyId, Text = "GGWP", Hotkey = "Ctrl+G" }
        });

        sut.SetActiveProfile("Default");
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = Guid.NewGuid(), Text = "Default phrase", Hotkey = "Ctrl+D" }
        });

        int profilesChangedCount = 0;
        int hotkeysChangedCount = 0;
        sut.ProfilesChanged += () => profilesChangedCount++;
        sut.HotkeysChanged += () => hotkeysChangedCount++;

        // Act
        sut.SetActiveProfile("Gaming");

        // Assert
        Assert.Equal("Gaming", sut.ProfileData.ActiveProfileName);
        Assert.Equal(1, profilesChangedCount);
        Assert.Equal(1, hotkeysChangedCount);

        var activeHotkey = Assert.Single(sut.Hotkeys);
        Assert.Equal(gamingHotkeyId, activeHotkey.Id);
        Assert.Equal("GGWP", activeHotkey.Text);
        Assert.Equal("Ctrl+G", activeHotkey.Hotkey);

        var reloaded = new JsonConfigurationRepository(_pathProvider);
        Assert.Equal("Gaming", reloaded.ProfileData.ActiveProfileName);
        var persistedHotkey = Assert.Single(reloaded.Hotkeys);
        Assert.Equal(gamingHotkeyId, persistedHotkey.Id);
        Assert.Equal("GGWP", persistedHotkey.Text);
    }

    /* Verifies IPathProvider failures on load and save do not throw and keep default state intact */
    [Fact]
    public void LoadAndSave_WhenPathProviderFails_DoNotThrowAndPreserveDefaults()
    {
        // Arrange
        _pathProvider.FailureMessage = "Config directory unavailable";

        // Act
        var sut = new JsonConfigurationRepository(_pathProvider);

        // Assert defaults right after failed LoadAll
        Assert.Equal(ModelId.Unselected, sut.AppConfig.ActiveModel);
        Assert.True(sut.AppConfig.AlwaysOnTop);
        Assert.Equal("en", sut.AppConfig.Language);
        Assert.Empty(sut.DictionaryEntries);
        Assert.Empty(sut.Hotkeys);
        Assert.Empty(sut.HistoryEntries);
        Assert.Equal("Default", sut.ProfileData.ActiveProfileName);
        Assert.Single(sut.ProfileData.Profiles);

        // Act - exercise save/get/profile calls under failure
        sut.SaveAppConfig(new AppConfig { Language = "fr" });
        sut.SaveDictionary(new List<DictionaryEntry> { new() { Original = "a", Spelling = "b" } });
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile> { new() { Name = "Default", FolderName = "Default" } }
        });
        sut.SaveHotkeys(new List<HotkeyEntry> { new() { Id = Guid.NewGuid(), Text = "test", Hotkey = "Ctrl+T" } });
        sut.SaveHistory(new List<HistoryEntry>
        {
            new()
            {
                Id = Guid.NewGuid(),
                Text = "test",
                CreatedAt = DateTime.UtcNow,
                WavFileName = "test.wav"
            }
        });
        sut.SaveEngineConfig(new ModelId("kokoro", "v1"), new EngineConfig { VoiceId = "v1", Speed = 1.5f });
        var missingEngineConfig = sut.GetEngineConfig(new ModelId("other", "m2"));
        sut.SetActiveProfile("Default");

        // Assert no files were created and fallback EngineConfig has defaults
        Assert.Equal(string.Empty, missingEngineConfig.VoiceId);
        Assert.Equal(1.0f, missingEngineConfig.Speed);
        Assert.Empty(Directory.GetFiles(_pathProvider.RootDirectory, "*", SearchOption.AllDirectories));
    }

    /* Verifies SetActiveProfile matches profile names case-insensitively when loading hotkeys */
    [Fact]
    public void SetActiveProfile_WhenProfileNameDiffersOnlyInCase_LoadsMatchingProfileHotkeys()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        });

        var gamingHotkeyId = Guid.NewGuid();
        sut.SetActiveProfile("Gaming");
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = gamingHotkeyId, Text = "Gaming callout", Hotkey = "Ctrl+G" }
        });

        sut.SetActiveProfile("Default");
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = Guid.NewGuid(), Text = "Default phrase", Hotkey = "Ctrl+D" }
        });

        // Act
        sut.SetActiveProfile("gaming");

        // Assert
        var loaded = Assert.Single(sut.Hotkeys);
        Assert.Equal(gamingHotkeyId, loaded.Id);
        Assert.Equal("Gaming callout", loaded.Text);
        Assert.Equal("Ctrl+G", loaded.Hotkey);
    }

    /* Verifies SaveHotkeys confines traversal FolderName values inside the profiles directory */
    [Fact]
    public void SaveHotkeys_WithTraversalActiveProfileFolderName_DoesNotWriteOutsideProfilesDirectory()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        string profilesDir = Path.GetFullPath(GetProfilesDir());
        string profilesDirWithSep = profilesDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Escaped",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Escaped", FolderName = "../../escaped" }
            }
        });

        var hotkeys = new List<HotkeyEntry>
        {
            new() { Id = Guid.NewGuid(), Text = "Escaped", Hotkey = "Ctrl+E" }
        };

        // Act
        sut.SaveHotkeys(hotkeys);

        // Assert
        string escapedPath = Path.GetFullPath(Path.Combine(profilesDir, "../../escaped", "hotkeys.json"));
        Assert.False(File.Exists(escapedPath));

        string[] hotkeyFiles = Directory.GetFiles(_pathProvider.RootDirectory, "hotkeys.json", SearchOption.AllDirectories);
        Assert.All(hotkeyFiles, f => Assert.StartsWith(profilesDirWithSep, Path.GetFullPath(f), StringComparison.Ordinal));
    }

    /* Verifies LoadAll clears cached per-model engine configs so disk updates are loaded on subsequent GetEngineConfig calls */
    [Fact]
    public void LoadAll_ClearsCachedEngineConfigsAndReloadsFromDisk()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        var model = new ModelId("kokoro", "v1");
        sut.SaveEngineConfig(model, new EngineConfig { VoiceId = "initial_voice", Speed = 1.0f });

        var cached = sut.GetEngineConfig(model);
        Assert.Equal("initial_voice", cached.VoiceId);
        Assert.Equal(1.0f, cached.Speed);

        string engineConfigPath = Path.Combine(GetConfigDir(), "engine configurations", "kokoro", "v1.json");
        File.WriteAllText(engineConfigPath, """{ "VoiceId": "updated_voice", "Speed": 1.75 }""");

        // Act
        sut.LoadAll();
        var reloaded = sut.GetEngineConfig(model);

        // Assert
        Assert.Equal("updated_voice", reloaded.VoiceId);
        Assert.Equal(1.75f, reloaded.Speed);
    }

    /* Verifies each Save method raises its matching change event without firing unrelated events */
    [Fact]
    public void SaveMethods_FireOnlyMatchingChangeEvent()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        int appConfigEvents = 0;
        int dictionaryEvents = 0;
        int profileEvents = 0;
        int hotkeyEvents = 0;
        int historyEvents = 0;
        int engineConfigEvents = 0;

        sut.AppConfigChanged += () => appConfigEvents++;
        sut.DictionaryChanged += () => dictionaryEvents++;
        sut.ProfilesChanged += () => profileEvents++;
        sut.HotkeysChanged += () => hotkeyEvents++;
        sut.HistoryChanged += () => historyEvents++;
        sut.EngineConfigChanged += () => engineConfigEvents++;

        // Act & Assert
        sut.SaveAppConfig(new AppConfig { Language = "fr" });
        Assert.Equal((1, 0, 0, 0, 0, 0), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));

        sut.SaveDictionary(new List<DictionaryEntry> { new() { Original = "a", Spelling = "b" } });
        Assert.Equal((1, 1, 0, 0, 0, 0), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));

        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Default",
            Profiles = new List<HotkeyProfile> { new() { Name = "Default", FolderName = "Default" } }
        });
        Assert.Equal((1, 1, 1, 0, 0, 0), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));

        sut.SaveHotkeys(new List<HotkeyEntry> { new() { Id = Guid.NewGuid(), Text = "hi", Hotkey = "Ctrl+1" } });
        Assert.Equal((1, 1, 1, 1, 0, 0), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));

        sut.SaveHistory(new List<HistoryEntry>
        {
            new() { Id = Guid.NewGuid(), Text = "hi", CreatedAt = DateTime.UtcNow, WavFileName = "a.wav" }
        });
        Assert.Equal((1, 1, 1, 1, 1, 0), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));

        sut.SaveEngineConfig(new ModelId("kokoro", "v1"), new EngineConfig { VoiceId = "af_sky", Speed = 1.2f });
        Assert.Equal((1, 1, 1, 1, 1, 1), (appConfigEvents, dictionaryEvents, profileEvents, hotkeyEvents, historyEvents, engineConfigEvents));
    }

    /* Verifies SaveEngineConfig and GetEngineConfig map ModelId.Unselected and named models to exact relative JSON paths */
    [Fact]
    public void SaveAndGetEngineConfig_WritesToExpectedModelAndUnselectedPaths()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        var model = new ModelId("kokoro", "v1");
        string expectedUnselectedPath = Path.Combine(GetConfigDir(), "engine configurations", "unselected", "unselected.json");
        string expectedModelPath = Path.Combine(GetConfigDir(), "engine configurations", "kokoro", "v1.json");

        // Act
        sut.SaveEngineConfig(ModelId.Unselected, new EngineConfig { VoiceId = "default_voice", Speed = 0.9f });
        sut.SaveEngineConfig(model, new EngineConfig { VoiceId = "kokoro_voice", Speed = 1.4f });

        // Assert
        Assert.True(File.Exists(expectedUnselectedPath));
        Assert.True(File.Exists(expectedModelPath));
        Assert.Contains("default_voice", File.ReadAllText(expectedUnselectedPath), StringComparison.Ordinal);
        Assert.Contains("kokoro_voice", File.ReadAllText(expectedModelPath), StringComparison.Ordinal);

        var reader = new JsonConfigurationRepository(_pathProvider);
        var unselectedConfig = reader.GetEngineConfig(ModelId.Unselected);
        var modelConfig = reader.GetEngineConfig(model);
        Assert.Equal("default_voice", unselectedConfig.VoiceId);
        Assert.Equal(0.9f, unselectedConfig.Speed);
        Assert.Equal("kokoro_voice", modelConfig.VoiceId);
        Assert.Equal(1.4f, modelConfig.Speed);
    }

    /* Verifies corrupt JSON backup creation overwrites an existing timestamped .bak file instead of failing silently */
    [Fact]
    public void LoadAll_WithCorruptSettingsJsonAndExistingBackup_OverwritesBackupFile()
    {
        // Arrange
        string configDir = GetConfigDir();
        Directory.CreateDirectory(configDir);
        string settingsPath = Path.Combine(configDir, "settings.json");
        const string oldBackupContent = "old backup content";
        const string newCorruptPayload = "{ new corrupt json !!!";
        File.WriteAllText(settingsPath, newCorruptPayload);

        DateTime now = DateTime.UtcNow;
        string[] candidateBackups =
        [
            $"{settingsPath}.corrupt.{now:yyyyMMddHHmmss}.bak",
            $"{settingsPath}.corrupt.{now.AddSeconds(1):yyyyMMddHHmmss}.bak",
            $"{settingsPath}.corrupt.{now.AddSeconds(2):yyyyMMddHHmmss}.bak"
        ];

        foreach (string backupPath in candidateBackups)
        {
            File.WriteAllText(backupPath, oldBackupContent);
        }

        // Act
        var sut = new JsonConfigurationRepository(_pathProvider);

        // Assert
        Assert.Equal(ModelId.Unselected, sut.AppConfig.ActiveModel);
        Assert.Contains(candidateBackups, path => File.ReadAllText(path) == newCorruptPayload);
    }

    /* Verifies atomic save failure returns a failed Result, preserves in-memory state, and deletes the temp file */
    [Fact]
    public void SaveAppConfig_WhenTargetPathIsDirectory_ReturnsFailureAndDeletesTempFile()
    {
        // Arrange
        string configDir = GetConfigDir();
        Directory.CreateDirectory(Path.Combine(configDir, "settings.json"));
        var sut = new JsonConfigurationRepository(_pathProvider);
        string originalLanguage = sut.AppConfig.Language;

        // Act
        var result = sut.SaveAppConfig(new AppConfig { Language = "de" });

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.Exception);
        Assert.True(result.Exception is IOException or UnauthorizedAccessException,
            $"Unexpected exception type: {result.Exception.GetType().FullName}");
        Assert.Equal(originalLanguage, sut.AppConfig.Language);
        string[] tmpFiles = Directory.GetFiles(_pathProvider.RootDirectory, "*.tmp", SearchOption.AllDirectories);
        Assert.Empty(tmpFiles);
    }

    /* Verifies transient IO failures (e.g. locked file) never quarantine valid JSON as corrupt */
    [Fact]
    public void LoadAll_WhenFileLockedWithIoException_DoesNotCreateCorruptBackup()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        sut.SaveAppConfig(new AppConfig { Language = "es" });
        string settingsPath = Path.Combine(GetConfigDir(), "settings.json");

        // Act: hold an exclusive lock on settings.json while attempting to reload
        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            sut.LoadAll();
        }

        // Assert: no corrupt backup was created for an IOException
        string[] backups = Directory.GetFiles(GetConfigDir(), "settings.json.corrupt.*.bak");
        Assert.Empty(backups);
    }

    /* Verifies AppConfig on save and EngineConfig on get/save are cloned to prevent external mutation of cached state */
    [Fact]
    public void SaveAppConfig_AndGetEngineConfig_CloneReturnedInstances()
    {
        // Arrange
        var sut = new JsonConfigurationRepository(_pathProvider);
        var model = new ModelId("kokoro", "v1");
        var appConfig = new AppConfig { Language = "en" };
        var engineConfig = new EngineConfig { VoiceId = "af_heart", Speed = 1.0f };

        // Act
        Assert.True(sut.SaveAppConfig(appConfig).IsSuccess);
        appConfig.Language = "mutated";

        Assert.True(sut.SaveEngineConfig(model, engineConfig).IsSuccess);
        engineConfig.VoiceId = "mutated";
        var fetched = sut.GetEngineConfig(model);
        fetched.Speed = 9.9f;

        // Assert
        Assert.Equal("en", sut.AppConfig.Language);
        var refetched = sut.GetEngineConfig(model);
        Assert.Equal("af_heart", refetched.VoiceId);
        Assert.Equal(1.0f, refetched.Speed);
    }

    /* Verifies empty profile lists fall back to Default and unmatched active profile names fall back to the first profile */
    [Fact]
    public void SaveAndLoadHotkeys_WhenProfilesEmptyOrActiveProfileMissing_UseDefaultAndFirstProfileFallbacks()
    {
        // Arrange - empty profiles list must save and load under audio/profiles/Default/hotkeys.json
        var sut = new JsonConfigurationRepository(_pathProvider);
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Ghost",
            Profiles = new List<HotkeyProfile>()
        });

        var defaultHotkeyId = Guid.NewGuid();
        string defaultHotkeysPath = Path.Combine(GetProfilesDir(), "Default", "hotkeys.json");

        // Act
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = defaultHotkeyId, Text = "Fallback default", Hotkey = "Ctrl+Alt+D" }
        });

        // Assert
        Assert.True(File.Exists(defaultHotkeysPath));
        sut.SetActiveProfile("StillGhost");
        var loadedDefaultHotkey = Assert.Single(sut.Hotkeys);
        Assert.Equal(defaultHotkeyId, loadedDefaultHotkey.Id);

        // Arrange - non-empty list with no matching ActiveProfileName must fall back to Profiles[0]
        sut.SaveProfileData(new ProfileDataStore
        {
            ActiveProfileName = "Missing",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Primary", FolderName = "PrimaryFolder" },
                new() { Name = "Secondary", FolderName = "SecondaryFolder" }
            }
        });

        var primaryHotkeyId = Guid.NewGuid();
        string primaryHotkeysPath = Path.Combine(GetProfilesDir(), "PrimaryFolder", "hotkeys.json");

        // Act
        sut.SaveHotkeys(new List<HotkeyEntry>
        {
            new() { Id = primaryHotkeyId, Text = "Fallback first", Hotkey = "Ctrl+Alt+1" }
        });
        sut.SetActiveProfile("AlsoMissing");

        // Assert
        Assert.True(File.Exists(primaryHotkeysPath));
        var loadedPrimaryHotkey = Assert.Single(sut.Hotkeys);
        Assert.Equal(primaryHotkeyId, loadedPrimaryHotkey.Id);
        Assert.Equal("Fallback first", loadedPrimaryHotkey.Text);
    }
}
