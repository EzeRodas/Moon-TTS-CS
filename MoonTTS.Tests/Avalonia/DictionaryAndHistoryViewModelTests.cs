using MoonTTS.Avalonia.ViewModels.Settings;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - DictionarySettingsViewModelTests (Class)
            - _repo
            - _dictManager
            - _statusMessages
            - _sut
            - DictionarySettingsViewModelTests()
            - Constructor_InitializesInputFieldsToEmptyStrings()
            - Load_WithRepositoryEntries_PopulatesEntries()
            - Load_WithNullDictionaryManager_ReturnsCleanly()
            - AddEntryCommand_WithValidTrimmedInputs_AddsRuleClearsInputsAndReloadsEntries()
            - AddEntryCommand_WithBlankOriginalOrSpelling_IgnoresWithoutStatusOrMutation(string original, string spelling)
            - AddEntryCommand_WithDuplicateRule_ReportsErrorViaShowStatusAndPreservesInputs()
            - DeleteEntryCommand_WithExistingId_RemovesRuleAndReloadsEntries()
            - DeleteEntryCommand_WithNullDictionaryManager_ReturnsCleanly()
        - HistorySettingsViewModelTests (Class)
            - _pathProvider
            - _repo
            - _historyManager
            - _pipeline
            - _statusMessages
            - _sut
            - HistorySettingsViewModelTests()
            - Dispose()
            - CreateSeedEntryWithWav(string text, bool createWavFile)
            - Load_WithSeededHistory_PopulatesEntries()
            - PlayItemCommand_WithExistingEntryAndWav_CallsSpeechPipelineWithoutStatus()
            - PlayItemCommand_WithMissingEntry_CallsShowStatusWithoutCallingPipeline()
            - PlayItemCommand_WithMissingWavOnDisk_CallsShowStatusWithoutCallingPipeline()
            - PlayItemCommand_WhenPipelineReturnsCancelledMessage_DoesNotCallShowStatus()
            - PlayItemCommand_WhenPipelineReturnsFailure_CallsShowStatus()
            - DeleteItemCommand_WithExistingEntry_RemovesItemDeletesWavAndReloads()
            - ClearAllCommand_WithEntries_ClearsEntriesRepoAndDiskFiles()
            - NullDependencies_LoadAndCommands_ReturnCleanlyWithoutThrowing(bool hasHistory, bool hasPipeline)
*/

/* Unit tests for DictionarySettingsViewModel loading, validation, conflict status reporting, and deletion */
public sealed class DictionarySettingsViewModelTests
{
    /* In-memory configuration repository backing DictionaryManager */
    private readonly InMemoryConfigurationRepository _repo;

    /* Core dictionary manager under test via the ViewModel */
    private readonly DictionaryManager _dictManager;

    /* Recorded status messages emitted by the ViewModel */
    private readonly List<string> _statusMessages;

    /* ViewModel under test */
    private readonly DictionarySettingsViewModel _sut;

    /* Initializes repository, DictionaryManager, and DictionarySettingsViewModel per test */
    public DictionarySettingsViewModelTests()
    {
        _repo = new InMemoryConfigurationRepository();
        _dictManager = new DictionaryManager(_repo);
        _statusMessages = new List<string>();
        _sut = new DictionarySettingsViewModel(_dictManager, msg => _statusMessages.Add(msg));
    }

    /* Verifies constructor initializes both dictionary input fields to empty strings */
    [Fact]
    public void Constructor_InitializesInputFieldsToEmptyStrings()
    {
        Assert.Equal(string.Empty, _sut.NewDictOriginal);
        Assert.Equal(string.Empty, _sut.NewDictSpelling);
    }

    /* Verifies Load populates Entries from the underlying DictionaryManager */
    [Fact]
    public void Load_WithRepositoryEntries_PopulatesEntries()
    {
        // Arrange
        _dictManager.AddEntry("API", "A P I", caseSensitive: true);
        _dictManager.AddEntry("CLI", "C L I", caseSensitive: false);

        // Act
        _sut.Load();

        // Assert
        Assert.Equal(2, _sut.Entries.Count);
        Assert.Equal("API", _sut.Entries[0].Original);
        Assert.Equal("A P I", _sut.Entries[0].Spelling);
        Assert.True(_sut.Entries[0].CaseSensitive);
        Assert.Equal("CLI", _sut.Entries[1].Original);
        Assert.Equal("C L I", _sut.Entries[1].Spelling);
        Assert.False(_sut.Entries[1].CaseSensitive);
    }

