using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Commands;
using MoonTTS.CLI.Commands.Daemon;
using MoonTTS.CLI.Commands.Output;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Daemon;
using MoonTTS.Infrastructure.Daemon.DTOs;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.CLI;

/* File Structure:
        - CliCommandsTests (Class)
            - Dispose() : void
            - EnableMonitorOutputCommand_Build_ConfiguresExpectedNameAndDescription()
            - EnableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackTrueAndReturnsZero()
            - EnableMonitorOutputCommand_WhenInvoked_OutputsEnabledMessage()
            - DisableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackFalseAndReturnsZero()
            - DisableMonitorOutputCommand_Description_DescribesDisablingMonitorOutput()
            - SetModelCommand_Build_ConfiguresExpectedMetadata()
            - SetModelCommand_WithUnknownModel_ReturnsOne()
            - SetModelCommand_WithUndownloadedModel_ReturnsOne()
            - SetModelCommand_WithDownloadedModel_SwitchesModelAndReturnsZero()
            - SetModelCommand_WhenSwitchFails_ReturnsOne()
            - DeleteModelCommand_Build_ConfiguresExpectedMetadata()
            - DeleteModelCommand_WithUnknownModel_ReturnsOne()
            - DeleteModelCommand_WhenModelNotDownloaded_ReturnsZero()
            - DeleteModelCommand_WithSkipFlagOnDownloadedModel_DeletesFilesAndReturnsZero()
            - DeleteModelCommand_WithSkipFlagOnActiveModel_UnselectsModelBeforeDeleting()
            - DeleteModelCommand_WithActiveModelAndDeclinedConfirmation_CancelsWithoutSwitchingOrDeleting()
            - DeleteModelCommand_WithActiveModelAndAcceptedConfirmation_UnselectsAndDeletes()
            - DeleteModelCommand_WithNonActiveModelAndDeclinedConfirmation_CancelsWithoutDeleting()
            - DeleteModelCommand_WithNonActiveModelAndAcceptedConfirmation_DeletesFiles()
            - DeleteModelCommand_WhenDeleteModelFails_ReturnsOneAndPrintsErrorMessage()
            - DeleteModelCommand_WhenSwitchModelToUnselectedFails_AbortsDeletionWithoutDeletingFiles()
            - DownloadModelCommand_Build_ConfiguresExpectedMetadata()
            - DownloadModelCommand_WithUnknownModel_ReturnsOne()
            - DownloadModelCommand_WhenAlreadyDownloaded_ReturnsZeroWithoutCallingDownloader()
            - DownloadModelCommand_WhenFreshDownloadSucceeds_CallsDownloaderAndReturnsZero()
            - DownloadModelCommand_WhenDownloadFails_ReturnsOne()
            - DownloadModelCommand_WhenProgressReports50Percent_DoesNotRender100PercentPrematurely()
            - ListModelsCommand_Build_ConfiguresExpectedNameAndDescription()
            - ListModelsCommand_WhenNoEnginesInstalled_PrintsWarningAndReturnsZero()
            - ListModelsCommand_WithAvailableModels_PrintsTableAndReturnsZero()
            - ListModelsCommand_WhenActiveModelNotDownloaded_DoesNotMutatePersistedConfig()
            - PlayCommand_Build_ConfiguresExpectedNameArgumentsAndOptions()
            - DaemonStatusCommand_Build_ConfiguresExpectedNameAndDescription()
            - BuildServices(ITtsEngineProvider? engineProviderOverride) : ServiceProvider
            - InvokeAndCaptureOutputAsync(Command command, params string[] args) : Task<(int ExitCode, string Output)>
            - InvokeWithInputAsync(Command command, string stdinInput, params string[] args) : Task<(int ExitCode, string Output)>
            - ParseTableRow(string output, string modelKey) : string[]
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

    /* Verifies OutputChannelCommandBuilder.BuildMonitor configures the expected enable subcommand name and description */
    [Fact]
    public void EnableMonitorOutputCommand_Build_ConfiguresExpectedNameAndDescription()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command branch = OutputChannelCommandBuilder.BuildMonitor(services);
        Command command = branch.Subcommands.First(c => c.Name == "enable");

        // Assert
        Assert.Equal("enable", command.Name);
        Assert.Equal("Enables the monitor audio output.", command.Description);
    }

    /* Verifies monitor enable sets EnableMonitorPlayback to true, persists config, and returns exit code 0 */
    [Fact]
    public async Task EnableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackTrueAndReturnsZero()
    {
        // Arrange
        _repo.AppConfig.EnableMonitorPlayback = false;
        int appConfigChangedCount = 0;
        _repo.AppConfigChanged += () => appConfigChangedCount++;
        using ServiceProvider services = BuildServices();
        Command command = OutputChannelCommandBuilder.BuildMonitor(services);

        // Act
        (int exitCode, _) = await InvokeAndCaptureOutputAsync(command, "enable");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.True(_repo.AppConfig.EnableMonitorPlayback);
        Assert.Equal(1, appConfigChangedCount);
    }

    /* Verifies monitor enable outputs a message confirming monitor audio output was enabled */
    [Fact]
    public async Task EnableMonitorOutputCommand_WhenInvoked_OutputsEnabledMessage()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = OutputChannelCommandBuilder.BuildMonitor(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "enable");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("enabled", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("disabled", output, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies monitor disable sets EnableMonitorPlayback to false, persists config, and returns exit code 0 */
    [Fact]
    public async Task DisableMonitorOutputCommand_WhenInvoked_SetsEnableMonitorPlaybackFalseAndReturnsZero()
    {
        // Arrange
        _repo.AppConfig.EnableMonitorPlayback = true;
        int appConfigChangedCount = 0;
        _repo.AppConfigChanged += () => appConfigChangedCount++;
        using ServiceProvider services = BuildServices();
        Command command = OutputChannelCommandBuilder.BuildMonitor(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "disable");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.False(_repo.AppConfig.EnableMonitorPlayback);
        Assert.Equal(1, appConfigChangedCount);
        Assert.Contains("disabled", output, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies monitor disable describes disabling the monitor audio output */
    [Fact]
    public void DisableMonitorOutputCommand_Description_DescribesDisablingMonitorOutput()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command branch = OutputChannelCommandBuilder.BuildMonitor(services);
        Command command = branch.Subcommands.First(c => c.Name == "disable");

        // Assert
        Assert.NotNull(command.Description);
        Assert.Contains("Disables", command.Description, StringComparison.Ordinal);
    }

    /* Verifies OutputChannelCommandBuilder.BuildMain toggles primary playback and sets volume */
    [Fact]
    public async Task OutputChannelCommandBuilder_BuildMain_TogglesPlaybackAndUpdatesVolume()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command branch = OutputChannelCommandBuilder.BuildMain(services);

        // Act
        (int disableCode, _) = await InvokeAndCaptureOutputAsync(branch, "disable");
        (int enableCode, _) = await InvokeAndCaptureOutputAsync(branch, "enable");
        (int volCode, string volOut) = await InvokeAndCaptureOutputAsync(branch, "vol", "65");

        // Assert
        Assert.Equal(0, disableCode);
        Assert.Equal(0, enableCode);
        Assert.Equal(0, volCode);
        Assert.True(_repo.AppConfig.EnablePrimaryPlayback);
        Assert.Equal(65, _repo.AppConfig.PrimaryVolume);
        Assert.Contains("65%", volOut, StringComparison.Ordinal);
    }

    /* Verifies SetModelCommand configures the expected command name, description, and model argument */
    [Fact]
    public void SetModelCommand_Build_ConfiguresExpectedMetadata()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = SetModelCommand.Build(services);

        // Assert
        Assert.Equal("set", command.Name);
        Assert.Equal("Sets the active TTS model.", command.Description);
        Argument modelArg = Assert.Single(command.Arguments);
        Assert.Equal("model", modelArg.Name);
        Assert.Equal("The name of the model to activate.", modelArg.Description);
    }

    /* Verifies SetModelCommand returns exit code 1 and lists available models when the requested model does not exist */
    [Fact]
    public async Task SetModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        _registry.Models.Add(CreateModel("kokoro", "voice-a", fileNames: "a.bin"));
        _registry.Models.Add(CreateModel("piper", "voice-b", fileNames: "b.onnx"));
        using ServiceProvider services = BuildServices();
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
        Assert.Contains("Available models: kokoro/voice-a, piper/voice-b", output, StringComparison.Ordinal);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
    }

    /* Verifies SetModelCommand returns exit code 1 and prints download instructions when the model is not downloaded */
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
        Assert.Contains("Download it first with: mtts model download kokoro/voice-a", output, StringComparison.Ordinal);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
    }

    /* Verifies SetModelCommand persists the active model directly to config without spawning an engine worker */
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
        Assert.Equal(model.Id, _repo.AppConfig.ActiveModel);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
        Assert.Contains("kokoro/voice-a", output, StringComparison.Ordinal);
    }

    /* Verifies SetModelCommand returns exit code 1 when persisting settings fails */
    [Fact]
    public async Task SetModelCommand_WhenSwitchFails_ReturnsOne()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "a.bin");
        _registry.Models.Add(model);
        CreateModelFile(model.Id, "a.bin");
        var failingRepo = new FailingSaveConfigurationRepository(_repo.AppConfig.CustomModelsDirectory!);
        var services = new ServiceCollection()
            .AddSingleton<IConfigurationRepository>(failingRepo)
            .AddSingleton<IPathProvider>(_pathProvider)
            .AddSingleton(new SettingsManager(failingRepo, _pathProvider))
            .AddSingleton<IModelRegistry>(_registry)
            .AddSingleton<IModelDownloader>(_downloader)
            .AddSingleton(sp => new DownloadManager(_registry, _downloader, sp.GetRequiredService<SettingsManager>()))
            .BuildServiceProvider();
        using var _ = services;
        Command command = SetModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Disk full.", output, StringComparison.Ordinal);
    }

    /* Verifies DeleteModelCommand configures the expected command name, descriptions, argument, and skip option */
    [Fact]
    public void DeleteModelCommand_Build_ConfiguresExpectedMetadata()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = DeleteModelCommand.Build(services);

        // Assert
        Assert.Equal("delete", command.Name);
        Assert.Equal("Deletes the selected model files.", command.Description);
        Argument modelArg = Assert.Single(command.Arguments);
        Assert.Equal("model", modelArg.Name);
        Assert.Equal("The name of the model to delete.", modelArg.Description);
        Option skipOpt = Assert.Single(command.Options);
        Assert.Equal("-s", skipOpt.Name);
        Assert.Contains("--skip", skipOpt.Aliases);
        Assert.Equal("Skip confirmation prompt.", skipOpt.Description);
    }

    /* Verifies DeleteModelCommand returns exit code 1 and lists supported models when the specified model is not registered */
    [Fact]
    public async Task DeleteModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        _registry.Models.Add(CreateModel("kokoro", "voice-a", fileNames: "a.bin"));
        _registry.Models.Add(CreateModel("piper", "voice-b", fileNames: "b.onnx"));
        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
        Assert.Contains("Supported models: kokoro/voice-a, piper/voice-b", output, StringComparison.Ordinal);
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

    /* Verifies DeleteModelCommand with --skip warns and switches the active model to Unselected before deleting its files */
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
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a", "--skip");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Warning: 'kokoro/voice-a' is currently the active model.", output, StringComparison.Ordinal);
        Assert.True(fileExistedDuringSwitch);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
        Assert.False(File.Exists(modelFilePath));
        Assert.False(_downloadManager.IsModelDownloaded(model.Id));
    }

    /* Verifies DeleteModelCommand cancels without switching or deleting when declining the active model prompt */
    [Fact]
    public async Task DeleteModelCommand_WithActiveModelAndDeclinedConfirmation_CancelsWithoutSwitchingOrDeleting()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");
        _repo.AppConfig.ActiveModel = model.Id;
        _engineProvider.CurrentModel = model.Id;

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeWithInputAsync(command, "n\n", "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Warning: 'kokoro/voice-a' is currently the active model.", output, StringComparison.Ordinal);
        Assert.Contains("Deleting it will set active model to Unselected. Proceed?", output, StringComparison.Ordinal);
        Assert.Contains("Deletion cancelled.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Successfully deleted", output, StringComparison.Ordinal);
        Assert.Equal(model.Id, _engineProvider.CurrentModel);
        Assert.True(File.Exists(modelFilePath));
    }

    /* Verifies DeleteModelCommand unselects and deletes the active model when confirming interactively */
    [Fact]
    public async Task DeleteModelCommand_WithActiveModelAndAcceptedConfirmation_UnselectsAndDeletes()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");
        _repo.AppConfig.ActiveModel = model.Id;
        _engineProvider.CurrentModel = model.Id;

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeWithInputAsync(command, "y\n", "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Warning: 'kokoro/voice-a' is currently the active model.", output, StringComparison.Ordinal);
        Assert.Contains("Deleting it will set active model to Unselected. Proceed?", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion cancelled.", output, StringComparison.Ordinal);
        Assert.Contains("Successfully deleted model: kokoro/voice-a", output, StringComparison.Ordinal);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);
        Assert.False(File.Exists(modelFilePath));
    }

    /* Verifies DeleteModelCommand cancels without deleting when declining the non-active model prompt */
    [Fact]
    public async Task DeleteModelCommand_WithNonActiveModelAndDeclinedConfirmation_CancelsWithoutDeleting()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");

        var otherModel = new ModelId("kokoro", "voice-b");
        _repo.AppConfig.ActiveModel = otherModel;
        _engineProvider.CurrentModel = otherModel;

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeWithInputAsync(command, "n\n", "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Are you sure you want to delete model 'kokoro/voice-a'?", output, StringComparison.Ordinal);
        Assert.Contains("Deletion cancelled.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Successfully deleted", output, StringComparison.Ordinal);
        Assert.True(File.Exists(modelFilePath));
    }

    /* Verifies DeleteModelCommand deletes a non-active model when confirming interactively */
    [Fact]
    public async Task DeleteModelCommand_WithNonActiveModelAndAcceptedConfirmation_DeletesFiles()
    {
        // Arrange
        ModelMetadata model = CreateModel("kokoro", "voice-a", fileNames: "model.onnx");
        _registry.Models.Add(model);
        string modelFilePath = CreateModelFile(model.Id, "model.onnx");

        var otherModel = new ModelId("kokoro", "voice-b");
        _repo.AppConfig.ActiveModel = otherModel;
        _engineProvider.CurrentModel = otherModel;

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeWithInputAsync(command, "y\n", "kokoro/voice-a");

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Are you sure you want to delete model 'kokoro/voice-a'?", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion cancelled.", output, StringComparison.Ordinal);
        Assert.Contains("Successfully deleted model: kokoro/voice-a", output, StringComparison.Ordinal);
        Assert.False(File.Exists(modelFilePath));
        Assert.Equal(otherModel, _engineProvider.CurrentModel);
    }

    /* Verifies DeleteModelCommand returns exit code 1 and prints the failure message when DeleteModel fails */
    [Fact]
    public async Task DeleteModelCommand_WhenDeleteModelFails_ReturnsOneAndPrintsErrorMessage()
    {
        // Arrange: two downloaded models sharing the same file cause DeleteModel to skip deletion and fail
        ModelMetadata modelA = CreateModel("kokoro", "voice-a", fileNames: "shared.bin");
        ModelMetadata modelB = CreateModel("kokoro", "voice-b", fileNames: "shared.bin");
        _registry.Models.Add(modelA);
        _registry.Models.Add(modelB);
        string sharedPath = CreateModelFile(modelA.Id, "shared.bin");

        using ServiceProvider services = BuildServices();
        Command command = DeleteModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/voice-a", "--skip");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("Failed to delete model files: No files found for model 'kokoro/voice-a'.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Successfully deleted", output, StringComparison.Ordinal);
        Assert.True(File.Exists(sharedPath));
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

    /* Verifies DownloadModelCommand configures the expected command name, description, and model argument */
    [Fact]
    public void DownloadModelCommand_Build_ConfiguresExpectedMetadata()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = DownloadModelCommand.Build(services);

        // Assert
        Assert.Equal("download", command.Name);
        Assert.Equal("Downloads the selected model files.", command.Description);
        Argument modelArg = Assert.Single(command.Arguments);
        Assert.Equal("model", modelArg.Name);
        Assert.Equal("The name of the model to download.", modelArg.Description);
    }

    /* Verifies DownloadModelCommand returns exit code 1 and lists supported models without calling the downloader */
    [Fact]
    public async Task DownloadModelCommand_WithUnknownModel_ReturnsOne()
    {
        // Arrange
        _registry.Models.Add(CreateModel("kokoro", "voice-a", fileNames: "a.bin"));
        _registry.Models.Add(CreateModel("piper", "voice-b", fileNames: "b.onnx"));
        using ServiceProvider services = BuildServices();
        Command command = DownloadModelCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command, "kokoro/missing");

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Equal(0, _downloader.CallCount);
        Assert.Contains("Unknown model", output, StringComparison.Ordinal);
        Assert.Contains("Supported models: kokoro/voice-a, piper/voice-b", output, StringComparison.Ordinal);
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

    /* Verifies DownloadModelCommand prints info text, invokes the downloader, and returns exit code 0 for a fresh download */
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
        Assert.Contains("Downloading model files for 'kokoro/voice-a'...", output, StringComparison.Ordinal);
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
            Assert.Contains("Downloading kokoro/voice-a", output, StringComparison.Ordinal);
            Assert.Contains(" 50%", output, StringComparison.Ordinal);
            Assert.DoesNotContain("100%", output, StringComparison.Ordinal);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    /* Verifies ListModelsCommand configures the expected command name and description */
    [Fact]
    public void ListModelsCommand_Build_ConfiguresExpectedNameAndDescription()
    {
        // Arrange
        using ServiceProvider services = BuildServices();

        // Act
        Command command = ListModelsCommand.Build(services);

        // Assert
        Assert.Equal("list", command.Name);
        Assert.Equal("Lists all supported models and download status.", command.Description);
    }

    /* Verifies ListModelsCommand prints a warning with engine install hint and returns exit code 0 when no engines are installed */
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
        Assert.Contains(
            "Install an engine by placing its folder (with an engine.json) in the Moon-TTS engines folder.",
            output,
            StringComparison.Ordinal);
    }

    /* Verifies ListModelsCommand renders headers, resource stats, fallbacks, download status, and active status accurately */
    [Fact]
    public async Task ListModelsCommand_WithAvailableModels_PrintsTableAndReturnsZero()
    {
        // Arrange
        ModelMetadata activeModel = CreateModel("kokoro", "voice-a", size: 120, ramUsage: 256, cpuUsage: "Low", "a.bin");
        ModelMetadata missingStatsModel = CreateModel("piper", "voice-b", size: null, ramUsage: null, cpuUsage: "   ", "b.onnx");
        ModelMetadata downloadedInactiveModel = CreateModel("espeak", "voice-c", size: 50, ramUsage: 64, cpuUsage: "Medium", "c.bin");
        _registry.Models.Add(activeModel);
        _registry.Models.Add(missingStatsModel);
        _registry.Models.Add(downloadedInactiveModel);
        CreateModelFile(activeModel.Id, "a.bin");
        CreateModelFile(downloadedInactiveModel.Id, "c.bin");
        _repo.AppConfig.ActiveModel = activeModel.Id;

        using ServiceProvider services = BuildServices();
        Command command = ListModelsCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("Supported TTS Models", output, StringComparison.Ordinal);
        Assert.Contains("Model Key", output, StringComparison.Ordinal);
        Assert.Contains("Display Name", output, StringComparison.Ordinal);
        Assert.Contains("Size", output, StringComparison.Ordinal);
        Assert.Contains("RAM", output, StringComparison.Ordinal);
        Assert.Contains("CPU", output, StringComparison.Ordinal);
        Assert.Contains("Downloaded", output, StringComparison.Ordinal);
        Assert.Contains("Status", output, StringComparison.Ordinal);

        Assert.Equal(
            new[] { "kokoro/voice-a", "kokoro:voice-a", "120 MB", "256 MB", "Low", "Yes", "ACTIVE" },
            ParseTableRow(output, "kokoro/voice-a"));
        Assert.Equal(
            new[] { "piper/voice-b", "piper:voice-b", "-", "-", "-", "No", "-" },
            ParseTableRow(output, "piper/voice-b"));
        Assert.Equal(
            new[] { "espeak/voice-c", "espeak:voice-c", "50 MB", "64 MB", "Medium", "Yes", "-" },
            ParseTableRow(output, "espeak/voice-c"));
    }

    /* Verifies ListModelsCommand remains read-only and does not mark an undownloaded active model as ACTIVE */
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
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(model.Id, _repo.AppConfig.ActiveModel);
        Assert.Equal(0, appConfigChangedCount);
        Assert.DoesNotContain("ACTIVE", output, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "kokoro/voice-a", "kokoro:voice-a", "-", "-", "-", "No", "-" },
            ParseTableRow(output, "kokoro/voice-a"));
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

    /* Verifies DaemonStatusCommand exits with code 1 when the daemon is not running */
    [Fact]
    public async Task DaemonStatusCommand_WhenStopped_ReturnsOne()
    {
        // Arrange
        using ServiceProvider services = BuildServices();
        Command command = DaemonStatusCommand.Build(services);

        // Act
        (int exitCode, string output) = await InvokeAndCaptureOutputAsync(command);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("STOPPED", output, StringComparison.Ordinal);
    }

    /* Verifies ListVoicesCommand and SetVoiceCommand use cached voices.json without spawning a worker */
    [Fact]
    public async Task VoiceCommands_WithCachedVoicesJson_DoNotSpawnEngineWorker()
    {
        // Arrange
        string engineDir = Path.Combine(_pathProvider.RootDirectory, "engines", "kokoro");
        Directory.CreateDirectory(engineDir);
        var modelId = new ModelId("kokoro", "v1");
        var model = CreateModel("kokoro", "v1", fileNames: "model.onnx");
        var descriptor = new EngineDescriptor("kokoro", "Kokoro", engineDir, "worker", new[] { model });
        _registry.Engines.Add(descriptor);
        _registry.Models.Add(model);
        _repo.AppConfig.ActiveModel = modelId;

        var voiceStore = new EngineVoiceStore();
        Assert.True(voiceStore.SaveVoices(descriptor, "v1", new[]
        {
            new VoiceInfo("af_heart", "Heart", "en-US"),
            new VoiceInfo("bm_george", "George", "en-GB")
        }).IsSuccess);

        using ServiceProvider services = BuildServices(new FailingSwitchTtsEngineProvider());
        Command listCmd = ListVoicesCommand.Build(services);
        Command setCmd = SetVoiceCommand.Build(services);

        // Act
        (int setCode, string setOut) = await InvokeAndCaptureOutputAsync(setCmd, "bm_george");
        (int listCode, string listOut) = await InvokeAndCaptureOutputAsync(listCmd);

        // Assert
        Assert.Equal(0, setCode);
        Assert.Contains("bm_george", setOut, StringComparison.Ordinal);
        Assert.Equal("bm_george", _repo.GetEngineConfig(modelId).VoiceId);
        Assert.Equal(0, listCode);
        Assert.Contains("bm_george", listOut, StringComparison.Ordinal);
        Assert.Contains("ACTIVE", listOut, StringComparison.Ordinal);
    }

    /* Verifies PlayCommand reads redirected stdin when text argument is omitted and passes EnablePlayback=false for -o when outputs are disabled */
    [Fact]
    public async Task PlayCommand_WithRedirectedStdinAndDisabledOutputs_ExportsWav()
    {
        // Arrange
        _repo.AppConfig.EnablePrimaryPlayback = false;
        _repo.AppConfig.EnableMonitorPlayback = false;
        using ServiceProvider services = BuildServices();
        Command command = PlayCommand.Build(services);

        // Act
        string exportPath = Path.Combine(_pathProvider.RootDirectory, "out.wav");
        (int exitCode, _) = await InvokeWithInputAsync(command, "Piped hello", "-", "-o", exportPath);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal("Piped hello", _pipeline.LastSpeakText);
        Assert.NotNull(_pipeline.LastSpeakOptions);
        Assert.False(_pipeline.LastSpeakOptions.EnablePlayback);
        Assert.Equal(exportPath, _pipeline.LastSpeakOptions.ExportPath);
    }

    /* Verifies Terminal.Error routes errors strictly to stderr and respects redirected stdout for untruncated tables */
    [Fact]
    public void Terminal_ErrorWritesToStderr_AndRedirectedTableDoesNotTruncateLongId()
    {
        // Arrange
        string longId = "alsa_output.usb-VeryLongDeviceIdentifierForPipedConsumers_001-analog-stereo";
        TextWriter originalOut = Console.Out;
        TextWriter originalErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            // Act
            Terminal.Error("boom error");
            Terminal.Table("Devices", ["Name", "Device ID"], [["Speaker", longId]]);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        // Assert
        Assert.Contains("boom error", errWriter.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("boom error", outWriter.ToString(), StringComparison.Ordinal);
        Assert.Contains(longId, outWriter.ToString(), StringComparison.Ordinal);
    }

    /* Verifies DaemonServer surfaces SetEngineAsync failures in its IPC response instead of continuing silently */
    [Fact]
    public async Task DaemonServer_WhenEngineSwitchFails_WritesFailureResponse()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = new ModelId("kokoro", "v1");
        var server = new DaemonServer(
            new FailingSwitchTtsEngineProvider(),
            new DictionaryManager(_repo),
            _settingsManager,
            _pathProvider);
        using var stream = new MemoryStream();
        var request = new DaemonRequest { Action = DaemonIpcProtocol.ActionSynthesize, Text = "Hello" };

        // Act
        await server.HandleSynthesizeAsync(stream, request, CancellationToken.None);
        stream.Position = 0;
        var (opcode, payload) = await DaemonIpcProtocol.ReadFrameAsync(stream);
        var response = System.Text.Json.JsonSerializer.Deserialize(payload, MoonTTS.Infrastructure.Persistence.AppJsonContext.Default.DaemonResponse);

        // Assert
        Assert.Equal(DaemonOpcode.Response, opcode);
        Assert.NotNull(response);
        Assert.False(response.Success);
        Assert.Equal("Engine initialization failed.", response.ErrorMessage);
    }

    /* Builds an isolated DI container for CLI command tests */
    private ServiceProvider BuildServices(ITtsEngineProvider? engineProviderOverride = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfigurationRepository>(_repo);
        services.AddSingleton<IPathProvider>(_pathProvider);
        services.AddSingleton(_settingsManager);
        services.AddSingleton<IModelRegistry>(_registry);
        services.AddSingleton<EngineVoiceStore>();
        services.AddSingleton<IModelDownloader>(_downloader);
        services.AddSingleton(_downloadManager);
        services.AddSingleton(engineProviderOverride ?? _engineProvider);
        services.AddSingleton<IAudioPlayer>(_audioPlayer);
        services.AddSingleton<ISpeechPipeline>(_pipeline);
        services.AddSingleton<DaemonClient>();
        return services.BuildServiceProvider();
    }

    /* Executes a System.CommandLine command while capturing Console.Out and Console.Error and restoring both */
    private static async Task<(int ExitCode, string Output)> InvokeAndCaptureOutputAsync(Command command, params string[] args)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalErr = Console.Error;
        using var writer = new StringWriter();
        Console.SetOut(writer);
        Console.SetError(writer);
        try
        {
            int exitCode = await command.Parse(args).InvokeAsync();
            return (exitCode, writer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    /* Executes a System.CommandLine command with redirected Console.In and Console.Out, restoring both unconditionally */
    private static async Task<(int ExitCode, string Output)> InvokeWithInputAsync(Command command, string stdinInput, params string[] args)
    {
        TextReader originalIn = Console.In;
        using var reader = new StringReader(stdinInput);
        Console.SetIn(reader);
        try
        {
            return await InvokeAndCaptureOutputAsync(command, args);
        }
        finally
        {
            Console.SetIn(originalIn);
        }
    }

    /* Parses the trimmed cell values for a specific row from Terminal.Table output using its dashed divider line */
    private static string[] ParseTableRow(string output, string modelKey)
    {
        string[] lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        string divider = lines.First(line => line.StartsWith("---", StringComparison.Ordinal));
        string row = lines.First(line => line.StartsWith(modelKey, StringComparison.Ordinal));

        var cells = new List<string>();
        int index = 0;
        while (index < divider.Length)
        {
            while (index < divider.Length && divider[index] == ' ')
                index++;
            if (index >= divider.Length)
                break;

            int start = index;
            while (index < divider.Length && divider[index] == '-')
                index++;

            int length = Math.Min(index - start, Math.Max(0, row.Length - start));
            cells.Add(start < row.Length ? row.Substring(start, length).Trim() : string.Empty);
        }

        return cells.ToArray();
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

    /* Minimal IConfigurationRepository stub returning failure from SaveAppConfig */
    private sealed class FailingSaveConfigurationRepository : IConfigurationRepository
    {
        private readonly Dictionary<ModelId, EngineConfig> _engines = new();

        /* Initializes repository with a custom models directory */
        public FailingSaveConfigurationRepository(string modelsDir)
        {
            AppConfig = new AppConfig { CustomModelsDirectory = modelsDir };
        }

        public AppConfig AppConfig { get; }
        public IReadOnlyList<DictionaryEntry> DictionaryEntries { get; } = Array.Empty<DictionaryEntry>();
        public ProfileDataStore ProfileData { get; } = new();
        public IReadOnlyList<HotkeyEntry> Hotkeys { get; } = Array.Empty<HotkeyEntry>();
        public IReadOnlyList<HistoryEntry> HistoryEntries { get; } = Array.Empty<HistoryEntry>();

        public event Action? AppConfigChanged { add { } remove { } }
        public event Action? EngineConfigChanged { add { } remove { } }
        public event Action? DictionaryChanged { add { } remove { } }
        public event Action? ProfilesChanged { add { } remove { } }
        public event Action? HotkeysChanged { add { } remove { } }
        public event Action? HistoryChanged { add { } remove { } }

        public void LoadAll() { }
        public Result SaveAppConfig(AppConfig config) => Result.Failure("Disk full.");
        public EngineConfig GetEngineConfig(ModelId model) => _engines.TryGetValue(model, out var c) ? c.Clone() : new EngineConfig();
        public Result SaveEngineConfig(ModelId model, EngineConfig config) { _engines[model] = config.Clone(); return Result.Success(); }
        public Result SaveDictionary(IReadOnlyList<DictionaryEntry> entries) => Result.Success();
        public Result SaveProfileData(ProfileDataStore profile) => Result.Success();
        public Result SetActiveProfile(string profileName) => Result.Success();
        public Result SaveHotkeys(IReadOnlyList<HotkeyEntry> entries) => Result.Success();
        public Result SaveHistory(IReadOnlyList<HistoryEntry> entries) => Result.Success();
    }
}
