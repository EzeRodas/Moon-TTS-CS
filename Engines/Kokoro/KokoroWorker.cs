using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MoonTTS.Engine.Protocol;

namespace MoonTTS.Engine.Kokoro;

/* File Structure:
        - KokoroWorker(Stream output)
        - GetMetadata() : EngineMetadataMessage
        - ListVoices() : List<VoiceEntry>
        - LoadModelAsync(LoadModelRequest request) : Task
        - CreateSessionOptions() : SessionOptions
        - WarmUpSession(InferenceSession session, string tokenInputName, IReadOnlyDictionary<string, float[]> voices, string modelId) : void
        - SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken) : Task
        - RunChunkToPooledPcm(long[] framedTokens, string voiceId, float speed, CancellationToken cancellationToken) : (byte[]? Buffer, int Length)
        - DisposeResources() : void
*/

/* Answers the Moon-TTS engine protocol directly via Microsoft.ML.OnnxRuntime and MisakiSharp G2P */
public sealed class KokoroWorker : EngineWorkerBase
{
    private const string EngineId = "kokoro";
    private const int SampleRate = 24000;

    private readonly object _sessionLock = new();
    private InferenceSession? _session;
    private Dictionary<string, float[]> _voices = new(StringComparer.OrdinalIgnoreCase);
    private string _tokenInputName = "tokens";
    private string? _loadedModelId;
    private bool _isZhV11;

    /* Binds the worker to the protocol output stream */
    public KokoroWorker(Stream output) : base(output)
    {
    }

    /* Returns Kokoro metadata and 24 kHz mono 16-bit PCM format */
    protected override EngineMetadataMessage GetMetadata() => new()
    {
        EngineId = EngineId,
        EngineName = "Kokoro ONNX Neural Synthesizer",
        Version = "2.0.0",
        Author = "Moon-TTS",
        AudioFormat = new EngineAudioFormat { SampleRate = SampleRate, Channels = 1, BitDepth = 16 },
        SupportsStreaming = false,
        SupportsSpeedAdjustment = true,
        SupportsPitchAdjustment = false
    };

    /* Returns supported Kokoro voice presets available in the loaded voice embeddings */
    protected override List<VoiceEntry> ListVoices()
    {
        lock (_sessionLock)
        {
            List<VoiceEntry> catalog = KokoroVoices.Describe(_loadedModelId);
            if (_voices.Count == 0)
                return catalog;

            return catalog.Where(v => _voices.ContainsKey(v.Id)).ToList();
        }
    }

