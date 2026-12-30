using System.Buffers.Binary;
using System.Text;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - WavWriterAndFormatReaderTests (Class)
            - WriteFmtSubchunk(Span<byte> target, AudioFormat format, int chunkSize) : void
            - CreateWav_WithValidPcm_WritesStandard44ByteHeaderAndPreservesPayload()
            - WriteWavHeader_RoundTripsThroughFormatReaderAcrossFormats(int sampleRate, short channels, short bitDepth)
            - GetFormatFromWavHeader_WithNullOrTruncatedInput_ReturnsDefaultFormat()
            - GetFormatFromWavHeader_AndTryGetDataChunk_WithHeaderLengthBoundary_ReturnDefaults(int length)
            - GetFormatFromWavHeader_AndTryGetDataChunk_WithPartialInvalidMagic_ReturnDefaults(string riffTag, string waveTag)
            - GetFormatFromWavHeader_WithFmtChunkSizeBelow16_ReturnsDefaultFormat()
            - GetFormatFromWavHeader_WithExact16ByteFmtChunkAtEndOfBuffer_ParsesFormat()
            - GetFormatFromWavHeader_WithNonPositiveFormatField_ReturnsDefaultFormat(int sampleRate, short channels, short bitDepth)
            - GetFormatFromWavHeader_WithLeadingJunkChunkBeforeFmt_ReadsActualFmtChunk()
            - FormatReader_WithOddSizedLeadingJunkChunk_RespectsPadByteForFmtAndData()
            - FormatReader_WithCorruptHugeChunkSize_StopsScanningSafely()
            - FormatReader_WithExactEndJunkChunk_ReturnsDefaultsWithoutOverreading()
            - TryGetDataChunk_WithFmtOnlyNoData_ReturnsFalse()
            - TryGetDataChunk_WithZeroLengthDataChunkAtExactEnd_ReturnsTrueWithZeroLength()
            - TryGetDataChunk_WithTruncatedDataChunk_ClampsLengthToAvailableBytes()
            - TryGetDataChunk_WithTrailingListChunk_ExcludesTrailingMetadata()
            - TryReadWavMetadata_WithCanonicalAndJunkChunks_ParsesFormatAndBounds()
            - TryReadWavMetadata_WithMissingDataOrInvalidStream_ReturnsFalse()
            - GetFormatFromWavHeader_WithInvalidRiffMagic_DoesNotReturnZeroCorruptFormat()
*/

/* Unit tests for WavWriter encoding and FormatReader WAV header parsing */
public sealed class WavWriterAndFormatReaderTests
{
    private static readonly AudioFormat DefaultFormat = new(24000, 1, 16);

