using MoonTTS.Core.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - SettingsManagerTests (Class)
            - SaveAppConfig_WithValidConfig_PersistsToRepoAndFiresSettingsChanged()
            - SaveEngineConfig_WithValidConfig_PersistsToRepoAndFiresSettingsChanged()
            - GetEngineConfig_WhenUnconfigured_ReturnsDefaultConfig()
            - GetEngineConfig_WhenConfiguredForMultipleModels_ReturnsIsolatedConfigs()
            - ReloadAppConfig_WhenCalled_CallsRepoLoadAllAndFiresSettingsChanged()
            - TryGetModelsDirectory_WhenCustomDirectorySet_ReturnsCustomDirectoryWithoutCallingProvider()
            - TryGetModelsDirectory_WhenCustomDirectoryNullOrWhitespace_DelegatesToPathProvider(string? customDirectory)
            - TryGetModelsDirectory_WhenPathProviderFails_PropagatesFailure()
            - GetModelsDirectory_WhenPathProviderSucceeds_CreatesDirectoryAndReturnsPath()
            - GetModelsDirectory_WhenCustomDirectorySet_CreatesCustomDirectoryAndReturnsPath()
            - GetModelsDirectory_WhenPathProviderFails_ReturnsEmptyString()
            - GetModelDirectory_WithEngineId_AppendsSanitizedEngineSubfolder(string engineId, string expectedFolder)
            - GetModelDirectory_WithUnselectedModel_AppendsDefaultFallbackSubfolder()
            - GetModelDirectory_WhenPathProviderFails_ReturnsEmptyString()
*/

/* Unit tests for SettingsManager configuration persistence, event propagation, and directory resolution */
public sealed class SettingsManagerTests : IDisposable
{
    /* In-memory repository double used for isolated settings persistence assertions */
    private readonly InMemoryConfigurationRepository _repo;

    /* Per-test temp directory path provider cleaned up on disposal */
    private readonly TestPathProvider _pathProvider;

    /* System under test */
    private readonly SettingsManager _sut;

    /* Initializes a fresh repository, temp path provider, and SettingsManager per test */
    public SettingsManagerTests()
    {
        _repo = new InMemoryConfigurationRepository();
        _pathProvider = new TestPathProvider();
        _sut = new SettingsManager(_repo, _pathProvider);
    }

    /* Cleans up the isolated temp root directory */
    public void Dispose() => _pathProvider.Dispose();

    /* Verifies SaveAppConfig persists the new config to the repository and fires SettingsChanged */
    [Fact]
    public void SaveAppConfig_WithValidConfig_PersistsToRepoAndFiresSettingsChanged()
    {
        // Arrange
        int settingsChangedCount = 0;
        _sut.SettingsChanged += () => settingsChangedCount++;
        var newConfig = new AppConfig
        {
            AlwaysOnTop = false,
            PrimaryVolume = 42,
            Language = "es",
            CustomModelsDirectory = Path.Combine(_pathProvider.RootDirectory, "custom")
        };

        // Act
        Result result = _sut.SaveAppConfig(newConfig);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotSame(newConfig, _repo.AppConfig);
        Assert.Same(_repo.AppConfig, _sut.CurrentAppConfig);
        Assert.False(_sut.CurrentAppConfig.AlwaysOnTop);
        Assert.Equal(42, _sut.CurrentAppConfig.PrimaryVolume);
        Assert.Equal("es", _sut.CurrentAppConfig.Language);
        Assert.Equal(newConfig.CustomModelsDirectory, _sut.CurrentAppConfig.CustomModelsDirectory);
        Assert.Equal(1, settingsChangedCount);
    }

