using MoonTTS.CLI.commands.Output;
using MoonTTS.Domain.Entities;
using Xunit;

namespace MoonTTS.Tests.CLI;

/* File Structure:
        - DeviceFinderTests (Class)
            - FindDevice_WithExactIdMatchCaseInsensitive_ReturnsMatchingDevice()
            - FindDevice_WithExactNameMatchCaseInsensitive_ReturnsMatchingDevice()
            - FindDevice_WithSubstringNameMatchCaseInsensitive_ReturnsMatchingDevice()
            - FindDevice_WhenIdAndNameMatchDifferentDevices_PrefersIdMatch()
            - FindDevice_WhenExactNameAndSubstringMatchDifferentDevices_PrefersExactNameMatch()
            - FindDevice_WithNoMatch_ReturnsNull()
            - FindDevice_WithEmptyDeviceList_ReturnsNull()
            - FindDevice_WithEmptyOrWhitespaceQuery_ReturnsNull(string query)
            - CreateSampleDevices() : List<AudioDeviceInfo>
*/

/* Unit tests for DeviceFinder audio output lookup and precedence rules */
public sealed class DeviceFinderTests
{
    /* Verifies exact device ID lookup matches case-insensitively */
    [Fact]
    public void FindDevice_WithExactIdMatchCaseInsensitive_ReturnsMatchingDevice()
    {
        // Arrange
        List<AudioDeviceInfo> devices = CreateSampleDevices();

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "ALSA_OUTPUT.PCI");

        // Assert
        Assert.NotNull(match);
        Assert.Equal("alsa_output.pci", match.DeviceId);
        Assert.Equal("Built-in Audio", match.DeviceName);
    }

    /* Verifies exact device name lookup matches case-insensitively */
    [Fact]
    public void FindDevice_WithExactNameMatchCaseInsensitive_ReturnsMatchingDevice()
    {
        // Arrange
        List<AudioDeviceInfo> devices = CreateSampleDevices();

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "usb headset");

        // Assert
        Assert.NotNull(match);
        Assert.Equal("usb_headset", match.DeviceId);
        Assert.Equal("USB Headset", match.DeviceName);
    }

    /* Verifies substring device name lookup matches case-insensitively when no exact ID or name matches */
    [Fact]
    public void FindDevice_WithSubstringNameMatchCaseInsensitive_ReturnsMatchingDevice()
    {
        // Arrange
        List<AudioDeviceInfo> devices = CreateSampleDevices();

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "HEADSET");

        // Assert
        Assert.NotNull(match);
        Assert.Equal("usb_headset", match.DeviceId);
        Assert.Equal("USB Headset", match.DeviceName);
    }

    /* Verifies exact ID match takes precedence over an exact name match on a different device */
    [Fact]
    public void FindDevice_WhenIdAndNameMatchDifferentDevices_PrefersIdMatch()
    {
        // Arrange
        var nameMatchedFirst = new AudioDeviceInfo { DeviceId = "sink-1", DeviceName = "shared-token" };
        var idMatchedSecond = new AudioDeviceInfo { DeviceId = "SHARED-TOKEN", DeviceName = "Monitor Sink" };
        var devices = new List<AudioDeviceInfo> { nameMatchedFirst, idMatchedSecond };

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "shared-token");

        // Assert
        Assert.Same(idMatchedSecond, match);
    }

    /* Verifies exact name match takes precedence over an earlier substring name match */
    [Fact]
    public void FindDevice_WhenExactNameAndSubstringMatchDifferentDevices_PrefersExactNameMatch()
    {
        // Arrange
        var substringMatchedFirst = new AudioDeviceInfo { DeviceId = "sink-1", DeviceName = "Speakers Pro" };
        var exactNameMatchedSecond = new AudioDeviceInfo { DeviceId = "sink-2", DeviceName = "Speakers" };
        var devices = new List<AudioDeviceInfo> { substringMatchedFirst, exactNameMatchedSecond };

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "speakers");

        // Assert
        Assert.Same(exactNameMatchedSecond, match);
    }

    /* Verifies non-matching queries return null */
    [Fact]
    public void FindDevice_WithNoMatch_ReturnsNull()
    {
        // Arrange
        List<AudioDeviceInfo> devices = CreateSampleDevices();

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "nonexistent-sink");

        // Assert
        Assert.Null(match);
    }

    /* Verifies searching an empty device list returns null */
    [Fact]
    public void FindDevice_WithEmptyDeviceList_ReturnsNull()
    {
        // Arrange
        var devices = new List<AudioDeviceInfo>();

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, "Default");

        // Assert
        Assert.Null(match);
    }

    /* Verifies empty and whitespace queries return null instead of matching via substring Contains */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void FindDevice_WithEmptyOrWhitespaceQuery_ReturnsNull(string query)
    {
        // Arrange
        var devices = new List<AudioDeviceInfo>
        {
            new() { DeviceId = "alsa_output.pci", DeviceName = "Built-in Audio" },
            new() { DeviceId = "usb_headset", DeviceName = "USB   Headset" }
        };

        // Act
        AudioDeviceInfo? match = DeviceFinder.FindDevice(devices, query);

        // Assert
        Assert.Null(match);
    }

    /* Creates a representative list of audio output devices */
    private static List<AudioDeviceInfo> CreateSampleDevices() =>
        new()
        {
            new() { DeviceId = "-1", DeviceName = "Default" },
            new() { DeviceId = "alsa_output.pci", DeviceName = "Built-in Audio" },
            new() { DeviceId = "usb_headset", DeviceName = "USB Headset" }
        };
}
