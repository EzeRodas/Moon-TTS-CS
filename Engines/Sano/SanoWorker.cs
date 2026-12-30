using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using MoonTTS.Engine.Protocol;

namespace MoonTTS.Engine.Sano;

/* File Structure:
        - LoadedSanoVoice (Sealed Class)
        - SanoWorker (Sealed Class)
            - EngineId
            - OutputSampleRate
            - MaxCachedVoices
            - FadeInSamples
            - FadeOutSamples
            - SanoWorker(Stream output)
            - GetMetadata() : EngineMetadataMessage
            - ListVoices() : List<VoiceEntry>
            - LoadModelAsync(LoadModelRequest request) : Task
            - SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken) : Task
            - EnsureVoiceLoaded(SanoVoiceSpec spec) : LoadedSanoVoice
            - LoadVoiceFromDisk(SanoVoiceSpec spec) : LoadedSanoVoice
            - ComputeLengthScale(float speed) : float
            - ApplyFadeIn(Span<float> samples, ref int fadeRemaining) : void
            - ApplyFadeOut(Span<float> samples) : void
            - EmitFloatChunkAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken) : Task
            - DisposeResources() : void
*/

/* Cached in-memory voice weights and frontend configuration for a loaded sanoTTS voice */
internal sealed class LoadedSanoVoice
{
    public required SanoVoiceSpec Spec { get; init; }
    public required SanoVoiceMeta Meta { get; init; }
    public required SanoFrontWeights Front { get; init; }
    public required SanoDspWeights Dsp { get; init; }
    public SanoPiperPhonemeConfig? PiperConfig { get; init; }
    public required string EspeakVoice { get; init; }
}

/* Answers the Moon-TTS engine protocol with streaming 24 kHz sanoTTS Nano neural synthesis */
public sealed class SanoWorker : EngineWorkerBase
{
    private const string EngineId = "sano";
    private const int OutputSampleRate = SanoDspWeights.SampleRate;
    private const int MaxCachedVoices = 4;
    private const int FadeInSamples = OutputSampleRate * 3 / 1000;   /* 3 ms = 72 samples */
    private const int FadeOutSamples = OutputSampleRate * 5 / 1000;  /* 5 ms = 120 samples */

    private readonly Lock _cacheLock = new();
    private readonly LinkedList<(string VoiceId, LoadedSanoVoice Voice)> _voiceLru = new();

    private string _modelDirectory = string.Empty;
    private List<SanoVoiceSpec> _voiceCatalog = [];

    /* Binds the worker to the protocol stdout stream */
    public SanoWorker(Stream output) : base(output)
    {
    }

    /* Returns sanoTTS metadata declaring streaming 24 kHz mono 16-bit PCM output */
    protected override EngineMetadataMessage GetMetadata() => new()
    {
        EngineId = EngineId,
        EngineName = "sanoTTS Nano Neural Synthesizer",
        Version = "1.0.0",
        Author = "Moon-TTS",
        AudioFormat = new EngineAudioFormat
        {
            SampleRate = OutputSampleRate,
            Channels = 1,
            BitDepth = 16
        },
        SupportsStreaming = true,
        SupportsSpeedAdjustment = true,
        SupportsPitchAdjustment = false
    };

    /* Returns all voices discovered for the loaded sanoTTS model pack */
    protected override List<VoiceEntry> ListVoices() => SanoVoices.Describe(_voiceCatalog);

