using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Interfaces;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - PlatformPathProviderTests (Class)
            - AllDirectories_WithValidRoots_ReturnsExpectedRootedPathsWithoutCreatingFolders()
            - AllDirectories_WithNullOrEmptyOrWhitespaceBase_ReturnsFailure(string? basePath)
            - AllDirectories_WithRelativeBase_ReturnsFailure()
            - AllDirectories_WhenResolverThrows_ReturnsFailureWithException()
            - DerivedDirectories_WhenConfigResolverFails_PropagateFailure()
            - DefaultInstance_OnCurrentPlatform_ReturnsValidRootedPaths()
*/

/* Unit tests for PlatformPathProvider dynamic path resolution and failure handling */
public sealed class PlatformPathProviderTests
{
    /* Verifies all seven directory methods return expected rooted paths without creating directories on disk */
    [Fact]
    public void AllDirectories_WithValidRoots_ReturnsExpectedRootedPathsWithoutCreatingFolders()
    {
        // Arrange
        string uniqueRoot = Path.Combine(Path.GetTempPath(), $"moontts-path-test-{Guid.NewGuid():N}");
        string configBase = Path.Combine(uniqueRoot, "config-base");
        string dataBase = Path.Combine(uniqueRoot, "data-base");
        IPathProvider provider = new PlatformPathProvider(() => configBase, () => dataBase);

        // Act
        var config = provider.GetConfigDirectory();
        var logs = provider.GetLogsDirectory();
        var models = provider.GetModelsDirectory();
        var engines = provider.GetEnginesDirectory();
        var history = provider.GetHistoryDirectory();
        var profiles = provider.GetProfilesDirectory();
        var locales = provider.GetLocalesDirectory();

        // Assert
        Assert.True(config.IsSuccess);
        Assert.True(logs.IsSuccess);
        Assert.True(models.IsSuccess);
        Assert.True(engines.IsSuccess);
        Assert.True(history.IsSuccess);
        Assert.True(profiles.IsSuccess);
        Assert.True(locales.IsSuccess);

        string expectedConfig = Path.Combine(configBase, "Moon-TTS");
        string expectedData = Path.Combine(dataBase, "Moon-TTS");

        Assert.Equal(expectedConfig, config.Value);
        Assert.Equal(Path.Combine(expectedConfig, "logs"), logs.Value);
        Assert.Equal(Path.Combine(expectedData, "models"), models.Value);
        Assert.Equal(Path.Combine(expectedData, "engines"), engines.Value);
        Assert.Equal(Path.Combine(expectedConfig, "audio", "history"), history.Value);
        Assert.Equal(Path.Combine(expectedConfig, "audio", "profiles"), profiles.Value);
        Assert.Equal(Path.Combine(expectedConfig, "locales"), locales.Value);

        Assert.False(Directory.Exists(uniqueRoot));
    }

    /* Verifies null, empty, or whitespace base folders produce descriptive failures on every method */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AllDirectories_WithNullOrEmptyOrWhitespaceBase_ReturnsFailure(string? basePath)
    {
        // Arrange
        IPathProvider provider = new PlatformPathProvider(() => basePath, () => basePath);

        // Act & Assert
        Assert.True(provider.GetConfigDirectory().IsFailure);
        Assert.True(provider.GetLogsDirectory().IsFailure);
        Assert.True(provider.GetModelsDirectory().IsFailure);
        Assert.True(provider.GetEnginesDirectory().IsFailure);
        Assert.True(provider.GetHistoryDirectory().IsFailure);
        Assert.True(provider.GetProfilesDirectory().IsFailure);
        Assert.True(provider.GetLocalesDirectory().IsFailure);
        Assert.False(string.IsNullOrWhiteSpace(provider.GetConfigDirectory().ErrorMessage));
        Assert.False(string.IsNullOrWhiteSpace(provider.GetModelsDirectory().ErrorMessage));
    }

    /* Verifies relative base directories are rejected as invalid paths */
    [Fact]
    public void AllDirectories_WithRelativeBase_ReturnsFailure()
    {
        // Arrange
        IPathProvider provider = new PlatformPathProvider(() => "relative/config", () => "relative/data");

        // Act
        var config = provider.GetConfigDirectory();
        var models = provider.GetModelsDirectory();
        var engines = provider.GetEnginesDirectory();

        // Assert
        Assert.True(config.IsFailure);
        Assert.True(models.IsFailure);
        Assert.True(engines.IsFailure);
        Assert.Contains("rooted", config.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies exceptions thrown by base-directory resolvers are captured in Result.Failure */
    [Fact]
    public void AllDirectories_WhenResolverThrows_ReturnsFailureWithException()
    {
        // Arrange
        var expectedEx = new UnauthorizedAccessException("Access denied.");
        IPathProvider provider = new PlatformPathProvider(
            () => throw expectedEx,
            () => throw expectedEx);

        // Act
        var config = provider.GetConfigDirectory();
        var models = provider.GetModelsDirectory();

        // Assert
        Assert.True(config.IsFailure);
        Assert.Same(expectedEx, config.Exception);
        Assert.Contains("Access denied.", config.ErrorMessage, StringComparison.Ordinal);

        Assert.True(models.IsFailure);
        Assert.Same(expectedEx, models.Exception);
    }

    /* Verifies config subdirectories propagate the failure from GetConfigDirectory without masking it */
    [Fact]
    public void DerivedDirectories_WhenConfigResolverFails_PropagateFailure()
    {
        // Arrange
        string validDataBase = Path.Combine(Path.GetTempPath(), $"moontts-valid-data-{Guid.NewGuid():N}");
        IPathProvider provider = new PlatformPathProvider(() => null, () => validDataBase);

        // Act
        var logs = provider.GetLogsDirectory();
        var history = provider.GetHistoryDirectory();
        var profiles = provider.GetProfilesDirectory();
        var locales = provider.GetLocalesDirectory();
        var models = provider.GetModelsDirectory();

        // Assert
        Assert.True(logs.IsFailure);
        Assert.True(history.IsFailure);
        Assert.True(profiles.IsFailure);
        Assert.True(locales.IsFailure);
        Assert.True(models.IsSuccess);
    }

    /* Verifies the shared Default instance resolves valid rooted paths on the current operating system */
    [Fact]
    public void DefaultInstance_OnCurrentPlatform_ReturnsValidRootedPaths()
    {
        // Arrange
        IPathProvider provider = PlatformPathProvider.Default;

        // Act
        var config = provider.GetConfigDirectory();
        var logs = provider.GetLogsDirectory();
        var models = provider.GetModelsDirectory();
        var engines = provider.GetEnginesDirectory();
        var history = provider.GetHistoryDirectory();
        var profiles = provider.GetProfilesDirectory();
        var locales = provider.GetLocalesDirectory();

        // Assert
        Assert.True(config.IsSuccess && Path.IsPathRooted(config.Value));
        Assert.True(logs.IsSuccess && Path.IsPathRooted(logs.Value));
        Assert.True(models.IsSuccess && Path.IsPathRooted(models.Value));
        Assert.True(engines.IsSuccess && Path.IsPathRooted(engines.Value));
        Assert.True(history.IsSuccess && Path.IsPathRooted(history.Value));
        Assert.True(profiles.IsSuccess && Path.IsPathRooted(profiles.Value));
        Assert.True(locales.IsSuccess && Path.IsPathRooted(locales.Value));
    }
}
