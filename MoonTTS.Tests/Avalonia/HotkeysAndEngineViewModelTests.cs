using MoonTTS.Avalonia.ViewModels.Settings;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - HotkeysSettingsViewModelTests (Class)
            - Dispose() : void
            - Load_PopulatesStateAndResetsRecordingAndEditFlags()
            - RecordingWorkflow_TogglesCancelsAppliesAndClearsShortcuts()
            - DisplayProperties_ReflectRecordingAndValueStates()
            - OnToggleAppHotkeyChanged_WithInvalidCombo_RevertsAndSkipsCallback(string)
            - OnToggleAppHotkeyChanged_WithValidCombo_PersistsAndInvokesCallback()
            - StartAndConfirmAddProfile_CreatesActivatesAndResetsFlags()
            - StartAndConfirmRenameProfile_RenamesSelectedProfileAndResetsFlags()
            - CancelAddProfile_ResetsEditFlagsAndName()
            - DeleteProfile_RemovesSelectedProfileAndRefreshesList()
            - DeleteProfile_WhileEditingProfile_ResetsEditModeFlags()
            - ProfileCrud_OnError_ReportsStatus()
            - AddHotkeyPhrase_OnSuccess_AssignsClearsInputsAndRefreshes()
            - AddHotkeyPhrase_OnFailure_ReportsStatusAndPreservesInputs()
            - PlayHotkeyPhrase_WhenCancelled_SuppressesStatus()
            - PlayHotkeyPhrase_WhenNonCancelFailure_ReportsStatus()
            - DeleteHotkeyPhrase_RemovesEntryAndRefreshesList()
        - EngineManagementViewModelTests (Class)
            - Dispose() : void
            - Load_BuildsSeparatorsTagsAndSkipsEmptyEngines()
            - Load_CpuUsageNormalization_SetsMatchingCpuFlags(string, bool, bool, bool)
            - Load_CanDownloadAndCanDelete_ReflectFilePresenceAndDownloadState()
            - RescanEngines_RefreshesRegistryReloadsStatusesAndInvokesCallback()
            - DownloadModel_OnSuccess_MarksDownloadedAndInvokesCallbacks()
            - DownloadModel_OnFailure_LeavesNotDownloadedAndReportsStatus()
            - CancelDownload_CancelsInFlightDownloadWithoutReportingStatus()
            - CancelAllDownloads_CancelsInFlightDownloadsWithoutReportingStatus()
            - DeleteModel_UnloadsBeforeDeletingFilesAndInvokesCallback()
            - DeleteModel_OnFailure_ReportsStatusAndSkipsCallback()
            - DownloadModelAsync_WhenLoadCalledDuringActiveDownload_UpdatesLiveItemOnCompletion()
            - Load_WhileDownloadActive_PreservesInFlightProgressInsteadOfResettingToZero()
            - InlineSynchronizationContext (Nested Class)
*/

/* Unit tests for HotkeysSettingsViewModel recording, shortcut validation, profile CRUD, and phrase CRUD */
public sealed class HotkeysSettingsViewModelTests : IDisposable
{
    /* Timeout applied to every asynchronous wait in this test class */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* In-memory repository shared across managers */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* Fake speech pipeline used by HotkeyManager */
    private readonly FakeSpeechPipeline _speechPipeline = new();

    /* Real settings manager */
    private readonly SettingsManager _settingsManager;

    /* Real hotkey manager */
    private readonly HotkeyManager _hotkeyManager;

    /* Real profile manager */
    private readonly ProfileManager _profileManager;

    /* Count of onConfigChanged callback invocations */
    private int _configChangedCount;

    /* Status messages emitted by the ViewModel */
    private readonly List<string> _statusMessages = new();

    /* System under test */
    private readonly HotkeysSettingsViewModel _sut;

    /* Initializes HotkeysSettingsViewModel with real managers and isolated test fakes */
    public HotkeysSettingsViewModelTests()
    {
        _settingsManager = new SettingsManager(_repo, _pathProvider);
        _hotkeyManager = new HotkeyManager(_speechPipeline, _repo, _pathProvider);
        _profileManager = new ProfileManager(_repo, _pathProvider);
        _sut = new HotkeysSettingsViewModel(
            _settingsManager,
            _hotkeyManager,
            _profileManager,
            () => _configChangedCount++,
            msg => _statusMessages.Add(msg));
    }

