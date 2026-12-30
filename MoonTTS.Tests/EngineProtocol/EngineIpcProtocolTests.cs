using System.Buffers.Binary;
using System.Text;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.EngineProtocol;

/* File Structure:
        - EngineIpcProtocolTests (Class)
            - WriteAndReadFrameAsync_WithEmptyPayloadOpcodes_RoundTripsHeaderAndEmptyPayload(EngineOpcode opcode)
            - WriteAndReadFrameAsync_WithBinaryPcmPayload_RoundTripsExactBytes()
            - WriteAndReadFrameAsync_WithMultipleSequentialFrames_ReadsInOrderAndReturnsNullAtEof()
            - WriteAndReadFrameAsync_WithExactMaxPayloadSize_RoundTripsSuccessfully()
            - WriteJsonFrameAsync_AndReadJson_WithEngineMetadataMessage_RoundTripsAndUsesCamelCase()
            - WriteJsonFrameAsync_AndReadJson_WithLoadModelRequest_RoundTripsAndUsesCamelCase()
            - WriteJsonFrameAsync_AndReadJson_WithVoicesResponse_RoundTripsAndUsesCamelCase()
            - WriteJsonFrameAsync_AndReadJson_WithSynthesizeRequest_RoundTripsAndUsesCamelCase()
            - WriteJsonFrameAsync_AndReadJson_WithEngineErrorMessage_RoundTripsAndUsesCamelCase()
            - ReadJson_WithNullJsonLiteral_ThrowsInvalidDataException()
            - ReadFrameAsync_AtCleanZeroByteEof_ReturnsNull()
            - ReadFrameAsync_WithTruncatedHeader_ThrowsEndOfStreamException(int byteCount)
            - ReadFrameAsync_WithTruncatedPayload_ThrowsEndOfStreamException()
            - ReadFrameAsync_WithBadMagicBytes_ThrowsInvalidDataException(byte first, byte second)
            - ReadFrameAsync_WithOversizedHeaderPayloadLength_ThrowsInvalidDataException(uint claimedLength)
            - WriteFrameAsync_WithPayloadExceedingMaxPayloadSize_ThrowsInvalidOperationException()
            - WriteFrameAsync_WithSmallAndThresholdPayload_CoalescesIntoSingleWriteAndRoundTrips(int payloadLength)
            - WriteCountingStream (Class)
*/

