using MoonTTS.Core.Services;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - DownloadManagerTests (Class)
            - Dispose() : void
            - GetAvailableModels_ReturnsModelsFromRegistry()
            - GetEngines_ReturnsEnginesFromRegistry()
            - RefreshEngines_DelegatesToRegistryRefresh()
            - IsModelDownloaded_WithUnknownOrUnselectedModel_ReturnsFalse()
            - IsModelDownloaded_WhenAnyRequiredFileIsMissing_ReturnsFalse()
            - IsModelDownloaded_WhenAllRequiredFilesExist_ReturnsTrue()
            - IsModelDownloaded_WithPathTraversalFileName_ReturnsFalse()
            - IsModelDownloaded_WithBlankBackslashOrRootedFileName_ReturnsFalse(string unsafeFileName)
            - IsModelDownloaded_WithLiteralUnsafeNameInsideEngineDir_ReturnsFalse(string unsafeFileName)
            - IsModelDownloaded_WithRootedPathInsideEngineDir_ReturnsFalse()
            - IsModelDownloaded_WithEmptyDownloadFiles_ReturnsFalse()
            - DownloadModelAsync_WithUnknownModel_ReturnsFailureWithoutCallingDownloader()
            - DownloadModelAsync_WithKnownModel_CreatesEngineFolderAndForwardsArguments()
            - DownloadModelAsync_WhenDownloaderFails_PropagatesFailure()
            - DeleteModel_WithUnknownModel_ReturnsFailure()
            - DeleteModel_WhenEngineFolderIsMissing_ReturnsFailure()
            - DeleteModel_WhenEngineFolderExistsWithoutModelFiles_ReturnsFailure()
            - DeleteModel_WithUnsharedFiles_DeletesAllModelFiles()
            - DeleteModel_WhenSharedFileUsedByAnotherDownloadedModel_PreservesSharedFileAndDeletesModelOnlyFiles()
            - DeleteModel_AfterOtherModelSharingFileIsNoLongerDownloaded_DeletesSharedFile()
            - DeleteModel_WithPathTraversalFileName_DoesNotDeleteOutsideModelsDirectory()
            - DeleteModel_WithBlankBackslashOrRootedFileName_ReturnsFailureWithoutDeletingOutsideFiles(string unsafeFileName)
            - DeleteModel_WithRootedTempFile_ReturnsFailureWithoutDeletingFile()
            - DeleteModel_WhenDeletionThrows_ReturnsFailureWithErrorMessage()
            - CreateModel(string engineId, string modelName, params string[] fileNames) : ModelMetadata
            - CreateModelFile(ModelId modelId, string fileName, string content) : string
            - ThrowingAvailableModelsRegistry (Private Class)
*/

/* Unit tests for DownloadManager registry delegation, download coordination, and shared-file deletion */
public sealed class DownloadManagerTests : IDisposable
{
    /* Fake model registry holding engines and model metadata */
    private readonly FakeModelRegistry _registry = new();

    /* Fake model downloader recording download requests */
    private readonly FakeModelDownloader _downloader = new();

    /* In-memory repository backing SettingsManager */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* Root models folder configured under TestPathProvider.RootDirectory */
    private readonly string _modelsRoot;

    /* Real settings manager configured against isolated test fakes */
    private readonly SettingsManager _settingsManager;

    /* System under test */
    private readonly DownloadManager _sut;

    /* Initializes the download manager with isolated test fakes and a real SettingsManager */
    public DownloadManagerTests()
    {
        _modelsRoot = Path.Combine(_pathProvider.RootDirectory, "custom-models");
        _repo.AppConfig.CustomModelsDirectory = _modelsRoot;
        _settingsManager = new SettingsManager(_repo, _pathProvider);
        _sut = new DownloadManager(_registry, _downloader, _settingsManager);
    }

