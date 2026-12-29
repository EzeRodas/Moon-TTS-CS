using System.Buffers.Binary;
using System.Text;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - WavWriterAndFormatReaderTests (Class)
            - CreateWav_WithValidPcm_WritesStandard44ByteHeaderAndPreservesPayload()
            - WriteWavHeader_RoundTripsThroughFormatReaderAcrossFormats(int sampleRate, short channels, short bitDepth)
            - GetFormatFromWavHeader_WithNullOrTruncatedInput_ReturnsDefaultFormat()
            - GetFormatFromWavHeader_WithLeadingJunkChunkBeforeFmt_ReadsActualFmtChunk()
            - GetFormatFromWavHeader_WithInvalidRiffMagic_DoesNotReturnZeroCorruptFormat()
*/

/* Unit tests for WavWriter encoding and FormatReader WAV header parsing */
public sealed class WavWriterAndFormatReaderTests
{
    /* Verifies CreateWav emits a compliant 44-byte RIFF/WAVE header followed verbatim by PCM bytes */
    [Fact]
    public void CreateWav_WithValidPcm_WritesStandard44ByteHeaderAndPreservesPayload()
    {
        // Arrange
        var format = new AudioFormat(24000, 1, 16);
        byte[] pcm = [1, 2, 3, 4, 5, 6];

        // Act
        byte[] wav = WavWriter.CreateWav(pcm, format);

        // Assert
        Assert.Equal(WavWriter.HeaderSize + pcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));
        Assert.Equal(format.Channels, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(format.SampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(format.BytesPerSecond, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28, 4)));
        Assert.Equal(format.FrameSize, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32, 2)));
        Assert.Equal(format.BitDepth, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.Equal(pcm, wav.AsSpan(WavWriter.HeaderSize).ToArray());
    }

    /* Verifies both byte[] and ReadOnlySpan<byte> overloads round-trip formats written by WavWriter */
    [Theory]
    [InlineData(16000, 1, 8)]
    [InlineData(16000, 1, 16)]
    [InlineData(22050, 1, 16)]
    [InlineData(24000, 1, 16)]
    [InlineData(24000, 2, 16)]
    [InlineData(48000, 2, 16)]
    [InlineData(48000, 2, 24)]
    public void WriteWavHeader_RoundTripsThroughFormatReaderAcrossFormats(int sampleRate, short channels, short bitDepth)
    {
        // Arrange
        var expected = new AudioFormat(sampleRate, channels, bitDepth);
        byte[] header = new byte[WavWriter.HeaderSize];

        // Act
        WavWriter.WriteWavHeader(header, 1024, expected);
        AudioFormat fromArray = FormatReader.GetFormatFromWavHeader(header);
        AudioFormat fromSpan = FormatReader.GetFormatFromWavHeader((ReadOnlySpan<byte>)header);

        // Assert
        Assert.Equal(expected, fromArray);
        Assert.Equal(expected, fromSpan);
    }

    /* Verifies null or truncated buffers shorter than 36 bytes fall back to default 24 kHz mono 16-bit */
    [Fact]
    public void GetFormatFromWavHeader_WithNullOrTruncatedInput_ReturnsDefaultFormat()
    {
        // Arrange
        var fallback = new AudioFormat(24000, 1, 16);
        byte[] shortBuffer = new byte[20];

        // Act
        AudioFormat fromNull = FormatReader.GetFormatFromWavHeader(null!);
        AudioFormat fromShortArray = FormatReader.GetFormatFromWavHeader(shortBuffer);
        AudioFormat fromShortSpan = FormatReader.GetFormatFromWavHeader((ReadOnlySpan<byte>)shortBuffer);

        // Assert
        Assert.Equal(fallback, fromNull);
        Assert.Equal(fallback, fromShortArray);
        Assert.Equal(fallback, fromShortSpan);
    }

    /* Verifies GetFormatFromWavHeader scans RIFF subchunks to locate fmt when JUNK precedes it */
    [Fact]
    public void GetFormatFromWavHeader_WithLeadingJunkChunkBeforeFmt_ReadsActualFmtChunk()
    {
        // Arrange
        var expected = new AudioFormat(48000, 2, 16);
        byte[] wav = new byte[12 + 8 + 8 + 8 + 16 + 8];
        Span<byte> span = wav;
        "RIFF"u8.CopyTo(span.Slice(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(span.Slice(8, 4));

        // 8-byte JUNK subchunk placed before fmt
        "JUNK"u8.CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 8);
        "ABCDEFGH"u8.CopyTo(span.Slice(20, 8));

        // Real fmt subchunk starts at offset 28
        "fmt "u8.CopyTo(span.Slice(28, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(32, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(36, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(38, 2), expected.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), expected.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(44, 4), expected.BytesPerSecond);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(48, 2), (short)expected.FrameSize);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(50, 2), expected.BitDepth);

        "data"u8.CopyTo(span.Slice(52, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(56, 4), 0);

        // Act
        AudioFormat actual = FormatReader.GetFormatFromWavHeader(wav);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies GetFormatFromWavHeader validates RIFF/WAVE signatures and returns a positive fallback format */
    [Fact]
    public void GetFormatFromWavHeader_WithInvalidRiffMagic_DoesNotReturnZeroCorruptFormat()
    {
        // Arrange
        byte[] garbage = new byte[44];

        // Act
        AudioFormat actual = FormatReader.GetFormatFromWavHeader(garbage);

        // Assert
        Assert.True(actual.SampleRate > 0 && actual.Channels > 0 && actual.BitDepth > 0);
    }
}
