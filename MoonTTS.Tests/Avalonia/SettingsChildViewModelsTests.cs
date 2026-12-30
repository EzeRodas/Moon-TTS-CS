using Avalonia.Styling;
using MoonTTS.Avalonia.Services;
using MoonTTS.Avalonia.ViewModels.Settings;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - SettingsChildViewModelsTests (Class)
            - FakeOsShellService (Class)
            - FakeThemeService (Class)
            - Dispose() : void
            - OsShellService_OpenDirectory_RejectsEmptyOrWhitespacePath()
            - ThemeService_ResolveVariant_MapsPreferencesToExpectedVariants()
            - GeneralSettingsViewModel_LoadApplyAndAlwaysOnTop_DelegatesCleanly()
            - GeneralSettingsViewModel_ThemeLoadPreservesSystemUntilToggled_AndPersistsManualOverride()
            - GeneralSettingsViewModel_ThemeLoad_ExplicitModesOverrideSystemDefault()
            - GeneralSettingsViewModel_OpenLogsFolderCommand_DelegatesAndReportsFailure()
            - AudioSettingsViewModel_LoadApplyAndSyncLiveOutputs_RespectsEnableToggles()
            - EngineSettingsViewModel_DownloadStateAndUnloadBeforeDelete_UpdatesSelection()
            - EngineSettingsViewModel_SwitchModelFailure_RevertsAndReportsError()
*/

/* Unit tests for OsShellService and the decomposed General, Audio, and Engine settings ViewModels */
public sealed class SettingsChildViewModelsTests : IDisposable
{
    private readonly InMemoryConfigurationRepository _repo = new();
    private readonly TestPathProvider _pathProvider = new();
    private readonly FakeModelRegistry _registry = new();
    private readonly FakeModelDownloader _downloader = new();
    private readonly FakeAudioPlayer _audioPlayer = new();
    private readonly FakeTtsEngineProvider _engineProvider = new();

    /* Cleans up the isolated temp root directory */
    public void Dispose() => _pathProvider.Dispose();

    /* Test double recording directory launch requests without touching the host OS shell */
    private sealed class FakeOsShellService : IOsShellService
    {
        public string? LastOpenedPath { get; private set; }
        public Result ResultToReturn { get; set; } = Result.Success();

        public Result OpenDirectory(string directoryPath)
        {
            LastOpenedPath = directoryPath;
            return ResultToReturn;
        }
    }

    /* Test double recording theme inspection and switches without requiring an Avalonia Application instance */
    private sealed class FakeThemeService : IThemeService
    {
        public bool IsDarkTheme { get; set; }
        public List<string?> AppliedThemes { get; } = new();