    /* Disposes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies GetAvailableModels delegates directly to the model registry */
    [Fact]
    public void GetAvailableModels_ReturnsModelsFromRegistry()
    {
        // Arrange
        ModelMetadata first = CreateModel("kokoro", "voice-a", "a.bin");
        ModelMetadata second = CreateModel("piper", "voice-b", "b.onnx");
        _registry.Models.Add(first);
        _registry.Models.Add(second);

        // Act
        List<ModelMetadata> models = _sut.GetAvailableModels().ToList();

        // Assert
        Assert.Equal(2, models.Count);
        Assert.Same(first, models[0]);
        Assert.Same(second, models[1]);
    }

    /* Verifies GetEngines delegates directly to the model registry */
    [Fact]
    public void GetEngines_ReturnsEnginesFromRegistry()
    {
        // Arrange
        var engine = new EngineDescriptor("kokoro", "Kokoro TTS", "/engines/kokoro", "/engines/kokoro/worker", Array.Empty<ModelMetadata>());
        _registry.Engines.Add(engine);

        // Act
        IReadOnlyList<EngineDescriptor> engines = _sut.GetEngines();

        // Assert
        EngineDescriptor actual = Assert.Single(engines);
        Assert.Same(engine, actual);
    }

    /* Verifies RefreshEngines invokes IModelRegistry.Refresh */
    [Fact]
    public void RefreshEngines_DelegatesToRegistryRefresh()
    {
        // Arrange
        Assert.Equal(0, _registry.RefreshCount);

        // Act
        _sut.RefreshEngines();

        // Assert
        Assert.Equal(1, _registry.RefreshCount);
    }

    /* Verifies IsModelDownloaded returns false for unknown and unselected models */
    [Fact]
    public void IsModelDownloaded_WithUnknownOrUnselectedModel_ReturnsFalse()
    {
        // Arrange
        _registry.Models.Add(CreateModel("kokoro", "voice-a", "a.bin"));

        // Act
        bool unknown = _sut.IsModelDownloaded(new ModelId("kokoro", "missing"));
        bool unselected = _sut.IsModelDownloaded(ModelId.Unselected);

        // Assert
        Assert.False(unknown);
        Assert.False(unselected);
    }

