using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeTtsEngine (Class)
            - OutputFormat, IsAvailable, Speed, ActiveVoice, Voices
            - SynthesizedTexts, ObservedVoices, ObservedSpeeds, DisposeCount, IsDisposed
            - OnSynthesizeStreamAsync
            - SynthesizeStreamAsync(...) : IAsyncEnumerable<ReadOnlyMemory<byte>>
            - SynthesizeAsync(...) : Task<Result<byte[]>>
            - ListVoices() : IReadOnlyList<VoiceInfo>
            - Dispose() : void
*/

/* Recording ITtsEngine fake yielding a deterministic 4-byte chunk per sentence by default */
public sealed class FakeTtsEngine : ITtsEngine
{
    private int _disposeCount;

    /* Audio format reported by the engine */
    public AudioFormat OutputFormat { get; set; } = new(24000, 1, 16);

    /* Availability flag */
    public bool IsAvailable { get; set; } = true;

    /* Engine speed */
    public float Speed { get; set; } = 1.0f;

    /* Active voice id */
    public string ActiveVoice { get; set; } = "af_heart";

    /* Voices returned by ListVoices */
    public List<VoiceInfo> Voices { get; } = new();

    /* Sentences passed to SynthesizeStreamAsync */
    public ConcurrentQueue<string> SynthesizedTexts { get; } = new();

    /* ActiveVoice observed at each synthesis call */
    public ConcurrentQueue<string> ObservedVoices { get; } = new();

    /* Speed override observed at each synthesis call */
    public ConcurrentQueue<float?> ObservedSpeeds { get; } = new();

    /* Number of Dispose calls */
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /* True after the first Dispose call */
    public bool IsDisposed => DisposeCount > 0;

    /* Overrides the default chunk generator when set */
    public Func<string, float?, CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>>? OnSynthesizeStreamAsync { get; set; }

    /* Records the call and yields the configured chunks */
    public IAsyncEnumerable<ReadOnlyMemory<byte>> SynthesizeStreamAsync(
        string text,
        float? speedOverride = default,
        CancellationToken cancellationToken = default)
    {
        SynthesizedTexts.Enqueue(text);
        ObservedVoices.Enqueue(ActiveVoice);
        ObservedSpeeds.Enqueue(speedOverride);

        return OnSynthesizeStreamAsync != null
            ? OnSynthesizeStreamAsync(text, speedOverride, cancellationToken)
            : DefaultChunks(cancellationToken);
    }

    /* Yields one deterministic 4-byte PCM chunk */
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> DefaultChunks([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new byte[] { 1, 2, 3, 4 };
    }

    /* Returns the default chunk as a one-shot byte array */
    public Task<Result<byte[]>> SynthesizeAsync(string text, float? speedOverride = default, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<byte[]>.Success(new byte[] { 1, 2, 3, 4 }));

    /* Returns the configured voices */
    public IReadOnlyList<VoiceInfo> ListVoices() => Voices;

    /* Counts the disposal */
    public void Dispose() => Interlocked.Increment(ref _disposeCount);
}
