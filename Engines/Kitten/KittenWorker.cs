using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MoonTTS.Engine.Protocol;

namespace MoonTTS.Engine.Kitten;

/* File Structure:
        - KittenWorker(Stream output)
        - GetMetadata() : EngineMetadataMessage
        - ListVoices() : List<VoiceEntry>
        - LoadModelAsync(LoadModelRequest request) : Task
        - ResolveManifestFile(LoadModelRequest request, string suffix, string fallbackFileName) : string
        - ExtractFilePrefix(string filePath, string suffix) : string
        - EnsureLanguageLoadedLocked(string language) : (InferenceSession Session, Dictionary<string, float[]> Voices)
        - CreateSessionOptions() : SessionOptions
        - WarmUpSession(InferenceSession session, Dictionary<string, float[]> voices) : void
        - SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken) : Task
        - RunInferenceToPooledPcm(KittenVoiceItem voice, long[] tokens, float effectiveSpeed, CancellationToken cancellationToken) : (byte[]? Buffer, int Length)
        - ComputeTailTrimSamples(ReadOnlySpan<float> waveform, ReadOnlySpan<long> durations) : int
        - DisposeResources() : void
*/

/* Answers the Moon-TTS engine protocol with KittenTTS 2.0 Tiny multilingual ONNX synthesizers */
public sealed class KittenWorker : EngineWorkerBase
{
    private const string EngineId = "kitten";
    private const int DefaultOutputSampleRate = 24000;
    private const int MaxCachedSessions = 3;

    private readonly object _sessionLock = new();
    private readonly LinkedList<(string Path, InferenceSession Session)> _sessionLru = new();
    private readonly Dictionary<string, Dictionary<string, float[]>> _voicePackCache = new(StringComparer.OrdinalIgnoreCase);

    private int _outputSampleRate = DefaultOutputSampleRate;
    private KittenRepoConfig? _config;
    private Dictionary<string, int>? _vocab;
    private List<KittenVoiceItem> _voiceCatalog = new();
    private string _modelDirectory = string.Empty;
    private string _filePrefix = string.Empty;
    private string _weights = "int8";
    private string _defaultLanguage = "en";

    /* Binds the worker to the protocol output stream */
    public KittenWorker(Stream output) : base(output)
    {
    }

    /* Returns Kitten 2.0 metadata and configured mono 16-bit PCM format */
    protected override EngineMetadataMessage GetMetadata() => new()
    {
        EngineId = EngineId,
        EngineName = "Kitten TTS 2.0 ONNX Synthesizer",
        Version = "2.0.0",
        Author = "Moon-TTS",
        AudioFormat = new EngineAudioFormat
        {
            SampleRate = _outputSampleRate,
            Channels = 1,
            BitDepth = 16
        },
        SupportsStreaming = false,
        SupportsSpeedAdjustment = true,
        SupportsPitchAdjustment = false
    };

    /* Returns all supported voices for the currently loaded Kitten 2.0 model */
    protected override List<VoiceEntry> ListVoices() => KittenVoices.Describe(_voiceCatalog);