    /* Disposes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies Load populates toggle hotkey, profiles, selected profile, entries, and resets recording/edit flags */
    [Fact]
    public void Load_PopulatesStateAndResetsRecordingAndEditFlags()
    {
        // Arrange
        _repo.AppConfig.ToggleAppHotkey = "Ctrl+Shift+T";
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = Guid.NewGuid(), Hotkey = "Ctrl+1", Text = "Hello" }
        };
        _sut.IsRecordingToggleHotkey = true;
        _sut.IsRecordingPhraseHotkey = true;
        _sut.IsAddingProfile = true;
        _sut.IsRenamingProfile = true;
        _sut.NewProfileName = "Stale";

        // Act
        _sut.Load();

        // Assert
        Assert.Equal("Ctrl+Shift+T", _sut.ToggleAppHotkey);
        Assert.Single(_sut.AvailableProfiles);
        Assert.NotNull(_sut.SelectedProfile);
        Assert.Equal("Default", _sut.SelectedProfile.Name);
        Assert.Single(_sut.HotkeyEntries);
        Assert.Equal("Ctrl+1", _sut.HotkeyEntries[0].Hotkey);
        Assert.False(_sut.IsRecordingToggleHotkey);
        Assert.False(_sut.IsRecordingPhraseHotkey);
        Assert.False(_sut.IsAddingProfile);
        Assert.False(_sut.IsRenamingProfile);
        Assert.False(_sut.IsEditingProfile);
        Assert.Equal(string.Empty, _sut.NewProfileName);
    }

    /* Verifies recording toggle commands, mutual exclusion, CancelRecording, ApplyRecordedHotkey, and ClearNewHotkeyKey */
    [Fact]
    public void RecordingWorkflow_TogglesCancelsAppliesAndClearsShortcuts()
    {
        // Arrange
        _sut.Load();

        // Act & Assert: toggle recorder on
        _sut.ToggleRecordingToggleHotkeyCommand.Execute(null);
        Assert.True(_sut.IsRecordingToggleHotkey);
        Assert.False(_sut.IsRecordingPhraseHotkey);

        /* Starting phrase recording cancels toggle recording */
        _sut.ToggleRecordingPhraseHotkeyCommand.Execute(null);
        Assert.False(_sut.IsRecordingToggleHotkey);
        Assert.True(_sut.IsRecordingPhraseHotkey);

        /* Applying while phrase recording updates NewHotkeyKey and stops recording */
        _sut.ApplyRecordedHotkey("Alt+F5");
        Assert.Equal("Alt+F5", _sut.NewHotkeyKey);
        Assert.False(_sut.IsRecordingPhraseHotkey);

        /* Toggle recording on and apply updates ToggleAppHotkey and stops recording */
        _sut.ToggleRecordingToggleHotkeyCommand.Execute(null);
        _sut.ApplyRecordedHotkey("Ctrl+Alt+Z");
        Assert.Equal("Ctrl+Alt+Z", _sut.ToggleAppHotkey);
        Assert.False(_sut.IsRecordingToggleHotkey);

        /* Toggle off via same command and clear phrase key */
        _sut.ToggleRecordingToggleHotkeyCommand.Execute(null);
        Assert.True(_sut.IsRecordingToggleHotkey);
        _sut.ToggleRecordingToggleHotkeyCommand.Execute(null);
        Assert.False(_sut.IsRecordingToggleHotkey);

        _sut.ToggleRecordingPhraseHotkeyCommand.Execute(null);
        _sut.CancelRecording();
        Assert.False(_sut.IsRecordingPhraseHotkey);

        _sut.NewHotkeyKey = "Ctrl+2";
        _sut.ToggleRecordingPhraseHotkeyCommand.Execute(null);
        _sut.ClearNewHotkeyKeyCommand.Execute(null);
        Assert.Equal(string.Empty, _sut.NewHotkeyKey);
        Assert.False(_sut.IsRecordingPhraseHotkey);
    }

    /* Verifies computed display strings across recording, empty, and assigned states */
    [Fact]
    public void DisplayProperties_ReflectRecordingAndValueStates()
    {
        // Arrange
        _sut.Load();
        _sut.ToggleAppHotkey = "Ctrl+Alt+M";
        _sut.NewHotkeyKey = string.Empty;

        // Assert initial assigned / empty states
        Assert.Equal("Ctrl+Alt+M", _sut.ToggleHotkeyDisplayText);
        Assert.Equal(_sut.L.Strings.RecordShortcut, _sut.PhraseHotkeyDisplayText);
        Assert.Equal(_sut.L.Strings.ChangeButton, _sut.ToggleRecordButtonText);

        // Act: load an empty toggle hotkey from config and assign a phrase hotkey
        _repo.AppConfig.ToggleAppHotkey = string.Empty;
        _sut.Load();
        _sut.NewHotkeyKey = "Ctrl+Shift+P";

        // Assert
        Assert.Equal(_sut.L.Strings.NoneText, _sut.ToggleHotkeyDisplayText);
        Assert.Equal("Ctrl+Shift+P", _sut.PhraseHotkeyDisplayText);

        // Act: recording toggle hotkey
        _sut.IsRecordingToggleHotkey = true;

        // Assert
        Assert.Equal(_sut.L.Strings.PressKeysEscToCancel, _sut.ToggleHotkeyDisplayText);
        Assert.Equal(_sut.L.Strings.CancelButton, _sut.ToggleRecordButtonText);

        // Act: recording phrase hotkey
        _sut.IsRecordingPhraseHotkey = true;

        // Assert
        Assert.Equal(_sut.L.Strings.PressKeys, _sut.PhraseHotkeyDisplayText);
    }

    /* Verifies invalid global toggle shortcuts revert to the saved config value and do not invoke onConfigChanged */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a")]
    [InlineData("Ctrl+")]
    public void OnToggleAppHotkeyChanged_WithInvalidCombo_RevertsAndSkipsCallback(string invalidCombo)
    {
        // Arrange
        _repo.AppConfig.ToggleAppHotkey = "Ctrl+Alt+M";
        _sut.Load();

        // Act
        _sut.ToggleAppHotkey = invalidCombo;

        // Assert
        Assert.Equal("Ctrl+Alt+M", _sut.ToggleAppHotkey);
        Assert.Equal("Ctrl+Alt+M", _repo.AppConfig.ToggleAppHotkey);
        Assert.Equal(0, _configChangedCount);
    }

    /* Verifies a valid global toggle shortcut persists through HotkeyManager and invokes onConfigChanged */
    [Fact]
    public void OnToggleAppHotkeyChanged_WithValidCombo_PersistsAndInvokesCallback()
    {
        // Arrange
        _repo.AppConfig.ToggleAppHotkey = "Ctrl+Alt+M";
        _sut.Load();

        // Act
        _sut.ToggleAppHotkey = "Ctrl+Shift+K";

        // Assert
        Assert.Equal("Ctrl+Shift+K", _repo.AppConfig.ToggleAppHotkey);
        Assert.Equal(1, _configChangedCount);
        Assert.Empty(_statusMessages);
    }

    /* Verifies StartAddProfile and ConfirmAddProfile create, activate, select, and reset edit state */
    [Fact]
    public void StartAndConfirmAddProfile_CreatesActivatesAndResetsFlags()
    {
        // Arrange
        _sut.Load();

        // Act
        _sut.StartAddProfileCommand.Execute(null);
        bool addingAfterStart = _sut.IsAddingProfile;
        bool editingAfterStart = _sut.IsEditingProfile;
        _sut.NewProfileName = "  Gaming  ";
        _sut.ConfirmAddProfileCommand.Execute(null);

        // Assert
        Assert.True(addingAfterStart);
        Assert.True(editingAfterStart);
        Assert.False(_sut.IsAddingProfile);
        Assert.False(_sut.IsEditingProfile);
        Assert.Equal(string.Empty, _sut.NewProfileName);
        Assert.Equal("Gaming", _profileManager.GetActiveProfile().Name);
        Assert.NotNull(_sut.SelectedProfile);
        Assert.Equal("Gaming", _sut.SelectedProfile.Name);
        Assert.Equal(2, _sut.AvailableProfiles.Count);
        Assert.Empty(_statusMessages);
    }

    /* Verifies StartRenameProfile and ConfirmAddProfile rename the selected profile and reset edit state */
    [Fact]
    public void StartAndConfirmRenameProfile_RenamesSelectedProfileAndResetsFlags()
    {
        // Arrange
        _sut.Load();

        // Act
        _sut.StartRenameProfileCommand.Execute(null);
        string prefilled = _sut.NewProfileName;
        bool renamingAfterStart = _sut.IsRenamingProfile;
        _sut.NewProfileName = "Work";
        _sut.ConfirmAddProfileCommand.Execute(null);

        // Assert
        Assert.Equal("Default", prefilled);
        Assert.True(renamingAfterStart);
        Assert.False(_sut.IsRenamingProfile);
        Assert.False(_sut.IsEditingProfile);
        Assert.Equal(string.Empty, _sut.NewProfileName);
        Assert.NotNull(_sut.SelectedProfile);
        Assert.Equal("Work", _sut.SelectedProfile.Name);
        Assert.Single(_sut.AvailableProfiles);
        Assert.Empty(_statusMessages);
    }

    /* Verifies CancelAddProfile clears NewProfileName and exits both add and rename modes */
    [Fact]
    public void CancelAddProfile_ResetsEditFlagsAndName()
    {
        // Arrange
        _sut.Load();
        _sut.StartAddProfileCommand.Execute(null);
        _sut.NewProfileName = "Temporary";

        // Act
        _sut.CancelAddProfileCommand.Execute(null);

        // Assert
        Assert.Equal(string.Empty, _sut.NewProfileName);
        Assert.False(_sut.IsAddingProfile);
        Assert.False(_sut.IsRenamingProfile);
        Assert.False(_sut.IsEditingProfile);
    }

    /* Verifies DeleteProfile removes the selected profile and refreshes the remaining profiles list */
    [Fact]
    public void DeleteProfile_RemovesSelectedProfileAndRefreshesList()
    {
        // Arrange
        _profileManager.CreateProfile("Stream");
        _profileManager.SetActiveProfile("Stream");
        _sut.Load();
        Assert.Equal(2, _sut.AvailableProfiles.Count);
        Assert.NotNull(_sut.SelectedProfile);
        Assert.Equal("Stream", _sut.SelectedProfile.Name);

        // Act
        _sut.DeleteProfileCommand.Execute(null);

        // Assert
        Assert.Single(_sut.AvailableProfiles);
        Assert.Equal("Default", _sut.AvailableProfiles[0].Name);
        Assert.NotNull(_sut.SelectedProfile);
        Assert.Equal("Default", _sut.SelectedProfile.Name);
        Assert.Empty(_statusMessages);
    }

    /* Verifies DeleteProfile resets add/rename edit flags and clears NewProfileName on successful deletion */
    [Fact]
    public void DeleteProfile_WhileEditingProfile_ResetsEditModeFlags()
    {
        // Arrange
        _profileManager.CreateProfile("Stream");
        _profileManager.CreateProfile("Work");
        _profileManager.SetActiveProfile("Stream");
        _sut.Load();

        // Act: delete while adding a new profile
        _sut.StartAddProfileCommand.Execute(null);
        _sut.NewProfileName = "Draft";
        Assert.True(_sut.IsAddingProfile);
        _sut.DeleteProfileCommand.Execute(null);

        // Assert
        Assert.False(_sut.IsAddingProfile);
        Assert.False(_sut.IsRenamingProfile);
        Assert.False(_sut.IsEditingProfile);
        Assert.Equal(string.Empty, _sut.NewProfileName);

        // Act: delete while renaming the newly selected profile
        _sut.StartRenameProfileCommand.Execute(null);
        Assert.True(_sut.IsRenamingProfile);
        _sut.DeleteProfileCommand.Execute(null);

        // Assert
        Assert.False(_sut.IsAddingProfile);
        Assert.False(_sut.IsRenamingProfile);
        Assert.False(_sut.IsEditingProfile);
        Assert.Equal(string.Empty, _sut.NewProfileName);
    }

    /* Verifies profile creation, rename, and delete failures report errors through showStatus */
    [Fact]
    public void ProfileCrud_OnError_ReportsStatus()
    {
        // Arrange
        _profileManager.CreateProfile("Existing");
        _sut.Load();

        // Act: duplicate create
        _sut.StartAddProfileCommand.Execute(null);
        _sut.NewProfileName = "Existing";
        _sut.ConfirmAddProfileCommand.Execute(null);

        // Act: duplicate rename
        _sut.StartRenameProfileCommand.Execute(null);
        _sut.NewProfileName = "Existing";
        _sut.ConfirmAddProfileCommand.Execute(null);

        // Act: delete failure via failing path provider
        _pathProvider.FailureMessage = "Disk unavailable";
        _sut.DeleteProfileCommand.Execute(null);

        // Assert
        Assert.Equal(3, _statusMessages.Count);
        Assert.Contains("Existing", _statusMessages[0]);
        Assert.Contains("Existing", _statusMessages[1]);
        Assert.Equal("Disk unavailable", _statusMessages[2]);
    }

    /* Verifies AddHotkeyPhrase trims inputs, assigns the phrase, clears inputs, and refreshes HotkeyEntries */
    [Fact]
    public async Task AddHotkeyPhrase_OnSuccess_AssignsClearsInputsAndRefreshes()
    {
        // Arrange
        _sut.Load();
        _sut.NewHotkeyKey = "  Ctrl+3  ";
        _sut.NewHotkeyPhrase = "  Good morning  ";

        // Act
        await _sut.AddHotkeyPhraseCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(string.Empty, _sut.NewHotkeyKey);
        Assert.Equal(string.Empty, _sut.NewHotkeyPhrase);
        Assert.Single(_sut.HotkeyEntries);
        Assert.Equal("Ctrl+3", _sut.HotkeyEntries[0].Hotkey);
        Assert.Equal("Good morning", _sut.HotkeyEntries[0].Text);
        Assert.Empty(_statusMessages);
    }

    /* Verifies AddHotkeyPhrase reports synthesis failure via showStatus and keeps inputs intact */
    [Fact]
    public async Task AddHotkeyPhrase_OnFailure_ReportsStatusAndPreservesInputs()
    {
        // Arrange
        _sut.Load();
        _sut.NewHotkeyKey = "Ctrl+4";
        _sut.NewHotkeyPhrase = "Fail me";
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Failure("No voice"));

        // Act
        await _sut.AddHotkeyPhraseCommand.ExecuteAsync(null).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal("Ctrl+4", _sut.NewHotkeyKey);
        Assert.Equal("Fail me", _sut.NewHotkeyPhrase);
        Assert.Empty(_sut.HotkeyEntries);
        Assert.Single(_statusMessages);
        Assert.Contains("No voice", _statusMessages[0]);
    }

    /* Verifies PlayHotkeyPhrase suppresses CancelledMessage failures without calling showStatus */
    [Fact]
    public async Task PlayHotkeyPhrase_WhenCancelled_SuppressesStatus()
    {
        // Arrange
        _sut.Load();
        await _hotkeyManager.AssignHotkeyAsync("Ctrl+5", "Cancel test").WaitAsync(TestTimeout);
        _sut.RefreshHotkeyEntries();
        Guid entryId = _sut.HotkeyEntries[0].Id;
        _speechPipeline.OnPlayWavFileAsync = (_, _) =>
            Task.FromResult(Result.Failure(SpeechPipeline.CancelledMessage));

        // Act
        await _sut.PlayHotkeyPhraseCommand.ExecuteAsync(entryId).WaitAsync(TestTimeout);

        // Assert
        Assert.Single(_speechPipeline.PlayedWavPaths);
        Assert.Empty(_statusMessages);
    }

    /* Verifies PlayHotkeyPhrase reports non-cancel failures through showStatus */
    [Fact]
    public async Task PlayHotkeyPhrase_WhenNonCancelFailure_ReportsStatus()
    {
        // Arrange
        _sut.Load();
        await _hotkeyManager.AssignHotkeyAsync("Ctrl+6", "Error test").WaitAsync(TestTimeout);
        _sut.RefreshHotkeyEntries();
        Guid entryId = _sut.HotkeyEntries[0].Id;
        _speechPipeline.OnPlayWavFileAsync = (_, _) =>
            Task.FromResult(Result.Failure("Audio device lost"));

        // Act
        await _sut.PlayHotkeyPhraseCommand.ExecuteAsync(entryId).WaitAsync(TestTimeout);

        // Assert
        Assert.Single(_statusMessages);
        Assert.Equal("Audio device lost", _statusMessages[0]);
    }

    /* Verifies DeleteHotkeyPhrase deletes the assigned hotkey and refreshes HotkeyEntries */
    [Fact]
    public async Task DeleteHotkeyPhrase_RemovesEntryAndRefreshesList()
    {
        // Arrange
        _sut.Load();
        await _hotkeyManager.AssignHotkeyAsync("Ctrl+7", "Delete me").WaitAsync(TestTimeout);
        _sut.RefreshHotkeyEntries();
        Assert.Single(_sut.HotkeyEntries);
        Guid entryId = _sut.HotkeyEntries[0].Id;

        // Act
        _sut.DeleteHotkeyPhraseCommand.Execute(entryId);

        // Assert
        Assert.Empty(_sut.HotkeyEntries);
        Assert.Empty(_hotkeyManager.GetHotkeys());
    }
}