    /* Verifies Load returns cleanly without throwing when DictionaryManager is null */
    [Fact]
    public void Load_WithNullDictionaryManager_ReturnsCleanly()
    {
        // Arrange
        var statusMessages = new List<string>();
        var vm = new DictionarySettingsViewModel(dictManager: null, msg => statusMessages.Add(msg));

        // Act
        vm.Load();

        // Assert
        Assert.Empty(vm.Entries);
        Assert.Empty(statusMessages);
    }

    /* Verifies AddEntryCommand trims inputs, adds the rule, clears input fields, and reloads Entries */
    [Fact]
    public void AddEntryCommand_WithValidTrimmedInputs_AddsRuleClearsInputsAndReloadsEntries()
    {
        // Arrange
        _sut.NewDictOriginal = "  TTS  ";
        _sut.NewDictSpelling = "  Text To Speech  ";
        _sut.NewDictCaseSensitive = true;

        // Act
        _sut.AddEntryCommand.Execute(null);

        // Assert
        Assert.Equal(string.Empty, _sut.NewDictOriginal);
        Assert.Equal(string.Empty, _sut.NewDictSpelling);
        Assert.Empty(_statusMessages);

        DictionaryEntry added = Assert.Single(_sut.Entries);
        Assert.Equal("TTS", added.Original);
        Assert.Equal("Text To Speech", added.Spelling);
        Assert.True(added.CaseSensitive);
        Assert.Single(_repo.DictionaryEntries);
    }

    /* Verifies AddEntryCommand ignores blank original or spelling inputs without mutating state or showing status */
    [Theory]
    [InlineData("", "valid")]
    [InlineData("   ", "valid")]
    [InlineData("\t\r\n", "valid")]
    [InlineData("valid", "")]
    [InlineData("valid", "   ")]
    [InlineData("valid", "\t\r\n")]
    public void AddEntryCommand_WithBlankOriginalOrSpelling_IgnoresWithoutStatusOrMutation(string original, string spelling)
    {
        // Arrange
        _sut.NewDictOriginal = original;
        _sut.NewDictSpelling = spelling;

        // Act
        _sut.AddEntryCommand.Execute(null);

        // Assert
        Assert.Empty(_sut.Entries);
        Assert.Equal(0, _repo.SaveDictionaryCount);
        Assert.Empty(_statusMessages);
    }

    /* Verifies AddEntryCommand reports duplicate entry conflicts via showStatus without clearing inputs */
    [Fact]
    public void AddEntryCommand_WithDuplicateRule_ReportsErrorViaShowStatusAndPreservesInputs()
    {
        // Arrange
        _dictManager.AddEntry("API", "A P I", caseSensitive: false);
        _sut.Load();
        _sut.NewDictOriginal = "  api  ";
        _sut.NewDictSpelling = "Application Interface";
        _sut.NewDictCaseSensitive = false;

        // Act
        _sut.AddEntryCommand.Execute(null);

        // Assert
        string status = Assert.Single(_statusMessages);
        Assert.Contains("api", status, StringComparison.Ordinal);
        Assert.Single(_sut.Entries);
        Assert.Equal("  api  ", _sut.NewDictOriginal);
        Assert.Equal("Application Interface", _sut.NewDictSpelling);
    }

    /* Verifies DeleteEntryCommand removes the matching entry and reloads Entries */
    [Fact]
    public void DeleteEntryCommand_WithExistingId_RemovesRuleAndReloadsEntries()
    {
        // Arrange
        _dictManager.AddEntry("alpha", "alf");
        _dictManager.AddEntry("beta", "bet");
        _sut.Load();
        Guid alphaId = _sut.Entries.Single(e => e.Original == "alpha").Id;

        // Act
        _sut.DeleteEntryCommand.Execute(alphaId);

        // Assert
        DictionaryEntry remaining = Assert.Single(_sut.Entries);
        Assert.Equal("beta", remaining.Original);
        Assert.Single(_repo.DictionaryEntries);
        Assert.Empty(_statusMessages);
    }

    /* Verifies DeleteEntryCommand returns cleanly without throwing when DictionaryManager is null */
    [Fact]
    public void DeleteEntryCommand_WithNullDictionaryManager_ReturnsCleanly()
    {
        // Arrange
        var statusMessages = new List<string>();
        var vm = new DictionarySettingsViewModel(dictManager: null, msg => statusMessages.Add(msg));

        // Act
        vm.DeleteEntryCommand.Execute(Guid.NewGuid());

        // Assert
        Assert.Empty(vm.Entries);
        Assert.Empty(statusMessages);
    }
}