    /* Verifies IsModelDownloaded returns false when at least one required file is missing on disk */
    [Fact]
    public void IsModelDownloaded_WhenAnyRequiredFileIsMissing_ReturnsFalse()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", "model.onnx", "voice-a.bin");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "model.onnx");

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies IsModelDownloaded returns true once every file in DownloadFiles exists in the sanitized engine folder */
    [Fact]
    public void IsModelDownloaded_WhenAllRequiredFilesExist_ReturnsTrue()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro:v1", "voice-a", "model.onnx", "voice-a.bin");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "model.onnx");
        CreateModelFile(model.Id, "voice-a.bin");

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.True(downloaded);
    }

    /* Verifies IsModelDownloaded rejects DownloadFiles keys that traverse outside the engine directory */
    [Fact]
    public void IsModelDownloaded_WithPathTraversalFileName_ReturnsFalse()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "evil", "../outside.txt");
        _registry.Models.Add(model);

        string modelsDir = _settingsManager.GetModelsDirectory();
        string engineDir = _settingsManager.GetModelDirectory(model.Id);
        Directory.CreateDirectory(engineDir);

        string sentinelPath = Path.Combine(modelsDir, "outside.txt");
        File.WriteAllText(sentinelPath, "sentinel");

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies IsModelDownloaded rejects blank, whitespace, backslash, and rooted file keys */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..\\evil.bin")]
    [InlineData("/etc/passwd")]
    public void IsModelDownloaded_WithBlankBackslashOrRootedFileName_ReturnsFalse(string unsafeFileName)
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "unsafe", unsafeFileName);
        _registry.Models.Add(model);

        string modelsDir = _settingsManager.GetModelsDirectory();
        string engineDir = _settingsManager.GetModelDirectory(model.Id);
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(modelsDir, "evil.bin"), "sentinel");

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies IsModelDownloaded rejects whitespace and backslash names even when a literal file exists inside engineDir */
    [Theory]
    [InlineData("   ")]
    [InlineData("..\\evil.bin")]
    public void IsModelDownloaded_WithLiteralUnsafeNameInsideEngineDir_ReturnsFalse(string unsafeFileName)
    {
        if (OperatingSystem.IsWindows())
            return;

        // Arrange
        ModelMetadata model = CreateModel("kokoro", "unsafe-literal", unsafeFileName);
        _registry.Models.Add(model);
        string engineDir = _settingsManager.GetModelDirectory(model.Id);
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, unsafeFileName), "sentinel");

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies IsModelDownloaded rejects rooted paths even when the file exists inside the engine directory */
    [Fact]
    public void IsModelDownloaded_WithRootedPathInsideEngineDir_ReturnsFalse()
    {
        // Arrange
        var modelId = new ModelId("kokoro", "rooted-inside");
        string insideFile = CreateModelFile(modelId, "inside.bin");
        ModelMetadata model = CreateModel("kokoro", "rooted-inside", insideFile);
        _registry.Models.Add(model);

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies IsModelDownloaded returns false when DownloadFiles is empty */
    [Fact]
    public void IsModelDownloaded_WithEmptyDownloadFiles_ReturnsFalse()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "empty-files");
        _registry.Models.Add(model);

        // Act
        bool downloaded = _sut.IsModelDownloaded(model.Id);

        // Assert
        Assert.False(downloaded);
    }

    /* Verifies DownloadModelAsync rejects unknown models without invoking the downloader */
    [Fact]
    public async Task DownloadModelAsync_WithUnknownModel_ReturnsFailureWithoutCallingDownloader()
    {
        // Arrange
        var unknownId = new ModelId("kokoro", "unknown");

        // Act
        Result result = await _sut.DownloadModelAsync(unknownId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("kokoro/unknown", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, _downloader.CallCount);
    }

    /* Verifies DownloadModelAsync creates the sanitized engine directory and forwards all arguments */
    [Fact]
    public async Task DownloadModelAsync_WithKnownModel_CreatesEngineFolderAndForwardsArguments()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro:v1", "voice-a", "model.onnx");
        _registry.Models.Add(model);
        IProgress<double> progress = new Progress<double>();
        using var cts = new CancellationTokenSource();
        string expectedFolder = Path.Combine(_modelsRoot, "kokoro_v1");

        // Act
        Result result = await _sut.DownloadModelAsync(model.Id, progress, cts.Token);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.True(Directory.Exists(expectedFolder));
        Assert.Equal(1, _downloader.CallCount);
        Assert.Same(model, _downloader.LastModel);
        Assert.Equal(expectedFolder, _downloader.LastDestinationFolder);
        Assert.Same(progress, _downloader.LastProgress);
        Assert.Equal(cts.Token, _downloader.LastCancellationToken);
    }

    /* Verifies DownloadModelAsync propagates failures returned by the underlying downloader */
    [Fact]
    public async Task DownloadModelAsync_WhenDownloaderFails_PropagatesFailure()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", "model.onnx");
        _registry.Models.Add(model);
        _downloader.OnDownloadAsync = (_, _, _, _) => Task.FromResult(Result.Failure("HTTP 503"));

        // Act
        Result result = await _sut.DownloadModelAsync(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("HTTP 503", result.ErrorMessage);
    }

    /* Verifies DeleteModel returns a failure for unregistered models */
    [Fact]
    public void DeleteModel_WithUnknownModel_ReturnsFailure()
    {
        // Arrange
        var unknownId = new ModelId("kokoro", "missing");

        // Act
        Result result = _sut.DeleteModel(unknownId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("not provided", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies DeleteModel returns a failure when the engine model folder does not exist */
    [Fact]
    public void DeleteModel_WhenEngineFolderIsMissing_ReturnsFailure()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", "voice-a.bin");
        _registry.Models.Add(model);

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("No files found", result.ErrorMessage, StringComparison.Ordinal);
    }

    /* Verifies DeleteModel returns a failure when the engine folder exists but contains none of the model's files */
    [Fact]
    public void DeleteModel_WhenEngineFolderExistsWithoutModelFiles_ReturnsFailure()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", "voice-a.bin");
        _registry.Models.Add(model);
        string unrelatedFile = CreateModelFile(model.Id, "unrelated.txt");

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("No files found", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(File.Exists(unrelatedFile));
    }

    /* Verifies DeleteModel deletes every unshared file belonging to the model */
    [Fact]
    public void DeleteModel_WithUnsharedFiles_DeletesAllModelFiles()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", "model.onnx", "voice-a.bin");
        _registry.Models.Add(model);
        string onnxPath = CreateModelFile(model.Id, "model.onnx");
        string voicePath = CreateModelFile(model.Id, "voice-a.bin");

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(onnxPath));
        Assert.False(File.Exists(voicePath));
        Assert.False(_sut.IsModelDownloaded(model.Id));
    }

    /* Verifies DeleteModel preserves a file shared with another downloaded model of the same engine */
    [Fact]
    public void DeleteModel_WhenSharedFileUsedByAnotherDownloadedModel_PreservesSharedFileAndDeletesModelOnlyFiles()
    {
        // Arrange
        ModelMetadata modelA = CreateModel("kokoro", "voice-a", "shared.onnx", "voice-a.bin");
        ModelMetadata modelB = CreateModel("kokoro", "voice-b", "shared.onnx", "voice-b.bin");
        _registry.Models.Add(modelA);
        _registry.Models.Add(modelB);

        string sharedPath = CreateModelFile(modelA.Id, "shared.onnx");
        string voiceAPath = CreateModelFile(modelA.Id, "voice-a.bin");
        string voiceBPath = CreateModelFile(modelB.Id, "voice-b.bin");

        // Act
        Result result = _sut.DeleteModel(modelA.Id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(File.Exists(voiceAPath));
        Assert.True(File.Exists(sharedPath));
        Assert.True(File.Exists(voiceBPath));
        Assert.False(_sut.IsModelDownloaded(modelA.Id));
        Assert.True(_sut.IsModelDownloaded(modelB.Id));
    }

    /* Verifies DeleteModel removes the shared file once no other downloaded model of that engine requires it */
    [Fact]
    public void DeleteModel_AfterOtherModelSharingFileIsNoLongerDownloaded_DeletesSharedFile()
    {
        // Arrange
        ModelMetadata modelA = CreateModel("kokoro", "voice-a", "shared.onnx", "voice-a.bin");
        ModelMetadata modelB = CreateModel("kokoro", "voice-b", "shared.onnx", "voice-b.bin");
        _registry.Models.Add(modelA);
        _registry.Models.Add(modelB);

        string sharedPath = CreateModelFile(modelA.Id, "shared.onnx");
        CreateModelFile(modelA.Id, "voice-a.bin");
        string voiceBPath = CreateModelFile(modelB.Id, "voice-b.bin");

        Result firstDelete = _sut.DeleteModel(modelA.Id);
        Assert.True(firstDelete.IsSuccess);
        Assert.True(File.Exists(sharedPath));

        // Act
        Result secondDelete = _sut.DeleteModel(modelB.Id);

        // Assert
        Assert.True(secondDelete.IsSuccess);
        Assert.False(File.Exists(voiceBPath));
        Assert.False(File.Exists(sharedPath));
        Assert.False(_sut.IsModelDownloaded(modelB.Id));
    }

    /* Verifies DeleteModel rejects path traversal keys without deleting files outside the models directory */
    [Fact]
    public void DeleteModel_WithPathTraversalFileName_DoesNotDeleteOutsideModelsDirectory()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "evil", "../outside.txt");
        _registry.Models.Add(model);

        string modelsDir = _settingsManager.GetModelsDirectory();
        string engineDir = _settingsManager.GetModelDirectory(model.Id);
        Directory.CreateDirectory(engineDir);

        string sentinelPath = Path.Combine(modelsDir, "outside.txt");
        File.WriteAllText(sentinelPath, "sentinel");

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.True(File.Exists(sentinelPath));
    }

    /* Verifies DeleteModel rejects blank, whitespace, backslash, and rooted file keys without touching outside files */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..\\evil.bin")]
    [InlineData("/etc/passwd")]
    public void DeleteModel_WithBlankBackslashOrRootedFileName_ReturnsFailureWithoutDeletingOutsideFiles(string unsafeFileName)
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "unsafe-delete", unsafeFileName);
        _registry.Models.Add(model);

        string modelsDir = _settingsManager.GetModelsDirectory();
        string engineDir = _settingsManager.GetModelDirectory(model.Id);
        Directory.CreateDirectory(engineDir);
        string sentinelPath = Path.Combine(modelsDir, "evil.bin");
        File.WriteAllText(sentinelPath, "sentinel");

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.True(File.Exists(sentinelPath));
    }

    /* Verifies DeleteModel rejects a rooted path pointing to an existing file outside the engine directory */
    [Fact]
    public void DeleteModel_WithRootedTempFile_ReturnsFailureWithoutDeletingFile()
    {
        // Arrange
        string sentinelPath = Path.Combine(_pathProvider.RootDirectory, "rooted-sentinel.bin");
        File.WriteAllText(sentinelPath, "sentinel");
        ModelMetadata model = CreateModel("kokoro", "rooted-delete", sentinelPath);
        _registry.Models.Add(model);
        Directory.CreateDirectory(_settingsManager.GetModelDirectory(model.Id));

        // Act
        Result result = _sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.True(File.Exists(sentinelPath));
    }

    /* Verifies DeleteModel returns a formatted failure result when deleting files throws an exception */
    [Fact]
    public void DeleteModel_WhenDeletionThrows_ReturnsFailureWithErrorMessage()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "throwing", "model.onnx");
        string modelFile = CreateModelFile(model.Id, "model.onnx");
        var throwingRegistry = new ThrowingAvailableModelsRegistry(model, new IOException("disk error"));
        var sut = new DownloadManager(throwingRegistry, _downloader, _settingsManager);

        // Act
        Result result = sut.DeleteModel(model.Id);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("Failed to delete model files:", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("disk error", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(File.Exists(modelFile));
    }

    /* Creates a model metadata record with the specified engine, model name, and file keys */
    private static ModelMetadata CreateModel(string engineId, string modelName, params string[] fileNames)
    {
        var files = fileNames.ToDictionary(name => name, name => $"https://example.com/{name}");
        return new ModelMetadata(new ModelId(engineId, modelName), $"{engineId}:{modelName}", files);
    }

    /* Writes a placeholder file inside the sanitized engine model directory */
    private string CreateModelFile(ModelId modelId, string fileName, string content = "data")
    {
        string engineDir = _settingsManager.GetModelDirectory(modelId);
        Directory.CreateDirectory(engineDir);
        string filePath = Path.Combine(engineDir, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    /* Registry fake that returns a single model metadata entry and throws when enumerating models for deletion */
    private sealed class ThrowingAvailableModelsRegistry : IModelRegistry
    {
        private readonly ModelMetadata _model;
        private readonly Exception _exception;

        /* Initializes the registry fake with the target model and exception to raise */
        public ThrowingAvailableModelsRegistry(ModelMetadata model, Exception exception)
        {
            _model = model;
            _exception = exception;
        }

        /* Throws the configured exception to exercise DeleteModel's failure path */
        public IEnumerable<ModelMetadata> GetAvailableModels() => throw _exception;

        /* Returns an empty engine list */
        public IReadOnlyList<EngineDescriptor> GetEngines() => Array.Empty<EngineDescriptor>();

        /* Returns the configured model metadata when queried by matching id */
        public ModelMetadata? GetModelMetadata(ModelId modelId) =>
            modelId == _model.Id ? _model : null;

        /* Returns the configured model metadata when queried by display id */
        public ModelMetadata? FindModel(string query) =>
            string.Equals(_model.Id.ToString(), query, StringComparison.OrdinalIgnoreCase) ? _model : null;

        /* Returns null as no engines are registered */
        public EngineDescriptor? GetEngine(string engineId) => null;

        /* No-op refresh implementation */
        public void Refresh() { }
    }
}
