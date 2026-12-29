using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Constants;
using MoonTTS.Domain.Entities;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - HotkeyManagerTests (Class)
            - Dispose() : void
            - AssignToggleHotkey_WithEmptyOrInvalidInput_ReturnsFailureAndLeavesConfigUnchanged(string? input)
            - AssignToggleHotkey_WithValidUnnormalizedCombo_NormalizesPersistsAndRaisesEvent(string input, string expected)
            - LoadToggleHotkey_WithPersistedValue_ReturnsValueAndRaisesEvent()
            - AssignHotkeyAsync_WithEmptyHotkey_ReturnsFailureWithoutSynthesizingOrPersisting(string? hotkey)
            - AssignHotkeyAsync_WithEmptyText_ReturnsFailureWithoutSynthesizingOrPersisting(string? text)
            - AssignHotkeyAsync_WithNewValidHotkey_SynthesizesWithoutPlaybackOrHistoryAndPersists()
            - AssignHotkeyAsync_WhenNewEntryExceedsMaxLimit_ReturnsFailureWithoutPersisting()
            - AssignHotkeyAsync_UpdatingExistingHotkeyCaseInsensitivelyAtLimit_KeepsIdAndUpdatesText()
            - AssignHotkeyAsync_WhenSynthesisFails_ReturnsFailureAndDoesNotPersist()
            - AssignHotkeyAsync_WhenPathProviderFails_ReturnsFailureWithoutSynthesizingOrPersisting()
            - AssignHotkeyAsync_WithInvalidHotkeyString_ReturnsFailure()
            - AssignHotkeyAsync_WhenActiveProfileNameDiffersOnlyInCase_UsesActiveProfileFolder()
            - AssignHotkeyAsync_WhenProfileDirectoryMissing_CreatesDirectoryBeforeSynthesis()
            - AssignHotkeyAsync_WhenActiveProfileMissingFromList_FallsBackToFirstProfileFolder()
            - AssignHotkeyAsync_WhenProfilesListIsEmpty_FallsBackToDefaultFolder()
            - AssignHotkeyAsync_WithUnnormalizedValidHotkey_PersistsCanonicalCombo()
            - PlayHotkeyAsync_WithExistingEntryAndWavFile_PlaysWavFile()
            - PlayHotkeyAsync_WithUnknownEntryId_ReturnsFailureWithoutPlaying()
            - PlayHotkeyAsync_WhenWavFileIsMissing_ReturnsFailureWithoutPlaying()
            - PlayHotkeyAsync_WhenPathProviderFails_ReturnsFailureWithoutPlaying()
            - PlayHotkeyByStringAsync_MatchingCaseInsensitively_PlaysWavFile()
            - PlayHotkeyByStringAsync_WithUnassignedHotkey_ReturnsFailure()
            - DeleteHotkey_WithExistingEntryAndWavFile_RemovesEntryAndDeletesFile()
            - DeleteHotkey_WithUnknownEntryId_ReturnsFailure()
            - DeleteHotkey_WhenPathProviderFails_ReturnsFailureAndKeepsEntry()
*/

/* Unit tests for HotkeyManager toggle hotkeys, phrase synthesis, playback, and deletion */
public sealed class HotkeyManagerTests : IDisposable
{
    /* Fake speech pipeline recording synthesis and WAV playback calls */
    private readonly FakeSpeechPipeline _speechPipeline = new();

    /* In-memory repository for app config, profiles, and hotkeys */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* System under test */
    private readonly HotkeyManager _sut;

    /* Initializes the hotkey manager with isolated test fakes */
    public HotkeyManagerTests()
    {
        _sut = new HotkeyManager(_speechPipeline, _repo, _pathProvider);
    }

