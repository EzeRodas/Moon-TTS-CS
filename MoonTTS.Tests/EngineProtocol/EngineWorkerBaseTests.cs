using System.Buffers.Binary;
using System.Text;
using System.Threading.Channels;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.EngineProtocol;

/* File Structure:
        - EngineWorkerBaseTests (Class)
            - TestTimeout
            - HandleAsync_Ping_SendsPongAndReturnsTrue()
            - HandleAsync_GetMetadata_SendsMetadataResponseAndReturnsTrue()
            - HandleAsync_LoadModel_SendsModelLoadedAndPassesRequest()
            - HandleAsync_LoadModelThrowsWorkerErrorException_SendsMatchingError()
            - HandleAsync_LoadModelThrowsGenericException_SendsModelLoadFailedError()
            - HandleAsync_LoadModelThrowsTypeInitializationException_UnwrapsInnerExceptionMessage()
            - HandleAsync_LoadModelWithMalformedJson_ReturnsInvalidRequestErrorCode()
            - HandleAsync_ListVoices_SendsVoicesResponseAndReturnsTrue()
            - HandleAsync_Synthesize_EmitsNonEmptyAudioChunksThenEndOfStream()
            - HandleAsync_SynthesizeThrowsWorkerErrorException_EmitsMatchingErrorFrame()
            - HandleAsync_SynthesizeThrowsUnexpectedException_EmitsSynthesisFailedErrorFrame()
            - HandleAsync_CancelDuringBlockedSynthesize_CancelsTokenAndEmitsEndOfStream()
            - HandleAsync_OverlappingSynthesizeWhileActive_EmitsBusyErrorAndCompletesOriginalJob()
            - HandleAsync_SynthesizeWithInvalidJson_EmitsInvalidRequestError(string jsonPayload)
            - HandleAsync_UnsupportedOpcode_EmitsUnsupportedOpcodeError(EngineOpcode opcode)
            - HandleAsync_Shutdown_ReturnsFalseAndEmitsNoFrame()
            - WaitForIdleAsync_WithActiveSynthesis_CancelsAndAwaitsJob()
            - WaitForIdleAsync_WhileSynthesisIsGated_DoesNotCompleteUntilJobFinishes()
            - Dispose_WithActiveSynthesis_CancelsSynthesisToken()
            - Dispose_CalledMultipleTimes_DisposesResourcesOnce()
            - HandleAsync_SynthesizeWithOversizedPcmBuffer_SlicesIntoFrameAlignedChunks()
            - CreateJsonFrame<T>(EngineOpcode opcode, T value, ...) : EngineFrame
            - FrameCaptureStream (Class)
                - _lock
                - _pending
                - _frames
                - _position
                - CanRead
                - CanSeek
                - CanWrite
                - Length
                - Position
                - ReadNextFrameAsync() : Task<EngineFrame>
                - TryDequeueFrame(out EngineFrame frame) : bool
                - Write(byte[] buffer, int offset, int count) : void
                - Write(ReadOnlySpan<byte> buffer) : void
                - WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) : ValueTask
                - WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) : Task
                - Flush() : void
                - FlushAsync(CancellationToken cancellationToken) : Task
                - TryDrainFramesLocked() : void
                - Read(byte[] buffer, int offset, int count) : int
                - Seek(long offset, SeekOrigin origin) : long
                - SetLength(long value) : void
            - TestEngineWorker (Class)
                - _disposeResourcesCount
                - MetadataToReturn
                - VoicesToReturn
                - LoadModelHandler
                - SynthesizeHandler
                - LastLoadModelRequest
                - LastSynthesizeRequest
                - DisposeResourcesCount
                - TestEngineWorker(Stream output)
                - GetMetadata() : EngineMetadataMessage
                - ListVoices() : List<VoiceEntry>
                - LoadModelAsync(LoadModelRequest request) : Task
                - SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken) : Task
                - DisposeResources() : void
*/

