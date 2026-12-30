using Microsoft.Extensions.DependencyInjection;
using MoonTTS.Avalonia.Services;
using MoonTTS.Avalonia.ViewModels;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - Wave5AvaloniaTests (Class)
            - Dispose() : void
            - TransientStatusBanner_ShowSupersedeAndClear_WorksAsExpected()
            - MainViewModel_DismissStatusCommand_ClearsStatusMessage()
            - SettingsViewModel_AutoSaveAndFlush_PersistsClonedAppAndEngineConfigs()
            - SettingsViewModel_SelectingUnavailableModel_ShowsHintWithoutForcingViewSwitch()
            - ServiceCollectionExtensions_AddMoonTtsCoreServices_RegistersCoreSingletons()
*/

/* Focused unit tests covering Wave 5 status banner, ViewModel cloning/a11y fixes, and shared DI registration */
public sealed class Wave5AvaloniaTests : IDisposable
{
    private readonly InMemoryConfigurationRepository _repo = new();
    private readonly TestPathProvider _pathProvider = new();
    private readonly FakeModelRegistry _registry = new();
    private readonly FakeModelDownloader _downloader = new();
    private readonly FakeAudioPlayer _audioPlayer = new();
    private readonly FakeTtsEngineProvider _engineProvider = new();

    /* Cleans up the isolated temp root directory */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies TransientStatusBanner displays messages, cancels superseded timers, and clears immediately */
    [Fact]
    public async Task TransientStatusBanner_ShowSupersedeAndClear_WorksAsExpected()
    {
        // Arrange
        var observed = new List<string?>();
        using var banner = new TransientStatusBanner(msg => observed.Add(msg), durationMs: 120);

        // Act
        banner.Show("first");
        banner.Show("second");
        await Task.Delay(50);
        banner.Clear();
        await Task.Delay(150);

        // Assert
        Assert.Equal(new string?[] { "first", "second", null }, observed);
    }

    /* Verifies MainViewModel.DismissStatusCommand clears an active error popup immediately */
    [Fact]
    public async Task MainViewModel_DismissStatusCommand_ClearsStatusMessage()
    {
        // Arrange
        var pipeline = new FakeSpeechPipeline
        {
            OnSpeakAsync = (_, _, _) => Task.FromResult(
                MoonTTS.Domain.Common.Result<SpeechResult>.Failure(SpeechPipeline.NoModelSelectedMessage))
        };
        var vm = new MainViewModel(pipeline, windowService: null, historyManager: null)
        {
            TextToSpeak = "Hello"
        };

        // Act
        await vm.PlayCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrEmpty(vm.StatusMessage));
        vm.DismissStatusCommand.Execute(null);

        // Assert
        Assert.Null(vm.StatusMessage);
    }

    /* Verifies SettingsViewModel.AutoSave + FlushPendingSave persists cloned AppConfig and EngineConfig snapshots */
    [Fact]
    public void SettingsViewModel_AutoSaveAndFlush_PersistsClonedAppAndEngineConfigs()
    {
        // Arrange
        var modelId = new ModelId("kokoro", "v1");
        string modelsDir = Path.Combine(_pathProvider.RootDirectory, "models");
        _repo.AppConfig.CustomModelsDirectory = modelsDir;
        _repo.AppConfig.ActiveModel = modelId;
        string engineDir = Path.Combine(modelsDir, "kokoro");
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, "model.onnx"), "stub");

        var model = new ModelMetadata(
            modelId,
            "Kokoro v1",
            new Dictionary<string, string> { ["model.onnx"] = "https://example.com/model.onnx" });
        _registry.Models.Add(model);
        _registry.Engines.Add(new EngineDescriptor("kokoro", "Kokoro", _pathProvider.RootDirectory, "worker", new[] { model }));

        var settings = new SettingsManager(_repo, _pathProvider);
        var download = new DownloadManager(_registry, _downloader, settings);
        using var vm = new SettingsViewModel(
            settings,
            _audioPlayer,
            windowService: null!,
            download,
            engineProvider: _engineProvider);

        // Act
        vm.Audio.PrimaryVolume = 42;
        vm.Engine.SpeechSpeed = 1.4f;
        vm.Engine.SelectedVoice = new VoiceInfo("af_bella", "Bella", "en-US");
        vm.FlushPendingSave();

        // Assert
        Assert.Equal(42, _repo.AppConfig.PrimaryVolume);
        var savedEngine = _repo.GetEngineConfig(modelId);
        Assert.Equal(1.4f, savedEngine.Speed);
        Assert.Equal("af_bella", savedEngine.VoiceId);
    }

    /* Verifies highlighting an uninstalled model shows a hint instead of hijacking keyboard focus, while explicit activation navigates */
    [Fact]
    public async Task SettingsViewModel_SelectingUnavailableModel_ShowsHintWithoutForcingViewSwitch()
    {
        // Arrange
        var uninstalled = new ModelMetadata(
            new ModelId("kokoro", "missing"),
            "Missing Model",
            new Dictionary<string, string> { ["missing.onnx"] = "https://example.com/missing.onnx" });
        _registry.Models.Add(uninstalled);
        _registry.Engines.Add(new EngineDescriptor("kokoro", "Kokoro", _pathProvider.RootDirectory, "worker", new[] { uninstalled }));
        _repo.AppConfig.CustomModelsDirectory = Path.Combine(_pathProvider.RootDirectory, "models");

        var settings = new SettingsManager(_repo, _pathProvider);
        var download = new DownloadManager(_registry, _downloader, settings);
        using var vm = new SettingsViewModel(
            settings,
            _audioPlayer,
            windowService: null!,
            download,
            engineProvider: _engineProvider);

        // Act: simulate arrow-key highlight over uninstalled item
        vm.Engine.SelectedModel = vm.Engine.AvailableModels.First(m => m.Id == uninstalled.Id);

        // Assert: stays in Quick view and surfaces status hint
        Assert.False(vm.IsAdvancedView);
        Assert.False(string.IsNullOrEmpty(vm.ModelStatusMessage));

        // Act: simulate explicit activation (click / Enter)
        vm.Engine.ActivateUnavailableModel();
        await Task.Delay(50);

        // Assert: now switches to Engine Management
        Assert.True(vm.IsAdvancedView);
        Assert.Equal(AdvancedTab.EngineManagement, vm.SelectedTab);
    }

    /* Verifies AddMoonTtsCoreServices registers the shared DI service graph cleanly */
    [Fact]
    public void ServiceCollectionExtensions_AddMoonTtsCoreServices_RegistersCoreSingletons()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddMoonTtsCoreServices();
        var descriptors = services.ToList();

        // Assert
        Assert.Contains(descriptors, d => d.ServiceType == typeof(IPathProvider) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(IConfigurationRepository) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(SettingsManager) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(IAudioPlayer) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(ISpeechPipeline) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(ITtsEngineProvider) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(TtsEngineProvider) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(descriptors, d => d.ServiceType == typeof(HotkeyManager) && d.Lifetime == ServiceLifetime.Singleton);
    }
}