/* Unit tests for EngineManagementViewModel catalog loading, rescanning, download lifecycle, and safe deletion */
public sealed class EngineManagementViewModelTests : IDisposable
{
    /* Timeout applied to every asynchronous wait in this test class */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* Fake model registry */
    private readonly FakeModelRegistry _registry = new();

    /* Fake model downloader */
    private readonly FakeModelDownloader _downloader = new();

    /* In-memory repository backing SettingsManager */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* Real settings manager */
    private readonly SettingsManager _settingsManager;

    /* Real download manager */
    private readonly DownloadManager _downloadManager;

    /* Recorded (ModelId, IsDownloaded) notifications */
    private readonly List<(ModelId Model, bool IsDownloaded)> _downloadStateChanges = new();

    /* Recorded ensureModelUnloadedAsync calls */
    private readonly List<ModelId> _unloadedModels = new();

    /* Hook invoked during ensureModelUnloadedAsync for ordering assertions */
    private Action<ModelId>? _onUnloadHook;

    /* Number of refreshVoicesAsync invocations */
    private int _refreshVoicesCount;

    /* Number of onEnginesRescanned invocations */
    private int _enginesRescannedCount;

    /* Status messages emitted by the ViewModel */
    private readonly List<string> _statusMessages = new();

    /* System under test */
    private readonly EngineManagementViewModel _sut;