        public void ApplyTheme(string? themeMode)
        {
            AppliedThemes.Add(themeMode);
            if (string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase))
                IsDarkTheme = true;
            else if (string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase))
                IsDarkTheme = false;
        }
    }

    /* Verifies ThemeService.ResolveVariant maps Light, Dark, System, and invalid values cleanly */
    [Theory]
    [InlineData("Dark", "Dark")]
    [InlineData("dark", "Dark")]
    [InlineData("Light", "Light")]
    [InlineData("light", "Light")]
    [InlineData("System", "Default")]
    [InlineData("", "Default")]
    [InlineData(null, "Default")]
    [InlineData("unknown", "Default")]
    public void ThemeService_ResolveVariant_MapsPreferencesToExpectedVariants(string? input, string expectedKey)
    {
        ThemeVariant resolved = ThemeService.ResolveVariant(input);
        ThemeVariant expected = expectedKey switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };

        Assert.Equal(expected, resolved);
    }

    /* Verifies OsShellService rejects empty or whitespace paths cleanly with Result.Failure */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void OsShellService_OpenDirectory_RejectsEmptyOrWhitespacePath(string path)
    {
        var service = new OsShellService();
        var result = service.OpenDirectory(path);
        Assert.True(result.IsFailure);
    }

    /* Verifies GeneralSettingsViewModel hydrates/applies AppConfig and suppresses side effects while loading */
    [Fact]
    public void GeneralSettingsViewModel_LoadApplyAndAlwaysOnTop_DelegatesCleanly()
    {
        bool isLoading = true;
        int autoSaveCalls = 0;
        var vm = new GeneralSettingsViewModel(
            windowService: null,
            osShellService: new FakeOsShellService(),
            autoSave: () => autoSaveCalls++,
            showStatus: _ => { },
            isLoading: () => isLoading);

        var source = new AppConfig
        {
            DefaultMonitor = 2,
            AlwaysOnTop = false,
            OpenOnStartup = true,
            HideOnSynth = true,
            QueueSpeech = true,
            RememberPosition = true,
            CreateMicOnStartup = true,
            Language = "en"
        };

        vm.Load(source);
        Assert.Equal(0, autoSaveCalls);
        Assert.Equal(2, vm.SelectedMonitorIndex);
        Assert.False(vm.AlwaysOnTop);
        Assert.True(vm.OpenOnStartup);
        Assert.True(vm.HideOnSynth);
        Assert.True(vm.QueueSpeech);
        Assert.True(vm.RememberPosition);
        Assert.True(vm.CreateMicOnStartup);

        isLoading = false;
        vm.QueueSpeech = false;
        vm.AlwaysOnTop = true;
        Assert.True(autoSaveCalls >= 2);

        var target = new AppConfig();
        vm.ApplyTo(target);
        Assert.Equal(2, target.DefaultMonitor);
        Assert.True(target.AlwaysOnTop);
        Assert.False(target.QueueSpeech);
        Assert.True(target.RememberPosition);
        Assert.Equal("en", target.Language);
    }

    /* Verifies GeneralSettingsViewModel keeps System theme until toggled, then applies and persists Light/Dark */
    [Fact]
    public void GeneralSettingsViewModel_ThemeLoadPreservesSystemUntilToggled_AndPersistsManualOverride()
    {
        bool isLoading = true;
        int autoSaveCalls = 0;
        var fakeTheme = new FakeThemeService { IsDarkTheme = true };
        var vm = new GeneralSettingsViewModel(
            windowService: null,
            osShellService: new FakeOsShellService(),
            autoSave: () => autoSaveCalls++,
            showStatus: _ => { },
            isLoading: () => isLoading,
            themeService: fakeTheme);

        vm.Load(new AppConfig { Theme = "System" });
        Assert.True(vm.IsDarkTheme);
        Assert.Empty(fakeTheme.AppliedThemes);
        Assert.Equal(0, autoSaveCalls);

        /* Editing an unrelated setting must not overwrite "System" */
        isLoading = false;
        vm.QueueSpeech = true;
        var unchangedThemeTarget = new AppConfig();
        vm.ApplyTo(unchangedThemeTarget);
        Assert.Equal("System", unchangedThemeTarget.Theme);
        Assert.Empty(fakeTheme.AppliedThemes);

        /* Toggling to Light applies and persists "Light" */
        vm.IsDarkTheme = false;
        var lightTarget = new AppConfig();
        vm.ApplyTo(lightTarget);
        Assert.Equal("Light", lightTarget.Theme);
        Assert.Equal(new string?[] { "Light" }, fakeTheme.AppliedThemes);

        /* Toggling back to Dark applies and persists "Dark" */
        vm.IsDarkTheme = true;
        var darkTarget = new AppConfig();
        vm.ApplyTo(darkTarget);
        Assert.Equal("Dark", darkTarget.Theme);
        Assert.Equal(new string?[] { "Light", "Dark" }, fakeTheme.AppliedThemes);
        Assert.True(autoSaveCalls >= 3);
    }

    /* Verifies explicit Light and Dark config values take precedence over the active system theme on Load */
    [Theory]
    [InlineData("Light", true, false, "Light")]
    [InlineData("Dark", false, true, "Dark")]
    public void GeneralSettingsViewModel_ThemeLoad_ExplicitModesOverrideSystemDefault(
        string savedTheme,
        bool systemIsDark,
        bool expectedToggle,
        string expectedApplied)
    {
        var fakeTheme = new FakeThemeService { IsDarkTheme = systemIsDark };
        var vm = new GeneralSettingsViewModel(
            windowService: null,
            osShellService: new FakeOsShellService(),
            autoSave: () => { },
            showStatus: _ => { },
            isLoading: () => true,
            themeService: fakeTheme);

        vm.Load(new AppConfig { Theme = savedTheme });

        Assert.Equal(expectedToggle, vm.IsDarkTheme);
        var target = new AppConfig();
        vm.ApplyTo(target);
        Assert.Equal(expectedApplied, target.Theme);
    }

    /* Verifies GeneralSettingsViewModel.OpenLogsFolderCommand delegates to IOsShellService and surfaces errors */
    [Fact]
    public void GeneralSettingsViewModel_OpenLogsFolderCommand_DelegatesAndReportsFailure()
    {
        var fakeShell = new FakeOsShellService
        {
            ResultToReturn = Result.Failure("xdg-open missing")
        };
        var statuses = new List<string>();
        var vm = new GeneralSettingsViewModel(
            windowService: null,
            osShellService: fakeShell,
            autoSave: () => { },
            showStatus: msg => statuses.Add(msg),
            isLoading: () => false);

        vm.OpenLogsFolderCommand.Execute(null);

        Assert.False(string.IsNullOrWhiteSpace(fakeShell.LastOpenedPath));
        Assert.Contains("xdg-open missing", statuses);
    }

    /* Verifies AudioSettingsViewModel respects channel enable toggles when syncing live outputs */
    [Fact]
    public void AudioSettingsViewModel_LoadApplyAndSyncLiveOutputs_RespectsEnableToggles()
    {
        bool isLoading = false;
        int autoSaveCalls = 0;
        using var vm = new AudioSettingsViewModel(
            settingsManager: new SettingsManager(_repo, _pathProvider),
            audioPlayer: _audioPlayer,
            autoSave: () => autoSaveCalls++,
            isLoading: () => isLoading,
            runWhileLoading: action =>
            {
                bool prev = isLoading;
                isLoading = true;
                try { action(); }
                finally { isLoading = prev; }
            });

        vm.AvailableOutputDevices.Add(new AudioDeviceInfo { DeviceId = "dev-1", DeviceName = "Speakers" });
        vm.AvailableOutputDevices.Add(new AudioDeviceInfo { DeviceId = "dev-2", DeviceName = "Headphones" });

        var config = new AppConfig
        {
            EnablePrimaryPlayback = false,
            PrimaryAudioDeviceId = "dev-1",
            PrimaryVolume = 60,
            EnableMonitorPlayback = true,
            MonitorAudioDeviceId = "dev-2",
            MonitorVolume = 35
        };

        isLoading = true;
        vm.Load(config);
        isLoading = false;

        Assert.Equal("-1", vm.AvailableOutputDevices[0].DeviceId);
        Assert.Equal("dev-1", vm.SelectedPrimaryDevice?.DeviceId);
        Assert.Equal("dev-2", vm.SelectedMonitorDevice?.DeviceId);

        var applied = new AppConfig();
        vm.ApplyTo(applied);
        vm.SyncLiveOutputs(applied);

        Assert.False(applied.EnablePrimaryPlayback);
        Assert.Equal("dev-1", applied.PrimaryAudioDeviceId);
        Assert.Equal(60, applied.PrimaryVolume);
        Assert.True(applied.EnableMonitorPlayback);
        Assert.Equal("dev-2", applied.MonitorAudioDeviceId);
        Assert.Equal(35, applied.MonitorVolume);
        Assert.Null(_audioPlayer.LastPrimaryDeviceId);
        Assert.Equal("dev-2", _audioPlayer.LastMonitorDeviceId);
        Assert.Equal(60, _audioPlayer.LastPrimaryVolume);
        Assert.Equal(35, _audioPlayer.LastMonitorVolume);
    }

    /* Verifies EngineSettingsViewModel tracks download state and unloads the active model before deletion */
    [Fact]
    public async Task EngineSettingsViewModel_DownloadStateAndUnloadBeforeDelete_UpdatesSelection()
    {
        var modelId = new ModelId("kokoro", "v1");
        string modelsDir = Path.Combine(_pathProvider.RootDirectory, "models");
        _repo.AppConfig.CustomModelsDirectory = modelsDir;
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
        bool isLoading = false;

        using var vm = new EngineSettingsViewModel(
            settings,
            download,
            _engineProvider,
            autoSave: () => { },
            showStatus: _ => { },
            clearStatus: () => { },
            navigateToEngineManagement: () => { },
            isLoading: () => isLoading,
            runWhileLoading: action =>
            {
                bool prev = isLoading;
                isLoading = true;
                try { action(); }
                finally { isLoading = prev; }
            });

        isLoading = true;
        vm.LoadTtsEngines();
        vm.SelectedModel = vm.AvailableModels.First(m => m.Id == modelId);
        vm.AvailableVoices.Add(new VoiceInfo("af_heart", "Heart", "en-US"));
        isLoading = false;

        await vm.EnsureModelUnloadedBeforeDeleteAsync(modelId);

        Assert.True(vm.SelectedModel?.IsUnselected);
        Assert.Empty(vm.AvailableVoices);
        Assert.Equal(ModelId.Unselected, _engineProvider.CurrentModel);

        vm.UpdateAvailableModelDownloadState(modelId, isDownloaded: false);
        Assert.False(vm.AvailableModels.First(m => m.Id == modelId).IsDownloaded);
    }

    /* Verifies EngineSettingsViewModel surfaces an error and reverts selection when SwitchModelAsync fails */
    [Fact]
    public async Task EngineSettingsViewModel_SwitchModelFailure_RevertsAndReportsError()
    {
        var modelId = new ModelId("kokoro", "broken");
        string modelsDir = Path.Combine(_pathProvider.RootDirectory, "models");
        _repo.AppConfig.CustomModelsDirectory = modelsDir;
        string engineDir = Path.Combine(modelsDir, "kokoro");
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, "model.onnx"), "stub");

        var model = new ModelMetadata(
            modelId,
            "Broken Model",
            new Dictionary<string, string> { ["model.onnx"] = "https://example.com/model.onnx" });
        _registry.Models.Add(model);
        _registry.Engines.Add(new EngineDescriptor("kokoro", "Kokoro", _pathProvider.RootDirectory, "worker", new[] { model }));

        var failingProvider = new FailingTtsEngineProvider("worker crashed");

        var settings = new SettingsManager(_repo, _pathProvider);
        var download = new DownloadManager(_registry, _downloader, settings);
        var statuses = new List<string>();
        bool isLoading = false;

        using var vm = new EngineSettingsViewModel(
            settings,
            download,
            failingProvider,
            autoSave: () => { },
            showStatus: msg => statuses.Add(msg),
            clearStatus: () => { },
            navigateToEngineManagement: () => { },
            isLoading: () => isLoading,
            runWhileLoading: action =>
            {
                bool prev = isLoading;
                isLoading = true;
                try { action(); }
                finally { isLoading = prev; }
            });

        isLoading = true;
        vm.LoadTtsEngines();
        vm.SelectedModel = vm.AvailableModels.First(m => m.IsUnselected);
        isLoading = false;

        vm.SelectedModel = vm.AvailableModels.First(m => m.Id == modelId);
        await Task.Delay(80);

        Assert.Contains("worker crashed", statuses);
        Assert.True(vm.SelectedModel?.IsUnselected);
    }

    /* Local provider double that returns a configured failure when switching models */
    private sealed class FailingTtsEngineProvider(string errorMessage) : MoonTTS.Domain.Interfaces.ITtsEngineProvider
    {
        public MoonTTS.Domain.Interfaces.ITtsEngine CurrentEngine => new FakeTtsEngine();
        public ModelId CurrentModel => ModelId.Unselected;
        public event Action? OnEngineChanged { add { } remove { } }
        public Task<MoonTTS.Domain.Interfaces.ITtsEngine> GetEngineAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<MoonTTS.Domain.Interfaces.ITtsEngine>(new FakeTtsEngine());
        public Task<Result> SetEngineAsync(ModelId modelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure(errorMessage));
        public Task<Result> SwitchModelAsync(ModelId modelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure(errorMessage));
        public Task<Result> ReloadFromSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());
    }
}