/* Unit tests for EngineIpcProtocol binary framing and EngineProtocolJsonContext AOT JSON serialization */
public sealed class EngineIpcProtocolTests
{
    /* Verifies empty-payload control opcodes write the exact 8-byte header and round-trip cleanly */
    [Theory]
    [InlineData(EngineOpcode.Ping)]
    [InlineData(EngineOpcode.Pong)]
    [InlineData(EngineOpcode.EndOfStream)]
    [InlineData(EngineOpcode.GetMetadata)]
    [InlineData(EngineOpcode.ListVoices)]
    [InlineData(EngineOpcode.ModelLoaded)]
    [InlineData(EngineOpcode.Cancel)]
    [InlineData(EngineOpcode.Shutdown)]
    public async Task WriteAndReadFrameAsync_WithEmptyPayloadOpcodes_RoundTripsHeaderAndEmptyPayload(EngineOpcode opcode)
    {
        // Arrange
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteFrameAsync(stream, opcode, ReadOnlyMemory<byte>.Empty);
        byte[] wire = stream.ToArray();
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(EngineIpcProtocol.HeaderSize, wire.Length);
        Assert.Equal(EngineIpcProtocol.MagicFirst, wire[0]);
        Assert.Equal(EngineIpcProtocol.MagicSecond, wire[1]);
        Assert.Equal((byte)opcode, wire[2]);
        Assert.Equal(0, wire[3]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4, 4)));

        Assert.NotNull(frame);
        Assert.Equal(opcode, frame.Value.Opcode);
        Assert.Equal(0, frame.Value.Flags);
        Assert.True(frame.Value.Payload.IsEmpty);
    }

    /* Verifies binary PCM AudioChunk payloads round-trip byte-for-byte with big-endian length framing */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithBinaryPcmPayload_RoundTripsExactBytes()
    {
        // Arrange
        byte[] pcm = [0x00, 0xFF, 0x80, 0x7F, 0x01, 0xFE, 0x12, 0x34, 0xAB, 0xCD];
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.AudioChunk, pcm);
        byte[] wire = stream.ToArray();
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(EngineIpcProtocol.HeaderSize + pcm.Length, wire.Length);
        Assert.Equal((uint)pcm.Length, BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4, 4)));
        Assert.Equal(pcm, wire[EngineIpcProtocol.HeaderSize..]);

        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.AudioChunk, frame.Value.Opcode);
        Assert.Equal(0, frame.Value.Flags);
        Assert.Equal(pcm, frame.Value.Payload.ToArray());
    }

    /* Verifies multiple sequential frames read back in order and return null on subsequent clean EOF */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithMultipleSequentialFrames_ReadsInOrderAndReturnsNullAtEof()
    {
        // Arrange
        byte[] chunk = [0x10, 0x20, 0x30, 0x40];
        using var stream = new MemoryStream();
        await EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.Ping, ReadOnlyMemory<byte>.Empty);
        await EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.AudioChunk, chunk);
        await EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.EndOfStream, ReadOnlyMemory<byte>.Empty);
        stream.Position = 0;

        // Act
        EngineFrame? first = await EngineIpcProtocol.ReadFrameAsync(stream);
        EngineFrame? second = await EngineIpcProtocol.ReadFrameAsync(stream);
        EngineFrame? third = await EngineIpcProtocol.ReadFrameAsync(stream);
        EngineFrame? eof = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(first);
        Assert.Equal(EngineOpcode.Ping, first.Value.Opcode);
        Assert.True(first.Value.Payload.IsEmpty);

        Assert.NotNull(second);
        Assert.Equal(EngineOpcode.AudioChunk, second.Value.Opcode);
        Assert.Equal(chunk, second.Value.Payload.ToArray());

        Assert.NotNull(third);
        Assert.Equal(EngineOpcode.EndOfStream, third.Value.Opcode);
        Assert.True(third.Value.Payload.IsEmpty);

        Assert.Null(eof);
    }

    /* Verifies a payload of exact MaxPayloadSize writes and reads cleanly at the boundary */
    [Fact]
    public async Task WriteAndReadFrameAsync_WithExactMaxPayloadSize_RoundTripsSuccessfully()
    {
        // Arrange
        byte[] payload = new byte[EngineIpcProtocol.MaxPayloadSize];
        payload[0] = 0xAA;
        payload[payload.Length / 2] = 0x55;
        payload[^1] = 0xEE;
        using var stream = new MemoryStream(EngineIpcProtocol.HeaderSize + payload.Length);

        // Act
        await EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.AudioChunk, payload);
        long writtenLength = stream.Length;
        Assert.True(stream.TryGetBuffer(out ArraySegment<byte> wire));
        uint encodedPayloadLength = BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4, 4));
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Equal(EngineIpcProtocol.HeaderSize + (long)EngineIpcProtocol.MaxPayloadSize, writtenLength);
        Assert.Equal((uint)EngineIpcProtocol.MaxPayloadSize, encodedPayloadLength);
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.AudioChunk, frame.Value.Opcode);
        Assert.Equal(0, frame.Value.Flags);
        ReadOnlySpan<byte> roundTripped = frame.Value.Payload.Span;
        Assert.Equal(EngineIpcProtocol.MaxPayloadSize, roundTripped.Length);
        Assert.Equal(0xAA, roundTripped[0]);
        Assert.Equal(0x55, roundTripped[roundTripped.Length / 2]);
        Assert.Equal(0xEE, roundTripped[^1]);
        Assert.Equal(stream.Length, stream.Position);
    }

    /* Verifies EngineMetadataMessage round-trips through WriteJsonFrameAsync/ReadJson with camelCase wire keys */
    [Fact]
    public async Task WriteJsonFrameAsync_AndReadJson_WithEngineMetadataMessage_RoundTripsAndUsesCamelCase()
    {
        // Arrange
        var message = new EngineMetadataMessage
        {
            EngineId = "kokoro",
            EngineName = "Kokoro TTS",
            Version = "1.2.0",
            Author = "MoonTTS",
            AudioFormat = new EngineAudioFormat
            {
                SampleRate = 24000,
                Channels = 1,
                BitDepth = 16,
                Encoding = "PCM_SIGNED"
            },
            SupportsStreaming = true,
            SupportsSpeedAdjustment = true,
            SupportsPitchAdjustment = false
        };
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteJsonFrameAsync(
            stream,
            EngineOpcode.MetadataResponse,
            message,
            EngineProtocolJsonContext.Default.EngineMetadataMessage);
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.MetadataResponse, frame.Value.Opcode);

        string json = Encoding.UTF8.GetString(frame.Value.Payload.Span);
        Assert.Contains("\"engineId\":", json, StringComparison.Ordinal);
        Assert.Contains("\"engineName\":", json, StringComparison.Ordinal);
        Assert.Contains("\"audioFormat\":", json, StringComparison.Ordinal);
        Assert.Contains("\"sampleRate\":", json, StringComparison.Ordinal);
        Assert.Contains("\"bitDepth\":", json, StringComparison.Ordinal);
        Assert.Contains("\"supportsStreaming\":", json, StringComparison.Ordinal);
        Assert.Contains("\"supportsSpeedAdjustment\":", json, StringComparison.Ordinal);
        Assert.Contains("\"supportsPitchAdjustment\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"EngineId\":", json, StringComparison.Ordinal);

        EngineMetadataMessage actual = EngineIpcProtocol.ReadJson(
            frame.Value,
            EngineProtocolJsonContext.Default.EngineMetadataMessage);
        Assert.Equal(message.EngineId, actual.EngineId);
        Assert.Equal(message.EngineName, actual.EngineName);
        Assert.Equal(message.Version, actual.Version);
        Assert.Equal(message.Author, actual.Author);
        Assert.Equal(message.AudioFormat.SampleRate, actual.AudioFormat.SampleRate);
        Assert.Equal(message.AudioFormat.Channels, actual.AudioFormat.Channels);
        Assert.Equal(message.AudioFormat.BitDepth, actual.AudioFormat.BitDepth);
        Assert.Equal(message.AudioFormat.Encoding, actual.AudioFormat.Encoding);
        Assert.Equal(message.SupportsStreaming, actual.SupportsStreaming);
        Assert.Equal(message.SupportsSpeedAdjustment, actual.SupportsSpeedAdjustment);
        Assert.Equal(message.SupportsPitchAdjustment, actual.SupportsPitchAdjustment);
    }

    /* Verifies LoadModelRequest round-trips through WriteJsonFrameAsync/ReadJson with camelCase wire keys */
    [Fact]
    public async Task WriteJsonFrameAsync_AndReadJson_WithLoadModelRequest_RoundTripsAndUsesCamelCase()
    {
        // Arrange
        var message = new LoadModelRequest
        {
            ModelId = "v1-fp16",
            ModelDirectory = "/tmp/models/kokoro",
            Files = ["model.onnx", "voices.bin"]
        };
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteJsonFrameAsync(
            stream,
            EngineOpcode.LoadModel,
            message,
            EngineProtocolJsonContext.Default.LoadModelRequest);
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.LoadModel, frame.Value.Opcode);

        string json = Encoding.UTF8.GetString(frame.Value.Payload.Span);
        Assert.Contains("\"modelId\":", json, StringComparison.Ordinal);
        Assert.Contains("\"modelDirectory\":", json, StringComparison.Ordinal);
        Assert.Contains("\"files\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ModelId\":", json, StringComparison.Ordinal);

        LoadModelRequest actual = EngineIpcProtocol.ReadJson(
            frame.Value,
            EngineProtocolJsonContext.Default.LoadModelRequest);
        Assert.Equal(message.ModelId, actual.ModelId);
        Assert.Equal(message.ModelDirectory, actual.ModelDirectory);
        Assert.Equal(message.Files, actual.Files);
    }

    /* Verifies VoicesResponse round-trips through WriteJsonFrameAsync/ReadJson with camelCase wire keys */
    [Fact]
    public async Task WriteJsonFrameAsync_AndReadJson_WithVoicesResponse_RoundTripsAndUsesCamelCase()
    {
        // Arrange
        var message = new VoicesResponse
        {
            Voices =
            [
                new VoiceEntry { Id = "af_bella", Name = "Bella", Language = "en-US" },
                new VoiceEntry { Id = "bf_emma", Name = null, Language = null }
            ]
        };
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteJsonFrameAsync(
            stream,
            EngineOpcode.VoicesResponse,
            message,
            EngineProtocolJsonContext.Default.VoicesResponse);
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.VoicesResponse, frame.Value.Opcode);

        string json = Encoding.UTF8.GetString(frame.Value.Payload.Span);
        Assert.Contains("\"voices\":", json, StringComparison.Ordinal);
        Assert.Contains("\"id\":", json, StringComparison.Ordinal);
        Assert.Contains("\"name\":", json, StringComparison.Ordinal);
        Assert.Contains("\"language\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Voices\":", json, StringComparison.Ordinal);

        VoicesResponse actual = EngineIpcProtocol.ReadJson(
            frame.Value,
            EngineProtocolJsonContext.Default.VoicesResponse);
        Assert.Equal(2, actual.Voices.Count);
        Assert.Equal("af_bella", actual.Voices[0].Id);
        Assert.Equal("Bella", actual.Voices[0].Name);
        Assert.Equal("en-US", actual.Voices[0].Language);
        Assert.Equal("bf_emma", actual.Voices[1].Id);
        Assert.Null(actual.Voices[1].Name);
        Assert.Null(actual.Voices[1].Language);
    }

    /* Verifies SynthesizeRequest round-trips through WriteJsonFrameAsync/ReadJson with camelCase wire keys */
    [Fact]
    public async Task WriteJsonFrameAsync_AndReadJson_WithSynthesizeRequest_RoundTripsAndUsesCamelCase()
    {
        // Arrange
        var message = new SynthesizeRequest
        {
            Text = "Hello Moon TTS",
            VoiceId = "af_bella",
            Speed = 1.25f,
            Pitch = 0.95f
        };
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteJsonFrameAsync(
            stream,
            EngineOpcode.Synthesize,
            message,
            EngineProtocolJsonContext.Default.SynthesizeRequest);
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.Synthesize, frame.Value.Opcode);

        string json = Encoding.UTF8.GetString(frame.Value.Payload.Span);
        Assert.Contains("\"text\":", json, StringComparison.Ordinal);
        Assert.Contains("\"voiceId\":", json, StringComparison.Ordinal);
        Assert.Contains("\"speed\":", json, StringComparison.Ordinal);
        Assert.Contains("\"pitch\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"VoiceId\":", json, StringComparison.Ordinal);

        SynthesizeRequest actual = EngineIpcProtocol.ReadJson(
            frame.Value,
            EngineProtocolJsonContext.Default.SynthesizeRequest);
        Assert.Equal(message.Text, actual.Text);
        Assert.Equal(message.VoiceId, actual.VoiceId);
        Assert.Equal(message.Speed, actual.Speed);
        Assert.Equal(message.Pitch, actual.Pitch);
    }

    /* Verifies EngineErrorMessage round-trips through WriteJsonFrameAsync/ReadJson with camelCase wire keys */
    [Fact]
    public async Task WriteJsonFrameAsync_AndReadJson_WithEngineErrorMessage_RoundTripsAndUsesCamelCase()
    {
        // Arrange
        var message = new EngineErrorMessage
        {
            Code = "MODEL_LOAD_FAILED",
            Message = "Missing ONNX graph."
        };
        using var stream = new MemoryStream();

        // Act
        await EngineIpcProtocol.WriteJsonFrameAsync(
            stream,
            EngineOpcode.Error,
            message,
            EngineProtocolJsonContext.Default.EngineErrorMessage);
        stream.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.Error, frame.Value.Opcode);

        string json = Encoding.UTF8.GetString(frame.Value.Payload.Span);
        Assert.Contains("\"code\":", json, StringComparison.Ordinal);
        Assert.Contains("\"message\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Code\":", json, StringComparison.Ordinal);

        EngineErrorMessage actual = EngineIpcProtocol.ReadJson(
            frame.Value,
            EngineProtocolJsonContext.Default.EngineErrorMessage);
        Assert.Equal(message.Code, actual.Code);
        Assert.Equal(message.Message, actual.Message);
    }

    /* Verifies ReadJson throws InvalidDataException when a JSON control frame deserializes to null */
    [Fact]
    public void ReadJson_WithNullJsonLiteral_ThrowsInvalidDataException()
    {
        // Arrange
        var frame = new EngineFrame(EngineOpcode.Error, 0, "null"u8.ToArray());

        // Act & Assert
        Assert.Throws<InvalidDataException>(() =>
            EngineIpcProtocol.ReadJson(frame, EngineProtocolJsonContext.Default.EngineErrorMessage));
    }

    /* Verifies ReadFrameAsync returns null on an empty stream representing clean EOF between frames */
    [Fact]
    public async Task ReadFrameAsync_AtCleanZeroByteEof_ReturnsNull()
    {
        // Arrange
        using var stream = new MemoryStream();

        // Act
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(stream);

        // Assert
        Assert.Null(frame);
    }

    /* Verifies ReadFrameAsync throws EndOfStreamException when fewer than HeaderSize bytes precede EOF */
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    public async Task ReadFrameAsync_WithTruncatedHeader_ThrowsEndOfStreamException(int byteCount)
    {
        // Arrange
        byte[] bytes = [EngineIpcProtocol.MagicFirst, EngineIpcProtocol.MagicSecond, (byte)EngineOpcode.Ping, 0, 0, 0, 0];
        using var stream = new MemoryStream(bytes[..byteCount]);

        // Act & Assert
        EndOfStreamException ex = await Assert.ThrowsAsync<EndOfStreamException>(() =>
            EngineIpcProtocol.ReadFrameAsync(stream).AsTask());
        Assert.Equal("Engine IPC stream ended in the middle of a frame header.", ex.Message);
    }

    /* Verifies ReadFrameAsync throws EndOfStreamException when stream ends before declared payload completes */
    [Fact]
    public async Task ReadFrameAsync_WithTruncatedPayload_ThrowsEndOfStreamException()
    {
        // Arrange
        byte[] bytes = new byte[EngineIpcProtocol.HeaderSize + 5];
        bytes[0] = EngineIpcProtocol.MagicFirst;
        bytes[1] = EngineIpcProtocol.MagicSecond;
        bytes[2] = (byte)EngineOpcode.AudioChunk;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), 16u);
        using var stream = new MemoryStream(bytes);

        // Act & Assert
        await Assert.ThrowsAsync<EndOfStreamException>(() => EngineIpcProtocol.ReadFrameAsync(stream).AsTask());
    }

    /* Verifies ReadFrameAsync throws InvalidDataException when the frame header lacks valid magic bytes */
    [Theory]
    [InlineData(0x00, 0x54)]
    [InlineData(0x4D, 0x00)]
    [InlineData(0x54, 0x4D)]
    public async Task ReadFrameAsync_WithBadMagicBytes_ThrowsInvalidDataException(byte first, byte second)
    {
        // Arrange
        byte[] header = new byte[EngineIpcProtocol.HeaderSize];
        header[0] = first;
        header[1] = second;
        header[2] = (byte)EngineOpcode.Ping;
        using var stream = new MemoryStream(header);

        // Act & Assert
        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            EngineIpcProtocol.ReadFrameAsync(stream).AsTask());
        Assert.Equal("Engine IPC frame has invalid magic bytes; the stream is out of sync.", ex.Message);
    }

    /* Verifies ReadFrameAsync throws InvalidDataException when the header declares a payload larger than MaxPayloadSize */
    [Theory]
    [InlineData((uint)(EngineIpcProtocol.MaxPayloadSize + 1))]
    [InlineData(uint.MaxValue)]
    public async Task ReadFrameAsync_WithOversizedHeaderPayloadLength_ThrowsInvalidDataException(uint claimedLength)
    {
        // Arrange
        byte[] header = new byte[EngineIpcProtocol.HeaderSize];
        header[0] = EngineIpcProtocol.MagicFirst;
        header[1] = EngineIpcProtocol.MagicSecond;
        header[2] = (byte)EngineOpcode.AudioChunk;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), claimedLength);
        using var stream = new MemoryStream(header);

        // Act & Assert
        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            EngineIpcProtocol.ReadFrameAsync(stream).AsTask());
        Assert.Equal($"Invalid engine IPC payload size: {claimedLength} bytes.", ex.Message);
    }

    /* Verifies WriteFrameAsync throws InvalidOperationException without writing when payload exceeds MaxPayloadSize */
    [Fact]
    public async Task WriteFrameAsync_WithPayloadExceedingMaxPayloadSize_ThrowsInvalidOperationException()
    {
        // Arrange
        byte[] oversized = new byte[EngineIpcProtocol.MaxPayloadSize + 1];
        using var stream = new MemoryStream();

        // Act & Assert
        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EngineIpcProtocol.WriteFrameAsync(stream, EngineOpcode.AudioChunk, oversized).AsTask());
        Assert.Equal($"Engine IPC payload too large: {oversized.Length} bytes.", ex.Message);
        Assert.Equal(0, stream.Length);
    }

    /* Verifies payloads at or below 64 KiB are coalesced with the 8-byte header into a single WriteAsync call */
    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    [InlineData(65536)]
    public async Task WriteFrameAsync_WithSmallAndThresholdPayload_CoalescesIntoSingleWriteAndRoundTrips(int payloadLength)
    {
        // Arrange
        byte[] payload = new byte[payloadLength];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i & 0xFF);

        using var counting = new WriteCountingStream();

        // Act
        await EngineIpcProtocol.WriteFrameAsync(counting, EngineOpcode.AudioChunk, payload);
        counting.Inner.Position = 0;
        EngineFrame? frame = await EngineIpcProtocol.ReadFrameAsync(counting.Inner);

        // Assert
        Assert.Equal(1, counting.WriteCount);
        Assert.NotNull(frame);
        Assert.Equal(EngineOpcode.AudioChunk, frame.Value.Opcode);
        Assert.Equal(payload, frame.Value.Payload.ToArray());
    }

    /* Helper stream counting write invocations while buffering written bytes in memory */
    private sealed class WriteCountingStream : Stream
    {
        public MemoryStream Inner { get; } = new();
        public int WriteCount { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Inner.Length;
        public override long Position { get => Inner.Position; set => Inner.Position = value; }

        public override void Flush() => Inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => Inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCount++;
            Inner.Write(buffer, offset, count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            return Inner.WriteAsync(buffer, cancellationToken);
        }
    }
}