    /* Initializes EngineManagementViewModel with isolated fakes and callback recorders */
    public EngineManagementViewModelTests()
    {
        _repo.AppConfig.CustomModelsDirectory = Path.Combine(_pathProvider.RootDirectory, "models");
        _settingsManager = new SettingsManager(_repo, _pathProvider);
        _downloadManager = new DownloadManager(_registry, _downloader, _settingsManager);
        _sut = new EngineManagementViewModel(
            _downloadManager,
            (id, downloaded) => _downloadStateChanges.Add((id, downloaded)),
            id =>
            {
                _unloadedModels.Add(id);
                _onUnloadHook?.Invoke(id);
                return Task.CompletedTask;
            },
            () =>
            {
                _refreshVoicesCount++;
                return Task.CompletedTask;
            },
            () => _enginesRescannedCount++,
            msg => _statusMessages.Add(msg));
    }

    /* Disposes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies Load creates engine separator headers, formats resource/language tags, and skips empty engines */
    [Fact]
    public void Load_BuildsSeparatorsTagsAndSkipsEmptyEngines()
    {
        // Arrange
        var singleLang = new ModelMetadata(
            new ModelId("kokoro", "en-only"),
            "English Model",
            new Dictionary<string, string> { ["model.bin"] = "https://example.com/model.bin" },
            Size: 120,
            RamUsage: 400,
            CpuUsage: "Low",
            Languages: new[] { "en" });

        var multiLang = new ModelMetadata(
            new ModelId("kokoro", "multi"),
            "Multi Model",
            new Dictionary<string, string> { ["multi.bin"] = "https://example.com/multi.bin" },
            Languages: new[] { " fr ", "en", "FR", "  ", "de" });

        var fallbackEngineModel = new ModelMetadata(
            new ModelId("custom", "basic"),
            "Basic",
            new Dictionary<string, string>());

        _registry.Engines.Add(new EngineDescriptor("empty", "Empty Engine", "/e", "/e/w", Array.Empty<ModelMetadata>()));
        _registry.Engines.Add(new EngineDescriptor("kokoro", "Kokoro TTS", "/k", "/k/w", new[] { singleLang, multiLang }));
        _registry.Engines.Add(new EngineDescriptor("custom", "   ", "/c", "/c/w", new[] { fallbackEngineModel }));
        _registry.Models.AddRange(new[] { singleLang, multiLang, fallbackEngineModel });

        // Act
        _sut.Load();

        // Assert
        Assert.Equal(5, _sut.ModelStatuses.Count);

        ModelStatusItem kokoroHeader = _sut.ModelStatuses[0];
        Assert.True(kokoroHeader.IsSeparator);
        Assert.Equal("Kokoro TTS", kokoroHeader.SeparatorTitle);
        Assert.False(kokoroHeader.CanDownload);
        Assert.False(kokoroHeader.CanDelete);

        ModelStatusItem first = _sut.ModelStatuses[1];
        Assert.False(first.IsSeparator);
        Assert.Equal(string.Format(_sut.L.Strings.SizeTagFormat, 120), first.SizeTag);
        Assert.Equal(string.Format(_sut.L.Strings.RamUsageTagFormat, 400), first.RamUsageTag);
        Assert.Equal(string.Format(_sut.L.Strings.CpuUsageTagFormat, "Low"), first.CpuUsageTag);
        Assert.True(first.IsCpuLow);
        Assert.False(first.IsCpuMedium);
        Assert.False(first.IsCpuHigh);
        Assert.Equal(string.Format(_sut.L.Strings.SingleLanguageTagFormat, "en"), first.LanguageTag);
        Assert.False(first.HasMultipleLanguages);
        Assert.Null(first.LanguagesPopupText);
        Assert.True(first.HasTags);

        ModelStatusItem second = _sut.ModelStatuses[2];
        Assert.Equal(string.Format(_sut.L.Strings.MultipleLanguagesTagFormat, 3), second.LanguageTag);
        Assert.True(second.HasMultipleLanguages);
        Assert.Equal("de, en, fr", second.LanguagesPopupText);
        Assert.True(second.HasTags);

        ModelStatusItem fallbackHeader = _sut.ModelStatuses[3];
        Assert.True(fallbackHeader.IsSeparator);
        Assert.Equal("custom", fallbackHeader.SeparatorTitle);

        ModelStatusItem basic = _sut.ModelStatuses[4];
        Assert.False(basic.HasTags);
    }