    /* Disposes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies empty, whitespace, modifier-less, and key-less toggle hotkeys are rejected without modifying config */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M")]
    [InlineData("Ctrl+")]
    [InlineData("invalid_no_modifier")]
    public void AssignToggleHotkey_WithEmptyOrInvalidInput_ReturnsFailureAndLeavesConfigUnchanged(string? input)
    {
        // Arrange
        string original = _repo.AppConfig.ToggleAppHotkey;
        bool eventRaised = false;
        _sut.OnToggleHotkeyChanged += _ => eventRaised = true;

        // Act
        Result result = _sut.AssignToggleHotkey(input!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Invalid hotkey combination.", result.ErrorMessage);
        Assert.Equal(original, _repo.AppConfig.ToggleAppHotkey);
        Assert.False(eventRaised);
    }

    /* Verifies valid toggle hotkeys are normalized via ShortcutCombo, persisted, and broadcast */
    [Theory]
    [InlineData("ctrl+alt+m", "Ctrl+Alt+M")]
    [InlineData("control+shift+super+f5", "Ctrl+Shift+Win+F5")]
    [InlineData("f12", "F12")]
    public void AssignToggleHotkey_WithValidUnnormalizedCombo_NormalizesPersistsAndRaisesEvent(string input, string expected)
    {
        // Arrange
        string? raisedHotkey = null;
        int saveAppConfigCount = 0;
        _sut.OnToggleHotkeyChanged += hotkey => raisedHotkey = hotkey;
        _repo.AppConfigChanged += () => saveAppConfigCount++;

        // Act
        Result result = _sut.AssignToggleHotkey(input);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, saveAppConfigCount);
        Assert.Equal(expected, _repo.AppConfig.ToggleAppHotkey);
        Assert.Equal(expected, _sut.GetToggleHotkey());
        Assert.Equal(expected, raisedHotkey);
    }

    /* Verifies LoadToggleHotkey returns the persisted value and notifies listeners */
    [Fact]
    public void LoadToggleHotkey_WithPersistedValue_ReturnsValueAndRaisesEvent()
    {
        // Arrange
        _repo.AppConfig.ToggleAppHotkey = "Ctrl+Shift+K";
        string? raisedHotkey = null;
        _sut.OnToggleHotkeyChanged += hotkey => raisedHotkey = hotkey;

        // Act
        string loaded = _sut.LoadToggleHotkey();

        // Assert
        Assert.Equal("Ctrl+Shift+K", loaded);
        Assert.Equal("Ctrl+Shift+K", raisedHotkey);
    }

