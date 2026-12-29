using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.commands;
using MoonTTS.CLI.commands.Daemon;
using MoonTTS.CLI.commands.Output.Monitor;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Daemon;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.CLI;

/* File Structure:
        - CliCommandsTests (Class)
            - Dispose() : void
            - EnableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackTrueAndReturnsZero()
            - EnableMonitorOutputCommand_WhenInvoked_OutputsEnabledMessage()
            - DisableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackFalseAndReturnsZero()
            - DisableMonitorOutputCommand_Description_DescribesDisablingMonitorOutput()
            - SetModelCommand_WithUnknownModel_ReturnsOne()
            - SetModelCommand_WithUndownloadedModel_ReturnsOne()
            - SetModelCommand_WithDownloadedModel_SwitchesModelAndReturnsZero()
            - SetModelCommand_WhenSwitchFails_ReturnsOne()
            - DeleteModelCommand_WithUnknownModel_ReturnsOne()
            - DeleteModelCommand_WhenModelNotDownloaded_ReturnsZero()
            - DeleteModelCommand_WithSkipFlagOnDownloadedModel_DeletesFilesAndReturnsZero()
            - DeleteModelCommand_WithSkipFlagOnActiveModel_UnselectsModelBeforeDeleting()
            - DeleteModelCommand_WhenSwitchModelToUnselectedFails_AbortsDeletionWithoutDeletingFiles()
            - DownloadModelCommand_WithUnknownModel_ReturnsOne()
            - DownloadModelCommand_WhenAlreadyDownloaded_ReturnsZeroWithoutCallingDownloader()
            - DownloadModelCommand_WhenFreshDownloadSucceeds_CallsDownloaderAndReturnsZero()
            - DownloadModelCommand_WhenDownloadFails_ReturnsOne()
            - DownloadModelCommand_WhenProgressReports50Percent_DoesNotRender100PercentPrematurely()
            - ListModelsCommand_WhenNoEnginesInstalled_PrintsWarningAndReturnsZero()
            - ListModelsCommand_WithAvailableModels_PrintsTableAndReturnsZero()
            - ListModelsCommand_WhenActiveModelNotDownloaded_DoesNotMutatePersistedConfig()
            - PlayCommand_Build_ConfiguresExpectedNameArgumentsAndOptions()
            - DaemonStatusCommand_Build_ConfiguresExpectedNameAndDescription()
            - BuildServices(ITtsEngineProvider? engineProviderOverride) : ServiceProvider
            - InvokeAndCaptureOutputAsync(Command command, params string[] args) : Task<(int ExitCode, string Output)>
            - CreateModel(string engineId, string modelName, int? size, int? ramUsage, string? cpuUsage, params string[] fileNames) : ModelMetadata
            - CreateModelFile(ModelId modelId, string fileName, string content) : string
            - FailingSwitchTtsEngineProvider (Nested Class)
            - InlineSynchronizationContext (Nested Class)
*/

/* Unit tests for MoonTTS.CLI commands executed via System.CommandLine against isolated test fakes */
[Collection("Console")]
public sealed class CliCommandsTests : IDisposable
{
    /* In-memory configuration repository shared across command services */
    private readonly InMemoryConfigurationRepository _repo = new();

    /* Isolated temporary directory provider */
    private readonly TestPathProvider _pathProvider = new();

    /* Fake model registry holding installed engines and models */
    private readonly FakeModelRegistry _registry = new();

    /* Fake model downloader recording download calls */
    private readonly FakeModelDownloader _downloader = new();

    /* Fake TTS engine provider recording model switches */
    private readonly FakeTtsEngineProvider _engineProvider = new();

    /* Fake audio player */
    private readonly FakeAudioPlayer _audioPlayer = new();

    /* Fake speech pipeline */
    private readonly FakeSpeechPipeline _pipeline = new();

    /* Real settings manager backed by in-memory repository and temp path provider */
    private readonly SettingsManager _settingsManager;

    /* Real download manager backed by fake registry and downloader */
    private readonly DownloadManager _downloadManager;

    /* Initializes isolated services rooted under a per-test temp directory */
    public CliCommandsTests()
    {
        _repo.AppConfig.CustomModelsDirectory = Path.Combine(_pathProvider.RootDirectory, "models");
        _settingsManager = new SettingsManager(_repo, _pathProvider);
        _downloadManager = new DownloadManager(_registry, _downloader, _settingsManager);
    }

    /* Cleans up the isolated temp root directory */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies EnableMonitorOutputCommand enables monitor playback and returns exit code 0 */
    [Fact]
    public async Task EnableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackTrueAndReturnsZero()
    {
        // Arrange
        _repo.AppConfig.EnableMonitorPlayback = false;
        using ServiceProvider services = BuildServices();
        Command command = EnableMonitorOutputCommand.Build(services);

        // Act
        (int exitCode, _) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.True(_repo.AppConfig.EnableMonitorPlayback);
    }