    /* Writes a PCM "fmt " subchunk header and payload into target at offset 0 */
    private static void WriteFmtSubchunk(Span<byte> target, AudioFormat format, int chunkSize = 16)
    {
        "fmt "u8.CopyTo(target.Slice(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(target.Slice(4, 4), chunkSize);
        BinaryPrimitives.WriteInt16LittleEndian(target.Slice(8, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(target.Slice(10, 2), format.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(target.Slice(12, 4), format.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(target.Slice(16, 4), format.BytesPerSecond);
        BinaryPrimitives.WriteInt16LittleEndian(target.Slice(20, 2), (short)format.FrameSize);
        BinaryPrimitives.WriteInt16LittleEndian(target.Slice(22, 2), format.BitDepth);
    }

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

    /* Verifies 11-byte truncated and 12-byte header-only RIFF/WAVE buffers return default format and no data chunk */
    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    public void GetFormatFromWavHeader_AndTryGetDataChunk_WithHeaderLengthBoundary_ReturnDefaults(int length)
    {
        // Arrange
        byte[] buffer = new byte[length];
        "RIFF"u8.CopyTo(buffer.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 4);
        if (length >= 12)
            "WAVE"u8.CopyTo(buffer.AsSpan(8, 4));
        else
            "WAV"u8.CopyTo(buffer.AsSpan(8, 3));

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(buffer);
        bool foundData = FormatReader.TryGetDataChunk(buffer, out int dataOffset, out int dataLength);

        // Assert
        Assert.Equal(DefaultFormat, format);
        Assert.False(foundData);
        Assert.Equal(0, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies either an invalid RIFF tag or an invalid WAVE tag fails header validation */
    [Theory]
    [InlineData("XXXX", "WAVE")]
    [InlineData("RIFF", "XXXX")]
    public void GetFormatFromWavHeader_AndTryGetDataChunk_WithPartialInvalidMagic_ReturnDefaults(string riffTag, string waveTag)
    {
        // Arrange
        byte[] wav = WavWriter.CreateWav([1, 2, 3, 4], new AudioFormat(48000, 2, 16));
        Encoding.ASCII.GetBytes(riffTag).CopyTo(wav, 0);
        Encoding.ASCII.GetBytes(waveTag).CopyTo(wav, 8);

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(wav);
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.Equal(DefaultFormat, format);
        Assert.False(foundData);
        Assert.Equal(0, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies an fmt subchunk reporting chunkSize 15 (< 16) falls back to DefaultFormat */
    [Fact]
    public void GetFormatFromWavHeader_WithFmtChunkSizeBelow16_ReturnsDefaultFormat()
    {
        // Arrange
        byte[] wav = new byte[12 + 8 + 16];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        WriteFmtSubchunk(wav.AsSpan(12), new AudioFormat(48000, 2, 16), chunkSize: 15);

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(wav);

        // Assert
        Assert.Equal(DefaultFormat, format);
    }

    /* Verifies an exact 16-byte fmt subchunk ending right at wavBytes.Length parses cleanly with no data chunk */
    [Fact]
    public void GetFormatFromWavHeader_WithExact16ByteFmtChunkAtEndOfBuffer_ParsesFormat()
    {
        // Arrange
        var expected = new AudioFormat(48000, 2, 16);
        byte[] wav = new byte[12 + 8 + 16];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        WriteFmtSubchunk(wav.AsSpan(12), expected, chunkSize: 16);

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(wav);

        // Assert
        Assert.Equal(expected, format);
    }

    /* Verifies zero or negative sample rate, channel count, or bit depth each fall back to DefaultFormat */
    [Theory]
    [InlineData(0, 1, 16)]
    [InlineData(24000, 0, 16)]
    [InlineData(24000, 1, 0)]
    [InlineData(-1, 1, 16)]
    [InlineData(24000, -1, 16)]
    [InlineData(24000, 1, -1)]
    public void GetFormatFromWavHeader_WithNonPositiveFormatField_ReturnsDefaultFormat(int sampleRate, short channels, short bitDepth)
    {
        // Arrange
        byte[] wav = new byte[WavWriter.HeaderSize];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "fmt "u8.CopyTo(wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), 0);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 0);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), bitDepth);
        "data"u8.CopyTo(wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), 0);

        // Act
        AudioFormat actual = FormatReader.GetFormatFromWavHeader(wav);

        // Assert
        Assert.Equal(DefaultFormat, actual);
    }

    /* Verifies odd-sized leading JUNK chunk advances past its 1-byte RIFF pad for both fmt and data scanning */
    [Fact]
    public void FormatReader_WithOddSizedLeadingJunkChunk_RespectsPadByteForFmtAndData()
    {
        // Arrange
        var expected = new AudioFormat(44100, 2, 16);
        byte[] payload = [10, 20, 30, 40, 50, 60];
        // 12 (RIFF header) + 8 + 5 + 1 (odd JUNK + pad) + 8 + 16 (fmt) + 8 + 6 (data)
        byte[] wav = new byte[12 + 14 + 24 + 8 + payload.Length];
        Span<byte> span = wav;
        "RIFF"u8.CopyTo(span.Slice(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(span.Slice(8, 4));

        "JUNK"u8.CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 5);
        "12345"u8.CopyTo(span.Slice(20, 5));
        span[25] = 0; // Pad byte

        WriteFmtSubchunk(span.Slice(26), expected);

        int expectedDataOffset = 26 + 24 + 8;
        "data"u8.CopyTo(span.Slice(50, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(54, 4), payload.Length);
        payload.CopyTo(span.Slice(expectedDataOffset));

        // Act
        AudioFormat actualFormat = FormatReader.GetFormatFromWavHeader(wav);
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.Equal(expected, actualFormat);
        Assert.True(foundData);
        Assert.Equal(expectedDataOffset, dataOffset);
        Assert.Equal(payload.Length, dataLength);
        Assert.Equal(payload, wav.AsSpan(dataOffset, dataLength).ToArray());
    }

    /* Verifies a corrupt uint.MaxValue chunk size breaks out safely and returns default format and false */
    [Fact]
    public void FormatReader_WithCorruptHugeChunkSize_StopsScanningSafely()
    {
        // Arrange
        byte[] wav = new byte[12 + 8 + 16];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "JUNK"u8.CopyTo(wav.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16, 4), uint.MaxValue);

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(wav);
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.Equal(DefaultFormat, format);
        Assert.False(foundData);
        Assert.Equal(0, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies an exact-size subchunk reaching wavBytes.Length terminates cleanly without overreading */
    [Fact]
    public void FormatReader_WithExactEndJunkChunk_ReturnsDefaultsWithoutOverreading()
    {
        // Arrange
        byte[] wav = new byte[12 + 8 + 4];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "JUNK"u8.CopyTo(wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 4);

        // Act
        AudioFormat format = FormatReader.GetFormatFromWavHeader(wav);
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.Equal(DefaultFormat, format);
        Assert.False(foundData);
        Assert.Equal(0, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies TryGetDataChunk returns false when a valid RIFF/WAVE has fmt but no data subchunk */
    [Fact]
    public void TryGetDataChunk_WithFmtOnlyNoData_ReturnsFalse()
    {
        // Arrange
        byte[] wav = new byte[12 + 8 + 16];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        WriteFmtSubchunk(wav.AsSpan(12), new AudioFormat(48000, 2, 16));

        // Act
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.False(foundData);
        Assert.Equal(0, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies TryGetDataChunk recognizes an 8-byte zero-length data subchunk ending exactly at wavBytes.Length */
    [Fact]
    public void TryGetDataChunk_WithZeroLengthDataChunkAtExactEnd_ReturnsTrueWithZeroLength()
    {
        // Arrange
        byte[] wav = WavWriter.CreateWav([], new AudioFormat(24000, 1, 16));

        // Act
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.True(foundData);
        Assert.Equal(WavWriter.HeaderSize, dataOffset);
        Assert.Equal(0, dataLength);
    }

    /* Verifies TryGetDataChunk clamps a declared data length exceeding the buffer to remaining bytes */
    [Fact]
    public void TryGetDataChunk_WithTruncatedDataChunk_ClampsLengthToAvailableBytes()
    {
        // Arrange
        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        byte[] wav = WavWriter.CreateWav(payload, new AudioFormat(24000, 1, 16));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), 100);

        // Act
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.True(foundData);
        Assert.Equal(WavWriter.HeaderSize, dataOffset);
        Assert.Equal(payload.Length, dataLength);
    }

    /* Verifies TryGetDataChunk stops at the declared data chunk size and excludes trailing LIST metadata */
    [Fact]
    public void TryGetDataChunk_WithTrailingListChunk_ExcludesTrailingMetadata()
    {
        // Arrange
        byte[] payload = [11, 22, 33, 44, 55, 66];
        byte[] wav = new byte[WavWriter.HeaderSize + payload.Length + 8 + 4];
        Span<byte> span = wav;
        "RIFF"u8.CopyTo(span.Slice(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), wav.Length - 8);
        "WAVE"u8.CopyTo(span.Slice(8, 4));
        WriteFmtSubchunk(span.Slice(12), new AudioFormat(24000, 1, 16));
        "data"u8.CopyTo(span.Slice(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), payload.Length);
        payload.CopyTo(span.Slice(44));
        int listOffset = 44 + payload.Length;
        "LIST"u8.CopyTo(span.Slice(listOffset, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(listOffset + 4, 4), 4);
        "INFO"u8.CopyTo(span.Slice(listOffset + 8, 4));

        // Act
        bool foundData = FormatReader.TryGetDataChunk(wav, out int dataOffset, out int dataLength);

        // Assert
        Assert.True(foundData);
        Assert.Equal(WavWriter.HeaderSize, dataOffset);
        Assert.Equal(payload.Length, dataLength);
        Assert.Equal(payload, wav.AsSpan(dataOffset, dataLength).ToArray());
    }

    /* Verifies TryReadWavMetadata reads format and data bounds from canonical and padded-chunk WAV streams */
    [Fact]
    public void TryReadWavMetadata_WithCanonicalAndJunkChunks_ParsesFormatAndBounds()
    {
        // Arrange - canonical
        var expected = new AudioFormat(44100, 2, 16);
        byte[] pcm = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[] canonical = WavWriter.CreateWav(pcm, expected);
        using var canonicalStream = new MemoryStream(canonical);

        // Act & Assert - canonical
        Assert.True(FormatReader.TryReadWavMetadata(canonicalStream, out var cFmt, out long cOff, out long cLen));
        Assert.Equal(expected, cFmt);
        Assert.Equal(WavWriter.HeaderSize, cOff);
        Assert.Equal(pcm.Length, cLen);

        // Arrange - odd-sized leading JUNK chunk before fmt and data
        byte[] padded = new byte[12 + 14 + 24 + 8 + pcm.Length];
        Span<byte> span = padded;
        "RIFF"u8.CopyTo(span.Slice(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), padded.Length - 8);
        "WAVE"u8.CopyTo(span.Slice(8, 4));
        "JUNK"u8.CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 5);
        WriteFmtSubchunk(span.Slice(26), expected);
        "data"u8.CopyTo(span.Slice(50, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(54, 4), 999);
        pcm.CopyTo(span.Slice(58));
        using var paddedStream = new MemoryStream(padded);

        // Act & Assert - odd JUNK and clamped truncated data length
        Assert.True(FormatReader.TryReadWavMetadata(paddedStream, out var pFmt, out long pOff, out long pLen));
        Assert.Equal(expected, pFmt);
        Assert.Equal(58, pOff);
        Assert.Equal(pcm.Length, pLen);
    }

    /* Verifies TryReadWavMetadata returns false when a stream is empty or has no data subchunk */
    [Fact]
    public void TryReadWavMetadata_WithMissingDataOrInvalidStream_ReturnsFalse()
    {
        // Arrange
        byte[] fmtOnly = new byte[12 + 8 + 16];
        "RIFF"u8.CopyTo(fmtOnly.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(fmtOnly.AsSpan(4, 4), fmtOnly.Length - 8);
        "WAVE"u8.CopyTo(fmtOnly.AsSpan(8, 4));
        WriteFmtSubchunk(fmtOnly.AsSpan(12), new AudioFormat(48000, 2, 16));

        using var fmtOnlyStream = new MemoryStream(fmtOnly);
        using var emptyStream = new MemoryStream([]);

        // Act & Assert
        Assert.False(FormatReader.TryReadWavMetadata(fmtOnlyStream, out _, out _, out _));
        Assert.False(FormatReader.TryReadWavMetadata(emptyStream, out _, out _, out _));
    }
}
