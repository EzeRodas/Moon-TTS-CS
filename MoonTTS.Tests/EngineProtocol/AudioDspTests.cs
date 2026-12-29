using System.Runtime.InteropServices;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.EngineProtocol;

/* File Structure:
        - AudioDspTests (Class)
            - ConvertFloatToPcm16_WithEmptyInput_DoesNotModifyDestination()
            - ConvertFloatToPcm16_WithBoundaryAndClampedSamples_ConvertsAccurately()
            - ConvertFloatToPcm16_AcrossVectorAndTailLengths_MatchesScalarReference(int length)
            - ConvertFloatToPcm16_WithSmallerDestination_StopsAtDestinationCapacity()
            - ConvertFloatToPcm16_WithNaNInSimdBuffer_WritesSilenceZero()
            - ApplyDeClickingInPlace_WithShortOrInvalidRate_DoesNotModifyBuffer()
            - ApplyDeClickingInPlace_OnMonoAndStereo_AppliesEdgeFadesAndPreservesCenter(int channels)
*/

/* Unit tests for AudioDsp float-to-PCM16 conversion and boundary de-clicking routines */
public sealed class AudioDspTests
{
    /* Verifies empty float input leaves destination PCM bytes untouched */
    [Fact]
    public void ConvertFloatToPcm16_WithEmptyInput_DoesNotModifyDestination()
    {
        // Arrange
        byte[] destination = [0x11, 0x22, 0x33, 0x44];

        // Act
        AudioDsp.ConvertFloatToPcm16(ReadOnlySpan<float>.Empty, destination);

        // Assert
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44 }, destination);
    }

    /* Verifies zero, unit extrema, out-of-range clamping, and infinities map to expected PCM16 values */
    [Fact]
    public void ConvertFloatToPcm16_WithBoundaryAndClampedSamples_ConvertsAccurately()
    {
        // Arrange
        float[] samples = [0f, 1.0f, -1.0f, 2.5f, -2.5f, float.PositiveInfinity, float.NegativeInfinity, 0.5f];
        byte[] pcm = new byte[samples.Length * sizeof(short)];

        // Act
        AudioDsp.ConvertFloatToPcm16(samples, pcm);
        short[] actual = MemoryMarshal.Cast<byte, short>(pcm).ToArray();

        // Assert
        Assert.Equal(0, actual[0]);
        Assert.Equal(32767, actual[1]);
        Assert.Equal(-32767, actual[2]);
        Assert.Equal(32767, actual[3]);
        Assert.Equal(-32767, actual[4]);
        Assert.Equal(32767, actual[5]);
        Assert.Equal(-32767, actual[6]);
        Assert.Equal(16384, actual[7]);
    }

    /* Verifies SIMD vector lanes and scalar tail produce identical output across unaligned lengths */
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(33)]
    public void ConvertFloatToPcm16_AcrossVectorAndTailLengths_MatchesScalarReference(int length)
    {
        // Arrange
        float[] samples = new float[length];
        for (int i = 0; i < length; i++)
            samples[i] = MathF.Sin(i * 0.37f) * 1.25f;

        byte[] pcm = new byte[length * sizeof(short)];

        // Act
        AudioDsp.ConvertFloatToPcm16(samples, pcm);
        short[] actual = MemoryMarshal.Cast<byte, short>(pcm).ToArray();

        // Assert
        for (int i = 0; i < length; i++)
        {
            short expected = (short)MathF.Round(Math.Clamp(samples[i], -1.0f, 1.0f) * 32767.0f, MidpointRounding.AwayFromZero);
            Assert.InRange(Math.Abs(actual[i] - expected), 0, 1);
        }
    }

    /* Verifies conversion stops safely when destination buffer holds fewer samples than source */
    [Fact]
    public void ConvertFloatToPcm16_WithSmallerDestination_StopsAtDestinationCapacity()
    {
        // Arrange
        float[] samples = [1.0f, 1.0f, 1.0f, 1.0f];
        byte[] pcm = new byte[2 * sizeof(short)];

        // Act
        AudioDsp.ConvertFloatToPcm16(samples, pcm);
        short[] actual = MemoryMarshal.Cast<byte, short>(pcm).ToArray();

        // Assert
        Assert.Equal(new short[] { 32767, 32767 }, actual);
    }

    /* Verifies float.NaN samples in SIMD-processed buffers convert to zero silence instead of spikes */
    [Fact]
    public void ConvertFloatToPcm16_WithNaNInSimdBuffer_WritesSilenceZero()
    {
        // Arrange
        float[] samples = new float[32];
        samples[3] = float.NaN;
        byte[] pcm = new byte[samples.Length * sizeof(short)];

        // Act
        AudioDsp.ConvertFloatToPcm16(samples, pcm);
        short[] actual = MemoryMarshal.Cast<byte, short>(pcm).ToArray();

        // Assert
        Assert.Equal(0, actual[3]);
    }

    /* Verifies ApplyDeClickingInPlace returns immediately on buffers too short or non-positive sample rates */
    [Fact]
    public void ApplyDeClickingInPlace_WithShortOrInvalidRate_DoesNotModifyBuffer()
    {
        // Arrange
        short[] original = [10000, -10000, 10000, -10000];
        byte[] invalidRatePcm = MemoryMarshal.AsBytes(original.AsSpan()).ToArray();
        byte[] tinyPcm = [0x10, 0x20];

        // Act
        AudioDsp.ApplyDeClickingInPlace(invalidRatePcm, sampleRate: 0, channels: 1);
        AudioDsp.ApplyDeClickingInPlace(tinyPcm, sampleRate: 24000, channels: 1);

        // Assert
        Assert.Equal(original, MemoryMarshal.Cast<byte, short>(invalidRatePcm).ToArray());
        Assert.Equal(new byte[] { 0x10, 0x20 }, tinyPcm);
    }

    /* Verifies fade-in and fade-out ramp both endpoints to zero across mono and stereo while preserving center */
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ApplyDeClickingInPlace_OnMonoAndStereo_AppliesEdgeFadesAndPreservesCenter(int channels)
    {
        // Arrange
        const int sampleRate = 24000;
        const int totalFrames = 1000;
        short[] samples = Enumerable.Repeat((short)20000, totalFrames * channels).ToArray();
        Span<byte> pcm = MemoryMarshal.AsBytes(samples.AsSpan());

        // Act
        AudioDsp.ApplyDeClickingInPlace(pcm, sampleRate, channels);

        // Assert
        int fadeInFrames = sampleRate * 3 / 1000;
        int fadeOutFrames = sampleRate * 5 / 1000;
        for (int c = 0; c < channels; c++)
        {
            Assert.Equal(0, samples[c]);
            Assert.Equal(0, samples[(totalFrames - 1) * channels + c]);
            Assert.True(samples[(fadeInFrames / 2) * channels + c] < 20000);
            Assert.True(samples[(totalFrames - 1 - fadeOutFrames / 2) * channels + c] < 20000);
            Assert.Equal(20000, samples[(totalFrames / 2) * channels + c]);
        }
    }
}
