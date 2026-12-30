using System.Buffers.Binary;
using MoonTTS.Domain.Audio;

namespace MoonTTS.Core.Utilities;

/* File Structure:
        - FormatReader (Class)
            - DefaultFormat
            - GetFormatFromWavHeader(byte[] wavBytes) : AudioFormat
            - GetFormatFromWavHeader(ReadOnlySpan<byte> wavBytes) : AudioFormat
            - TryGetDataChunk(ReadOnlySpan<byte> wavBytes, out int dataOffset, out int dataLength) : bool
            - TryReadWavMetadata(Stream stream, out AudioFormat format, out long dataOffset, out long dataLength) : bool
            - HasRiffWaveHeader(ReadOnlySpan<byte> wavBytes) : bool
*/

/* Utility for extracting audio format and data subchunk bounds from RIFF/WAVE headers */
public class FormatReader
{
    private static readonly AudioFormat DefaultFormat = new(24000, 1, 16);

    /* Extracts PCM audio format from a WAV byte array, falling back to DefaultFormat on invalid input */
    public static AudioFormat GetFormatFromWavHeader(byte[] wavBytes) =>
        wavBytes == null ? DefaultFormat : GetFormatFromWavHeader((ReadOnlySpan<byte>)wavBytes);

    /* Scans RIFF subchunks for "fmt " and extracts PCM audio format, falling back to DefaultFormat */
    public static AudioFormat GetFormatFromWavHeader(ReadOnlySpan<byte> wavBytes)
    {
        if (!HasRiffWaveHeader(wavBytes))
            return DefaultFormat;

        long offset = 12;
        while (offset + 8 <= wavBytes.Length)
        {
            ReadOnlySpan<byte> chunkId = wavBytes.Slice((int)offset, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.Slice((int)offset + 4, 4));
            long dataStart = offset + 8;

            if (chunkId.SequenceEqual("fmt "u8))
            {
                if (chunkSize < 16 || dataStart + 16 > wavBytes.Length)
                    return DefaultFormat;

                short channels = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.Slice((int)dataStart + 2, 2));
                int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.Slice((int)dataStart + 4, 4));
                short bitDepth = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.Slice((int)dataStart + 14, 2));

                return sampleRate > 0 && channels > 0 && bitDepth > 0
                    ? new AudioFormat(sampleRate, channels, bitDepth)
                    : DefaultFormat;
            }

            long nextOffset = dataStart + (long)chunkSize + (chunkSize & 1u);
            if (nextOffset <= offset || nextOffset > wavBytes.Length)
                break;

            offset = nextOffset;
        }

        return DefaultFormat;
    }

    /* Scans RIFF subchunks for "data" and outputs its payload offset and buffer-clamped length */
    public static bool TryGetDataChunk(ReadOnlySpan<byte> wavBytes, out int dataOffset, out int dataLength)
    {
        dataOffset = 0;
        dataLength = 0;

        if (!HasRiffWaveHeader(wavBytes))
            return false;

        long offset = 12;
        while (offset + 8 <= wavBytes.Length)
        {
            ReadOnlySpan<byte> chunkId = wavBytes.Slice((int)offset, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.Slice((int)offset + 4, 4));
            long dataStart = offset + 8;

            if (chunkId.SequenceEqual("data"u8))
            {
                dataOffset = (int)dataStart;
                dataLength = (int)Math.Min((long)chunkSize, wavBytes.Length - dataStart);
                return true;
            }

            long nextOffset = dataStart + (long)chunkSize + (chunkSize & 1u);
            if (nextOffset <= offset || nextOffset > wavBytes.Length)
                break;

            offset = nextOffset;
        }

        return false;
    }

    /* Scans a seekable WAV stream for "fmt " and "data" subchunks without loading the entire file into memory */
    public static bool TryReadWavMetadata(Stream stream, out AudioFormat format, out long dataOffset, out long dataLength)
    {
        format = DefaultFormat;
        dataOffset = 0;
        dataLength = 0;

        if (stream == null || !stream.CanRead || !stream.CanSeek)
            return false;

        long fileLength = stream.Length;
        if (fileLength < 12)
            return false;

        Span<byte> header = stackalloc byte[12];
        stream.Position = 0;
        if (stream.ReadAtLeast(header, 12, throwOnEndOfStream: false) < 12 || !HasRiffWaveHeader(header))
            return false;

        bool foundFmt = false;
        bool foundData = false;
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> fmtBuffer = stackalloc byte[16];

        long offset = 12;
        while (offset + 8 <= fileLength && !(foundFmt && foundData))
        {
            stream.Position = offset;
            if (stream.ReadAtLeast(chunkHeader, 8, throwOnEndOfStream: false) < 8)
                break;

            ReadOnlySpan<byte> chunkId = chunkHeader.Slice(0, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
            long dataStart = offset + 8;

            if (!foundFmt && chunkId.SequenceEqual("fmt "u8) && chunkSize >= 16 && dataStart + 16 <= fileLength)
            {
                if (stream.ReadAtLeast(fmtBuffer, 16, throwOnEndOfStream: false) == 16)
                {
                    short channels = BinaryPrimitives.ReadInt16LittleEndian(fmtBuffer.Slice(2, 2));
                    int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmtBuffer.Slice(4, 4));
                    short bitDepth = BinaryPrimitives.ReadInt16LittleEndian(fmtBuffer.Slice(14, 2));
                    if (sampleRate > 0 && channels > 0 && bitDepth > 0)
                        format = new AudioFormat(sampleRate, channels, bitDepth);
                    foundFmt = true;
                }
            }
            else if (!foundData && chunkId.SequenceEqual("data"u8))
            {
                dataOffset = dataStart;
                dataLength = Math.Min(chunkSize, fileLength - dataStart);
                foundData = true;
            }

            long nextOffset = dataStart + chunkSize + (chunkSize & 1u);
            if (nextOffset <= offset || nextOffset > fileLength)
                break;

            offset = nextOffset;
        }

        return foundData;
    }

    /* Validates the minimum 12-byte RIFF/WAVE header signatures */
    private static bool HasRiffWaveHeader(ReadOnlySpan<byte> wavBytes) =>
        wavBytes.Length >= 12
        && wavBytes.Slice(0, 4).SequenceEqual("RIFF"u8)
        && wavBytes.Slice(8, 4).SequenceEqual("WAVE"u8);
}