    /* Verifies CPU usage classification normalizes whitespace and casing for low, medium, high, and unknown values */
    [Theory]
    [InlineData("low", true, false, false)]
    [InlineData("  LOW ", true, false, false)]
    [InlineData("Medium", false, true, false)]
    [InlineData("HIGH", false, false, true)]
    [InlineData("extreme", false, false, false)]
    [InlineData("", false, false, false)]
    public void Load_CpuUsageNormalization_SetsMatchingCpuFlags(
        string cpuUsage,
        bool expectedLow,
        bool expectedMedium,
        bool expectedHigh)
    {
        // Arrange
        var model = new ModelMetadata(
            new ModelId("eng", "m"),
            "M",
            new Dictionary<string, string>(),
            CpuUsage: cpuUsage);
        _registry.Engines.Add(new EngineDescriptor("eng", "Engine", "/e", "/e/w", new[] { model }));
        _registry.Models.Add(model);

        // Act
        _sut.Load();

        // Assert
        ModelStatusItem item = _sut.ModelStatuses[1];
        Assert.Equal(expectedLow, item.IsCpuLow);
        Assert.Equal(expectedMedium, item.IsCpuMedium);
        Assert.Equal(expectedHigh, item.IsCpuHigh);
    }

    /* Verifies CanDownload and CanDelete reflect downloadable files presence and downloaded status */
    [Fact]
    public void Load_CanDownloadAndCanDelete_ReflectFilePresenceAndDownloadState()
    {
        // Arrange
        var missing = CreateModel("kokoro", "missing", "missing.bin");
        var installed = CreateModel("kokoro", "installed", "installed.bin");
        var builtIn = CreateModel("kokoro", "builtin");
        RegisterEngine("kokoro", "Kokoro", missing, installed, builtIn);
        CreateModelFile(installed.Id, "installed.bin");

        // Act
        _sut.Load();

        // Assert
        ModelStatusItem missingItem = _sut.ModelStatuses[1];
        Assert.False(missingItem.IsDownloaded);
        Assert.True(missingItem.CanDownload);
        Assert.False(missingItem.CanDelete);

        ModelStatusItem installedItem = _sut.ModelStatuses[2];
        Assert.True(installedItem.IsDownloaded);
        Assert.False(installedItem.CanDownload);
        Assert.True(installedItem.CanDelete);

        ModelStatusItem builtInItem = _sut.ModelStatuses[3];
        Assert.False(builtInItem.HasDownloadableFiles);
        Assert.False(builtInItem.CanDownload);
        Assert.False(builtInItem.CanDelete);
    }

