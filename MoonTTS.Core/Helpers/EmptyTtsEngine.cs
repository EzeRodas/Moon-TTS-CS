namespace MoonTTS.Core.Helpers;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

public class EmptyTtsEngine : ITtsEngine
{
    /* No audio is ever produced, so the format only has to be a valid placeholder for consumers */
    public AudioFormat OutputFormat => new AudioFormat(24000, 1, 16);
    public bool IsAvailable => false;
    public float Speed { get; set; } = 1.0f;
    public string ActiveVoice { get; set; } =  string.Empty;

    /* Returns an empty list since no engine is active */
    public IReadOnlyList<VoiceInfo> ListVoices() => Array.Empty<VoiceInfo>();

    /* Yields no audio chunks since no engine is active */
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> SynthesizeStreamAsync(
        string text,
        float? speedOverride = default,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    /* Disposes resources (no-op for empty engine) */
    public void Dispose() { }
}
