using System.Runtime.InteropServices;
using MoonTTS.Infrastructure.Audio;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - SimdAudioProcessorTests (Class)
            - ScaleVolumeInPlace_WithEmptyBuffer_DoesNotThrow()
            - ScaleVolumeInPlace_WithNearUnityVolume_LeavesSamplesUnchanged(float volume)
            - ScaleVolumeInPlace_WithZeroOrNegativeVolume_MutesAllSamples(float volume)
            - ScaleVolumeInPlace_WithHalfVolumeAcrossLengths_HalvesSamples(int length)
            - ScaleVolumeInPlace_WithBoostedOrExcessiveVolume_ClampsWithoutOverflow(float volume)
*/

/* Unit tests for SimdAudioProcessor volume scaling across SIMD and scalar paths */
public sealed class SimdAudioProcessorTests
{
    /* Verifies empty spans are ignored safely */
    [Fact]
    public void ScaleVolumeInPlace_WithEmptyBuffer_DoesNotThrow()
    {
        // Arrange
        Span<byte> empty = Span<byte>.Empty;

        // Act & Assert
        SimdAudioProcessor.ScaleVolumeInPlace(empty, 0.5f);
    }

    /* Verifies unity and near-unity volumes hit the no-op fast path without rounding drift */
    [Theory]
    [InlineData(1.0f)]
    [InlineData(0.9995f)]
    [InlineData(1.0005f)]
    public void ScaleVolumeInPlace_WithNearUnityVolume_LeavesSamplesUnchanged(float volume)
    {
        // Arrange
        short[] expected = Enumerable.Range(-10, 21).Select(i => (short)(i * 1234)).ToArray();
        short[] actual = expected.ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(actual.AsSpan()), volume);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies zero and negative volumes clamp to mute across vector and scalar tail samples */
    [Theory]
    [InlineData(0f)]
    [InlineData(-1.5f)]
    public void ScaleVolumeInPlace_WithZeroOrNegativeVolume_MutesAllSamples(float volume)
    {
        // Arrange
        short[] samples = Enumerable.Repeat((short)12345, 33).ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(samples.AsSpan()), volume);

        // Assert
        Assert.All(samples, s => Assert.Equal(0, s));
    }

    /* Verifies 0.5x scaling reduces samples accurately across both SIMD vectors and scalar tails */
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    public void ScaleVolumeInPlace_WithHalfVolumeAcrossLengths_HalvesSamples(int length)
    {
        // Arrange
        short[] samples = Enumerable.Range(0, length)
            .Select(i => i % 2 == 0 ? (short)10000 : (short)-10000)
            .ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(samples.AsSpan()), 0.5f);

        // Assert
        for (int i = 0; i < length; i++)
        {
            short expected = i % 2 == 0 ? (short)5000 : (short)-5000;
            Assert.Equal(expected, samples[i]);
        }
    }

    /* Verifies 2.0x and >2.0x volume saturate cleanly at PCM16 bounds without integer wraparound */
    [Theory]
    [InlineData(2.0f)]
    [InlineData(5.0f)]
    public void ScaleVolumeInPlace_WithBoostedOrExcessiveVolume_ClampsWithoutOverflow(float volume)
    {
        // Arrange
        short[] samples = new short[33];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = i % 2 == 0 ? (short)25000 : (short)-25000;

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(samples.AsSpan()), volume);

        // Assert
        for (int i = 0; i < samples.Length; i++)
        {
            short expected = i % 2 == 0 ? short.MaxValue : short.MinValue;
            Assert.Equal(expected, samples[i]);
        }
    }
}
