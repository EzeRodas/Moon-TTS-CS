using MoonTTS.Domain.Audio;
using Xunit;

namespace MoonTTS.Tests.Domain;

/* File Structure:
        - AudioFormatTests (Class)
            - DerivedMetrics_WithStandardFormats_ComputeExpectedValues(int sampleRate, short channels, short bitDepth, int expectedBytesPerSample, int expectedFrameSize, int expectedBytesPerSecond)
            - GetDuration_WithOneSecondByteCount_ReturnsOneSecond(int sampleRate, short channels, short bitDepth)
            - GetDuration_WithZeroByteCount_ReturnsZeroDuration(int sampleRate, short channels, short bitDepth)
            - GetDuration_WithZeroSampleRateOrChannelsOrBitDepth_ReturnsZeroDuration(int sampleRate, short channels, short bitDepth)
*/

/* Unit tests for AudioFormat PCM size calculations and duration arithmetic */
public sealed class AudioFormatTests
{
    /* Verifies BytesPerSample, FrameSize, and BytesPerSecond across supported PCM formats */
    [Theory]
    [InlineData(16000, 1, 16, 2, 2, 32000)]
    [InlineData(22050, 1, 16, 2, 2, 44100)]
    [InlineData(24000, 1, 16, 2, 2, 48000)]
    [InlineData(48000, 2, 16, 2, 4, 192000)]
    [InlineData(48000, 2, 24, 3, 6, 288000)]
    [InlineData(16000, 1, 8, 1, 1, 16000)]
    [InlineData(44100, 2, 32, 4, 8, 352800)]
    public void DerivedMetrics_WithStandardFormats_ComputeExpectedValues(
        int sampleRate,
        short channels,
        short bitDepth,
        int expectedBytesPerSample,
        int expectedFrameSize,
        int expectedBytesPerSecond
    )
    {
        // Arrange
        var format = new AudioFormat(sampleRate, channels, bitDepth);

        // Act
        int bytesPerSample = format.BytesPerSample;
        int frameSize = format.FrameSize;
        int bytesPerSecond = format.BytesPerSecond;

        // Assert
        Assert.Equal(expectedBytesPerSample, bytesPerSample);
        Assert.Equal(expectedFrameSize, frameSize);
        Assert.Equal(expectedBytesPerSecond, bytesPerSecond);
    }

    /* Verifies GetDuration returns one second when passed exactly BytesPerSecond bytes */
    [Theory]
    [InlineData(16000, 1, 16)]
    [InlineData(22050, 1, 16)]
    [InlineData(24000, 1, 16)]
    [InlineData(48000, 2, 16)]
    [InlineData(48000, 2, 24)]
    [InlineData(16000, 1, 8)]
    [InlineData(44100, 2, 32)]
    public void GetDuration_WithOneSecondByteCount_ReturnsOneSecond(
        int sampleRate,
        short channels,
        short bitDepth
    )
    {
        // Arrange
        var format = new AudioFormat(sampleRate, channels, bitDepth);
        int oneSecondBytes = format.BytesPerSecond;

        // Act
        TimeSpan duration = format.GetDuration(oneSecondBytes);

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(1), duration);
    }

    /* Verifies GetDuration returns TimeSpan.Zero when pcmByteCount is zero */
    [Theory]
    [InlineData(16000, 1, 16)]
    [InlineData(22050, 1, 16)]
    [InlineData(24000, 1, 16)]
    [InlineData(48000, 2, 16)]
    [InlineData(48000, 2, 24)]
    [InlineData(16000, 1, 8)]
    [InlineData(44100, 2, 32)]
    public void GetDuration_WithZeroByteCount_ReturnsZeroDuration(
        int sampleRate,
        short channels,
        short bitDepth
    )
    {
        // Arrange
        var format = new AudioFormat(sampleRate, channels, bitDepth);

        // Act
        TimeSpan duration = format.GetDuration(0);

        // Assert
        Assert.Equal(TimeSpan.Zero, duration);
    }

    /* Verifies GetDuration returns TimeSpan.Zero when sample rate, channels, or bit depth is zero */
    [Theory]
    [InlineData(0, 1, 16)]
    [InlineData(24000, 0, 16)]
    [InlineData(24000, 1, 0)]
    public void GetDuration_WithZeroSampleRateOrChannelsOrBitDepth_ReturnsZeroDuration(
        int sampleRate,
        short channels,
        short bitDepth
    )
    {
        // Arrange
        var format = new AudioFormat(sampleRate, channels, bitDepth);

        // Act
        TimeSpan duration = format.GetDuration(100);

        // Assert
        Assert.Equal(TimeSpan.Zero, duration);
    }
}