    /* Verifies EnableMonitorOutputCommand outputs a message confirming monitor audio output was enabled */
    [Fact]
    public async Task EnableMonitorOutputCommand_WhenInvoked_OutputsEnabledMessage()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = EnableMonitorOutputCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("enabled", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("disabled", output, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies DisableMonitorOutputCommand disables monitor playback and returns exit code 0 */
    [Fact]
    public async Task DisableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackFalseAndReturnsZero()
    {
        // Arrange
        _repo.AppConfig.EnableMonitorPlayback = true;
        using ServiceProvider services = BuildServices();
        Command command = DisableMonitorOutputCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.False(_repo.AppConfig.EnableMonitorPlayback);
        Assert.Contains("disabled", output, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies DisableMonitorOutputCommand describes disabling the monitor audio output */
    [Fact]
    public void DisableMonitorOutputCommand_Description_DescribesDisablingMonitorOutput()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = DisableMonitorOutputCommand.Build(services);

        // Assert
        Assert.NotNull(command.Description);
        Assert.Contains("Disables", command.Description, StringComparison.Ordinal);
    }

    /* Verifies SetModelCommand returns exit code 1 when the requested model does not exist in the registry */
    [Fact]
    public async Task SetModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        _registry.Models.Add(CreateModel("kokoro", "voice-a", fileNames: "a.bin"));
        using ServiceProvider services = BuildServices();
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
    }

    /* Verifies SetModelCommand returns exit code 1 when the model exists in the registry but is not downloaded */
    [Fact]
    public async Task SetModelCommand_WithUndownloadedModel_ReturnsOne()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        using ServiceProvider services = BuildServices();
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("not installed", output, StringComparison.Ordinal);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
    }

    /* Verifies SetModelCommand switches the active model and returns exit code 0 when the model is downloaded */
    [Fact]
    public async Task SetModelCommand_WithDownloadedModel_SwitchesModelAndReturnsZero()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "a.bin");
        using ServiceProvider services = BuildServices();
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(model.Id, _engineProvider.CurrentModel);
        Assert.Contains("kokoro/voice-a", output, StringComparison.Ordinal);
    }

    /* Verifies SetModelCommand returns exit code 1 when the engine provider fails to switch models */
    [Fact]
    public async Task SetModelCommand_WhenSwitchFails_ReturnsOne()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "a.bin");
        using ServiceProvider services = BuildServices(new FailingSwitchTtsEngineProvider());
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Engine initialization failed.", output, StringComparison.Ordinal);
    }

    /* Verifies DeleteModelCommand returns exit code 1 when the specified model is not registered */
    [Fact]
    public async Task DeleteModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
    }

    /* Verifies DeleteModelCommand warns and returns exit code 0 when the model has not been downloaded */
    [Fact]
    public async Task DeleteModelCommand_WhenModelNotDownloaded_ReturnsZero()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("not downloaded", output, StringComparison.Ordinal);
    }

    /* Verifies DeleteModelCommand with --skip deletes downloaded model files and returns exit code 0 */
    [Fact]
    public async Task DeleteModelCommand_WithSkipFlagOnDownloadedModel_DeletesFilesAndReturnsZero()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: new[] { "model.onnx", "voice-a.bin" });
        _registry.Models.Add(model);
        string onnxPath = CreateModelFile(model.Id, "model.onnx");
        string voicePath = CreateModelFile(model.Id, "voice-a.bin");

        var otherModel = new ModelId("kokoro", "voice-b");
        _repo.AppConfig.ActiveModel = otherModel;
        _engineProvider.CurrentModel = otherModel;

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a", "--skip");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.False(File.Exists(onnxPath));
        Assert.False(File.Exists(voicePath));
        Assert.False(_downloadManager.IsModelDownloaded(model.Id));
        Assert.Equal(otherModel, _engineProvider.CurrentModel);
        Assert.Contains("Successfully deleted", output, StringComparison.Ordinal);
    }

    /* Verifies DeleteModelCommand with --skip switches the active model to Unselected before deleting its files */
    [Fact]
    public async Task DeleteModelCommand_WithSkipFlagOnActiveModel_UnselectsModelBeforeDeleting()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");
        _repo.AppConfig.ActiveModel = model.Id;
        _engineProvider.CurrentModel = model.Id;

        bool fileExistedDuringSwitch = false;
        _engineProvider.OnEngineChanged += () => fileExistedDuringSwitch = File.Exists(modelFilePath);

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, _) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a", "--skip");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.True(fileExistedDuringSwitch);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
        Assert.False(File.Exists(modelFilePath));
        Assert.False(_downloadManager.IsModelDownloaded(model.Id));
    }

    /* Verifies DeleteModelCommand aborts deletion without removing files when switching the active model to Unselected fails */
    [Fact]
    public async Task DeleteModelCommand_WhenSwitchModelToUnselectedFails_AbortsDeletionWithoutDeletingFiles()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");
        _repo.AppConfig.ActiveModel = model.Id;

        using ServiceProvider services = BuildServices(new FailingSwitchTtsEngineProvider());
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a", "--skip");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(modelFilePath));
        Assert.True(_downloadManager.IsModelDownloaded(model.Id));
        Assert.Equal(model.Id, _repo.AppConfig.ActiveModel);
        Assert.Contains("Engine initialization failed.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Successfully deleted", output, StringComparison.Ordinal);
    }

    /* Verifies DownloadModelCommand returns exit code 1 for an unknown model without calling the downloader */
    [Fact]
    public async Task DownloadModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Equal(0, _downloader.CallCount);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
    }

    /* Verifies DownloadModelCommand returns exit code 0 without calling the downloader when already downloaded */
    [Fact]
    public async Task DownloadModelCommand_WhenAlreadyDownloaded_ReturnsZeroWithoutCallingDownloader()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "model.onnx");
        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(0, _downloader.CallCount);
        Assert.Contains("already downloaded", output, StringComparison.Ordinal);
    }

    /* Verifies DownloadModelCommand invokes the downloader and returns exit code 0 for a fresh download */
    [Fact]
    public async Task DownloadModelCommand_WhenFreshDownloadSucceeds_CallsDownloaderAndReturnsZero()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(1, _downloader.CallCount);
        Assert.Same(model, _downloader.LastModel);
        Assert.Contains("Successfully downloaded", output, StringComparison.Ordinal);
    }

    /* Verifies DownloadModelCommand returns exit code 1 and prints the error when the downloader fails */
    [Fact]
    public async Task DownloadModelCommand_WhenDownloadFails_ReturnsOne()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        _downloader.OnDownloadAsync = (_, _, _, _) => Task.FromResult(Result.Failure("HTTP 503"));
        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Equal(1, _downloader.CallCount);
        Assert.Contains("HTTP 503", output, StringComparison.Ordinal);
    }

    /* Verifies DownloadModelCommand renders 50% when IProgress<double> reports 50.0 instead of scaling by 100 */
    [Fact]
    public async Task DownloadModelCommand_WhenProgressReports50Percent_DoesNotRender100PercentPrematurely()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        _downloader.OnDownloadAsync = (_, _, progress, _) =>
        {
            progress?.Report(50.0);
            return Task.FromResult(Result.Success());
        };

        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
            // Act
            (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

            // Assert
            Assert.Equal(0, exitCode);
            Assert.Contains(" 50%", output, StringComparison.Ordinal);
            Assert.DoesNotContain("100%", output, StringComparison.Ordinal);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    /* Verifies ListModelsCommand prints a warning and returns exit code 0 when no engines are installed */
    [Fact]
    public async Task ListModelsCommand_WhenNoEnginesInstalled_PrintsWarningAndReturnsZero()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = ListModelsCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("No engines are installed.", output, StringComparison.Ordinal);
    }

    /* Verifies ListModelsCommand renders the models table with download and active status and returns exit code 0 */
    [Fact]
    public async Task ListModelsCommand_WithAvailableModels_PrintsTableAndReturnsZero()
    {
        // Arrange
        ModelMetadata activeModel = CreateModel("kokoro", "voice-a", size: 80, ramUsage: 200, cpuUsage: "Low", "a.bin");
        ModelMetadata otherModel = CreateModel("piper", "voice-b", size: 50, ramUsage: 120, cpuUsage: "Medium", "b.onnx");
        _registry.Models.Add(activeModel);
        _registry.Models.Add(otherModel);
        CreateModelFile(activeModel.Id, "a.bin");
        _repo.AppConfig.ActiveModel = activeModel.Id;

        using ServiceProvider services = BuildServices();
        Command command = ListModelsCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Supported TTS Models", output, StringComparison.Ordinal);
        Assert.Contains("kokoro/voice-a", output, StringComparison.Ordinal);
        Assert.Contains("piper/voice-b", output, StringComparison.Ordinal);
        Assert.Contains("Yes", output, StringComparison.Ordinal);
        Assert.Contains("No", output, StringComparison.Ordinal);
        Assert.Contains("ACTIVE", output, StringComparison.Ordinal);
    }

    /* Verifies ListModelsCommand remains read-only and does not mutate or persist AppConfig when the active model is missing */
    [Fact]
    public async Task ListModelsCommand_WhenActiveModelNotDownloaded_DoesNotMutatePersistedConfig()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        _repo.AppConfig.ActiveModel = model.Id;

        int appConfigChangedCount = 0;
        _repo.AppConfigChanged += () => appConfigChangedCount++;

        using ServiceProvider services = BuildServices();
        Command command = ListModelsCommand.Build(services);

        // Act
        (int exitCode, _) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(model.Id, _repo.AppConfig.ActiveModel);
        Assert.Equal(0, appConfigChangedCount);
    }

    /* Verifies PlayCommand.Build configures the play command with its expected text argument and options */
    [Fact]
    public void PlayCommand_Build_ConfiguresExpectedNameArgumentsAndOptions()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = PlayCommand.Build(services);

        // Assert
        Assert.Equal("play", command.Name);
        Argument textArg = Assert.Single(command.Arguments);
        Assert.Equal("text", textArg.Name);

        Assert.Equal(5, command.Options.Count);
        Assert.Contains(command.Options, o => o.Name == "-v" && o.Aliases.Contains("--volume"));
        Assert.Contains(command.Options, o => o.Name == "-p" && o.Aliases.Contains("--primary-volume"));
        Assert.Contains(command.Options, o => o.Name == "-m" && o.Aliases.Contains("--monitor-volume"));
        Assert.Contains(command.Options, o => o.Name == "-s" && o.Aliases.Contains("--speed"));
        Assert.Contains(command.Options, o => o.Name == "-o" && o.Aliases.Contains("--output"));
    }

    /* Verifies DaemonStatusCommand.Build configures the status command name and non-empty description */
    [Fact]
    public void DaemonStatusCommand_Build_ConfiguresExpectedNameAndDescription()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = DaemonStatusCommand.Build(services);

        // Assert
        Assert.Equal("status", command.Name);
        Assert.False(string.IsNullOrWhiteSpace(command.Description));
        Assert.Contains("daemon", command.Description, StringComparison.OrdinalIgnoreCase);
    }

    /* Builds an isolated DI container for CLI command tests */
    private ServiceProvider BuildServices(ITtsEngineProvider? engineProviderOverride = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfigurationRepository>(_repo);
        services.AddSingleton<IPathProvider>(_pathProvider);
        services.AddSingleton(_settingsManager);
        services.AddSingleton<IModelRegistry>(_registry);
        services.AddSingleton<IModelDownloader>(_downloader);
        services.AddSingleton(_downloadManager);
        services.AddSingleton(engineProviderOverride ?? _engineProvider);
        services.AddSingleton<IAudioPlayer>(_audioPlayer);
        services.AddSingleton<ISpeechPipeline>(_pipeline);
        services.AddSingleton<DaemonClient>();
        return services.BuildServiceProvider();
    }

    /* Executes a System.CommandLine command while capturing Console.Out and restoring it unconditionally */
    private static async Task<(int ExitCode, string Output)> InvokeAndCaptureOutputAsync(Command command, params string[] args)
    {
        TextWriter originalOut = Console.Out;
        using var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            int exitCode = await command.Parse(args).InvokeAsync();
            return (exitCode, writer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    /* Creates a model metadata record with optional resource stats and required files */
    private static ModelMetadata CreateModel(
        string engineId,
        string modelName,
        int? size = null,
        int? ramUsage = null,
        string? cpuUsage = null,
        params string[] fileNames)
    {
        var files = fileNames.ToDictionary(name => name, name => $"https://example.com/{name}");
        return new ModelMetadata(
            new ModelId(engineId, modelName),
            $"{engineId}:{modelName}",
            files,
            Size: size,
            RamUsage: ramUsage,
            CpuUsage: cpuUsage);
    }

    /* Writes a placeholder model file inside the configured engine directory */
    private string CreateModelFile(ModelId modelId, string fileName, string content = "data")
    {
        string engineDir = _settingsManager.GetModelDirectory(modelId);
        Directory.CreateDirectory(engineDir);
        string filePath = Path.Combine(engineDir, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    /* Stub ITtsEngineProvider whose SwitchModelAsync always fails */
    private sealed class FailingSwitchTtsEngineProvider : ITtsEngineProvider
    {
        /* Dummy engine exposed as CurrentEngine */
        public ITtsEngine CurrentEngine { get; } = new FakeTtsEngine();

        /* Current model remains unselected */
        public ModelId CurrentModel => ModelId.Unselected;

        /* Required event stub */
        public event Action? OnEngineChanged
        {
            add { }
            remove { }
        }

        /* Returns the dummy engine */
        public Task<ITtsEngine> GetEngineAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CurrentEngine);

        /* Returns a deterministic failure */
        public Task<Result> SetEngineAsync(ModelId modelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure("Engine initialization failed."));

        /* Returns a deterministic failure */
        public Task<Result> SwitchModelAsync(ModelId modelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure("Engine initialization failed."));

        /* Returns success without side effects */
        public Task<Result> ReloadFromSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());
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