/* Unit tests for HistorySettingsViewModel loading, playback delegation, status reporting, and deletion */
public sealed class HistorySettingsViewModelTests : IDisposable
{
    /* Isolated temporary directory provider for history WAV files */
    private readonly TestPathProvider _pathProvider;

    /* In-memory configuration repository backing HistoryManager */
    private readonly InMemoryConfigurationRepository _repo;

    /* Core history manager under test via the ViewModel */
    private readonly HistoryManager _historyManager;

    /* Speech pipeline fake verifying PlayWavFileAsync calls and error handling */
    private readonly FakeSpeechPipeline _pipeline;

    /* Recorded status messages emitted by the ViewModel */
    private readonly List<string> _statusMessages;

    /* ViewModel under test */
    private readonly HistorySettingsViewModel _sut;

    /* Initializes isolated temp paths, HistoryManager, FakeSpeechPipeline, and HistorySettingsViewModel */
    public HistorySettingsViewModelTests()
    {
        _pathProvider = new TestPathProvider();
        _repo = new InMemoryConfigurationRepository();
        _historyManager = new HistoryManager(_repo, _pathProvider);
        _pipeline = new FakeSpeechPipeline();
        _statusMessages = new List<string>();
        _sut = new HistorySettingsViewModel(_historyManager, _pipeline, msg => _statusMessages.Add(msg));
    }

    /* Cleans up the temporary root directory created by TestPathProvider */
    public void Dispose() => _pathProvider.Dispose();

    /* Creates a HistoryEntry and optionally writes its matching WAV file inside the temporary history directory */
    private (HistoryEntry Entry, string WavPath) CreateSeedEntryWithWav(string text, bool createWavFile = true)
    {
        var dirResult = _pathProvider.GetHistoryDirectory();
        Assert.True(dirResult.IsSuccess);
        Assert.NotNull(dirResult.Value);

        Guid id = Guid.NewGuid();
        string fileName = $"tts_output_{id}.wav";
        string wavPath = Path.Combine(dirResult.Value, fileName);

        if (createWavFile)
        {
            Directory.CreateDirectory(dirResult.Value);
            File.WriteAllBytes(wavPath, new byte[] { 0x52, 0x49, 0x46, 0x46 });
        }

        var entry = new HistoryEntry
        {
            Id = id,
            Text = text,
            ProcessedText = text,
            CreatedAt = DateTime.UtcNow,
            WavFileName = fileName,
            Model = new ModelId("kokoro", "v1"),
            Voice = "af_heart",
            Speed = 1.0f
        };
        return (entry, wavPath);
    }

    /* Verifies Load populates Entries from HistoryManager */
    [Fact]
    public void Load_WithSeededHistory_PopulatesEntries()
    {
        // Arrange
        var (first, _) = CreateSeedEntryWithWav("First phrase");
        var (second, _) = CreateSeedEntryWithWav("Second phrase");
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };

        // Act
        _sut.Load();

