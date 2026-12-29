using MoonTTS.Core.Services;
using MoonTTS.Domain.Constants;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - HistoryManagerTests (Class)
            - _pathProvider
            - _repo
            - _sut
            - HistoryManagerTests()
            - Dispose()
            - GetHistoryDir()
            - CreateWavFileOnDisk(string fileName, byte[]? bytes)
            - CreateSeedEntry(Guid? id, string text, string processedText, ModelId? model, string voice, float speed, string? wavFileName)
            - GetHistory_WithSeededEntries_ReturnsIndependentCopy()
            - AddEntry_WithValidInput_WritesWavPrependsAtIndexZeroAndFiresOnHistoryChanged()
            - AddEntry_WithEmptyProcessedText_FallsBackToRawText()
            - AddEntry_WithNonPositiveOrNaNSpeed_NormalizesToOne(float speed)
            - AddEntry_WithValidPositiveSpeed_StoresSpeed(float speed)
            - AddEntry_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
            - AddEntry_WhenExceedingMaxHistoryEntries_EvictsOldestAndDeletesItsWavFile()
            - FindMatchingEntry_WithExactMatch_ReturnsMatchingEntry()
            - FindMatchingEntry_WhenEntryProcessedTextIsEmpty_MatchesRawText()
            - FindMatchingEntry_WhenSpeedWithinTolerance_ReturnsMatchingEntry()
            - FindMatchingEntry_WhenModelIsUnselected_ReturnsNull()
            - FindMatchingEntry_WhenVoiceIsNullOrEmpty_ReturnsNull(string? voice)
            - FindMatchingEntry_WhenSpeedDiffersByAtLeastTolerance_ReturnsNull(float querySpeed)
            - FindMatchingEntry_WhenWavFileMissingOnDisk_ReturnsNull()
            - FindMatchingEntry_WhenPathProviderFails_ReturnsNull()
            - GetEntryWavPath_WhenEntryAndFileExist_ReturnsSuccessWithFullPath()
            - GetEntryWavPath_WhenEntryMissing_ReturnsFailure()
            - GetEntryWavPath_WhenWavFileMissingOnDisk_ReturnsFailure()
            - GetEntryWavPath_WhenPathProviderFails_ReturnsFailure()
            - GetEntryWavPath_WithTraversalWavFileName_ResolvesInsideHistoryDirectory()
            - DeleteEntry_WhenEntryExists_RemovesMetadataDeletesWavAndFiresEvent()
            - DeleteEntry_WhenEntryUnknown_ReturnsFailureAndLeavesRepoUntouched()
            - DeleteEntry_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
            - ClearHistory_WhenEntriesExist_RemovesAllMetadataDeletesWavsAndFiresEvent()
            - ClearHistory_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
*/

/* Unit tests for HistoryManager persistence, FIFO eviction, lookup matching, and path safety */
public sealed class HistoryManagerTests : IDisposable
{
    /* Isolated temporary directory provider for the test instance */
    private readonly TestPathProvider _pathProvider;

    /* In-memory repository double for verifying metadata persistence and events */
    private readonly InMemoryConfigurationRepository _repo;

    /* History manager instance under test */
    private readonly HistoryManager _sut;

    /* Initializes an isolated test path provider, repository fake, and HistoryManager */
    public HistoryManagerTests()
    {
        _pathProvider = new TestPathProvider();
        _repo = new InMemoryConfigurationRepository();
        _sut = new HistoryManager(_repo, _pathProvider);
    }

    /* Cleans up the temporary root directory created by TestPathProvider */
    public void Dispose() => _pathProvider.Dispose();