    /* Loads the model's config.json, vocab.json, and warms up the default language session */
    protected override Task LoadModelAsync(LoadModelRequest request)
    {
        string configPath = ResolveManifestFile(request, "config.json", "config.json");
        if (!File.Exists(configPath))
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"Missing config JSON for model '{request.ModelId}' in '{request.ModelDirectory}'.");
        }

        string vocabPath = ResolveManifestFile(request, "vocab.json", "vocab.json");
        if (!File.Exists(vocabPath))
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"Missing vocab JSON for model '{request.ModelId}' in '{request.ModelDirectory}'.");
        }

        string filePrefix = ExtractFilePrefix(configPath, "config.json");

        KittenRepoConfig? config;
        using (FileStream fs = File.OpenRead(configPath))
        {
            config = JsonSerializer.Deserialize(fs, KittenJsonContext.Default.KittenRepoConfig);
        }

        if (config == null || config.Languages.Count == 0)
        {
            throw new WorkerErrorException("model_load_failed", $"Invalid Kitten 2.0 config in '{configPath}'.");
        }

        Dictionary<string, int>? vocab;
        using (FileStream fs = File.OpenRead(vocabPath))
        {
            vocab = JsonSerializer.Deserialize(fs, KittenJsonContext.Default.DictionaryStringInt32);
        }

        if (vocab == null || vocab.Count == 0)
        {
            throw new WorkerErrorException("model_load_failed", $"Invalid Kitten 2.0 vocab in '{vocabPath}'.");
        }

        string weights = request.ModelId.Contains("int4", StringComparison.OrdinalIgnoreCase)
            ? "int4"
            : (string.IsNullOrWhiteSpace(config.DefaultWeights) ? "int8" : config.DefaultWeights);

        List<KittenVoiceItem> catalog = KittenVoices.BuildCatalog(config, request.ModelDirectory, weights, filePrefix);
        if (catalog.Count == 0)
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"No usable Kitten 2.0 ONNX graphs and voice packs found in '{request.ModelDirectory}'.");
        }

        EspeakPhonemizer.EnsureInitialized();

        lock (_sessionLock)
        {
            foreach ((_, InferenceSession cachedSession) in _sessionLru)
                cachedSession.Dispose();
            _sessionLru.Clear();
            _voicePackCache.Clear();

            _outputSampleRate = config.SampleRate > 0 ? config.SampleRate : DefaultOutputSampleRate;
            _config = config;
            _vocab = vocab;
            _voiceCatalog = catalog;
            _modelDirectory = request.ModelDirectory;
            _filePrefix = filePrefix;
            _weights = weights;
            _defaultLanguage = !string.IsNullOrWhiteSpace(config.DefaultLanguage)
                && config.Languages.ContainsKey(config.DefaultLanguage)
                && catalog.Any(v => v.Language.Equals(config.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
                    ? config.DefaultLanguage!
                    : catalog[0].Language;

            EnsureLanguageLoadedLocked(_defaultLanguage);
        }
        return Task.CompletedTask;
    }

    /* Resolves a model-scoped file from request.Files by suffix (e.g. "pico_config.json"), falling back to unprefixed name */
    private static string ResolveManifestFile(LoadModelRequest request, string suffix, string fallbackFileName)
    {
        string? matched = request.Files
            .FirstOrDefault(f => f.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(matched))
            return Path.Combine(request.ModelDirectory, matched);

        return Path.Combine(request.ModelDirectory, fallbackFileName);
    }

    /* Extracts the model filename prefix (e.g. "pico_" from "pico_config.json") so voices_<lang>.npz resolve per model */
    private static string ExtractFilePrefix(string filePath, string suffix)
    {
        string fileName = Path.GetFileName(filePath);
        if (fileName.Length > suffix.Length && fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return fileName[..^suffix.Length];

        return string.Empty;
    }

    /* Lazily loads and LRU-caches the ONNX session and NPZ voice pack for the requested language (caller must hold _sessionLock) */
    private (InferenceSession Session, Dictionary<string, float[]> Voices) EnsureLanguageLoadedLocked(string language)
    {
        if (_config == null || !_config.Languages.TryGetValue(language, out KittenLanguageEntry? langEntry))
        {
            throw new WorkerErrorException("unsupported_language", $"Language '{language}' is not configured for this model.");
        }

        string onnxPath = Path.Combine(_modelDirectory, langEntry.ResolveOnnxFile(_weights));
        if (!File.Exists(onnxPath))
            throw new WorkerErrorException("model_not_found", $"Missing ONNX graph '{onnxPath}'.");

        string npzPath = Path.Combine(_modelDirectory, $"{_filePrefix}{langEntry.Voices}");
        if (!File.Exists(npzPath))
            throw new WorkerErrorException("voices_not_found", $"Missing voice archive '{npzPath}'.");

        if (!_voicePackCache.TryGetValue(npzPath, out Dictionary<string, float[]>? voices))
        {
            voices = NpzVoiceLoader.Load(npzPath);
            _voicePackCache[npzPath] = voices;
        }

        LinkedListNode<(string Path, InferenceSession Session)>? node = _sessionLru.First;
        while (node != null)
        {
            if (string.Equals(node.Value.Path, onnxPath, StringComparison.OrdinalIgnoreCase))
            {
                if (!ReferenceEquals(node, _sessionLru.First))
                {
                    _sessionLru.Remove(node);
                    _sessionLru.AddFirst(node);
                }
                return (node.Value.Session, voices);
            }
            node = node.Next;
        }

        using SessionOptions options = CreateSessionOptions();
        var session = new InferenceSession(onnxPath, options);
        WarmUpSession(session, voices);

        _sessionLru.AddFirst((onnxPath, session));
        while (_sessionLru.Count > MaxCachedSessions)
        {
            LinkedListNode<(string Path, InferenceSession Session)>? oldest = _sessionLru.Last;
            if (oldest == null)
                break;
            _sessionLru.RemoveLast();
            oldest.Value.Session.Dispose();
        }

        return (session, voices);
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

    /* Executes a tiny 3-token warm-up pass so ONNX Runtime pre-allocates its memory arena at load time */
    private static void WarmUpSession(InferenceSession session, Dictionary<string, float[]> voices)
    {
        try
        {
            ReadOnlyMemory<float> styleMem = NpzVoiceLoader.GetStyleVectorMemory(voices, voices.Keys.FirstOrDefault() ?? string.Empty, 3);
            var inputIdsTensor = new DenseTensor<long>(new long[] { 0, 10, 0 }, new[] { 1, 3 });
            var styleTensor = new DenseTensor<float>(MemoryMarshal.AsMemory(styleMem), new[] { 1, 256 });
            var speedTensor = new DenseTensor<float>(new[] { 1.0f }, new[] { 1 });

            var inputs = new NamedOnnxValue[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
                NamedOnnxValue.CreateFromTensor("style", styleTensor),
                NamedOnnxValue.CreateFromTensor("speed", speedTensor)
            };

            using var _ = session.Run(inputs);
        }
        catch
        {
            /* Warm-up failure is non-fatal; actual synthesis will report real session errors */
        }
    }

    /* Phonemizes text, runs Kitten 2.0 ONNX inference, trims via durations, and streams de-clicked PCM bytes */
    protected override async Task SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
            return;

        cancellationToken.ThrowIfCancellationRequested();

        KittenRepoConfig? config;
        Dictionary<string, int>? vocab;
        List<KittenVoiceItem> catalog;
        string defaultLanguage;
        lock (_sessionLock)
        {
            if (_config == null || _vocab == null || _voiceCatalog.Count == 0)
                throw new WorkerErrorException("model_not_loaded", "No model is loaded.");

            config = _config;
            vocab = _vocab;
            catalog = _voiceCatalog;
            defaultLanguage = _defaultLanguage;
        }

        KittenVoiceItem? voice = KittenVoices.ResolveVoice(catalog, request.VoiceId, defaultLanguage);
        if (voice == null)
            throw new WorkerErrorException("unknown_voice", $"Voice '{request.VoiceId}' is not available.");

        float effectiveSpeed = request.Speed > 0 ? request.Speed : 1.0f;
        string phonemes = EspeakPhonemizer.Phonemize(request.Text, voice.Language, config.Phonemizer);
        long[] tokens = EspeakPhonemizer.Tokenize(phonemes, vocab);

        (byte[]? pooledBuffer, int byteLength) = RunInferenceToPooledPcm(voice, tokens, effectiveSpeed, cancellationToken);
        if (pooledBuffer == null || byteLength <= 0)
            return;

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

    /* Executes ONNX inference under _sessionLock with RunOptions cancellation and writes de-clicked PCM into a pooled buffer */
    private (byte[]? Buffer, int Length) RunInferenceToPooledPcm(
        KittenVoiceItem voice,
        long[] tokens,
        float effectiveSpeed,
        CancellationToken cancellationToken)
    {
        lock (_sessionLock)
        {
            if (_config == null || _vocab == null || _voiceCatalog.Count == 0)
                throw new WorkerErrorException("model_not_loaded", "No model is loaded.");

            cancellationToken.ThrowIfCancellationRequested();

            (InferenceSession session, Dictionary<string, float[]> voices) = EnsureLanguageLoadedLocked(voice.Language);

            var inputIdsTensor = new DenseTensor<long>(tokens, new[] { 1, tokens.Length });
            ReadOnlyMemory<float> styleMem = NpzVoiceLoader.GetStyleVectorMemory(voices, voice.VoiceKey, tokens.Length);
            var styleTensor = new DenseTensor<float>(MemoryMarshal.AsMemory(styleMem), new[] { 1, 256 });
            var speedTensor = new DenseTensor<float>(new[] { effectiveSpeed }, new[] { 1 });

            var inputs = new NamedOnnxValue[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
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
                results = session.Run(inputs, session.OutputNames, runOptions);
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            using (results)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Tensor<float> outputTensor = results[0].AsTensor<float>();
                ReadOnlySpan<float> allSamples = outputTensor is DenseTensor<float> denseWav
                    ? denseWav.Buffer.Span
                    : outputTensor.ToArray();

                int trailSamples = 0;
                if (results.Count > 1)
                {
                    Tensor<long> durTensor = results[1].AsTensor<long>();
                    ReadOnlySpan<long> durations = durTensor is DenseTensor<long> denseDur
                        ? denseDur.Buffer.Span
                        : durTensor.ToArray();
                    trailSamples = ComputeTailTrimSamples(allSamples, durations);
                }

                int validLength = allSamples.Length - trailSamples;
                ReadOnlySpan<float> validSamples = validLength > 0
                    ? allSamples.Slice(0, validLength)
                    : allSamples;

                if (validSamples.IsEmpty)
                    return (null, 0);

                int byteLength = validSamples.Length * sizeof(short);
                byte[] pcmBuffer = ArrayPool<byte>.Shared.Rent(byteLength);
                try
                {
                    Span<byte> pcmSpan = pcmBuffer.AsSpan(0, byteLength);
                    AudioDsp.ConvertFloatToPcm16(validSamples, pcmSpan);
                    AudioDsp.ApplyDeClickingInPlace(pcmSpan, _outputSampleRate);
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

    /* Computes exact trailing end-token samples to trim from the ONNX durations output tensor */
    private static int ComputeTailTrimSamples(ReadOnlySpan<float> waveform, ReadOnlySpan<long> durations)
    {
        if (waveform.IsEmpty || durations.IsEmpty)
            return 0;

        long totalFrames = 0;
        for (int i = 0; i < durations.Length; i++)
            totalFrames += durations[i];

        int spf = Math.Max(1, (int)Math.Round((double)waveform.Length / Math.Max(totalFrames, 1)));
        int trail = Math.Max(0, (int)durations[^1] - 1) * spf;
        return trail + spf < waveform.Length ? trail : 0;
    }

    /* Releases cached ONNX runtime sessions and voice packs under _sessionLock */
    protected override void DisposeResources()
    {
        lock (_sessionLock)
        {
            foreach ((_, InferenceSession session) in _sessionLru)
                session.Dispose();
            _sessionLru.Clear();
            _voicePackCache.Clear();
            _config = null;
            _vocab = null;
        }
    }
}
