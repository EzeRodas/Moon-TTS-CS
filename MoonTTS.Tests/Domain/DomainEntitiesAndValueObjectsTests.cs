using MoonTTS.Domain.Entities;
using MoonTTS.Domain.ValueObjects;
using Xunit;

namespace MoonTTS.Tests.Domain;

/* File Structure:
        - DomainEntitiesAndValueObjectsTests (Class)
            - AppConfig_DefaultProperties_HaveExpectedValues()
            - AppConfig_Clone_CopiesThemeAndLanguageIndependently()
            - ModelMetadata_Unselected_HasExpectedFlagsAndDisplayName()
            - ModelMetadata_CreateSeparator_HasExpectedFlagsAndDisplayName()
            - ModelMetadata_DownloadedModel_IsSelectableAndAvailable()
            - ModelMetadata_UndownloadedModel_IsNotSelectableAndUnavailable()
            - VoiceInfo_DisplayName_WithNullOrWhitespaceName_ReturnsId(string? name)
            - VoiceInfo_DisplayName_WithNameAndNullOrWhitespaceLanguage_ReturnsNameAndId(string? language)
            - VoiceInfo_DisplayName_WithNameAndLanguage_ReturnsNameIdAndLanguage()
*/

/* Unit tests for AppConfig defaults, ModelMetadata state flags, and VoiceInfo display formatting */
public sealed class DomainEntitiesAndValueObjectsTests
{
    /* Verifies AppConfig initializes default startup, HUD, virtual mic, and audio output properties */
    [Fact]
    public void AppConfig_DefaultProperties_HaveExpectedValues()
    {
        // Arrange & Act
        var config = new AppConfig();

        // Assert
        Assert.False(config.HideOnSynth);
        Assert.False(config.OpenOnStartup);
        Assert.False(config.RememberPosition);
        Assert.False(config.CreateMicOnStartup);
        Assert.Equal("-1", config.PrimaryAudioDeviceId);
        Assert.False(config.EnableMonitorPlayback);
        Assert.Equal("System", config.Theme);
    }

    /* Verifies AppConfig.Clone copies Theme and Language onto an independent instance */
    [Fact]
    public void AppConfig_Clone_CopiesThemeAndLanguageIndependently()
    {
        // Arrange
        var original = new AppConfig
        {
            Language = "es",
            Theme = "Dark"
        };

        // Act
        AppConfig clone = original.Clone();
        clone.Theme = "Light";

        // Assert
        Assert.Equal("es", clone.Language);
        Assert.Equal("Light", clone.Theme);
        Assert.Equal("Dark", original.Theme);
    }

    /* Verifies ModelMetadata.Unselected reports selectable unselected state with the expected display label */
    [Fact]
    public void ModelMetadata_Unselected_HasExpectedFlagsAndDisplayName()
    {
        // Arrange & Act
        ModelMetadata unselected = ModelMetadata.Unselected;

        // Assert
        Assert.Equal(ModelId.Unselected, unselected.Id);
        Assert.Equal("Unselected", unselected.DisplayName);
        Assert.Equal("Unselected", unselected.ToString());
        Assert.True(unselected.IsUnselected);
        Assert.False(unselected.IsSeparator);
        Assert.True(unselected.IsDownloaded);
        Assert.True(unselected.IsSelectable);
        Assert.False(unselected.IsUnavailable);
    }

    /* Verifies ModelMetadata.CreateSeparator creates a non-selectable, non-unselected, non-unavailable header */
    [Fact]
    public void ModelMetadata_CreateSeparator_HasExpectedFlagsAndDisplayName()
    {
        // Arrange
        string engineDisplayName = "Kokoro";

        // Act
        ModelMetadata separator = ModelMetadata.CreateSeparator(engineDisplayName);

        // Assert
        Assert.Equal(ModelId.Unselected, separator.Id);
        Assert.Equal(engineDisplayName, separator.DisplayName);
        Assert.Equal(engineDisplayName, separator.ToString());
        Assert.True(separator.IsSeparator);
        Assert.False(separator.IsDownloaded);
        Assert.False(separator.IsUnselected);
        Assert.False(separator.IsSelectable);
        Assert.False(separator.IsUnavailable);
    }

    /* Verifies a downloaded normal model is selectable and available */
    [Fact]
    public void ModelMetadata_DownloadedModel_IsSelectableAndAvailable()
    {
        // Arrange
        var modelId = new ModelId("kokoro", "v1");

        // Act
        var model = new ModelMetadata(modelId, "Kokoro v1", new Dictionary<string, string>(), IsDownloaded: true);

        // Assert
        Assert.False(model.IsSeparator);
        Assert.False(model.IsUnselected);
        Assert.True(model.IsDownloaded);
        Assert.True(model.IsSelectable);
        Assert.False(model.IsUnavailable);
    }

    /* Verifies an undownloaded normal model is not selectable and is marked unavailable */
    [Fact]
    public void ModelMetadata_UndownloadedModel_IsNotSelectableAndUnavailable()
    {
        // Arrange
        var modelId = new ModelId("kokoro", "v1");

        // Act
        var model = new ModelMetadata(modelId, "Kokoro v1", new Dictionary<string, string>(), IsDownloaded: false);

        // Assert
        Assert.False(model.IsSeparator);
        Assert.False(model.IsUnselected);
        Assert.False(model.IsDownloaded);
        Assert.False(model.IsSelectable);
        Assert.True(model.IsUnavailable);
    }

    /* Verifies VoiceInfo.DisplayName falls back to Id when Name is null, empty, or whitespace */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void VoiceInfo_DisplayName_WithNullOrWhitespaceName_ReturnsId(string? name)
    {
        // Arrange
        var voice = new VoiceInfo("af_bella", name, "en-US");

        // Act
        string displayName = voice.DisplayName;

        // Assert
        Assert.Equal("af_bella", displayName);
        Assert.Equal("af_bella", voice.ToString());
    }

    /* Verifies VoiceInfo.DisplayName omits language when Language is null, empty, or whitespace */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void VoiceInfo_DisplayName_WithNameAndNullOrWhitespaceLanguage_ReturnsNameAndId(string? language)
    {
        // Arrange
        var voice = new VoiceInfo("af_bella", "Bella", language);

        // Act
        string displayName = voice.DisplayName;

        // Assert
        Assert.Equal("Bella (af_bella)", displayName);
        Assert.Equal("Bella (af_bella)", voice.ToString());
    }

    /* Verifies VoiceInfo.DisplayName includes Name, Id, and Language when both optional fields are populated */
    [Fact]
    public void VoiceInfo_DisplayName_WithNameAndLanguage_ReturnsNameIdAndLanguage()
    {
        // Arrange
        var voice = new VoiceInfo("af_bella", "Bella", "en-US");

        // Act
        string displayName = voice.DisplayName;

        // Assert
        Assert.Equal("Bella (af_bella, en-US)", displayName);
        Assert.Equal("Bella (af_bella, en-US)", voice.ToString());
    }
}