        // Assert
        Assert.Equal(2, _sut.Entries.Count);
        Assert.Equal(first.Id, _sut.Entries[0].Id);
        Assert.Equal(second.Id, _sut.Entries[1].Id);
    }

    /* Verifies PlayItemCommand resolves the WAV file path and delegates playback to ISpeechPipeline */
    [Fact]
    public async Task PlayItemCommand_WithExistingEntryAndWav_CallsSpeechPipelineWithoutStatus()
    {
        // Arrange
        var (entry, wavPath) = CreateSeedEntryWithWav("Play me");
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _sut.Load();

        // Act
        await _sut.PlayItemCommand.ExecuteAsync(entry.Id);

        // Assert
        string playedPath = Assert.Single(_pipeline.PlayedWavPaths);
        Assert.Equal(wavPath, playedPath);
        Assert.Empty(_statusMessages);
    }

    /* Verifies PlayItemCommand reports an error via showStatus without calling the pipeline when the entry is missing */
    [Fact]
    public async Task PlayItemCommand_WithMissingEntry_CallsShowStatusWithoutCallingPipeline()
    {
        // Arrange
        Guid missingId = Guid.NewGuid();

        // Act
        await _sut.PlayItemCommand.ExecuteAsync(missingId);

        // Assert
        Assert.Empty(_pipeline.PlayedWavPaths);
        string status = Assert.Single(_statusMessages);
        Assert.Contains("not found", status, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies PlayItemCommand reports an error via showStatus without calling the pipeline when the WAV file is missing */
    [Fact]
    public async Task PlayItemCommand_WithMissingWavOnDisk_CallsShowStatusWithoutCallingPipeline()
    {
        // Arrange
        var (entry, _) = CreateSeedEntryWithWav("Missing audio", createWavFile: false);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _sut.Load();

        // Act
        await _sut.PlayItemCommand.ExecuteAsync(entry.Id);

        // Assert
        Assert.Empty(_pipeline.PlayedWavPaths);
        string status = Assert.Single(_statusMessages);
        Assert.Contains("not found", status, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies PlayItemCommand suppresses showStatus when playback fails with SpeechPipeline.CancelledMessage */
    [Fact]
    public async Task PlayItemCommand_WhenPipelineReturnsCancelledMessage_DoesNotCallShowStatus()
    {
        // Arrange
        var (entry, wavPath) = CreateSeedEntryWithWav("Cancelled audio");
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _sut.Load();
        _pipeline.OnPlayWavFileAsync = (_, _) => Task.FromResult(Result.Failure(SpeechPipeline.CancelledMessage));

        // Act
        await _sut.PlayItemCommand.ExecuteAsync(entry.Id);

        // Assert
        string playedPath = Assert.Single(_pipeline.PlayedWavPaths);
        Assert.Equal(wavPath, playedPath);
        Assert.Empty(_statusMessages);
    }

    /* Verifies PlayItemCommand surfaces non-cancellation playback failures through showStatus */
    [Fact]
    public async Task PlayItemCommand_WhenPipelineReturnsFailure_CallsShowStatus()
    {
        // Arrange
        var (entry, wavPath) = CreateSeedEntryWithWav("Failed audio");
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _sut.Load();
        _pipeline.OnPlayWavFileAsync = (_, _) => Task.FromResult(Result.Failure("Audio device busy"));

        // Act
        await _sut.PlayItemCommand.ExecuteAsync(entry.Id);

        // Assert
        string playedPath = Assert.Single(_pipeline.PlayedWavPaths);
        Assert.Equal(wavPath, playedPath);
        string status = Assert.Single(_statusMessages);
        Assert.Equal("Audio device busy", status);
    }

    /* Verifies DeleteItemCommand removes the entry, deletes its WAV file, and reloads Entries */
    [Fact]
    public void DeleteItemCommand_WithExistingEntry_RemovesItemDeletesWavAndReloads()
    {
        // Arrange
        var (first, firstWav) = CreateSeedEntryWithWav("Delete me");
        var (second, secondWav) = CreateSeedEntryWithWav("Keep me");
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };
        _sut.Load();

        // Act
        _sut.DeleteItemCommand.Execute(first.Id);

        // Assert
        HistoryEntry remaining = Assert.Single(_sut.Entries);
        Assert.Equal(second.Id, remaining.Id);
        Assert.Single(_repo.HistoryEntries);
        Assert.False(File.Exists(firstWav));
        Assert.True(File.Exists(secondWav));
    }

    /* Verifies ClearAllCommand clears Entries, repository metadata, and all history WAV files on disk */
    [Fact]
    public void ClearAllCommand_WithEntries_ClearsEntriesRepoAndDiskFiles()
    {
        // Arrange
        var (first, firstWav) = CreateSeedEntryWithWav("One");
        var (second, secondWav) = CreateSeedEntryWithWav("Two");
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };
        _sut.Load();

        // Act
        _sut.ClearAllCommand.Execute(null);

        // Assert
        Assert.Empty(_sut.Entries);
        Assert.Empty(_repo.HistoryEntries);
        Assert.False(File.Exists(firstWav));
        Assert.False(File.Exists(secondWav));
    }

    /* Verifies Load, PlayItemCommand, DeleteItemCommand, and ClearAllCommand return cleanly when either or both dependencies are null */
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NullDependencies_LoadAndCommands_ReturnCleanlyWithoutThrowing(bool hasHistory, bool hasPipeline)
    {
        // Arrange
        var (entry, _) = CreateSeedEntryWithWav("Guard check");
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        var statusMessages = new List<string>();
        var vm = new HistorySettingsViewModel(
            hasHistory ? _historyManager : null,
            hasPipeline ? _pipeline : null,
            msg => statusMessages.Add(msg));

        // Act & Assert
        vm.Load();
        if (hasHistory)
            Assert.Single(vm.Entries);
        else
            Assert.Empty(vm.Entries);

        await vm.PlayItemCommand.ExecuteAsync(entry.Id);
        Assert.Empty(_pipeline.PlayedWavPaths);
        Assert.Empty(statusMessages);

        vm.DeleteItemCommand.Execute(entry.Id);
        Assert.Empty(vm.Entries);

        vm.ClearAllCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Empty(statusMessages);
    }
}