    /* Verifies SaveEngineConfig persists the model config to the repository and fires SettingsChanged */
    [Fact]
    public void SaveEngineConfig_WithValidConfig_PersistsToRepoAndFiresSettingsChanged()
    {
        // Arrange
        int settingsChangedCount = 0;
        _sut.SettingsChanged += () => settingsChangedCount++;
        var model = new ModelId("kokoro", "v1");
        var engineConfig = new EngineConfig
        {
            VoiceId = "af_bella",
            Speed = 1.25f
        };

        // Act
        Result result = _sut.SaveEngineConfig(model, engineConfig);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotSame(engineConfig, _repo.GetEngineConfig(model));
        Assert.NotSame(engineConfig, _sut.GetEngineConfig(model));
        Assert.Equal("af_bella", _sut.GetEngineConfig(model).VoiceId);
        Assert.Equal(1.25f, _sut.GetEngineConfig(model).Speed);
        Assert.Equal(1, settingsChangedCount);
    }

    /* Verifies GetEngineConfig returns default preferences when no config has been saved for the model */
    [Fact]
    public void GetEngineConfig_WhenUnconfigured_ReturnsDefaultConfig()
    {
        // Arrange
        var model = new ModelId("piper", "en_US-lessac-medium");

        // Act
        EngineConfig config = _sut.GetEngineConfig(model);

        // Assert
        Assert.Equal(string.Empty, config.VoiceId);
        Assert.Equal(1.0f, config.Speed);
    }

    /* Verifies GetEngineConfig keeps settings isolated per ModelId */
    [Fact]
    public void GetEngineConfig_WhenConfiguredForMultipleModels_ReturnsIsolatedConfigs()
    {
        // Arrange
        var modelA = new ModelId("kokoro", "v1");
        var modelB = new ModelId("piper", "v2");
        var configA = new EngineConfig { VoiceId = "bf_emma", Speed = 1.4f };
        _sut.SaveEngineConfig(modelA, configA);

        // Act
        EngineConfig actualA = _sut.GetEngineConfig(modelA);
        EngineConfig actualB = _sut.GetEngineConfig(modelB);

        // Assert
        Assert.NotSame(configA, actualA);
        Assert.Equal("bf_emma", actualA.VoiceId);
        Assert.Equal(1.4f, actualA.Speed);
        Assert.Equal(string.Empty, actualB.VoiceId);
        Assert.Equal(1.0f, actualB.Speed);
    }

    /* Verifies ReloadAppConfig invokes repository LoadAll and raises SettingsChanged */
    [Fact]
    public void ReloadAppConfig_WhenCalled_CallsRepoLoadAllAndFiresSettingsChanged()
    {
        // Arrange
        int settingsChangedCount = 0;
        _sut.SettingsChanged += () => settingsChangedCount++;
        _repo.AppConfig = new AppConfig { Language = "fr", PrimaryVolume = 75 };

        // Act
        _sut.ReloadAppConfig();

        // Assert
        Assert.Equal(1, _repo.LoadAllCount);
        Assert.Equal(1, settingsChangedCount);
        Assert.Equal("fr", _sut.CurrentAppConfig.Language);
        Assert.Equal(75, _sut.CurrentAppConfig.PrimaryVolume);
    }

    /* Verifies TryGetModelsDirectory returns CustomModelsDirectory without calling IPathProvider when set */
    [Fact]
    public void TryGetModelsDirectory_WhenCustomDirectorySet_ReturnsCustomDirectoryWithoutCallingProvider()
    {
        // Arrange
        string customDir = Path.Combine(_pathProvider.RootDirectory, "custom-models");
        _pathProvider.FailureMessage = "Provider should not be called when custom path is configured.";
        _sut.SaveAppConfig(new AppConfig { CustomModelsDirectory = customDir });

        // Act
        Result<string> result = _sut.TryGetModelsDirectory();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(customDir, result.Value);
    }

