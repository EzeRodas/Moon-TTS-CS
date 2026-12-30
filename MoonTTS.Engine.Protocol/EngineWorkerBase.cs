using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace MoonTTS.Engine.Protocol;

/* File Structure:
        - EngineWorkerBase(Stream output)
        - HandleAsync(EngineFrame frame) : Task<bool>
        - WaitForIdleAsync() : Task
        - GetMetadata() : EngineMetadataMessage
        - ListVoices() : List<VoiceEntry>
        - LoadModelAsync(LoadModelRequest request) : Task
        - SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken) : Task
        - HandleLoadModelFrameAsync(EngineFrame frame) : Task
        - StartSynthesis(EngineFrame frame) : Task
        - RunSynthesisAsync(SynthesizeRequest request, CancellationTokenSource cts, CancellationToken cancellationToken) : Task
        - SendAsync(EngineOpcode opcode, ReadOnlyMemory<byte> payload) : Task
        - SendAudioChunkAsync(ReadOnlyMemory<byte> pcmBytes) : Task
        - SendJsonAsync<T>(EngineOpcode opcode, T message, JsonTypeInfo<T> typeInfo) : Task
        - SendErrorAsync(string code, string message) : Task
        - FormatExceptionMessage(Exception ex) : string
        - DisposeResources() : void
        - Dispose() : void
        - WorkerErrorException(string code, string message)
        - EngineWorkerRunner
            - RunAsync<TWorker>(Func<Stream, TWorker> factory) : Task<int>
*/

/* Structured worker-side error carrying a protocol error code and human-readable message */
public sealed class WorkerErrorException : Exception
{
    public string Code { get; }

    /* Initializes a worker error with protocol code and message */
    public WorkerErrorException(string code, string message) : base(message)
    {
        Code = code;
    }
}

/* Shared protocol host base class for out-of-process C# TTS engine workers.
   Owns binary frame dispatch, serialized stdout writes, background synthesis scheduling, and cancellation */
public abstract class EngineWorkerBase : IDisposable
{
    /* Maximum PCM payload size per AudioChunk frame so large utterances stream smoothly without LOH spikes */
    public const int MaxAudioChunkBytes = 64 * 1024;

    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Lock _ctsLock = new();

    private Task? _activeSynthesis;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    /* Binds the worker to the protocol stdout stream */
    protected EngineWorkerBase(Stream output)
    {
        _output = output;
    }

    /* Returns the static metadata describing this engine and its PCM output geometry */
    protected abstract EngineMetadataMessage GetMetadata();

    /* Returns the voice presets offered by the currently loaded model */
    protected abstract List<VoiceEntry> ListVoices();

    /* Loads the requested model files from disk; throws WorkerErrorException on expected domain errors */
    protected abstract Task LoadModelAsync(LoadModelRequest request);

