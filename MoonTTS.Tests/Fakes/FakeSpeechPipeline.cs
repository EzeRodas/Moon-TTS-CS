using System.Collections.Concurrent;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeSpeechPipeline (Class)
            - OnSpeakAsync, OnPlayWavFileAsync
            - LastSpeakText, LastSpeakOptions, PlayedWavPaths
            - SpeakAsync(...) / PlayWavFileAsync(...) / PlayWavFileWithInfoAsync(...)
            - Pause() / Resume() / Stop()
*/

/* ISpeechPipeline fake; by default SpeakAsync writes a valid 4-byte-PCM WAV to ExportPath when requested */
public sealed class FakeSpeechPipeline : ISpeechPipeline
{
    /* Overrides SpeakAsync when set */
    public Func<string, SpeechOptions, CancellationToken, Task<Result<SpeechResult>>>? OnSpeakAsync { get; set; }

    /* Overrides PlayWavFileAsync when set */
    public Func<string, CancellationToken, Task<Result>>? OnPlayWavFileAsync { get; set; }

    /* Text of the last SpeakAsync call */
    public string? LastSpeakText { get; private set; }

    /* Options of the last SpeakAsync call */
    public SpeechOptions? LastSpeakOptions { get; private set; }

    /* Paths passed to PlayWavFileAsync / PlayWavFileWithInfoAsync */
    public ConcurrentQueue<string> PlayedWavPaths { get; } = new();

    public bool IsSpeaking { get; set; }
    public bool IsPaused { get; set; }

    public event Action? PlaybackStateChanged;

    /* Delegates to the options overload */
    public Task<Result<SpeechResult>> SpeakAsync(string text, CancellationToken cancellationToken = default) =>
        SpeakAsync(text, new SpeechOptions(), cancellationToken);

    /* Records the call and either runs the handler or writes the default WAV */
    public async Task<Result<SpeechResult>> SpeakAsync(string text, SpeechOptions options, CancellationToken cancellationToken = default)
    {
        LastSpeakText = text;
        LastSpeakOptions = options;

        if (OnSpeakAsync != null)
            return await OnSpeakAsync(text, options, cancellationToken);

        if (!string.IsNullOrWhiteSpace(options.ExportPath))
        {
            string? dir = Path.GetDirectoryName(options.ExportPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            byte[] wav = WavWriter.CreateWav(new byte[] { 1, 2, 3, 4 }, new AudioFormat(24000, 1, 16));
            await File.WriteAllBytesAsync(options.ExportPath, wav, cancellationToken);
        }

        return Result<SpeechResult>.Success(new SpeechResult { TotalPcmBytes = 4 });
    }

    /* Records the path and runs the handler when set */
    public Task<Result> PlayWavFileAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        PlayedWavPaths.Enqueue(wavPath);
        return OnPlayWavFileAsync != null
            ? OnPlayWavFileAsync(wavPath, cancellationToken)
            : Task.FromResult(Result.Success());
    }

    /* Records the path and reports zero duration */
    public Task<Result<(TimeSpan Duration, int PcmBytes)>> PlayWavFileWithInfoAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        PlayedWavPaths.Enqueue(wavPath);
        return Task.FromResult(Result<(TimeSpan Duration, int PcmBytes)>.Success((TimeSpan.Zero, 0)));
    }

    /* No-op */
    public void Pause() { }

    /* No-op */
    public void Resume() { }

    /* No-op */
    public void Stop() { }

    /* Raises the state event for tests that need it */
    public void RaisePlaybackStateChanged() => PlaybackStateChanged?.Invoke();
}