    /* Verifies TryGetModelsDirectory falls back to IPathProvider when CustomModelsDirectory is null or whitespace */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryGetModelsDirectory_WhenCustomDirectoryNullOrWhitespace_DelegatesToPathProvider(string? customDirectory)
    {
        // Arrange
        _sut.SaveAppConfig(new AppConfig { CustomModelsDirectory = customDirectory });
        string expected = _pathProvider.GetModelsDirectory().Value!;

        // Act
        Result<string> result = _sut.TryGetModelsDirectory();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value);
    }

    /* Verifies TryGetModelsDirectory propagates failure from IPathProvider */
    [Fact]
    public void TryGetModelsDirectory_WhenPathProviderFails_PropagatesFailure()
    {
        // Arrange
        _pathProvider.FailureMessage = "Models directory unavailable.";
        _sut.SaveAppConfig(new AppConfig { CustomModelsDirectory = null });

        // Act
        Result<string> result = _sut.TryGetModelsDirectory();

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Models directory unavailable.", result.ErrorMessage);
    }

    /* Verifies GetModelsDirectory creates the resolved directory on disk and returns its path */
    [Fact]
    public void GetModelsDirectory_WhenPathProviderSucceeds_CreatesDirectoryAndReturnsPath()
    {
        // Arrange
        string expected = _pathProvider.GetModelsDirectory().Value!;
        Assert.False(Directory.Exists(expected));

        // Act
        string actual = _sut.GetModelsDirectory();

        // Assert
        Assert.Equal(expected, actual);
        Assert.True(Directory.Exists(actual));
    }

    /* Verifies GetModelsDirectory creates and returns the custom directory when configured */
    [Fact]
    public void GetModelsDirectory_WhenCustomDirectorySet_CreatesCustomDirectoryAndReturnsPath()
    {
        // Arrange
        string customDir = Path.Combine(_pathProvider.RootDirectory, "my-custom-models");
        _sut.SaveAppConfig(new AppConfig { CustomModelsDirectory = customDir });
        Assert.False(Directory.Exists(customDir));

        // Act
        string actual = _sut.GetModelsDirectory();

        // Assert
        Assert.Equal(customDir, actual);
        Assert.True(Directory.Exists(actual));
    }

    /* Verifies GetModelsDirectory returns string.Empty when IPathProvider fails */
    [Fact]
    public void GetModelsDirectory_WhenPathProviderFails_ReturnsEmptyString()
    {
        // Arrange
        _pathProvider.FailureMessage = "Cannot resolve models folder.";

        // Act
        string actual = _sut.GetModelsDirectory();

        // Assert
        Assert.Equal(string.Empty, actual);
    }

    /* Verifies GetModelDirectory appends the PathSanitizer-sanitized EngineId subfolder to the models directory */
    [Theory]
    [InlineData("kokoro", "kokoro")]
    [InlineData("my:engine*1", "my_engine_1")]
    [InlineData("CON", "CON_profile")]
    [InlineData("piper?", "piper")]
    [InlineData("  ..engine..  ", "engine")]
    public void GetModelDirectory_WithEngineId_AppendsSanitizedEngineSubfolder(string engineId, string expectedFolder)
    {
        // Arrange
        var model = new ModelId(engineId, "default-model");
        string modelsRoot = _pathProvider.GetModelsDirectory().Value!;
        string expected = Path.Combine(modelsRoot, expectedFolder);

        // Act
        string actual = _sut.GetModelDirectory(model);

        // Assert
        Assert.Equal(expected, actual);
        Assert.True(Directory.Exists(modelsRoot));
    }

    /* Verifies GetModelDirectory uses PathSanitizer fallback subfolder name when ModelId is Unselected */
    [Fact]
    public void GetModelDirectory_WithUnselectedModel_AppendsDefaultFallbackSubfolder()
    {
        // Arrange
        string modelsRoot = _pathProvider.GetModelsDirectory().Value!;
        string expected = Path.Combine(modelsRoot, PathSanitizer.DefaultFallbackName);

        // Act
        string actual = _sut.GetModelDirectory(ModelId.Unselected);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies GetModelDirectory returns string.Empty when IPathProvider fails */
    [Fact]
    public void GetModelDirectory_WhenPathProviderFails_ReturnsEmptyString()
    {
        // Arrange
        _pathProvider.FailureMessage = "Models path unavailable.";

        // Act
        string actual = _sut.GetModelDirectory(new ModelId("kokoro", "v1"));

        // Assert
        Assert.Equal(string.Empty, actual);
    }
}