    /* Synthesizes the requested utterance and emits PCM via SendAudioChunkAsync */
    protected abstract Task SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken);

    /* Dispatches one decoded protocol frame. Returns false when Shutdown is received */
    public async Task<bool> HandleAsync(EngineFrame frame)
    {
        switch (frame.Opcode)
        {
            case EngineOpcode.Ping:
                await SendAsync(EngineOpcode.Pong, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
                return true;

            case EngineOpcode.GetMetadata:
                await SendJsonAsync(
                    EngineOpcode.MetadataResponse,
                    GetMetadata(),
                    EngineProtocolJsonContext.Default.EngineMetadataMessage).ConfigureAwait(false);
                return true;

            case EngineOpcode.LoadModel:
                await HandleLoadModelFrameAsync(frame).ConfigureAwait(false);
                return true;

            case EngineOpcode.ListVoices:
                await SendJsonAsync(
                    EngineOpcode.VoicesResponse,
                    new VoicesResponse { Voices = ListVoices() },
                    EngineProtocolJsonContext.Default.VoicesResponse).ConfigureAwait(false);
                return true;

            case EngineOpcode.Synthesize:
                await StartSynthesis(frame).ConfigureAwait(false);
                return true;

            case EngineOpcode.Cancel:
                /* Cancel has no direct reply: active synthesis concludes with EndOfStream */
                lock (_ctsLock)
                {
                    _activeCts?.Cancel();
                }
                return true;

            case EngineOpcode.Shutdown:
                return false;

            default:
                await SendErrorAsync("unsupported_opcode", $"Opcode {frame.Opcode} is not supported.")
                    .ConfigureAwait(false);
                return true;
        }
    }

    /* Cancels any active synthesis and awaits completion so its terminal frame is written cleanly */
    public async Task WaitForIdleAsync()
    {
        lock (_ctsLock)
        {
            _activeCts?.Cancel();
        }
        if (_activeSynthesis != null)
            await _activeSynthesis.ConfigureAwait(false);
    }

    /* Decodes a LoadModel frame and delegates to the derived worker */
    private async Task HandleLoadModelFrameAsync(EngineFrame frame)
    {
        if (_activeSynthesis is { IsCompleted: false })
        {
            await SendErrorAsync("busy", "Cannot load a model while synthesis is running.").ConfigureAwait(false);
            return;
        }

        LoadModelRequest request;
        try
        {
            request = EngineIpcProtocol.ReadJson(frame, EngineProtocolJsonContext.Default.LoadModelRequest);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            await SendErrorAsync("invalid_request", ex.Message).ConfigureAwait(false);
            return;
        }

        try
        {
            await LoadModelAsync(request).ConfigureAwait(false);
            await SendAsync(EngineOpcode.ModelLoaded, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        }
        catch (WorkerErrorException ex)
        {
            await SendErrorAsync(ex.Code, ex.Message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{GetType().Name}] LoadModel exception: {ex}");
            await SendErrorAsync("model_load_failed", FormatExceptionMessage(ex)).ConfigureAwait(false);
        }
    }

    /* Starts a synthesis job in the background; rejects overlapping requests while one is active */
    private async Task StartSynthesis(EngineFrame frame)
    {
        if (_activeSynthesis is { IsCompleted: false })
        {
            await SendErrorAsync("busy", "A synthesis job is already running.").ConfigureAwait(false);
            return;
        }

        SynthesizeRequest request;
        try
        {
            request = EngineIpcProtocol.ReadJson(frame, EngineProtocolJsonContext.Default.SynthesizeRequest);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            await SendErrorAsync("invalid_request", ex.Message).ConfigureAwait(false);
            return;
        }

        var cts = new CancellationTokenSource();
        lock (_ctsLock)
        {
            _activeCts = cts;
        }
        var token = cts.Token;
        _activeSynthesis = Task.Run(() => RunSynthesisAsync(request, cts, token));
    }

    /* Executes synthesis, emits terminal EndOfStream or Error frame, and disposes its own CTS */
    private async Task RunSynthesisAsync(
        SynthesizeRequest request,
        CancellationTokenSource cts,
        CancellationToken cancellationToken)
    {
        try
        {
            await SynthesizeAsync(request, cancellationToken).ConfigureAwait(false);
            await SendAsync(EngineOpcode.EndOfStream, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await SendAsync(EngineOpcode.EndOfStream, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        }
        catch (WorkerErrorException ex)
        {
            await SendErrorAsync(ex.Code, ex.Message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{GetType().Name}] Synthesis exception: {ex}");
            await SendErrorAsync("synthesis_failed", FormatExceptionMessage(ex)).ConfigureAwait(false);
        }
        finally
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_activeCts, cts))
                    _activeCts = null;
            }
            cts.Dispose();
        }
    }

    /* Sends raw PCM audio to the host, slicing buffers larger than MaxAudioChunkBytes on whole-frame boundaries */
    protected async Task SendAudioChunkAsync(ReadOnlyMemory<byte> pcmBytes)
    {
        if (pcmBytes.IsEmpty)
            return;

        EngineAudioFormat format = GetMetadata().AudioFormat;
        int bytesPerSample = Math.Max(1, format.BitDepth / 8);
        int frameBytes = Math.Max(1, format.Channels * bytesPerSample);
        int chunkLimit = Math.Max(frameBytes, (MaxAudioChunkBytes / frameBytes) * frameBytes);

        if (pcmBytes.Length <= chunkLimit)
        {
            await SendAsync(EngineOpcode.AudioChunk, pcmBytes).ConfigureAwait(false);
            return;
        }

        for (int offset = 0; offset < pcmBytes.Length; offset += chunkLimit)
        {
            int length = Math.Min(chunkLimit, pcmBytes.Length - offset);
            await SendAsync(EngineOpcode.AudioChunk, pcmBytes.Slice(offset, length)).ConfigureAwait(false);
        }
    }

    /* Writes one protocol frame to stdout under the write lock */
    protected async Task SendAsync(EngineOpcode opcode, ReadOnlyMemory<byte> payload)
    {
        if (_disposed)
            return;

        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (!_disposed)
                await EngineIpcProtocol.WriteFrameAsync(_output, opcode, payload).ConfigureAwait(false);
        }
        finally
        {
            try { _writeLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    /* Serializes and writes a JSON control frame */
    protected Task SendJsonAsync<T>(EngineOpcode opcode, T message, JsonTypeInfo<T> typeInfo) =>
        SendAsync(opcode, JsonSerializer.SerializeToUtf8Bytes(message, typeInfo));

    /* Writes the terminal Error frame of a failed request */
    protected Task SendErrorAsync(string code, string message) =>
        SendJsonAsync(
            EngineOpcode.Error,
            new EngineErrorMessage { Code = code, Message = message },
            EngineProtocolJsonContext.Default.EngineErrorMessage);

    /* Unwraps wrapper exceptions such as TypeInitializationException so Native AOT errors preserve root cause details */
    internal static string FormatExceptionMessage(Exception ex)
    {
        Exception current = ex;
        while (current.InnerException != null
               && (current is TypeInitializationException
                   || current is System.Reflection.TargetInvocationException
                   || (current is AggregateException agg && agg.InnerExceptions.Count == 1)))
        {
            current = current.InnerException;
        }

        string message = string.IsNullOrWhiteSpace(current.Message) ? ex.Message : current.Message;
        if (OperatingSystem.IsWindows()
            && current is DllNotFoundException
            && message.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase))
        {
            return $"{message} Install the Microsoft Visual C++ 2015-2022 Redistributable (x64): https://aka.ms/vs/17/release/vc_redist.x64.exe";
        }

        return message;
    }

    /* Releases derived worker resources */
    protected virtual void DisposeResources()
    {
    }

    /* Releases derived resources and synchronization primitives */
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        lock (_ctsLock)
        {
            _activeCts?.Cancel();
            _activeCts = null;
        }

        Task? active = _activeSynthesis;
        if (active != null && !active.IsCompleted)
        {
            try { active.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* Best-effort drain on dispose */ }
        }

        DisposeResources();
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }
}

/* Standard stdin/stdout protocol runner shared by all C# engine worker entrypoints */
public static class EngineWorkerRunner
{
    /* Redirects Console.Out to stderr and pumps frames until Shutdown or stdin EOF */
    public static async Task<int> RunAsync<TWorker>(Func<Stream, TWorker> factory)
        where TWorker : EngineWorkerBase
    {
        Stream input = Console.OpenStandardInput();
        Stream output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);

        using TWorker worker = factory(output);
        try
        {
            while (await EngineIpcProtocol.ReadFrameAsync(input).ConfigureAwait(false) is { } frame)
            {
                if (!await worker.HandleAsync(frame).ConfigureAwait(false))
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"Protocol channel closed: {ex.Message}");
        }
        finally
        {
            await worker.WaitForIdleAsync().ConfigureAwait(false);
        }

        return 0;
    }
}
