using MoonTTS.Domain.ValueObjects;
using MoonTTS.Engine.Protocol;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - EngineVoiceStoreTests (Class)
            - _pathProvider
            - _sut
            - _engine
            - EngineVoiceStoreTests()
            - Dispose()
            - TryGetVoices_WhenVoicesFileMissing_ReturnsNull()
            - TryGetVoices_WhenModelMissingOrVoiceListEmpty_ReturnsNull()
            - TryGetVoices_WhenEntriesContainBlankIds_FiltersOutBlankEntries()
            - SaveVoices_WritesAtomicallyRoundTripsAndPreservesSiblingModels()
            - TryGetVoices_AndSaveVoices_WithCorruptVoicesJson_IgnoresCorruptFileAndOverwritesCleanly()
            - TryGetVoices_WhenVoicesJsonHasNullModelsProperty_ReturnsNullWithoutThrowing()
            - SaveVoices_WhenExistingVoicesJsonHasNullModelsProperty_OverwritesCleanlyWithoutThrowing()
            - TryGetVoices_WhenModelMapsToNullList_ReturnsNullWithoutThrowing()
            - TryGetVoices_WhenAllEntriesHaveBlankIds_ReturnsNullInsteadOfEmptyList()
            - SaveVoices_WhenVoicesFilePathIsDirectory_ReturnsFailureWithPath()
*/

/* Unit tests for EngineVoiceStore reading, atomic writing, filtering, and corruption handling */
public sealed class EngineVoiceStoreTests : IDisposable
{
    /* Isolated temporary directory provider for each test instance */
    private readonly TestPathProvider _pathProvider;

    /* Voice store instance under test */
    private readonly EngineVoiceStore _sut;

    /* Engine descriptor pointing to an isolated temporary engine folder */
    private readonly EngineDescriptor _engine;

    /* Initializes an isolated engine directory and EngineVoiceStore instance */
    public EngineVoiceStoreTests()
    {
        _pathProvider = new TestPathProvider();
        var enginesDirResult = _pathProvider.GetEnginesDirectory();
        Assert.True(enginesDirResult.IsSuccess);
        Assert.NotNull(enginesDirResult.Value);

        string engineDir = Path.Combine(enginesDirResult.Value, "test-engine");
        Directory.CreateDirectory(engineDir);

        _engine = new EngineDescriptor(
            "test-engine",
            "Test Engine",
            engineDir,
            Path.Combine(engineDir, "worker"),
            Array.Empty<ModelMetadata>());

        _sut = new EngineVoiceStore();
    }

    /* Deletes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies TryGetVoices returns null when voices.json does not exist */
    [Fact]
    public void TryGetVoices_WhenVoicesFileMissing_ReturnsNull()
    {
        // Arrange / Act
        var voices = _sut.TryGetVoices(_engine, "model-a");

        // Assert
        Assert.Null(voices);
    }

