using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.Audio.MacOS;
using MoonTTS.Infrastructure.OS;
using MoonTTS.Infrastructure.OS.MacOS;
using MoonTTS.Tests.Attributes;
using Xunit;

namespace MoonTTS.Tests.Platforms.MacOS;

/* File Structure:
        - MacOSPlatformTests (Class)
            - AudioPlayerManager_Create_OnMacOS_ReturnsMacAudioPlayer()
            - WindowOverlayManager_Create_OnMacOS_ReturnsMacWindowOverlayHelper()
            - MacDynamicKeyMap_TryGetKeyCode_ResolvesStandardAndAliasedKeys(...)
            - MacAudioPlayer_GetAvailableDevices_DoesNotThrowAndReturnsValidResult()
*/

/* Host-OS tests verifying macOS-specific factories, Carbon TIS key mapping, and CoreAudio device enumeration */
public sealed class MacOSPlatformTests
{
    /* Verifies AudioPlayerManager instantiates MacAudioPlayer on macOS */
    [OsFact(TargetOs.MacOS)]
    public void AudioPlayerManager_Create_OnMacOS_ReturnsMacAudioPlayer()
    {
        // Act
        var player = AudioPlayerManager.Create();

        // Assert
        Assert.IsType<MacAudioPlayer>(player);
    }

    /* Verifies WindowOverlayManager instantiates MacWindowOverlayHelper on macOS */
    [OsFact(TargetOs.MacOS)]
    public void WindowOverlayManager_Create_OnMacOS_ReturnsMacWindowOverlayHelper()
    {
        // Act
        var helper = WindowOverlayManager.Create();

        // Assert
        Assert.IsType<MacWindowOverlayHelper>(helper);
    }

    /* Verifies MacDynamicKeyMap resolves standard printable, function, navigation, and operator key aliases */
    [OsTheory(TargetOs.MacOS)]
    [InlineData("A")]
    [InlineData("M")]
    [InlineData("F1")]
    [InlineData("SPACE")]
    [InlineData("PGUP")]
    [InlineData("PAGE_DOWN")]
    [InlineData("ARROWLEFT")]
    [InlineData("ARROWRIGHT")]
    [InlineData("PLUS")]
    [InlineData("MINUS")]
    public void MacDynamicKeyMap_TryGetKeyCode_ResolvesStandardAndAliasedKeys(string key)
    {
        // Act
        bool found = MacDynamicKeyMap.TryGetKeyCode(key, out _);

        // Assert
        Assert.True(found);
        Assert.False(MacDynamicKeyMap.TryGetKeyCode("NON_EXISTENT_KEY_XYZ", out _));
    }

    /* Verifies MacAudioPlayer.GetAvailableDevices returns a clean Result with Default ("-1") when CoreAudio responds */
    [OsFact(TargetOs.MacOS)]
    public void MacAudioPlayer_GetAvailableDevices_DoesNotThrowAndReturnsValidResult()
    {
        // Arrange
        var player = new MacAudioPlayer();

        // Act
        var result = player.GetAvailableDevices();

        // Assert
        if (result.IsSuccess)
        {
            Assert.Contains(result.Value, d => d.DeviceId == "-1");
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }
    }
}
