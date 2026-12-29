using System.Numerics;
using System.Runtime.InteropServices;
using MoonTTS.Infrastructure.Audio;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - SimdAudioProcessorTests (Class)
            - ScaleVolumeInPlace_WithEmptyBuffer_DoesNotThrow()
            - ScaleVolumeInPlace_WithNearUnityVolume_LeavesSamplesUnchanged(float volume)
            - ScaleVolumeInPlace_WithVolumeJustOutsideUnityTolerance_ScalesSamples(float volume, short expected)
            - ScaleVolumeInPlace_WithZeroOrNegativeVolume_MutesAllSamples(float volume)
            - ScaleVolumeInPlace_WithHalfVolumeAcrossLengths_HalvesSamples(int length)
            - ScaleVolumeInPlace_Pcm16AtSimdBoundaries_UsesSimdAndScalarTailPaths()
            - ScaleVolumeInPlace_WithBoostedOrExcessiveVolume_ClampsWithoutOverflow(float volume)
            - ScaleVolumeInPlace_Pcm8_ScalesRoundsAndClampsAroundMidpoint()
            - ScaleVolumeInPlace_Pcm24_ScalesPositiveAndNegativeLittleEndianSamples()
            - ScaleVolumeInPlace_Pcm32_ScalesAndClampsSignedSamples()
            - ScaleVolumeInPlace_WithUnsupportedBitDepth_LeavesBufferUnchanged()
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

    /* Verifies volumes just outside the 0.001 unity tolerance scale PCM16 samples instead of skipping */
    [Theory]
    [InlineData(0.998f, 9980)]
    [InlineData(1.002f, 10020)]
    public void ScaleVolumeInPlace_WithVolumeJustOutsideUnityTolerance_ScalesSamples(float volume, short expected)
    {
        // Arrange
        short[] samples = [10000];

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(samples.AsSpan()), volume);

        // Assert
        Assert.Equal(expected, samples[0]);
        Assert.NotEqual((short)10000, samples[0]);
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

    /* Distinguishes SIMD Q15 arithmetic-shift rounding (-1) from scalar truncation (0) across Vector<short>.Count boundaries */
    [Fact]
    public void ScaleVolumeInPlace_Pcm16AtSimdBoundaries_UsesSimdAndScalarTailPaths()
    {
        // Arrange
        int vecSize = Vector<short>.Count;
        int[] lengths = [vecSize, vecSize + 1, vecSize * 2 + 3];

        foreach (int length in lengths)
        {
            short[] samples = Enumerable.Repeat((short)-1, length).ToArray();
            int simdCount = Vector.IsHardwareAccelerated ? (length / vecSize) * vecSize : 0;

            // Act
            SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(samples.AsSpan()), 0.5f);

            // Assert
            for (int i = 0; i < length; i++)
            {
                short expected = i < simdCount ? (short)-1 : (short)0;
                Assert.Equal(expected, samples[i]);
            }
        }
    }

    /* Verifies unsigned 8-bit PCM samples scale, round, and clamp around midpoint 128 */
    [Fact]
    public void ScaleVolumeInPlace_Pcm8_ScalesRoundsAndClampsAroundMidpoint()
    {
        // Arrange
        byte[] halfSamples = [28, 128, 228, 0, 255];
        byte[] boostSamples = [28, 128, 228, 0, 255];

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(halfSamples, 0.5f, bitDepth: 8);
        SimdAudioProcessor.ScaleVolumeInPlace(boostSamples, 2.0f, bitDepth: 8);

        // Assert
        Assert.Equal(new byte[] { 78, 128, 178, 64, 192 }, halfSamples);
        Assert.Equal(new byte[] { 0, 128, 255, 0, 255 }, boostSamples);
    }

    /* Verifies signed 24-bit little-endian PCM scaling preserves sign extension and byte ordering for positive and negative values */
    [Fact]
    public void ScaleVolumeInPlace_Pcm24_ScalesPositiveAndNegativeLittleEndianSamples()
    {
        // Arrange: +0x008000, -0x008000, +0x400000, -0x400000, +0x7FFFFF, -0x800000
        byte[] halfSamples =
        [
            0x00, 0x80, 0x00,
            0x00, 0x80, 0xFF,
            0x00, 0x00, 0x40,
            0x00, 0x00, 0xC0,
            0xFF, 0xFF, 0x7F,
            0x00, 0x00, 0x80
        ];
        byte[] boostSamples = halfSamples.ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(halfSamples, 0.5f, bitDepth: 24);
        SimdAudioProcessor.ScaleVolumeInPlace(boostSamples, 2.0f, bitDepth: 24);

        // Assert
        byte[] expectedHalf =
        [
            0x00, 0x40, 0x00,
            0x00, 0xC0, 0xFF,
            0x00, 0x00, 0x20,
            0x00, 0x00, 0xE0,
            0x00, 0x00, 0x40,
            0x00, 0x00, 0xC0
        ];
        byte[] expectedBoost =
        [
            0x00, 0x00, 0x01,
            0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0x7F,
            0x00, 0x00, 0x80,
            0xFF, 0xFF, 0x7F,
            0x00, 0x00, 0x80
        ];
        Assert.Equal(expectedHalf, halfSamples);
        Assert.Equal(expectedBoost, boostSamples);
    }

    /* Verifies signed 32-bit little-endian PCM scaling handles positive, negative, and clamped boundary samples */
    [Fact]
    public void ScaleVolumeInPlace_Pcm32_ScalesAndClampsSignedSamples()
    {
        // Arrange
        int[] halfSamples = [0, 1_000_000, -1_000_000, 1_500_000_000, -1_500_000_000, int.MaxValue, int.MinValue];
        int[] boostSamples = halfSamples.ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(halfSamples.AsSpan()), 0.5f, bitDepth: 32);
        SimdAudioProcessor.ScaleVolumeInPlace(MemoryMarshal.AsBytes(boostSamples.AsSpan()), 2.0f, bitDepth: 32);

        // Assert
        Assert.Equal(
            new[] { 0, 500_000, -500_000, 750_000_000, -750_000_000, 1_073_741_824, -1_073_741_824 },
            halfSamples);
        Assert.Equal(
            new[] { 0, 2_000_000, -2_000_000, int.MaxValue, int.MinValue, int.MaxValue, int.MinValue },
            boostSamples);
    }

    /* Verifies unsupported bit depths leave raw PCM bytes untouched */
    [Fact]
    public void ScaleVolumeInPlace_WithUnsupportedBitDepth_LeavesBufferUnchanged()
    {
        // Arrange
        byte[] original = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66];
        byte[] actual = original.ToArray();

        // Act
        SimdAudioProcessor.ScaleVolumeInPlace(actual, 0.5f, bitDepth: 12);

        // Assert
        Assert.Equal(original, actual);
    }
}