    /* Discovers downloaded voice assets, initializes eSpeak NG, and preloads the default voice */
    protected override Task LoadModelAsync(LoadModelRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ModelDirectory) || !Directory.Exists(request.ModelDirectory))
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"Model directory '{request.ModelDirectory}' does not exist for '{request.ModelId}'.");
        }

        List<SanoVoiceSpec> catalog = SanoVoices.BuildCatalog(request.ModelId, request.ModelDirectory);
        if (catalog.Count == 0)
        {
            throw new WorkerErrorException(
                "model_not_found",
                $"No valid sanoTTS voice files were found for model '{request.ModelId}' in '{request.ModelDirectory}'.");
        }

        SanoPhonemizer.EnsureInitialized();

        lock (_cacheLock)
        {
            _voiceLru.Clear();
            _modelDirectory = request.ModelDirectory;
            _voiceCatalog = catalog;
        }

        /* Preload the first voice so first-utterance TTFA stays minimal */
        EnsureVoiceLoaded(catalog[0]);

        return Task.CompletedTask;
    }

    /* Streams synthesized 24 kHz PCM16 chunks incrementally with click-free sentence boundaries */
    protected override async Task SynthesizeAsync(SynthesizeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
            return;

        SanoVoiceSpec? spec;
        lock (_cacheLock)
        {
            spec = SanoVoices.ResolveVoice(_voiceCatalog, request.VoiceId);
        }

        if (spec == null)
            throw new WorkerErrorException("model_not_loaded", "No sanoTTS model is loaded.");

        LoadedSanoVoice voice = EnsureVoiceLoaded(spec);
        int maxTokens = voice.Front.DurMaxTokens;

        int[] ids = spec.FrontendKind == SanoFrontendKind.MisakiEspeak
            ? SanoPhonemizer.PhonemizeHeartNano(request.Text, maxTokens)
            : SanoPhonemizer.PhonemizePiper(request.Text, voice.PiperConfig!, voice.EspeakVoice, maxTokens);

        if (ids.Length < 3)
            return;

        float lengthScale = ComputeLengthScale(request.Speed);
        int fadeInRemaining = FadeInSamples;

        /* Hold a tiny 5 ms tail across streamed chunks so only the true utterance ending is faded out */
        var tail = new float[FadeOutSamples];
        int tailCount = 0;

        foreach (float[] rawChunk in SanoNanoDsp.StreamLocal(
                     voice.Front,
                     voice.Dsp,
                     ids,
                     seed: SanoNanoDsp.DefaultSeed,
                     lengthScale: lengthScale,
                     cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rawChunk.Length == 0)
                continue;

            int combinedLen = tailCount + rawChunk.Length;
            float[] combined = ArrayPool<float>.Shared.Rent(combinedLen);
            try
            {
                if (tailCount > 0)
                    Array.Copy(tail, 0, combined, 0, tailCount);
                Array.Copy(rawChunk, 0, combined, tailCount, rawChunk.Length);

                int emitCount = Math.Max(0, combinedLen - FadeOutSamples);
                if (emitCount > 0)
                {
                    ApplyFadeIn(combined.AsSpan(0, emitCount), ref fadeInRemaining);
                    await EmitFloatChunkAsync(combined.AsMemory(0, emitCount), cancellationToken).ConfigureAwait(false);
                }

                tailCount = combinedLen - emitCount;
                Array.Copy(combined, emitCount, tail, 0, tailCount);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(combined);
            }
        }

        if (tailCount > 0)
        {
            ApplyFadeIn(tail.AsSpan(0, tailCount), ref fadeInRemaining);
            ApplyFadeOut(tail.AsSpan(0, tailCount));
            await EmitFloatChunkAsync(tail.AsMemory(0, tailCount), cancellationToken).ConfigureAwait(false);
        }
    }

    /* Converts user playback speed [0.5, 2.0] into sanoTTS duration length_scale */
    public static float ComputeLengthScale(float speed)
    {
        if (float.IsNaN(speed) || float.IsInfinity(speed) || speed <= 0.0f)
            return 1.0f;

        float clamped = Math.Clamp(speed, 0.5f, 2.0f);
        return 1.0f / clamped;
    }

    /* Returns a cached LoadedSanoVoice or loads it from disk under a bounded LRU cache */
    private LoadedSanoVoice EnsureVoiceLoaded(SanoVoiceSpec spec)
    {
        lock (_cacheLock)
        {
            for (LinkedListNode<(string VoiceId, LoadedSanoVoice Voice)>? node = _voiceLru.First; node != null; node = node.Next)
            {
                if (string.Equals(node.Value.VoiceId, spec.Id, StringComparison.OrdinalIgnoreCase))
                {
                    if (!ReferenceEquals(node, _voiceLru.First))
                    {
                        _voiceLru.Remove(node);
                        _voiceLru.AddFirst(node);
                    }
                    return node.Value.Voice;
                }
            }
        }

        LoadedSanoVoice loaded = LoadVoiceFromDisk(spec);

        lock (_cacheLock)
        {
            for (LinkedListNode<(string VoiceId, LoadedSanoVoice Voice)>? node = _voiceLru.First; node != null; node = node.Next)
            {
                if (string.Equals(node.Value.VoiceId, spec.Id, StringComparison.OrdinalIgnoreCase))
                    return node.Value.Voice;
            }

            _voiceLru.AddFirst((spec.Id, loaded));
            while (_voiceLru.Count > MaxCachedVoices)
                _voiceLru.RemoveLast();
        }

        return loaded;
    }

    /* Reads meta.json, nano_q8_meta.h, front_q8.bin, dsp_decoder.npz, and optional piper-phoneme-config.json */
    private LoadedSanoVoice LoadVoiceFromDisk(SanoVoiceSpec spec)
    {
        string modelDir = _modelDirectory;
        string metaPath = SanoVoices.GetVoiceFilePath(spec, modelDir, "meta.json");
        string headerPath = SanoVoices.GetVoiceFilePath(spec, modelDir, "nano_q8_meta.h");
        string frontPath = SanoVoices.GetVoiceFilePath(spec, modelDir, "front_q8.bin");
        string dspPath = SanoVoices.GetVoiceFilePath(spec, modelDir, "dsp_decoder.npz");

        SanoVoiceMeta? meta;
        using (FileStream fs = File.OpenRead(metaPath))
        {
            meta = JsonSerializer.Deserialize(fs, SanoJsonContext.Default.SanoVoiceMeta);
        }

        if (meta == null)
            throw new WorkerErrorException("model_load_failed", $"Failed to parse '{metaPath}'.");

        if (meta.SampleRate != OutputSampleRate)
        {
            throw new WorkerErrorException(
                "unsupported_sample_rate",
                $"Voice '{spec.Id}' declares sample rate {meta.SampleRate} Hz, expected {OutputSampleRate} Hz.");
        }

        Dictionary<string, int> offsets = SanoMetaHeaderParser.Parse(File.ReadAllText(headerPath));
        var front = new SanoFrontWeights(File.ReadAllBytes(frontPath), offsets);
        _ = front.GetPlan();

        SanoDspWeights dsp = SanoDspWeights.LoadFromNpz(dspPath);

        SanoPiperPhonemeConfig? piperConfig = null;
        string espeakVoice = spec.DefaultEspeakVoice;
        if (spec.FrontendKind == SanoFrontendKind.PiperEspeak)
        {
            string piperPath = SanoVoices.GetVoiceFilePath(spec, modelDir, "piper-phoneme-config.json");
            using FileStream pfs = File.OpenRead(piperPath);
            piperConfig = JsonSerializer.Deserialize(pfs, SanoJsonContext.Default.SanoPiperPhonemeConfig)
                ?? throw new WorkerErrorException("model_load_failed", $"Failed to parse '{piperPath}'.");

            if (!string.IsNullOrWhiteSpace(piperConfig.Espeak?.Voice))
                espeakVoice = piperConfig.Espeak.Voice;
            else if (!string.IsNullOrWhiteSpace(meta.GetEspeakVoiceFallback()))
                espeakVoice = meta.GetEspeakVoiceFallback();
        }

        return new LoadedSanoVoice
        {
            Spec = spec,
            Meta = meta,
            Front = front,
            Dsp = dsp,
            PiperConfig = piperConfig,
            EspeakVoice = espeakVoice
        };
    }

    /* Applies a linear 3 ms utterance fade-in across the earliest emitted samples */
    internal static void ApplyFadeIn(Span<float> samples, ref int fadeRemaining)
    {
        if (fadeRemaining <= 0 || samples.IsEmpty)
            return;

        int count = Math.Min(fadeRemaining, samples.Length);
        int startIndex = FadeInSamples - fadeRemaining;
        for (int i = 0; i < count; i++)
        {
            float factor = (float)(startIndex + i) / FadeInSamples;
            samples[i] *= factor;
        }

        fadeRemaining -= count;
    }

    /* Applies a linear 5 ms utterance fade-out across the final held-back tail samples */
    internal static void ApplyFadeOut(Span<float> samples)
    {
        if (samples.Length < 2)
            return;

        int count = Math.Min(FadeOutSamples, samples.Length);
        int offset = samples.Length - count;
        for (int i = 0; i < count; i++)
        {
            float factor = (float)(count - 1 - i) / count;
            samples[offset + i] *= factor;
        }
    }

    /* Converts a float32 sample memory slice to pooled PCM16 bytes and streams it as AudioChunk frame(s) */
    private async Task EmitFloatChunkAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken)
    {
        int byteCount = samples.Length * sizeof(short);
        byte[] pcmBuffer = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            AudioDsp.ConvertFloatToPcm16(samples.Span, pcmBuffer.AsSpan(0, byteCount));
            cancellationToken.ThrowIfCancellationRequested();
            await SendAudioChunkAsync(pcmBuffer.AsMemory(0, byteCount)).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pcmBuffer);
        }
    }

    /* Releases cached voice references on shutdown */
    protected override void DisposeResources()
    {
        lock (_cacheLock)
        {
            _voiceLru.Clear();
            _voiceCatalog.Clear();
        }
    }
}