    /* Verifies TryGetVoices returns null when the requested model is absent or has an empty voice list */
    [Fact]
    public void TryGetVoices_WhenModelMissingOrVoiceListEmpty_ReturnsNull()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, """
        {
          "models": {
            "empty-model": [],
            "other-model": [ { "id": "v1", "name": "Voice 1" } ]
          }
        }
        """);

        // Act
        var missingModelVoices = _sut.TryGetVoices(_engine, "unknown-model");
        var emptyModelVoices = _sut.TryGetVoices(_engine, "empty-model");

        // Assert
        Assert.Null(missingModelVoices);
        Assert.Null(emptyModelVoices);
    }

    /* Verifies TryGetVoices filters out entries whose Id is empty or whitespace */
    [Fact]
    public void TryGetVoices_WhenEntriesContainBlankIds_FiltersOutBlankEntries()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, """
        {
          "models": {
            "model-a": [
              { "id": "", "name": "Empty" },
              { "id": "   ", "name": "Whitespace", "language": "en-US" },
              { "id": "af_heart", "name": "Heart", "language": "en-US" },
              { "id": "bm_lewis" }
            ]
          }
        }
        """);

        // Act
        var voices = _sut.TryGetVoices(_engine, "model-a");

        // Assert
        Assert.NotNull(voices);
        Assert.Equal(2, voices.Count);
        Assert.Equal(new VoiceInfo("af_heart", "Heart", "en-US"), voices[0]);
        Assert.Equal(new VoiceInfo("bm_lewis", null, null), voices[1]);
    }

    /* Verifies SaveVoices writes atomically without leftover .tmp files, round-trips, and preserves sibling models */
    [Fact]
    public void SaveVoices_WritesAtomicallyRoundTripsAndPreservesSiblingModels()
    {
        // Arrange
        var modelAVoices = new List<VoiceInfo>
        {
            new("v1", "Alice", "en-US"),
            new("v2", null, null)
        };
        var modelBVoices = new List<VoiceInfo>
        {
            new("v3", "Bob", "en-GB")
        };

        // Act
        var saveAResult = _sut.SaveVoices(_engine, "model-a", modelAVoices);
        var saveBResult = _sut.SaveVoices(_engine, "model-b", modelBVoices);
        var loadedA = _sut.TryGetVoices(_engine, "model-a");
        var loadedB = _sut.TryGetVoices(_engine, "model-b");

        // Assert
        Assert.True(saveAResult.IsSuccess);
        Assert.True(saveBResult.IsSuccess);
        Assert.True(File.Exists(Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName)));
        Assert.Empty(Directory.GetFiles(_engine.RootDirectory, "*.tmp"));

        Assert.NotNull(loadedA);
        Assert.Equal(modelAVoices, loadedA);

        Assert.NotNull(loadedB);
        Assert.Equal(modelBVoices, loadedB);
    }

    /* Verifies corrupt voices.json is ignored by TryGetVoices and cleanly overwritten by SaveVoices */
    [Fact]
    public void TryGetVoices_AndSaveVoices_WithCorruptVoicesJson_IgnoresCorruptFileAndOverwritesCleanly()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, "{ invalid json !!!");
        var replacement = new List<VoiceInfo>
        {
            new("af_sky", "Sky", "en-US")
        };

        // Act
        var beforeSave = _sut.TryGetVoices(_engine, "model-a");
        var saveResult = _sut.SaveVoices(_engine, "model-a", replacement);
        var afterSave = _sut.TryGetVoices(_engine, "model-a");

        // Assert
        Assert.Null(beforeSave);
        Assert.True(saveResult.IsSuccess);
        Assert.NotNull(afterSave);
        Assert.Equal(replacement, afterSave);
        Assert.Empty(Directory.GetFiles(_engine.RootDirectory, "*.tmp"));
    }

    /* Verifies TryGetVoices returns null without throwing when voices.json has a null models property */
    [Fact]
    public void TryGetVoices_WhenVoicesJsonHasNullModelsProperty_ReturnsNullWithoutThrowing()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, "{\"models\": null}");

        // Act
        var voices = _sut.TryGetVoices(_engine, "model-a");

        // Assert
        Assert.Null(voices);
    }

    /* Verifies SaveVoices initializes a null models map and overwrites cleanly without throwing */
    [Fact]
    public void SaveVoices_WhenExistingVoicesJsonHasNullModelsProperty_OverwritesCleanlyWithoutThrowing()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, "{\"models\": null}");
        var voices = new List<VoiceInfo>
        {
            new("v1", "Voice 1", "en-US")
        };

        // Act
        var result = _sut.SaveVoices(_engine, "model-a", voices);

        // Assert
        Assert.True(result.IsSuccess);
        var loaded = _sut.TryGetVoices(_engine, "model-a");
        Assert.NotNull(loaded);
        Assert.Equal(voices, loaded);
    }

    /* Verifies TryGetVoices returns null without throwing when a model entry maps to null */
    [Fact]
    public void TryGetVoices_WhenModelMapsToNullList_ReturnsNullWithoutThrowing()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, "{\"models\": {\"m1\": null}}");

        // Act
        var voices = _sut.TryGetVoices(_engine, "m1");

        // Assert
        Assert.Null(voices);
    }

    /* Verifies TryGetVoices returns null instead of an empty list when every entry has a blank Id */
    [Fact]
    public void TryGetVoices_WhenAllEntriesHaveBlankIds_ReturnsNullInsteadOfEmptyList()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        File.WriteAllText(voicesPath, "{\"models\": {\"m1\": [{\"id\": \"  \"}]}}");

        // Act
        var voices = _sut.TryGetVoices(_engine, "m1");

        // Assert
        Assert.Null(voices);
    }

    /* Verifies SaveVoices returns a failure containing the path and IO exception when voices.json is an existing directory */
    [Fact]
    public void SaveVoices_WhenVoicesFilePathIsDirectory_ReturnsFailureWithPath()
    {
        // Arrange
        string voicesPath = Path.Combine(_engine.RootDirectory, VoiceCatalogFile.FileName);
        Directory.CreateDirectory(voicesPath);
        var voices = new List<VoiceInfo>
        {
            new("v1", "Voice 1", "en-US")
        };

        // Act
        var result = _sut.SaveVoices(_engine, "model-a", voices);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Failed to write", result.ErrorMessage);
        Assert.Contains(voicesPath, result.ErrorMessage);
        Assert.True(
            result.Exception is IOException or UnauthorizedAccessException,
            $"Unexpected exception type: {result.Exception?.GetType().FullName}");
        Assert.Empty(Directory.GetFiles(_engine.RootDirectory, "*.tmp"));
    }
}