    /* Verifies RescanEngines refreshes the registry, reloads ModelStatuses, and invokes onEnginesRescanned */
    [Fact]
    public void RescanEngines_RefreshesRegistryReloadsStatusesAndInvokesCallback()
    {
        // Arrange
        _sut.Load();
        Assert.Empty(_sut.ModelStatuses);

        var added = CreateModel("piper", "v1", "v1.onnx");
        RegisterEngine("piper", "Piper", added);

        // Act
        _sut.RescanEnginesCommand.Execute(null);

        // Assert
        Assert.Equal(1, _registry.RefreshCount);
        Assert.Equal(2, _sut.ModelStatuses.Count);
        Assert.Equal(added.Id, _sut.ModelStatuses[1].Model);
        Assert.Equal(1, _enginesRescannedCount);
    }

    /* Verifies a successful download sets IsDownloaded, clears IsDownloading, and invokes callbacks without errors */
    [Fact]
    public async Task DownloadModel_OnSuccess_MarksDownloadedAndInvokesCallbacks()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];

        // Act
        await _sut.DownloadModelCommand.ExecuteAsync(item).WaitAsync(TestTimeout);

        // Assert
        Assert.True(item.IsDownloaded);
        Assert.False(item.IsDownloading);
        Assert.Single(_downloadStateChanges);
        Assert.Equal((model.Id, true), _downloadStateChanges[0]);
        Assert.Equal(1, _refreshVoicesCount);
        Assert.Empty(_statusMessages);
    }

    /* Verifies a failed download leaves IsDownloaded false, clears IsDownloading, and reports the error via showStatus */
    [Fact]
    public async Task DownloadModel_OnFailure_LeavesNotDownloadedAndReportsStatus()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        _downloader.OnDownloadAsync = (_, _, _, _) =>
            Task.FromResult(Result.Failure("Network timeout"));
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];

        // Act
        await _sut.DownloadModelCommand.ExecuteAsync(item).WaitAsync(TestTimeout);

        // Assert
        Assert.False(item.IsDownloaded);
        Assert.False(item.IsDownloading);
        Assert.Empty(_downloadStateChanges);
        Assert.Equal(0, _refreshVoicesCount);
        Assert.Single(_statusMessages);
        Assert.Equal("Network timeout", _statusMessages[0]);
    }

    /* Verifies CancelDownload cancels an active download without reporting an error to showStatus */
    [Fact]
    public async Task CancelDownload_CancelsInFlightDownloadWithoutReportingStatus()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloader.OnDownloadAsync = async (_, _, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Result.Success();
        };
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];

        // Act
        Task downloadTask = _sut.DownloadModelCommand.ExecuteAsync(item);
        await started.Task.WaitAsync(TestTimeout);
        _sut.CancelDownloadCommand.Execute(item);
        await downloadTask.WaitAsync(TestTimeout);

        // Assert
        Assert.False(item.IsDownloading);
        Assert.False(item.IsDownloaded);
        Assert.Empty(_downloadStateChanges);
        Assert.Empty(_statusMessages);
    }

    /* Verifies CancelAllDownloads cancels active downloads without reporting errors to showStatus */
    [Fact]
    public async Task CancelAllDownloads_CancelsInFlightDownloadsWithoutReportingStatus()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloader.OnDownloadAsync = async (_, _, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Result.Success();
        };
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];

        // Act
        Task downloadTask = _sut.DownloadModelCommand.ExecuteAsync(item);
        await started.Task.WaitAsync(TestTimeout);
        _sut.CancelAllDownloads();
        await downloadTask.WaitAsync(TestTimeout);

        // Assert
        Assert.False(item.IsDownloading);
        Assert.False(item.IsDownloaded);
        Assert.Empty(_statusMessages);
    }

    /* Verifies DeleteModel awaits ensureModelUnloadedAsync before removing files, resets state, and notifies parent */
    [Fact]
    public async Task DeleteModel_UnloadsBeforeDeletingFilesAndInvokesCallback()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        string filePath = CreateModelFile(model.Id, "model.bin");
        bool fileExistedDuringUnload = false;
        _onUnloadHook = _ => fileExistedDuringUnload = File.Exists(filePath);
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];
        item.Progress = 0.75;

        // Act
        await _sut.DeleteModelCommand.ExecuteAsync(item).WaitAsync(TestTimeout);

        // Assert
        Assert.True(fileExistedDuringUnload);
        Assert.Equal(new[] { model.Id }, _unloadedModels);
        Assert.False(File.Exists(filePath));
        Assert.False(item.IsDownloaded);
        Assert.Equal(0, item.Progress);
        Assert.Single(_downloadStateChanges);
        Assert.Equal((model.Id, false), _downloadStateChanges[0]);
        Assert.Empty(_statusMessages);
    }

    /* Verifies DeleteModel reports failure via showStatus and does not fire onDownloadStateChanged */
    [Fact]
    public async Task DeleteModel_OnFailure_ReportsStatusAndSkipsCallback()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "missing.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        _sut.Load();
        ModelStatusItem item = _sut.ModelStatuses[1];

        // Act
        await _sut.DeleteModelCommand.ExecuteAsync(item).WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(new[] { model.Id }, _unloadedModels);
        Assert.Empty(_downloadStateChanges);
        Assert.Single(_statusMessages);
        Assert.Contains("No files found", _statusMessages[0]);
    }

    /* Verifies DownloadModelAsync updates the live ModelStatusItem recreated by Load() upon completion */
    [Fact]
    public async Task DownloadModelAsync_WhenLoadCalledDuringActiveDownload_UpdatesLiveItemOnCompletion()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloader.OnDownloadAsync = (_, _, _, _) =>
        {
            started.TrySetResult();
            return gate.Task;
        };
        _sut.Load();
        ModelStatusItem originalItem = _sut.ModelStatuses[1];

        // Act
        Task downloadTask = _sut.DownloadModelCommand.ExecuteAsync(originalItem);
        await started.Task.WaitAsync(TestTimeout);

        _sut.Load();
        ModelStatusItem liveItem = _sut.ModelStatuses[1];
        Assert.NotSame(originalItem, liveItem);
        Assert.True(liveItem.IsDownloading);

        gate.SetResult(Result.Success());
        await downloadTask.WaitAsync(TestTimeout);

        // Assert
        Assert.False(liveItem.IsDownloading);
        Assert.True(liveItem.IsDownloaded);
    }

    /* Verifies Load preserves in-flight download progress instead of resetting active downloads to zero */
    [Fact]
    public async Task Load_WhileDownloadActive_PreservesInFlightProgressInsteadOfResettingToZero()
    {
        // Arrange
        var model = CreateModel("kokoro", "v1", "model.bin");
        RegisterEngine("kokoro", "Kokoro", model);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloader.OnDownloadAsync = (_, _, progress, _) =>
        {
            progress?.Report(42.0);
            started.TrySetResult();
            return gate.Task;
        };

        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        Task? downloadTask = null;
        try
        {
            _sut.Load();
            ModelStatusItem originalItem = _sut.ModelStatuses[1];

            // Act
            downloadTask = _sut.DownloadModelCommand.ExecuteAsync(originalItem);
            await started.Task.WaitAsync(TestTimeout);
            Assert.Equal(42.0, originalItem.Progress);

            _sut.Load();
            ModelStatusItem reloadedItem = _sut.ModelStatuses[1];

            // Assert
            Assert.True(reloadedItem.IsDownloading);
            Assert.Equal(42.0, reloadedItem.Progress);

            gate.SetResult(Result.Success());
            await downloadTask.WaitAsync(TestTimeout);
        }
        finally
        {
            gate.TrySetResult(Result.Failure("Test aborted"));
            if (downloadTask != null)
            {
                await downloadTask.WaitAsync(TestTimeout);
            }

            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    /* Creates a model metadata entry with dummy download URLs for the specified file names */
    private static ModelMetadata CreateModel(string engineId, string modelName, params string[] fileNames)
    {
        var files = fileNames.ToDictionary(name => name, name => $"https://example.com/{name}");
        return new ModelMetadata(new ModelId(engineId, modelName), $"{engineId}:{modelName}", files);
    }

    /* Registers an engine descriptor and its models in the fake registry */
    private void RegisterEngine(string engineId, string displayName, params ModelMetadata[] models)
    {
        _registry.Engines.Add(new EngineDescriptor(engineId, displayName, $"/engines/{engineId}", $"/engines/{engineId}/worker", models));
        _registry.Models.AddRange(models);
    }

    /* Creates a placeholder model file inside the sanitized engine model directory */
    private string CreateModelFile(ModelId modelId, string fileName, string content = "data")
    {
        string engineDir = _settingsManager.GetModelDirectory(modelId);
        Directory.CreateDirectory(engineDir);
        string filePath = Path.Combine(engineDir, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    /* SynchronizationContext that runs posted callbacks synchronously inline so Progress<T> reports immediately */
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        /* Executes the callback synchronously on the calling thread */
        public override void Post(SendOrPostCallback d, object? state) => d(state);

        /* Executes the callback synchronously on the calling thread */
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }
}