    /* Verifies null, empty, or whitespace hotkeys are rejected before synthesis or persistence */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AssignHotkeyAsync_WithEmptyHotkey_ReturnsFailureWithoutSynthesizingOrPersisting(string? hotkey)
    {
        // Arrange / Act
        Result result = await _sut.AssignHotkeyAsync(hotkey!, "Hello world");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Hotkey combination cannot be empty.", result.ErrorMessage);
        Assert.Null(_speechPipeline.LastSpeakText);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies null, empty, or whitespace phrase texts are rejected before synthesis or persistence */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AssignHotkeyAsync_WithEmptyText_ReturnsFailureWithoutSynthesizingOrPersisting(string? text)
    {
        // Arrange / Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+H", text!);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Phrase text cannot be empty.", result.ErrorMessage);
        Assert.Null(_speechPipeline.LastSpeakText);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies assigning a new hotkey synthesizes to the active profile WAV path without playback or history */
    [Fact]
    public async Task AssignHotkeyAsync_WithNewValidHotkey_SynthesizesWithoutPlaybackOrHistoryAndPersists()
    {
        // Arrange
        bool hotkeysChangedRaised = false;
        _sut.OnHotkeysChanged += () => hotkeysChangedRaised = true;
        string profilesDir = _pathProvider.GetProfilesDirectory().Value!;

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+H", "Hello there");

        // Assert
        Assert.True(result.IsSuccess);
        HotkeyEntry entry = Assert.Single(_sut.GetHotkeys());
        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.Equal("Ctrl+Alt+H", entry.Hotkey);
        Assert.Equal("Hello there", entry.Text);
        Assert.Equal("Hello there", _speechPipeline.LastSpeakText);

        SpeechOptions? options = _speechPipeline.LastSpeakOptions;
        Assert.NotNull(options);
        Assert.False(options.EnablePlayback);
        Assert.False(options.RecordHistory);

        string expectedWavPath = Path.Combine(profilesDir, "Default", $"{entry.Id}.wav");
        Assert.Equal(expectedWavPath, options.ExportPath);
        Assert.True(File.Exists(expectedWavPath));
        Assert.True(hotkeysChangedRaised);
    }

    /* Verifies creating a new hotkey beyond AppConstants.MaxHotkeyEntries fails without synthesizing or persisting */
    [Fact]
    public async Task AssignHotkeyAsync_WhenNewEntryExceedsMaxLimit_ReturnsFailureWithoutPersisting()
    {
        // Arrange
        var existingEntries = Enumerable.Range(1, AppConstants.MaxHotkeyEntries)
            .Select(i => new HotkeyEntry
            {
                Id = Guid.NewGuid(),
                Hotkey = $"Ctrl+F{i}",
                Text = $"Phrase {i}"
            })
            .ToList();
        _repo.Hotkeys = existingEntries;

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+Z", "Over limit");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains(AppConstants.MaxHotkeyEntries.ToString(), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(AppConstants.MaxHotkeyEntries, _repo.Hotkeys.Count);
        Assert.Null(_speechPipeline.LastSpeakText);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies updating an existing hotkey at the entry limit matches case-insensitively, preserves Id, and updates text */
    [Fact]
    public async Task AssignHotkeyAsync_UpdatingExistingHotkeyCaseInsensitivelyAtLimit_KeepsIdAndUpdatesText()
    {
        // Arrange
        Guid targetId = Guid.NewGuid();
        var entries = new List<HotkeyEntry>
        {
            new() { Id = targetId, Hotkey = "Ctrl+Alt+A", Text = "Original phrase" }
        };
        for (int i = 1; i < AppConstants.MaxHotkeyEntries; i++)
        {
            entries.Add(new HotkeyEntry
            {
                Id = Guid.NewGuid(),
                Hotkey = $"Ctrl+F{i}",
                Text = $"Phrase {i}"
            });
        }
        _repo.Hotkeys = entries;
        string expectedWavPath = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Default", $"{targetId}.wav");

        // Act
        Result result = await _sut.AssignHotkeyAsync("ctrl+alt+a", "Updated phrase");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(AppConstants.MaxHotkeyEntries, _repo.Hotkeys.Count);
        HotkeyEntry updated = Assert.Single(_repo.Hotkeys, e => e.Id == targetId);
        Assert.Equal("Updated phrase", updated.Text);
        Assert.Equal("Ctrl+Alt+A", updated.Hotkey);
        Assert.Equal(expectedWavPath, _speechPipeline.LastSpeakOptions?.ExportPath);
        Assert.True(File.Exists(expectedWavPath));
    }

    /* Verifies AssignHotkeyAsync creates the missing profile audio directory before invoking synthesis */
    [Fact]
    public async Task AssignHotkeyAsync_WhenProfileDirectoryMissing_CreatesDirectoryBeforeSynthesis()
    {
        // Arrange
        string expectedDir = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Default");
        Assert.False(Directory.Exists(expectedDir));

        bool dirExistedBeforeSynthesis = false;
        _speechPipeline.OnSpeakAsync = (_, options, _) =>
        {
            string? exportDir = Path.GetDirectoryName(options.ExportPath);
            dirExistedBeforeSynthesis = !string.IsNullOrEmpty(exportDir) && Directory.Exists(exportDir);
            return Task.FromResult(Result<SpeechResult>.Success(new SpeechResult { TotalPcmBytes = 4 }));
        };

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+D", "Directory check");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.True(dirExistedBeforeSynthesis);
    }

    /* Verifies GetWavPath falls back to the first profile when ActiveProfileName does not match any stored profile */
    [Fact]
    public async Task AssignHotkeyAsync_WhenActiveProfileMissingFromList_FallsBackToFirstProfileFolder()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Ghost",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Fallback", FolderName = "FallbackDir" }
            }
        };
        string expectedDir = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "FallbackDir");

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+F", "Fallback phrase");

        // Assert
        Assert.True(result.IsSuccess);
        HotkeyEntry entry = Assert.Single(_repo.Hotkeys);
        Assert.Equal(Path.Combine(expectedDir, $"{entry.Id}.wav"), _speechPipeline.LastSpeakOptions?.ExportPath);
    }

    /* Verifies GetWavPath falls back to the Default folder without throwing when ProfileData.Profiles is empty */
    [Fact]
    public async Task AssignHotkeyAsync_WhenProfilesListIsEmpty_FallsBackToDefaultFolder()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "Ghost",
            Profiles = new List<HotkeyProfile>()
        };
        string expectedDir = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, ProfileManager.DefaultProfileName);

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+E", "Empty store phrase");

        // Assert
        Assert.True(result.IsSuccess);
        HotkeyEntry entry = Assert.Single(_repo.Hotkeys);
        Assert.Equal(Path.Combine(expectedDir, $"{entry.Id}.wav"), _speechPipeline.LastSpeakOptions?.ExportPath);
    }

    /* Verifies failed synthesis aborts hotkey assignment without persisting an entry */
    [Fact]
    public async Task AssignHotkeyAsync_WhenSynthesisFails_ReturnsFailureAndDoesNotPersist()
    {
        // Arrange
        _speechPipeline.OnSpeakAsync = (_, _, _) =>
            Task.FromResult(Result<SpeechResult>.Failure("Engine crashed"));

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+H", "Hello");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Engine crashed", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_repo.Hotkeys);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies path provider errors abort hotkey assignment before synthesis or persistence */
    [Fact]
    public async Task AssignHotkeyAsync_WhenPathProviderFails_ReturnsFailureWithoutSynthesizingOrPersisting()
    {
        // Arrange
        _pathProvider.FailureMessage = "Profiles path unavailable";

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+H", "Hello");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Profiles path unavailable", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(_speechPipeline.LastSpeakText);
        Assert.Empty(_repo.Hotkeys);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies AssignHotkeyAsync validates hotkey syntax via ShortcutCombo.TryParse and rejects invalid strings */
    [Fact]
    public async Task AssignHotkeyAsync_WithInvalidHotkeyString_ReturnsFailure()
    {
        // Arrange
        const string invalidHotkey = "invalid_no_modifier";

        // Act
        Result result = await _sut.AssignHotkeyAsync(invalidHotkey, "Hello");

        // Assert
        Assert.True(result.IsFailure);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Null(_speechPipeline.LastSpeakText);
        Assert.Empty(_repo.Hotkeys);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies GetWavPath matches ActiveProfileName case-insensitively */
    [Fact]
    public async Task AssignHotkeyAsync_WhenActiveProfileNameDiffersOnlyInCase_UsesActiveProfileFolder()
    {
        // Arrange
        _repo.ProfileData = new ProfileDataStore
        {
            ActiveProfileName = "gaming",
            Profiles = new List<HotkeyProfile>
            {
                new() { Name = "Default", FolderName = "Default" },
                new() { Name = "Gaming", FolderName = "Gaming" }
            }
        };
        string expectedFolder = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Gaming");

        // Act
        Result result = await _sut.AssignHotkeyAsync("Ctrl+Alt+G", "Ready");

        // Assert
        Assert.True(result.IsSuccess);
        HotkeyEntry entry = Assert.Single(_repo.Hotkeys);
        string expectedWavPath = Path.Combine(expectedFolder, $"{entry.Id}.wav");
        Assert.Equal(expectedWavPath, _speechPipeline.LastSpeakOptions?.ExportPath);
        Assert.True(File.Exists(expectedWavPath));
    }

    /* Verifies AssignHotkeyAsync normalizes and persists the canonical ShortcutCombo string */
    [Fact]
    public async Task AssignHotkeyAsync_WithUnnormalizedValidHotkey_PersistsCanonicalCombo()
    {
        // Arrange / Act
        Result result = await _sut.AssignHotkeyAsync("ctrl+alt+h", "Hello");

        // Assert
        Assert.True(result.IsSuccess);
        HotkeyEntry entry = Assert.Single(_repo.Hotkeys);
        Assert.Equal("Ctrl+Alt+H", entry.Hotkey);
    }

    /* Verifies PlayHotkeyAsync plays the existing WAV file and forwards the cancellation token */
    [Fact]
    public async Task PlayHotkeyAsync_WithExistingEntryAndWavFile_PlaysWavFile()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = entryId, Hotkey = "Ctrl+Alt+1", Text = "One" }
        };
        string wavPath = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Default", $"{entryId}.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!);
        await File.WriteAllBytesAsync(wavPath, new byte[] { 1, 2, 3, 4 });

        using var cts = new CancellationTokenSource();
        CancellationToken capturedToken = default;
        _speechPipeline.OnPlayWavFileAsync = (_, ct) =>
        {
            capturedToken = ct;
            return Task.FromResult(Result.Success());
        };

        // Act
        Result result = await _sut.PlayHotkeyAsync(entryId, cts.Token);

        // Assert
        Assert.True(result.IsSuccess);
        string playedPath = Assert.Single(_speechPipeline.PlayedWavPaths);
        Assert.Equal(wavPath, playedPath);
        Assert.Equal(cts.Token, capturedToken);
    }

    /* Verifies PlayHotkeyAsync fails cleanly when the entry ID does not exist */
    [Fact]
    public async Task PlayHotkeyAsync_WithUnknownEntryId_ReturnsFailureWithoutPlaying()
    {
        // Arrange
        Guid unknownId = Guid.NewGuid();

        // Act
        Result result = await _sut.PlayHotkeyAsync(unknownId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains(unknownId.ToString(), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_speechPipeline.PlayedWavPaths);
    }

    /* Verifies PlayHotkeyAsync fails cleanly when the WAV file is missing from disk */
    [Fact]
    public async Task PlayHotkeyAsync_WhenWavFileIsMissing_ReturnsFailureWithoutPlaying()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = entryId, Hotkey = "Ctrl+Alt+1", Text = "One" }
        };

        // Act
        Result result = await _sut.PlayHotkeyAsync(entryId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("does not exist", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_speechPipeline.PlayedWavPaths);
    }

    /* Verifies PlayHotkeyAsync fails cleanly when the path provider fails */
    [Fact]
    public async Task PlayHotkeyAsync_WhenPathProviderFails_ReturnsFailureWithoutPlaying()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = entryId, Hotkey = "Ctrl+Alt+1", Text = "One" }
        };
        _pathProvider.FailureMessage = "Profiles unreadable";

        // Act
        Result result = await _sut.PlayHotkeyAsync(entryId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Profiles unreadable", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_speechPipeline.PlayedWavPaths);
    }

    /* Verifies PlayHotkeyByStringAsync matches assigned hotkeys case-insensitively */
    [Fact]
    public async Task PlayHotkeyByStringAsync_MatchingCaseInsensitively_PlaysWavFile()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = entryId, Hotkey = "Ctrl+Alt+P", Text = "Ping" }
        };
        string wavPath = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Default", $"{entryId}.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!);
        await File.WriteAllBytesAsync(wavPath, new byte[] { 1, 2, 3, 4 });

        // Act
        Result result = await _sut.PlayHotkeyByStringAsync("ctrl+alt+p");

        // Assert
        Assert.True(result.IsSuccess);
        string playedPath = Assert.Single(_speechPipeline.PlayedWavPaths);
        Assert.Equal(wavPath, playedPath);
    }

    /* Verifies PlayHotkeyByStringAsync fails cleanly when no matching hotkey is assigned */
    [Fact]
    public async Task PlayHotkeyByStringAsync_WithUnassignedHotkey_ReturnsFailure()
    {
        // Arrange / Act
        Result result = await _sut.PlayHotkeyByStringAsync("Ctrl+Alt+X");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Ctrl+Alt+X", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_speechPipeline.PlayedWavPaths);
    }

    /* Verifies DeleteHotkey removes the target entry, preserves others, and deletes only the target WAV */
    [Fact]
    public void DeleteHotkey_WithExistingEntryAndWavFile_RemovesEntryAndDeletesFile()
    {
        // Arrange
        Guid targetId = Guid.NewGuid();
        Guid otherId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = targetId, Hotkey = "Ctrl+Alt+1", Text = "First" },
            new() { Id = otherId, Hotkey = "Ctrl+Alt+2", Text = "Second" }
        };

        string profileDir = Path.Combine(_pathProvider.GetProfilesDirectory().Value!, "Default");
        Directory.CreateDirectory(profileDir);
        string targetWavPath = Path.Combine(profileDir, $"{targetId}.wav");
        string otherWavPath = Path.Combine(profileDir, $"{otherId}.wav");
        File.WriteAllBytes(targetWavPath, new byte[] { 1, 2 });
        File.WriteAllBytes(otherWavPath, new byte[] { 3, 4 });

        // Act
        Result result = _sut.DeleteHotkey(targetId);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(targetWavPath));
        Assert.True(File.Exists(otherWavPath));
        HotkeyEntry remaining = Assert.Single(_repo.Hotkeys);
        Assert.Equal(otherId, remaining.Id);
        Assert.Equal(1, _repo.SaveHotkeysCount);
    }

    /* Verifies DeleteHotkey fails cleanly when given an unknown entry ID */
    [Fact]
    public void DeleteHotkey_WithUnknownEntryId_ReturnsFailure()
    {
        // Arrange
        Guid unknownId = Guid.NewGuid();

        // Act
        Result result = _sut.DeleteHotkey(unknownId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains(unknownId.ToString(), result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }

    /* Verifies DeleteHotkey fails and preserves the entry when the path provider fails */
    [Fact]
    public void DeleteHotkey_WhenPathProviderFails_ReturnsFailureAndKeepsEntry()
    {
        // Arrange
        Guid entryId = Guid.NewGuid();
        _repo.Hotkeys = new List<HotkeyEntry>
        {
            new() { Id = entryId, Hotkey = "Ctrl+Alt+1", Text = "First" }
        };
        _pathProvider.FailureMessage = "Disk error";

        // Act
        Result result = _sut.DeleteHotkey(entryId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Disk error", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(_repo.Hotkeys);
        Assert.Equal(0, _repo.SaveHotkeysCount);
    }
}