/* Unit tests for EngineWorkerBase binary frame dispatch, synthesis lifecycle, cancellation, and disposal */
public sealed class EngineWorkerBaseTests
{
    /* Shared deadline applied to all async assertions to prevent hangs */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* Verifies Ping responds with an empty Pong frame and keeps the pump loop running */
    [Fact]
    public async Task HandleAsync_Ping_SendsPongAndReturnsTrue()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var ping = new EngineFrame(EngineOpcode.Ping, 0, ReadOnlyMemory<byte>.Empty);

        // Act
        bool keepRunning = await worker.HandleAsync(ping).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Pong, response.Opcode);
        Assert.True(response.Payload.IsEmpty);
    }

    /* Verifies GetMetadata serializes and emits MetadataResponse with exact engine and audio metadata */
    [Fact]
    public async Task HandleAsync_GetMetadata_SendsMetadataResponseAndReturnsTrue()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            MetadataToReturn = new EngineMetadataMessage
            {
                EngineId = "test-engine",
                EngineName = "Test Engine",
                Version = "1.2.3",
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
            }
        };
        var frame = new EngineFrame(EngineOpcode.GetMetadata, 0, ReadOnlyMemory<byte>.Empty);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineMetadataMessage decoded = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineMetadataMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.MetadataResponse, response.Opcode);
        Assert.Equal("test-engine", decoded.EngineId);
        Assert.Equal("Test Engine", decoded.EngineName);
        Assert.Equal("1.2.3", decoded.Version);
        Assert.Equal("MoonTTS", decoded.Author);
        Assert.Equal(24000, decoded.AudioFormat.SampleRate);
        Assert.Equal(1, decoded.AudioFormat.Channels);
        Assert.Equal(16, decoded.AudioFormat.BitDepth);
        Assert.Equal("PCM_SIGNED", decoded.AudioFormat.Encoding);
        Assert.True(decoded.SupportsStreaming);
        Assert.True(decoded.SupportsSpeedAdjustment);
        Assert.False(decoded.SupportsPitchAdjustment);
    }

    /* Verifies LoadModel forwards the decoded request and replies with an empty ModelLoaded frame */
    [Fact]
    public async Task HandleAsync_LoadModel_SendsModelLoadedAndPassesRequest()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var request = new LoadModelRequest
        {
            ModelId = "test-engine/voice-a",
            ModelDirectory = "/models/voice-a",
            Files = ["model.onnx", "voices.json"]
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.LoadModel,
            request,
            EngineProtocolJsonContext.Default.LoadModelRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.ModelLoaded, response.Opcode);
        Assert.True(response.Payload.IsEmpty);
        Assert.Equal("test-engine/voice-a", worker.LastLoadModelRequest?.ModelId);
        Assert.Equal("/models/voice-a", worker.LastLoadModelRequest?.ModelDirectory);
        Assert.Equal(new[] { "model.onnx", "voices.json" }, worker.LastLoadModelRequest?.Files);
    }

    /* Verifies WorkerErrorException during LoadModel emits an Error frame with matching code and message */
    [Fact]
    public async Task HandleAsync_LoadModelThrowsWorkerErrorException_SendsMatchingError()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            LoadModelHandler = _ => throw new WorkerErrorException("missing_file", "model.onnx not found")
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.LoadModel,
            new LoadModelRequest { ModelId = "test-engine/missing" },
            EngineProtocolJsonContext.Default.LoadModelRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("missing_file", error.Code);
        Assert.Equal("model.onnx not found", error.Message);
    }

    /* Verifies unexpected exceptions during LoadModel emit an Error frame with code model_load_failed */
    [Fact]
    public async Task HandleAsync_LoadModelThrowsGenericException_SendsModelLoadFailedError()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            LoadModelHandler = _ => throw new InvalidOperationException("corrupted weights")
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.LoadModel,
            new LoadModelRequest { ModelId = "test-engine/corrupt" },
            EngineProtocolJsonContext.Default.LoadModelRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("model_load_failed", error.Code);
        Assert.Equal("corrupted weights", error.Message);
    }

    /* Verifies TypeInitializationException during LoadModel unwraps its InnerException message for clear AOT diagnostics */
    [Fact]
    public async Task HandleAsync_LoadModelThrowsTypeInitializationException_UnwrapsInnerExceptionMessage()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            LoadModelHandler = _ => throw new TypeInitializationException(
                "Microsoft.ML.OnnxRuntime.NativeMethods",
                new DllNotFoundException("Unable to load DLL 'onnxruntime' or one of its dependencies."))
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.LoadModel,
            new LoadModelRequest { ModelId = "kokoro/kokoro-v1.0" },
            EngineProtocolJsonContext.Default.LoadModelRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("model_load_failed", error.Code);
        Assert.Contains("onnxruntime", error.Message);
    }

    /* Verifies malformed JSON LoadModel payloads emit an Error frame with code invalid_request */
    [Fact]
    public async Task HandleAsync_LoadModelWithMalformedJson_ReturnsInvalidRequestErrorCode()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var frame = new EngineFrame(
            EngineOpcode.LoadModel,
            0,
            Encoding.UTF8.GetBytes("{not-valid-json"));

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("invalid_request", error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    /* Verifies ListVoices responds with VoicesResponse containing the worker's voice entries */
    [Fact]
    public async Task HandleAsync_ListVoices_SendsVoicesResponseAndReturnsTrue()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            VoicesToReturn =
            [
                new VoiceEntry { Id = "af_heart", Name = "Heart", Language = "en-US" },
                new VoiceEntry { Id = "bf_emma", Name = "Emma", Language = "en-GB" }
            ]
        };
        var frame = new EngineFrame(EngineOpcode.ListVoices, 0, ReadOnlyMemory<byte>.Empty);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        VoicesResponse decoded = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.VoicesResponse);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.VoicesResponse, response.Opcode);
        Assert.Equal(2, decoded.Voices.Count);
        Assert.Equal("af_heart", decoded.Voices[0].Id);
        Assert.Equal("Heart", decoded.Voices[0].Name);
        Assert.Equal("en-US", decoded.Voices[0].Language);
        Assert.Equal("bf_emma", decoded.Voices[1].Id);
        Assert.Equal("Emma", decoded.Voices[1].Name);
        Assert.Equal("en-GB", decoded.Voices[1].Language);
    }

    /* Verifies Synthesize emits non-empty AudioChunk frames in order, skips empty chunks, and terminates with EndOfStream */
    [Fact]
    public async Task HandleAsync_Synthesize_EmitsNonEmptyAudioChunksThenEndOfStream()
    {
        // Arrange
        byte[] chunk1 = [1, 2, 3, 4];
        byte[] chunk2 = [5, 6, 7, 8, 9, 10];
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, _, sendChunk) =>
            {
                await sendChunk(chunk1);
                await sendChunk(ReadOnlyMemory<byte>.Empty);
                await sendChunk(chunk2);
            }
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Hello world", VoiceId = "af_heart", Speed = 1.2f, Pitch = 0.9f },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame first = await capture.ReadNextFrameAsync();
        EngineFrame second = await capture.ReadNextFrameAsync();
        EngineFrame terminal = await capture.ReadNextFrameAsync();
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal("Hello world", worker.LastSynthesizeRequest?.Text);
        Assert.Equal("af_heart", worker.LastSynthesizeRequest?.VoiceId);
        Assert.Equal(1.2f, worker.LastSynthesizeRequest?.Speed);
        Assert.Equal(0.9f, worker.LastSynthesizeRequest?.Pitch);
        Assert.Equal(EngineOpcode.AudioChunk, first.Opcode);
        Assert.Equal(chunk1, first.Payload.ToArray());
        Assert.Equal(EngineOpcode.AudioChunk, second.Opcode);
        Assert.Equal(chunk2, second.Payload.ToArray());
        Assert.Equal(EngineOpcode.EndOfStream, terminal.Opcode);
        Assert.True(terminal.Payload.IsEmpty);
        Assert.False(capture.TryDequeueFrame(out _));
    }

    /* Verifies WorkerErrorException during Synthesize emits an Error frame with matching code and message */
    [Fact]
    public async Task HandleAsync_SynthesizeThrowsWorkerErrorException_EmitsMatchingErrorFrame()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = (_, _, _) => throw new WorkerErrorException("custom_code", "custom msg")
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Fail cleanly", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("custom_code", error.Code);
        Assert.Equal("custom msg", error.Message);
        Assert.False(capture.TryDequeueFrame(out _));
    }

    /* Verifies unexpected exceptions during Synthesize emit an Error frame with code synthesis_failed */
    [Fact]
    public async Task HandleAsync_SynthesizeThrowsUnexpectedException_EmitsSynthesisFailedErrorFrame()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = (_, _, _) => throw new InvalidOperationException("synth boom")
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Fail unexpectedly", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("synthesis_failed", error.Code);
        Assert.Equal("synth boom", error.Message);
        Assert.False(capture.TryDequeueFrame(out _));
    }

    /* Verifies Cancel interrupts an active synthesis job, emits EndOfStream, and leaves the worker ready for subsequent jobs */
    [Fact]
    public async Task HandleAsync_CancelDuringBlockedSynthesize_CancelsTokenAndEmitsEndOfStream()
    {
        // Arrange
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] followUpChunk = [42, 43];
        int jobIndex = 0;

        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, ct, sendChunk) =>
            {
                int current = Interlocked.Increment(ref jobIndex);
                if (current == 1)
                {
                    synthesisStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        tokenCanceled.TrySetResult();
                        throw;
                    }
                }
                else
                {
                    await sendChunk(followUpChunk);
                }
            }
        };

        EngineFrame firstSynth = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Long utterance", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);
        var cancelFrame = new EngineFrame(EngineOpcode.Cancel, 0, ReadOnlyMemory<byte>.Empty);
        EngineFrame secondSynth = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Follow up", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(firstSynth).WaitAsync(TestTimeout);
        await synthesisStarted.Task.WaitAsync(TestTimeout);

        bool cancelKeepRunning = await worker.HandleAsync(cancelFrame).WaitAsync(TestTimeout);
        await tokenCanceled.Task.WaitAsync(TestTimeout);
        EngineFrame firstTerminal = await capture.ReadNextFrameAsync();
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        await worker.HandleAsync(secondSynth).WaitAsync(TestTimeout);
        EngineFrame followUpAudio = await capture.ReadNextFrameAsync();
        EngineFrame followUpTerminal = await capture.ReadNextFrameAsync();
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.True(cancelKeepRunning);
        Assert.Equal(EngineOpcode.EndOfStream, firstTerminal.Opcode);
        Assert.Equal(EngineOpcode.AudioChunk, followUpAudio.Opcode);
        Assert.Equal(followUpChunk, followUpAudio.Payload.ToArray());
        Assert.Equal(EngineOpcode.EndOfStream, followUpTerminal.Opcode);
    }

    /* Verifies a second Synthesize frame while one is active emits Error("busy") without disturbing the original job */
    [Fact]
    public async Task HandleAsync_OverlappingSynthesizeWhileActive_EmitsBusyErrorAndCompletesOriginalJob()
    {
        // Arrange
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] originalChunk = [7, 8, 9, 10];

        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, _, sendChunk) =>
            {
                synthesisStarted.TrySetResult();
                await releaseFirst.Task;
                await sendChunk(originalChunk);
            }
        };

        EngineFrame first = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "First", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);
        EngineFrame overlapping = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Second", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(first).WaitAsync(TestTimeout);
        await synthesisStarted.Task.WaitAsync(TestTimeout);

        bool overlapKeepRunning = await worker.HandleAsync(overlapping).WaitAsync(TestTimeout);
        EngineFrame busyFrame = await capture.ReadNextFrameAsync();
        EngineErrorMessage busyError = EngineIpcProtocol.ReadJson(
            busyFrame,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        releaseFirst.TrySetResult();
        EngineFrame originalAudio = await capture.ReadNextFrameAsync();
        EngineFrame originalTerminal = await capture.ReadNextFrameAsync();
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.True(overlapKeepRunning);
        Assert.Equal(EngineOpcode.Error, busyFrame.Opcode);
        Assert.Equal("busy", busyError.Code);
        Assert.Equal("A synthesis job is already running.", busyError.Message);
        Assert.Equal(EngineOpcode.AudioChunk, originalAudio.Opcode);
        Assert.Equal(originalChunk, originalAudio.Payload.ToArray());
        Assert.Equal(EngineOpcode.EndOfStream, originalTerminal.Opcode);
    }

    /* Verifies malformed, empty, or null JSON Synthesize payloads emit Error("invalid_request") */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not-valid-json")]
    [InlineData("null")]
    public async Task HandleAsync_SynthesizeWithInvalidJson_EmitsInvalidRequestError(string jsonPayload)
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var frame = new EngineFrame(
            EngineOpcode.Synthesize,
            0,
            Encoding.UTF8.GetBytes(jsonPayload));

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("invalid_request", error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    /* Verifies unrecognized or outbound-only opcodes emit Error("unsupported_opcode") */
    [Theory]
    [InlineData((EngineOpcode)0x00)]
    [InlineData((EngineOpcode)0x7F)]
    [InlineData(EngineOpcode.Error)]
    public async Task HandleAsync_UnsupportedOpcode_EmitsUnsupportedOpcodeError(EngineOpcode opcode)
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var frame = new EngineFrame(opcode, 0, ReadOnlyMemory<byte>.Empty);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        EngineFrame response = await capture.ReadNextFrameAsync();
        EngineErrorMessage error = EngineIpcProtocol.ReadJson(
            response,
            EngineProtocolJsonContext.Default.EngineErrorMessage);

        // Assert
        Assert.True(keepRunning);
        Assert.Equal(EngineOpcode.Error, response.Opcode);
        Assert.Equal("unsupported_opcode", error.Code);
        Assert.Equal($"Opcode {opcode} is not supported.", error.Message);
    }

    /* Verifies Shutdown returns false and does not emit any reply frame */
    [Fact]
    public async Task HandleAsync_Shutdown_ReturnsFalseAndEmitsNoFrame()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var frame = new EngineFrame(EngineOpcode.Shutdown, 0, ReadOnlyMemory<byte>.Empty);

        // Act
        bool keepRunning = await worker.HandleAsync(frame).WaitAsync(TestTimeout);

        // Assert
        Assert.False(keepRunning);
        Assert.False(capture.TryDequeueFrame(out _));
    }

    /* Verifies WaitForIdleAsync cancels any running synthesis job and waits until its EndOfStream frame is written */
    [Fact]
    public async Task WaitForIdleAsync_WithActiveSynthesis_CancelsAndAwaitsJob()
    {
        // Arrange
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool wasCanceled = false;
        bool jobFinished = false;

        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, ct, _) =>
            {
                synthesisStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    wasCanceled = true;
                    throw;
                }
                finally
                {
                    jobFinished = true;
                }
            }
        };

        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Cancel on idle", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        await synthesisStarted.Task.WaitAsync(TestTimeout);
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);
        EngineFrame terminal = await capture.ReadNextFrameAsync();

        // Assert
        Assert.True(wasCanceled);
        Assert.True(jobFinished);
        Assert.Equal(EngineOpcode.EndOfStream, terminal.Opcode);
    }

    /* Verifies WaitForIdleAsync waits for a gated synthesis job to finish rather than returning immediately */
    [Fact]
    public async Task WaitForIdleAsync_WhileSynthesisIsGated_DoesNotCompleteUntilJobFinishes()
    {
        // Arrange
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseJob = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool jobFinished = false;

        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, ct, _) =>
            {
                using CancellationTokenRegistration _ = ct.Register(() => tokenCanceled.TrySetResult());
                synthesisStarted.TrySetResult();
                await releaseJob.Task;
                jobFinished = true;
            }
        };

        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Gated job", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        await synthesisStarted.Task.WaitAsync(TestTimeout);

        Task waitTask = worker.WaitForIdleAsync();
        await tokenCanceled.Task.WaitAsync(TestTimeout);
        Task completedEarly = await Task.WhenAny(waitTask, Task.Delay(50));

        // Assert
        Assert.NotSame(waitTask, completedEarly);
        Assert.False(waitTask.IsCompleted);
        Assert.False(jobFinished);

        releaseJob.TrySetResult();
        await waitTask.WaitAsync(TestTimeout);
        EngineFrame terminal = await capture.ReadNextFrameAsync();

        Assert.True(jobFinished);
        Assert.Equal(EngineOpcode.EndOfStream, terminal.Opcode);
    }

    /* Verifies Dispose cancels the active synthesis job's CancellationToken */
    [Fact]
    public async Task Dispose_WithActiveSynthesis_CancelsSynthesisToken()
    {
        // Arrange
        var synthesisStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var capture = new FrameCaptureStream();
        var worker = new TestEngineWorker(capture)
        {
            SynthesizeHandler = async (_, ct, _) =>
            {
                synthesisStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    tokenCanceled.TrySetResult();
                    throw;
                }
            }
        };

        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Dispose mid-synthesis", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        await synthesisStarted.Task.WaitAsync(TestTimeout);
        worker.Dispose();
        await tokenCanceled.Task.WaitAsync(TestTimeout);

        // Assert
        Assert.True(tokenCanceled.Task.IsCompletedSuccessfully);
        Assert.Equal(1, worker.DisposeResourcesCount);
    }

    /* Verifies repeated Dispose calls invoke DisposeResources exactly once */
    [Fact]
    public void Dispose_CalledMultipleTimes_DisposesResourcesOnce()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        var worker = new TestEngineWorker(capture);

        // Act
        worker.Dispose();
        worker.Dispose();

        // Assert
        Assert.Equal(1, worker.DisposeResourcesCount);
    }

    /* Verifies LoadModel is rejected with a busy error while a synthesis job is actively running */
    [Fact]
    public async Task HandleAsync_LoadModelWhileSynthesisActive_EmitsBusyError()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        worker.SynthesizeHandler = async (_, ct, _) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
        };

        var synthFrame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Hello", VoiceId = "v1", Speed = 1.0f },
            EngineProtocolJsonContext.Default.SynthesizeRequest);
        var loadFrame = CreateJsonFrame(
            EngineOpcode.LoadModel,
            new LoadModelRequest { ModelId = "m1", ModelDirectory = "/tmp", Files = ["a.onnx"] },
            EngineProtocolJsonContext.Default.LoadModelRequest);

        await worker.HandleAsync(synthFrame);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        await worker.HandleAsync(loadFrame);
        EngineFrame errorFrame = await capture.ReadNextFrameAsync();

        release.TrySetResult();
        await worker.WaitForIdleAsync();

        // Assert
        Assert.Equal(EngineOpcode.Error, errorFrame.Opcode);
        var err = EngineIpcProtocol.ReadJson(errorFrame, EngineProtocolJsonContext.Default.EngineErrorMessage);
        Assert.Equal("busy", err.Code);
        Assert.Null(worker.LastLoadModelRequest);
    }

    /* Verifies Dispose cancels and drains an active synthesis without throwing ObjectDisposedException */
    [Fact]
    public async Task Dispose_WhileSynthesisActive_CancelsAndCompletesCleanly()
    {
        // Arrange
        using var capture = new FrameCaptureStream();
        var worker = new TestEngineWorker(capture);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        worker.SynthesizeHandler = async (_, ct, _) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult(true);
                throw;
            }
        };

        var synthFrame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Hello", VoiceId = "v1", Speed = 1.0f },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        await worker.HandleAsync(synthFrame);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        worker.Dispose();

        // Assert
        Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, worker.DisposeResourcesCount);
    }

    /* Verifies SendAudioChunkAsync slices large PCM buffers into frame-aligned chunks not exceeding MaxAudioChunkBytes */
    [Fact]
    public async Task HandleAsync_SynthesizeWithOversizedPcmBuffer_SlicesIntoFrameAlignedChunks()
    {
        // Arrange
        int totalBytes = (EngineWorkerBase.MaxAudioChunkBytes * 2) + 1234;
        byte[] source = new byte[totalBytes];
        for (int i = 0; i < source.Length; i++)
            source[i] = (byte)(i % 251);

        using var capture = new FrameCaptureStream();
        using var worker = new TestEngineWorker(capture)
        {
            MetadataToReturn = new EngineMetadataMessage
            {
                EngineId = "test-engine",
                AudioFormat = new EngineAudioFormat { SampleRate = 24000, Channels = 1, BitDepth = 16 }
            },
            SynthesizeHandler = (_, _, sendChunk) => sendChunk(source)
        };
        EngineFrame frame = CreateJsonFrame(
            EngineOpcode.Synthesize,
            new SynthesizeRequest { Text = "Long audio", VoiceId = "v1" },
            EngineProtocolJsonContext.Default.SynthesizeRequest);

        // Act
        await worker.HandleAsync(frame).WaitAsync(TestTimeout);
        var receivedChunks = new List<byte[]>();
        while (true)
        {
            EngineFrame emitted = await capture.ReadNextFrameAsync();
            if (emitted.Opcode == EngineOpcode.EndOfStream)
                break;

            Assert.Equal(EngineOpcode.AudioChunk, emitted.Opcode);
            receivedChunks.Add(emitted.Payload.ToArray());
        }
        await worker.WaitForIdleAsync().WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(3, receivedChunks.Count);
        Assert.All(receivedChunks, chunk =>
        {
            Assert.InRange(chunk.Length, 2, EngineWorkerBase.MaxAudioChunkBytes);
            Assert.Equal(0, chunk.Length % 2);
        });
        Assert.Equal(source, receivedChunks.SelectMany(c => c).ToArray());
    }

    /* Serializes a typed protocol message into an EngineFrame using source-generated JSON metadata */
    private static EngineFrame CreateJsonFrame<T>(
        EngineOpcode opcode,
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        new(opcode, 0, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, typeInfo));

    /* Thread-safe capture stream that parses complete binary protocol frames as they are written */
    private sealed class FrameCaptureStream : Stream
    {
        /* Protects pending byte buffer and stream position across background worker writes */
        private readonly Lock _lock = new();

        /* Accumulates raw bytes until a full protocol frame is present */
        private readonly List<byte> _pending = [];

        /* Delivers decoded frames deterministically to test assertions */
        private readonly Channel<EngineFrame> _frames = Channel.CreateUnbounded<EngineFrame>();

        /* Tracks total bytes written to satisfy Stream.Length and Stream.Position */
        private long _position;

        /* Stream is write-only for the worker under test */
        public override bool CanRead => false;

        /* Seeking is unsupported on the protocol capture stream */
        public override bool CanSeek => false;

        /* Writes are always supported */
        public override bool CanWrite => true;

        /* Returns total bytes written so far */
        public override long Length
        {
            get
            {
                lock (_lock)
                    return _position;
            }
        }

        /* Gets total bytes written so far; setting position is unsupported */
        public override long Position
        {
            get => Length;
            set => throw new NotSupportedException();
        }

        /* Waits up to TestTimeout for the next decoded frame */
        public Task<EngineFrame> ReadNextFrameAsync() =>
            _frames.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);

        /* Attempts to read an already-emitted frame without waiting */
        public bool TryDequeueFrame(out EngineFrame frame) =>
            _frames.Reader.TryRead(out frame);

        /* Appends bytes from a byte array segment and emits any completed frames */
        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        /* Appends bytes from a span and emits any completed frames */
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (_lock)
            {
                foreach (byte b in buffer)
                    _pending.Add(b);
                _position += buffer.Length;
                TryDrainFramesLocked();
            }
        }

        /* Asynchronously appends bytes from ReadOnlyMemory and emits any completed frames */
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        /* Asynchronously appends bytes from a byte array segment and emits any completed frames */
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        /* Drains any complete frames on flush */
        public override void Flush()
        {
            lock (_lock)
                TryDrainFramesLocked();
        }

        /* Asynchronously drains any complete frames on flush */
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flush();
            return Task.CompletedTask;
        }

        /* Decodes all complete protocol frames currently buffered in _pending */
        private void TryDrainFramesLocked()
        {
            Span<byte> lengthBytes = stackalloc byte[4];
            while (_pending.Count >= EngineIpcProtocol.HeaderSize)
            {
                if (_pending[0] != EngineIpcProtocol.MagicFirst || _pending[1] != EngineIpcProtocol.MagicSecond)
                    throw new InvalidDataException("Captured frame stream has invalid magic bytes.");

                lengthBytes[0] = _pending[4];
                lengthBytes[1] = _pending[5];
                lengthBytes[2] = _pending[6];
                lengthBytes[3] = _pending[7];
                uint payloadLength = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);

                int frameSize = checked(EngineIpcProtocol.HeaderSize + (int)payloadLength);
                if (_pending.Count < frameSize)
                    return;

                var opcode = (EngineOpcode)_pending[2];
                byte flags = _pending[3];
                byte[] payload = payloadLength == 0
                    ? []
                    : _pending.GetRange(EngineIpcProtocol.HeaderSize, (int)payloadLength).ToArray();

                _pending.RemoveRange(0, frameSize);
                _frames.Writer.TryWrite(new EngineFrame(opcode, flags, payload));
            }
        }

        /* Reading is unsupported on this write-only capture stream */
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        /* Seeking is unsupported on this write-only capture stream */
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        /* Setting length is unsupported on this write-only capture stream */
        public override void SetLength(long value) =>
            throw new NotSupportedException();
    }

    /* Minimal concrete EngineWorkerBase subclass exposing configurable hooks for unit tests */
    private sealed class TestEngineWorker : EngineWorkerBase
    {
        /* Counts how many times DisposeResources has been invoked */
        private int _disposeResourcesCount;

        /* Metadata returned by GetMetadata */
        public EngineMetadataMessage MetadataToReturn { get; set; } = new() { EngineId = "default-engine" };

        /* Voice list returned by ListVoices */
        public List<VoiceEntry> VoicesToReturn { get; set; } = [];

        /* Optional hook invoked during LoadModelAsync */
        public Func<LoadModelRequest, Task>? LoadModelHandler { get; set; }

        /* Optional hook invoked during SynthesizeAsync with a delegate bound to SendAudioChunkAsync */
        public Func<SynthesizeRequest, CancellationToken, Func<ReadOnlyMemory<byte>, Task>, Task>? SynthesizeHandler { get; set; }

        /* Captures the last request passed to LoadModelAsync */
        public LoadModelRequest? LastLoadModelRequest { get; private set; }

        /* Captures the last request passed to SynthesizeAsync */
        public SynthesizeRequest? LastSynthesizeRequest { get; private set; }

        /* Returns the number of times DisposeResources has been invoked */
        public int DisposeResourcesCount => Volatile.Read(ref _disposeResourcesCount);

        /* Constructs the test worker bound to the given capture stream */
        public TestEngineWorker(Stream output) : base(output)
        {
        }

        /* Returns the configured engine metadata */
        protected override EngineMetadataMessage GetMetadata() => MetadataToReturn;

        /* Returns the configured voice list */
        protected override List<VoiceEntry> ListVoices() => VoicesToReturn;

        /* Records the load request and invokes the configured handler if provided */
        protected override Task LoadModelAsync(LoadModelRequest request)
        {
            LastLoadModelRequest = request;
            return LoadModelHandler != null ? LoadModelHandler(request) : Task.CompletedTask;
        }

        /* Records the synthesis request and invokes the configured handler if provided */
        protected override Task SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken)
        {
            LastSynthesizeRequest = request;
            return SynthesizeHandler != null
                ? SynthesizeHandler(request, cancellationToken, SendAudioChunkAsync)
                : Task.CompletedTask;
        }

        /* Increments the disposal counter so idempotency can be asserted */
        protected override void DisposeResources() =>
            Interlocked.Increment(ref _disposeResourcesCount);
    }
}