    /* Resolves the active temporary history directory path */
    private string GetHistoryDir()
    {
        var result = _pathProvider.GetHistoryDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    /* Writes a WAV payload inside the temporary history directory */
    private string CreateWavFileOnDisk(string fileName, byte[]? bytes = null)
    {
        string historyDir = GetHistoryDir();
        Directory.CreateDirectory(historyDir);
        string fullPath = Path.Combine(historyDir, fileName);
        File.WriteAllBytes(fullPath, bytes ?? new byte[] { 0x52, 0x49, 0x46, 0x46 });
        return fullPath;
    }

    /* Creates a HistoryEntry with sensible test defaults */
    private static HistoryEntry CreateSeedEntry(
        Guid? id = null,
        string text = "Hello world",
        string processedText = "Hello world",
        ModelId? model = null,
        string voice = "af_heart",
        float speed = 1.0f,
        string? wavFileName = null)
    {
        Guid entryId = id ?? Guid.NewGuid();
        return new HistoryEntry
        {
            Id = entryId,
            Text = text,
            CreatedAt = DateTime.UtcNow,
            WavFileName = wavFileName ?? $"tts_output_{entryId}.wav",
            Model = model ?? new ModelId("kokoro", "v1"),
            Voice = voice,
            ProcessedText = processedText,
            Speed = speed
        };
    }

    /* Verifies GetHistory returns a defensive copy of repository history entries */
    [Fact]
    public void GetHistory_WithSeededEntries_ReturnsIndependentCopy()
    {
        // Arrange
        var first = CreateSeedEntry(text: "First");
        var second = CreateSeedEntry(text: "Second");
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };

        // Act
        var snapshot = _sut.GetHistory();
        _repo.HistoryEntries = new List<HistoryEntry>();

        // Assert
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(first.Id, snapshot[0].Id);
        Assert.Equal(second.Id, snapshot[1].Id);
    }

    /* Verifies AddEntry writes the WAV bytes, prepends at index 0, stores metadata, and raises OnHistoryChanged */
    [Fact]
    public async Task AddEntry_WithValidInput_WritesWavPrependsAtIndexZeroAndFiresOnHistoryChanged()
    {
        // Arrange
        var existing = CreateSeedEntry(text: "Older entry");
        _repo.HistoryEntries = new List<HistoryEntry> { existing };
        var model = new ModelId("kokoro", "fp16");
        byte[] wavBytes = { 0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00 };
        int eventCount = 0;
        _sut.OnHistoryChanged += () => eventCount++;

        // Act
        var result = await _sut.AddEntry("Raw input", wavBytes, model, "bf_emma", "Processed input", 1.25f);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, eventCount);
        Assert.Equal(1, _repo.SaveHistoryCount);
        Assert.Equal(2, _repo.HistoryEntries.Count);

        var added = _repo.HistoryEntries[0];
        Assert.Equal("Raw input", added.Text);
        Assert.Equal("Processed input", added.ProcessedText);
        Assert.Equal(model, added.Model);
        Assert.Equal("bf_emma", added.Voice);
        Assert.Equal(1.25f, added.Speed);
        Assert.Equal($"tts_output_{added.Id}.wav", added.WavFileName);
        Assert.Equal(existing.Id, _repo.HistoryEntries[1].Id);