    /* Loads the ONNX graph and speaker style embeddings, then warms up the CPU memory arena */
    protected override Task LoadModelAsync(LoadModelRequest request)
    {
        string? modelFile = request.Files
            .Where(f => f.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.Combine(request.ModelDirectory, f))
            .FirstOrDefault(File.Exists);

        if (modelFile == null)
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"No .onnx file of model '{request.ModelId}' was found in '{request.ModelDirectory}'.");
        }

        Dictionary<string, float[]> voices = KokoroVoiceLoader.LoadFromDirectoryAndManifest(
            request.ModelDirectory,
            request.Files);
        if (voices.Count == 0)
        {
            throw new WorkerErrorException(
                "voices_not_found",
                $"No Kokoro voice embeddings (.bin/.npz/.npy) were found for model '{request.ModelId}' in '{request.ModelDirectory}'.");
        }

        using SessionOptions options = CreateSessionOptions();
        var session = new InferenceSession(modelFile, options);
        string tokenInputName = session.InputMetadata.ContainsKey("input_ids") ? "input_ids" : "tokens";
        WarmUpSession(session, tokenInputName, voices, request.ModelId);

        lock (_sessionLock)
        {
            _session?.Dispose();
            _session = session;
            _voices = voices;
            _tokenInputName = tokenInputName;
            _loadedModelId = request.ModelId;
            _isZhV11 = KokoroVoices.IsZhV11Model(request.ModelId);
        }

        return Task.CompletedTask;
    }

    /* Creates tuned CPU ONNX Runtime session options for low-latency synthesis */
    private static SessionOptions CreateSessionOptions()
    {
        int intraThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        return new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            EnableCpuMemArena = true,
            EnableMemoryPattern = true,
            InterOpNumThreads = 1,
            IntraOpNumThreads = intraThreads
        };
    }

    /* Runs a tiny 3-token warm-up pass so ONNX Runtime pre-allocates its CPU memory arena at load time */
    private static void WarmUpSession(
        InferenceSession session,
        string tokenInputName,
        IReadOnlyDictionary<string, float[]> voices,
        string modelId)
    {
        try
        {
            string? firstVoice = KokoroVoices.GetIds(modelId).FirstOrDefault(voices.ContainsKey)
                ?? voices.Keys.FirstOrDefault();
            if (string.IsNullOrEmpty(firstVoice))
                return;

            ReadOnlyMemory<float> styleMem = KokoroVoiceLoader.GetStyleVectorMemory(voices, firstVoice, 1);
            var tokensTensor = new DenseTensor<long>(new long[] { 0, 16, 0 }, new[] { 1, 3 });
            var styleTensor = new DenseTensor<float>(MemoryMarshal.AsMemory(styleMem), new[] { 1, KokoroVoiceLoader.EmbeddingDim });
            var speedTensor = new DenseTensor<float>(new[] { 1.0f }, new[] { 1 });

            var inputs = new NamedOnnxValue[]
            {
                NamedOnnxValue.CreateFromTensor(tokenInputName, tokensTensor),
                NamedOnnxValue.CreateFromTensor("style", styleTensor),
                NamedOnnxValue.CreateFromTensor("speed", speedTensor)
            };

            using var _ = session.Run(inputs);
        }
        catch
        {
            /* Warm-up failure is non-fatal; real synthesis reports concrete session errors */
        }
    }

    /* Phonemizes text, chunks tokens <= 510, runs cancellable ONNX inference, and streams de-clicked PCM */
    protected override async Task SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
            return;

        cancellationToken.ThrowIfCancellationRequested();

        bool isZhV11;
        string? loadedModelId;
        lock (_sessionLock)
        {
            if (_session == null)
                throw new WorkerErrorException("model_not_loaded", "No model is loaded.");

            if (!KokoroVoices.GetIds(_loadedModelId).Contains(request.VoiceId, StringComparer.Ordinal)
                || !_voices.ContainsKey(request.VoiceId))
            {
                throw new WorkerErrorException("unknown_voice", $"Voice '{request.VoiceId}' does not exist.");
            }

            isZhV11 = _isZhV11;
            loadedModelId = _loadedModelId;
        }

        string phonemes = KokoroPhonemizer.Phonemize(request.Text, request.VoiceId, isZhV11);
        long[] innerTokens = KokoroTokenizer.Tokenize(phonemes, isZhV11);
        List<long[]> chunks = KokoroTokenizer.ChunkTokens(innerTokens);
        if (chunks.Count == 0)
            return;

        float effectiveSpeed = request.Speed > 0 ? request.Speed : 1.0f;

        foreach (long[] framedTokens in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (byte[]? pooledBuffer, int byteLength) = RunChunkToPooledPcm(
                framedTokens,
                request.VoiceId,
                effectiveSpeed,
                cancellationToken);

            if (pooledBuffer == null || byteLength <= 0)
                continue;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await SendAudioChunkAsync(pooledBuffer.AsMemory(0, byteLength)).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pooledBuffer);
            }
        }
    }

    /* Executes a single framed chunk under _sessionLock with RunOptions.Terminate cancellation into a pooled PCM buffer */
    private (byte[]? Buffer, int Length) RunChunkToPooledPcm(
        long[] framedTokens,
        string voiceId,
        float speed,
        CancellationToken cancellationToken)
    {
        lock (_sessionLock)
        {
            if (_session == null)
                throw new WorkerErrorException("model_not_loaded", "No model is loaded.");

            cancellationToken.ThrowIfCancellationRequested();

            int phonemeCount = Math.Max(1, framedTokens.Length - 2);
            ReadOnlyMemory<float> styleMem = KokoroVoiceLoader.GetStyleVectorMemory(_voices, voiceId, phonemeCount);
            var tokensTensor = new DenseTensor<long>(framedTokens, new[] { 1, framedTokens.Length });
            var styleTensor = new DenseTensor<float>(MemoryMarshal.AsMemory(styleMem), new[] { 1, KokoroVoiceLoader.EmbeddingDim });
            var speedTensor = new DenseTensor<float>(new[] { speed }, new[] { 1 });

            var inputs = new NamedOnnxValue[]
            {
                NamedOnnxValue.CreateFromTensor(_tokenInputName, tokensTensor),
                NamedOnnxValue.CreateFromTensor("style", styleTensor),
                NamedOnnxValue.CreateFromTensor("speed", speedTensor)
            };

            using var runOptions = new RunOptions();
            using CancellationTokenRegistration cancelReg = cancellationToken.Register(static state =>
            {
                try { ((RunOptions)state!).Terminate = true; } catch (ObjectDisposedException) { }
            }, runOptions);

            IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results;
            try
            {
                results = _session.Run(inputs, _session.OutputNames, runOptions);
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            using (results)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Tensor<float> outputTensor = results[0].AsTensor<float>();
                ReadOnlySpan<float> samples = outputTensor is DenseTensor<float> denseWav
                    ? denseWav.Buffer.Span
                    : outputTensor.ToArray();

                if (samples.IsEmpty)
                    return (null, 0);

                int byteLength = samples.Length * sizeof(short);
                byte[] pcmBuffer = ArrayPool<byte>.Shared.Rent(byteLength);
                try
                {
                    Span<byte> pcmSpan = pcmBuffer.AsSpan(0, byteLength);
                    AudioDsp.ConvertFloatToPcm16(samples, pcmSpan);
                    AudioDsp.ApplyDeClickingInPlace(pcmSpan, SampleRate);
                    return (pcmBuffer, byteLength);
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(pcmBuffer);
                    throw;
                }
            }
        }
    }

    /* Releases the ONNX session cleanly after acquiring _sessionLock */
    protected override void DisposeResources()
    {
        lock (_sessionLock)
        {
            _session?.Dispose();
            _session = null;
            _voices.Clear();
        }
    }
}