        string expectedPath = Path.Combine(GetHistoryDir(), added.WavFileName);
        Assert.True(File.Exists(expectedPath));
        Assert.Equal(wavBytes, File.ReadAllBytes(expectedPath));
    }

    /* Verifies AddEntry falls back to raw text when processedText is empty */
    [Fact]
    public async Task AddEntry_WithEmptyProcessedText_FallsBackToRawText()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        byte[] wavBytes = { 1, 2, 3, 4 };

        // Act
        var result = await _sut.AddEntry("Original text", wavBytes, model, "af_sky", string.Empty, 1.0f);

        // Assert
        Assert.True(result.IsSuccess);
        var added = Assert.Single(_repo.HistoryEntries);
        Assert.Equal("Original text", added.ProcessedText);
    }

    /* Verifies AddEntry normalizes zero, negative, and NaN/NegativeInfinity speeds to 1.0 */
    [Theory]
    [InlineData(0f)]
    [InlineData(-0.01f)]
    [InlineData(-2.5f)]
    [InlineData(float.NaN)]
    [InlineData(float.NegativeInfinity)]
    public async Task AddEntry_WithNonPositiveOrNaNSpeed_NormalizesToOne(float speed)
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        byte[] wavBytes = { 1, 2, 3, 4 };

        // Act
        var result = await _sut.AddEntry("Speed test", wavBytes, model, "af_heart", "Speed test", speed);

        // Assert
        Assert.True(result.IsSuccess);
        var added = Assert.Single(_repo.HistoryEntries);
        Assert.Equal(1.0f, added.Speed);
    }

    /* Verifies AddEntry preserves valid positive speed values */
    [Theory]
    [InlineData(0.5f)]
    [InlineData(1.0f)]
    [InlineData(2.0f)]
    public async Task AddEntry_WithValidPositiveSpeed_StoresSpeed(float speed)
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        byte[] wavBytes = { 1, 2, 3, 4 };

        // Act
        var result = await _sut.AddEntry("Speed test", wavBytes, model, "af_heart", "Speed test", speed);

        // Assert
        Assert.True(result.IsSuccess);
        var added = Assert.Single(_repo.HistoryEntries);
        Assert.Equal(speed, added.Speed);
    }

    /* Verifies AddEntry returns failure and leaves repository untouched when path provider fails */
    [Fact]
    public async Task AddEntry_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        var existing = CreateSeedEntry(text: "Keep me");
        _repo.HistoryEntries = new List<HistoryEntry> { existing };
        _pathProvider.FailureMessage = "History directory unavailable";
        int eventCount = 0;
        _sut.OnHistoryChanged += () => eventCount++;

        // Act
        var result = await _sut.AddEntry("New text", new byte[] { 1, 2 }, new ModelId("kokoro", "v1"), "af_heart");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("History directory unavailable", result.ErrorMessage);
        Assert.Equal(0, _repo.SaveHistoryCount);
        Assert.Equal(0, eventCount);
        var remaining = Assert.Single(_repo.HistoryEntries);
        Assert.Equal(existing.Id, remaining.Id);
    }

    /* Verifies the 21st entry evicts the oldest entry and deletes its WAV file */
    [Fact]
    public async Task AddEntry_WhenExceedingMaxHistoryEntries_EvictsOldestAndDeletesItsWavFile()
    {
        // Arrange
        var seeded = new List<HistoryEntry>();
        var wavPaths = new List<string>();
        for (int i = 0; i < AppConstants.MaxHistoryEntries; i++)
        {
            var entry = CreateSeedEntry(text: $"Entry {i}");
            seeded.Add(entry);
            wavPaths.Add(CreateWavFileOnDisk(entry.WavFileName, new[] { (byte)i }));
        }

        _repo.HistoryEntries = seeded;
        HistoryEntry oldestEntry = seeded[^1];
        string oldestWavPath = wavPaths[^1];
        HistoryEntry secondOldestEntry = seeded[^2];
        string secondOldestWavPath = wavPaths[^2];

        // Act
        var result = await _sut.AddEntry("Newest entry", new byte[] { 99, 100 }, new ModelId("kokoro", "v1"), "af_heart");

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(AppConstants.MaxHistoryEntries, _repo.HistoryEntries.Count);
        Assert.Equal("Newest entry", _repo.HistoryEntries[0].Text);
        Assert.DoesNotContain(_repo.HistoryEntries, e => e.Id == oldestEntry.Id);
        Assert.Contains(_repo.HistoryEntries, e => e.Id == secondOldestEntry.Id);
        Assert.False(File.Exists(oldestWavPath));
        Assert.True(File.Exists(secondOldestWavPath));
    }

    /* Verifies FindMatchingEntry returns the matching entry when all fields and WAV file match */
    [Fact]
    public void FindMatchingEntry_WithExactMatch_ReturnsMatchingEntry()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Raw", processedText: "Processed", model: model, voice: "af_heart", speed: 1.2f);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Raw", "Processed", model, "af_heart", 1.2f);

        // Assert
        Assert.NotNull(match);
        Assert.Equal(entry.Id, match.Id);
    }

    /* Verifies FindMatchingEntry falls back to entry Text when stored ProcessedText is empty */
    [Fact]
    public void FindMatchingEntry_WhenEntryProcessedTextIsEmpty_MatchesRawText()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Plain text", processedText: string.Empty, model: model, voice: "af_heart", speed: 1.0f);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Plain text", "Plain text", model, "af_heart", 1.0f);

        // Assert
        Assert.NotNull(match);
        Assert.Equal(entry.Id, match.Id);
    }

    /* Verifies FindMatchingEntry matches when speed differs by less than 0.01 */
    [Fact]
    public void FindMatchingEntry_WhenSpeedWithinTolerance_ReturnsMatchingEntry()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: model, voice: "af_heart", speed: 1.0f);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", model, "af_heart", 1.005f);

        // Assert
        Assert.NotNull(match);
        Assert.Equal(entry.Id, match.Id);
    }

    /* Verifies FindMatchingEntry returns null when the requested model is unselected */
    [Fact]
    public void FindMatchingEntry_WhenModelIsUnselected_ReturnsNull()
    {
        // Arrange
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: ModelId.Unselected, voice: "af_heart");
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", ModelId.Unselected, "af_heart", 1.0f);

        // Assert
        Assert.Null(match);
    }

    /* Verifies FindMatchingEntry returns null when voice is null or empty */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void FindMatchingEntry_WhenVoiceIsNullOrEmpty_ReturnsNull(string? voice)
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: model, voice: voice ?? string.Empty);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", model, voice!, 1.0f);

        // Assert
        Assert.Null(match);
    }

    /* Verifies FindMatchingEntry returns null when speed differs by 0.01 or more */
    [Theory]
    [InlineData(1.02f)]
    [InlineData(0.98f)]
    [InlineData(1.50f)]
    public void FindMatchingEntry_WhenSpeedDiffersByAtLeastTolerance_ReturnsNull(float querySpeed)
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: model, voice: "af_heart", speed: 1.0f);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", model, "af_heart", querySpeed);

        // Assert
        Assert.Null(match);
    }

    /* Verifies FindMatchingEntry returns null when the WAV file does not exist on disk */
    [Fact]
    public void FindMatchingEntry_WhenWavFileMissingOnDisk_ReturnsNull()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: model, voice: "af_heart", speed: 1.0f);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", model, "af_heart", 1.0f);

        // Assert
        Assert.Null(match);
    }

    /* Verifies FindMatchingEntry returns null when path provider fails */
    [Fact]
    public void FindMatchingEntry_WhenPathProviderFails_ReturnsNull()
    {
        // Arrange
        var model = new ModelId("kokoro", "v1");
        var entry = CreateSeedEntry(text: "Hello", processedText: "Hello", model: model, voice: "af_heart", speed: 1.0f);
        CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _pathProvider.FailureMessage = "Path resolution failed";

        // Act
        var match = _sut.FindMatchingEntry("Hello", "Hello", model, "af_heart", 1.0f);

        // Assert
        Assert.Null(match);
    }

    /* Verifies GetEntryWavPath returns the full path when both entry and WAV file exist */
    [Fact]
    public void GetEntryWavPath_WhenEntryAndFileExist_ReturnsSuccessWithFullPath()
    {
        // Arrange
        var entry = CreateSeedEntry();
        string expectedPath = CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var result = _sut.GetEntryWavPath(entry.Id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(expectedPath, result.Value);
    }

    /* Verifies GetEntryWavPath fails when the requested entry id is not in the repository */
    [Fact]
    public void GetEntryWavPath_WhenEntryMissing_ReturnsFailure()
    {
        // Arrange
        Guid missingId = Guid.NewGuid();

        // Act
        var result = _sut.GetEntryWavPath(missingId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies GetEntryWavPath fails when the entry exists but its WAV file is missing from disk */
    [Fact]
    public void GetEntryWavPath_WhenWavFileMissingOnDisk_ReturnsFailure()
    {
        // Arrange
        var entry = CreateSeedEntry();
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var result = _sut.GetEntryWavPath(entry.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies GetEntryWavPath propagates path provider failures */
    [Fact]
    public void GetEntryWavPath_WhenPathProviderFails_ReturnsFailure()
    {
        // Arrange
        var entry = CreateSeedEntry();
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _pathProvider.FailureMessage = "Storage offline";

        // Act
        var result = _sut.GetEntryWavPath(entry.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Storage offline", result.ErrorMessage);
    }

    /* Verifies GetEntryWavPath strips traversal segments and resolves strictly inside the history directory */
    [Fact]
    public void GetEntryWavPath_WithTraversalWavFileName_ResolvesInsideHistoryDirectory()
    {
        // Arrange
        string historyDir = GetHistoryDir();
        string insidePath = CreateWavFileOnDisk("secret.wav");
        string outsidePath = Path.Combine(_pathProvider.RootDirectory, "secret.wav");
        File.WriteAllBytes(outsidePath, new byte[] { 0xFF });

        var entry = CreateSeedEntry(wavFileName: "../../secret.wav");
        _repo.HistoryEntries = new List<HistoryEntry> { entry };

        // Act
        var result = _sut.GetEntryWavPath(entry.Id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(insidePath, result.Value);
        Assert.StartsWith(Path.GetFullPath(historyDir) + Path.DirectorySeparatorChar, Path.GetFullPath(result.Value!), StringComparison.Ordinal);
    }

    /* Verifies DeleteEntry removes metadata, deletes the WAV file on disk, and fires OnHistoryChanged */
    [Fact]
    public void DeleteEntry_WhenEntryExists_RemovesMetadataDeletesWavAndFiresEvent()
    {
        // Arrange
        var first = CreateSeedEntry(text: "Delete me");
        var second = CreateSeedEntry(text: "Keep me");
        string firstWav = CreateWavFileOnDisk(first.WavFileName);
        string secondWav = CreateWavFileOnDisk(second.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };
        int eventCount = 0;
        _sut.OnHistoryChanged += () => eventCount++;

        // Act
        var result = _sut.DeleteEntry(first.Id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, eventCount);
        Assert.Equal(1, _repo.SaveHistoryCount);
        var remaining = Assert.Single(_repo.HistoryEntries);
        Assert.Equal(second.Id, remaining.Id);
        Assert.False(File.Exists(firstWav));
        Assert.True(File.Exists(secondWav));
    }

    /* Verifies DeleteEntry returns failure and leaves repository untouched when the id is unknown */
    [Fact]
    public void DeleteEntry_WhenEntryUnknown_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        var existing = CreateSeedEntry();
        _repo.HistoryEntries = new List<HistoryEntry> { existing };
        Guid unknownId = Guid.NewGuid();

        // Act
        var result = _sut.DeleteEntry(unknownId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains(unknownId.ToString(), result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _repo.SaveHistoryCount);
        Assert.Single(_repo.HistoryEntries);
    }

    /* Verifies DeleteEntry returns failure and leaves repository and WAV intact when path provider fails */
    [Fact]
    public void DeleteEntry_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        var entry = CreateSeedEntry();
        string wavPath = CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _pathProvider.FailureMessage = "Path failed";

        // Act
        var result = _sut.DeleteEntry(entry.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Path failed", result.ErrorMessage);
        Assert.Equal(0, _repo.SaveHistoryCount);
        Assert.Single(_repo.HistoryEntries);
        Assert.True(File.Exists(wavPath));
    }

    /* Verifies ClearHistory removes all entries, deletes all WAV files, and fires OnHistoryChanged */
    [Fact]
    public void ClearHistory_WhenEntriesExist_RemovesAllMetadataDeletesWavsAndFiresEvent()
    {
        // Arrange
        var first = CreateSeedEntry(text: "One");
        var second = CreateSeedEntry(text: "Two");
        string firstWav = CreateWavFileOnDisk(first.WavFileName);
        string secondWav = CreateWavFileOnDisk(second.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { first, second };
        int eventCount = 0;
        _sut.OnHistoryChanged += () => eventCount++;

        // Act
        var result = _sut.ClearHistory();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, eventCount);
        Assert.Equal(1, _repo.SaveHistoryCount);
        Assert.Empty(_repo.HistoryEntries);
        Assert.False(File.Exists(firstWav));
        Assert.False(File.Exists(secondWav));
    }

    /* Verifies ClearHistory returns failure and leaves repository and WAVs intact when path provider fails */
    [Fact]
    public void ClearHistory_WhenPathProviderFails_ReturnsFailureAndLeavesRepoUntouched()
    {
        // Arrange
        var entry = CreateSeedEntry();
        string wavPath = CreateWavFileOnDisk(entry.WavFileName);
        _repo.HistoryEntries = new List<HistoryEntry> { entry };
        _pathProvider.FailureMessage = "Path failed";
        int eventCount = 0;
        _sut.OnHistoryChanged += () => eventCount++;

        // Act
        var result = _sut.ClearHistory();

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Path failed", result.ErrorMessage);
        Assert.Equal(0, eventCount);
        Assert.Equal(0, _repo.SaveHistoryCount);
        Assert.Single(_repo.HistoryEntries);
        Assert.True(File.Exists(wavPath));
    }
}
