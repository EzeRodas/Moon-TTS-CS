using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MoonTTS.Core.Services;
using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - SpeechPipelineTests (Class)
            - SpeechPipelineTests()
            - Dispose() : void
            - SpeakAsync(string text, SpeechOptions? options) : Task<Result<SpeechResult>>
            - Succeeded(Result<SpeechResult> result) : SpeechResult
            - DrainAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> chunks, CancellationToken ct) : Task
            - WaitUntilAsync(Func<bool> condition) : Task
            - StartBlockedSessionAsync() : Task<(Task<Result<SpeechResult>> Speak, TaskCompletionSource Release)>
            - ManyChunks(CancellationToken ct) : IAsyncEnumerable<ReadOnlyMemory<byte>>
            - WriteWavFile(string fileName, byte[] pcm, AudioFormat format) : string
            - SpeakAsync_WithEmptyOrWhitespaceText_ReturnsFailureWithoutSynthesizing(string text)
            - SpeakAsync_WithUnselectedModel_ReturnsNoModelSelectedMessage()
            - SpeakAsync_WithUnavailableEngine_ReturnsFailure()
            - SpeakAsync_WithAlreadyCancelledToken_ReturnsCancelledMessage()
            - SpeakAsync_WithSuccessfulSynthesis_StreamsChunksAndReportsMetrics()
            - SpeakAsync_DuringSynthesis_SetsIsSpeakingAndRaisesPlaybackStateChanged()
            - SpeakAsync_WhenPlayerFails_ReturnsPlayerErrorAndEndsSession()
            - SpeakAsync_WithDictionaryEntry_SendsReplacedTextToEngine()
            - SpeakAsync_WithApplyDictionaryDisabled_SendsRawTextToEngine()
            - SpeakAsync_WithMultiSentenceText_SynthesizesEachSentenceInOrder()
            - SpeakAsync_WithSpeedOption_PassesSpeedOverrideToEngine()
            - SpeakAsync_WithPlaybackToggles_GatesDeviceIdsAndAppliesConfigVolumes(bool enablePrimary, bool enableMonitor)
            - SpeakAsync_WithVolumeOverrides_UsesOptionVolumes()
            - SpeakAsync_WithPartialVolumeOverride_FallsBackToConfigForOtherChannel()
            - SpeakAsync_WithHistoryFlags_RecordsExpectedEntryCount(bool recordHistory, bool saveHistory, int expectedEntries)
            - SpeakAsync_WithHistoryEnabled_StoresEntryMetadataAndWavFile()
            - SpeakAsync_WithExportPath_WritesValidWavAtomicallyAndCreatesDirectory()
            - SpeakAsync_WithExportPathToExistingFile_OverwritesFile()
            - SpeakAsync_WithPlaybackDisabled_NeverStreamsToPlayer()
            - SpeakAsync_WithMatchingHistoryEntry_ReplaysViaPlayPcmWithoutSynthesizing()
            - SpeakAsync_WhenReplayIsNotApplicable_SynthesizesAgain(string variant)
            - Pause_WhenNotSpeaking_IsNoOp()
            - Pause_WhileSpeaking_PausesPlayerAndRaisesEvent()
            - Resume_WhileSpeakingButNotPaused_IsNoOp()
            - Resume_WhilePaused_ResumesPlayerAndRaisesEvent()
            - Stop_WhenIdle_DelegatesToPlayerWithoutStateChange()
            - Stop_WhileSpeaking_CancelsSynthesisAndReturnsCancelledMessage()
            - Stop_WhilePaused_ClearsPausedAndSpeakingState()
            - SpeakAsync_WithQueueEnabled_SerializesConcurrentCalls()
            - SpeakAsync_WhenInterruptedByNewSession_PreviousCancellationDoesNotStopNewPlayback()
            - SpeakAsync_WithVoiceOptionOverride_AppliesVoiceToEngine()
            - SpeakAsync_WhenAudioPlayerReturnsWithoutDrainingStream_DoesNotDeadlockProducer()
            - PlayWavFileAsync_WithMissingFile_ReturnsFailure()
            - PlayWavFileWithInfoAsync_WithBothOutputsDisabled_ReturnsZeroWithoutPlaying()
            - PlayWavFileWithInfoAsync_WithValidWav_PlaysPcmWithDynamicFormatAndReportsInfo()
            - PlayWavFileAsync_WithValidWav_ReturnsSuccessAndEndsSession()
            - PlayWavFileAsync_WhenPlayerFails_ReturnsPlayerError()
            - PlayWavFileWithInfoAsync_WithLeadingJunkChunk_StreamsOnlyDataPayload()
*/

/* Unit tests for SpeechPipeline orchestration, playback state, history, export, queueing and WAV playback */
public sealed class SpeechPipelineTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private static readonly ModelId ActiveModel = new("kokoro", "v1");
    private const string ShortText = "Hello there, this is a short test sentence.";
    private const string MultiText =
        "First sentence has enough length to stand alone. Second sentence shouts with real excitement! Third sentence asks a clear question?";

    private readonly TestPathProvider _paths = new();
    private readonly InMemoryConfigurationRepository _repo = new();
    private readonly FakeTtsEngine _engine = new();
    private readonly FakeTtsEngineProvider _provider;
    private readonly FakeAudioPlayer _player = new();
    private readonly SettingsManager _settings;
    private readonly DictionaryManager _dictionary;
    private readonly HistoryManager _history;
    private readonly SpeechPipeline _pipeline;

    /* Builds the pipeline over real managers backed by the in-memory repository and the temp path provider */
    public SpeechPipelineTests()
    {
        _repo.AppConfig.ActiveModel = ActiveModel;
        _provider = new FakeTtsEngineProvider(_engine);
        _settings = new SettingsManager(_repo, _paths);
        _dictionary = new DictionaryManager(_repo);
        _history = new HistoryManager(_repo, _paths);
        _pipeline = new SpeechPipeline(_provider, _dictionary, _history, _settings, _player);
    }

    /* Deletes the temp folder owned by the test instance */
    public void Dispose()
    {
        _paths.Dispose();
    }

    /* Runs SpeakAsync with default options (unless given) under the test timeout */
    private Task<Result<SpeechResult>> SpeakAsync(string text, SpeechOptions? options = null) =>
        _pipeline.SpeakAsync(text, options ?? new SpeechOptions()).WaitAsync(TestTimeout);

    /* Asserts the result succeeded and returns its value */
    private static SpeechResult Succeeded(Result<SpeechResult> result)
    {
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Value!;
    }

    /* Consumes every chunk of a PCM stream */
    private static async Task DrainAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> chunks, CancellationToken ct)
    {
        await foreach (var _ in chunks.WithCancellation(ct))
        {
            /* Chunks are only enumerated so the producer can finish */
        }
    }

    /* Polls a condition until it becomes true or the timeout elapses */
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestTimeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition was not met within the timeout.");

            await Task.Delay(10);
        }
    }

    /* Starts a speech session whose player blocks until Release is set (or the session is cancelled) */
    private async Task<(Task<Result<SpeechResult>> Speak, TaskCompletionSource Release)> StartBlockedSessionAsync()
    {
        var streaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.OnStreamPcmAsync = async (chunks, _, ct) =>
        {
            streaming.TrySetResult();
            await release.Task.WaitAsync(ct);
            await DrainAsync(chunks, ct);
            return Result.Success();
        };

        var speak = SpeakAsync(ShortText);
        await streaming.Task.WaitAsync(TestTimeout);
        return (speak, release);
    }

    /* Yields five 4-byte chunks, more than the capacity of the pipeline's bounded channel */
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ManyChunks([EnumeratorCancellation] CancellationToken ct)
    {
        for (int i = 0; i < 5; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new byte[] { 1, 2, 3, 4 };
        }
    }

    /* Writes a canonical 44-byte-header WAV under the temp root and returns its path */
    private string WriteWavFile(string fileName, byte[] pcm, AudioFormat format)
    {
        string directory = Path.Combine(_paths.RootDirectory, "wavs");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, WavWriter.CreateWav(pcm, format));
        return path;
    }

    /* Verifies blank input fails fast and never reaches the engine */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public async Task SpeakAsync_WithEmptyOrWhitespaceText_ReturnsFailureWithoutSynthesizing(string text)
    {
        // Arrange

        // Act
        var result = await SpeakAsync(text);

        // Assert
        Assert.True(result.IsFailure);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Empty(_engine.SynthesizedTexts);
        Assert.Equal(0, _provider.GetEngineCallCount);
    }

    /* Verifies an Unselected active model returns the dedicated message before loading an engine */
    [Fact]
    public async Task SpeakAsync_WithUnselectedModel_ReturnsNoModelSelectedMessage()
    {
        // Arrange
        _repo.AppConfig.ActiveModel = ModelId.Unselected;

        // Act
        var result = await SpeakAsync(ShortText);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(SpeechPipeline.NoModelSelectedMessage, result.ErrorMessage);
        Assert.Equal(0, _provider.GetEngineCallCount);
    }

    /* Verifies an unavailable engine yields a failure and no synthesis */
    [Fact]
    public async Task SpeakAsync_WithUnavailableEngine_ReturnsFailure()
    {
        // Arrange
        _engine.IsAvailable = false;

        // Act
        var result = await SpeakAsync(ShortText);

        // Assert
        Assert.True(result.IsFailure);
        Assert.NotEqual(SpeechPipeline.NoModelSelectedMessage, result.ErrorMessage);
        Assert.Empty(_engine.SynthesizedTexts);
        Assert.Empty(_player.StreamedChunks);
    }

    /* Verifies a token cancelled before the call produces the cancellation message and leaves no active session */
    [Fact]
    public async Task SpeakAsync_WithAlreadyCancelledToken_ReturnsCancelledMessage()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act
        var result = await _pipeline.SpeakAsync(ShortText, new SpeechOptions(), cts.Token).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(SpeechPipeline.CancelledMessage, result.ErrorMessage);
        Assert.False(_pipeline.IsSpeaking);
        Assert.Empty(_engine.SynthesizedTexts);
    }

    /* Verifies chunks reach the player with the engine's dynamic format and the result carries size, duration and latency */
    [Fact]
    public async Task SpeakAsync_WithSuccessfulSynthesis_StreamsChunksAndReportsMetrics()
    {
        // Arrange
        var format = new AudioFormat(16000, 1, 16);
        _engine.OutputFormat = format;

        // Act
        var speech = Succeeded(await SpeakAsync(ShortText));

        // Assert
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(_player.StreamedChunks));
        Assert.Equal(format, _player.LastStreamFormat);
        Assert.Equal(4, speech.TotalPcmBytes);
        Assert.Equal(format.GetDuration(4), speech.AudioDuration);
        Assert.True(speech.TimeToFirstSound > TimeSpan.Zero);
        Assert.Empty(_player.PlayPcmCalls);
    }

    /* Verifies IsSpeaking is true while streaming and PlaybackStateChanged fires true then false */
    [Fact]
    public async Task SpeakAsync_DuringSynthesis_SetsIsSpeakingAndRaisesPlaybackStateChanged()
    {
        // Arrange
        var states = new ConcurrentQueue<bool>();
        bool speakingWhileStreaming = false;
        _pipeline.PlaybackStateChanged += () => states.Enqueue(_pipeline.IsSpeaking);
        _player.OnStreamPcmAsync = async (chunks, _, ct) =>
        {
            speakingWhileStreaming = _pipeline.IsSpeaking;
            await DrainAsync(chunks, ct);
            return Result.Success();
        };

        // Act
        Succeeded(await SpeakAsync(ShortText));

        // Assert
        Assert.True(speakingWhileStreaming);
        Assert.Equal(new[] { true, false }, states.ToArray());
        Assert.False(_pipeline.IsSpeaking);
        Assert.False(_pipeline.IsPaused);
    }

    /* Verifies a failing player surfaces its error and the session ends cleanly */
    [Fact]
    public async Task SpeakAsync_WhenPlayerFails_ReturnsPlayerErrorAndEndsSession()
    {
        // Arrange
        _player.OnStreamPcmAsync = (_, _, _) => Task.FromResult(Result.Failure("device error"));

        // Act
        var result = await SpeakAsync(ShortText);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("device error", result.ErrorMessage);
        Assert.False(_pipeline.IsSpeaking);
        Assert.Empty(_repo.HistoryEntries);
    }

    /* Verifies dictionary replacements are applied to the text handed to the engine */
    [Fact]
    public async Task SpeakAsync_WithDictionaryEntry_SendsReplacedTextToEngine()
    {
        // Arrange
        Assert.True(_dictionary.AddEntry("GPU", "jee pee you").IsSuccess);

        // Act
        Succeeded(await SpeakAsync("The GPU renders frames very quickly today."));

        // Assert
        Assert.Equal("The jee pee you renders frames very quickly today.", Assert.Single(_engine.SynthesizedTexts));
    }

    /* Verifies ApplyDictionary=false bypasses dictionary replacement */
    [Fact]
    public async Task SpeakAsync_WithApplyDictionaryDisabled_SendsRawTextToEngine()
    {
        // Arrange
        Assert.True(_dictionary.AddEntry("GPU", "jee pee you").IsSuccess);
        var options = new SpeechOptions { ApplyDictionary = false };

        // Act
        Succeeded(await SpeakAsync("The GPU renders frames very quickly today.", options));

        // Assert
        Assert.Equal("The GPU renders frames very quickly today.", Assert.Single(_engine.SynthesizedTexts));
    }

    /* Verifies multi-sentence input is split with TextSplitter and each sentence is synthesized in order */
    [Fact]
    public async Task SpeakAsync_WithMultiSentenceText_SynthesizesEachSentenceInOrder()
    {
        // Arrange
        var expected = TextSplitter.SplitIntoSentences(MultiText);
        Assert.True(expected.Count >= 2);

        // Act
        var speech = Succeeded(await SpeakAsync(MultiText));

        // Assert
        Assert.Equal(expected, _engine.SynthesizedTexts.ToList());
        Assert.Equal(expected.Count, _player.StreamedChunks.Count);
        Assert.Equal(expected.Count * 4, speech.TotalPcmBytes);
    }

    /* Verifies a speed option is forwarded to the engine as the synthesis override */
    [Fact]
    public async Task SpeakAsync_WithSpeedOption_PassesSpeedOverrideToEngine()
    {
        // Arrange
        var options = new SpeechOptions { Speed = 1.5f };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(1.5f, Assert.Single(_engine.ObservedSpeeds));
    }

    /* Verifies device ids are nulled when their output is disabled and volumes come from AppConfig */
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SpeakAsync_WithPlaybackToggles_GatesDeviceIdsAndAppliesConfigVolumes(bool enablePrimary, bool enableMonitor)
    {
        // Arrange
        var config = _repo.AppConfig;
        config.EnablePrimaryPlayback = enablePrimary;
        config.EnableMonitorPlayback = enableMonitor;
        config.PrimaryAudioDeviceId = "dev-primary";
        config.MonitorAudioDeviceId = "dev-monitor";
        config.PrimaryVolume = 70;
        config.MonitorVolume = 30;

        // Act
        Succeeded(await SpeakAsync(ShortText));

        // Assert
        Assert.Equal(enablePrimary ? "dev-primary" : null, _player.LastPrimaryDeviceId);
        Assert.Equal(enableMonitor ? "dev-monitor" : null, _player.LastMonitorDeviceId);
        Assert.Equal(70, _player.LastPrimaryVolume);
        Assert.Equal(30, _player.LastMonitorVolume);
    }

    /* Verifies option volumes override the configured ones */
    [Fact]
    public async Task SpeakAsync_WithVolumeOverrides_UsesOptionVolumes()
    {
        // Arrange
        _repo.AppConfig.PrimaryVolume = 70;
        _repo.AppConfig.MonitorVolume = 30;
        var options = new SpeechOptions { PrimaryVolume = 25, MonitorVolume = 10 };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(25, _player.LastPrimaryVolume);
        Assert.Equal(10, _player.LastMonitorVolume);
    }

    /* Verifies a single overridden channel leaves the other on its configured volume */
    [Fact]
    public async Task SpeakAsync_WithPartialVolumeOverride_FallsBackToConfigForOtherChannel()
    {
        // Arrange
        _repo.AppConfig.PrimaryVolume = 70;
        _repo.AppConfig.MonitorVolume = 30;
        var options = new SpeechOptions { PrimaryVolume = 25 };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(25, _player.LastPrimaryVolume);
        Assert.Equal(30, _player.LastMonitorVolume);
    }

    /* Verifies history is only recorded when both the option and the config setting allow it */
    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(false, false, 0)]
    public async Task SpeakAsync_WithHistoryFlags_RecordsExpectedEntryCount(bool recordHistory, bool saveHistory, int expectedEntries)
    {
        // Arrange
        _repo.AppConfig.SaveHistory = saveHistory;
        var options = new SpeechOptions { RecordHistory = recordHistory };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(expectedEntries, _repo.HistoryEntries.Count);
        Assert.Equal(expectedEntries, _repo.SaveHistoryCount);
    }

    /* Verifies the stored history entry captures text, model, voice, speed and a WAV file with the dynamic format */
    [Fact]
    public async Task SpeakAsync_WithHistoryEnabled_StoresEntryMetadataAndWavFile()
    {
        // Arrange
        var format = new AudioFormat(22050, 1, 16);
        _engine.OutputFormat = format;
        _engine.ActiveVoice = "bf_emma";
        _engine.Speed = 1.25f;

        // Act
        Succeeded(await SpeakAsync(ShortText));

        // Assert
        var entry = Assert.Single(_repo.HistoryEntries);
        Assert.Equal(ShortText, entry.Text);
        Assert.Equal(ShortText, entry.ProcessedText);
        Assert.Equal(ActiveModel, entry.Model);
        Assert.Equal("bf_emma", entry.Voice);
        Assert.Equal(1.25f, entry.Speed);
        var wavPath = _history.GetEntryWavPath(entry.Id);
        Assert.True(wavPath.IsSuccess);
        Assert.Equal(WavWriter.CreateWav(new byte[] { 1, 2, 3, 4 }, format), File.ReadAllBytes(wavPath.Value!));
    }

    /* Verifies the export writes a valid WAV, creates missing directories and leaves no temp file behind */
    [Fact]
    public async Task SpeakAsync_WithExportPath_WritesValidWavAtomicallyAndCreatesDirectory()
    {
        // Arrange
        var format = new AudioFormat(16000, 1, 16);
        _engine.OutputFormat = format;
        string exportDirectory = Path.Combine(_paths.RootDirectory, "exports", "nested");
        string exportPath = Path.Combine(exportDirectory, "out.wav");
        var options = new SpeechOptions { ExportPath = exportPath, RecordHistory = false };
        Assert.False(Directory.Exists(exportDirectory));

        // Act
        Succeeded(await SpeakAsync(MultiText, options));

        // Assert
        byte[] wav = File.ReadAllBytes(exportPath);
        int expectedPcmBytes = TextSplitter.SplitIntoSentences(MultiText).Count * 4;
        Assert.Equal(WavWriter.HeaderSize + expectedPcmBytes, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(format, FormatReader.GetFormatFromWavHeader(wav));
        Assert.Equal(expectedPcmBytes, BitConverter.ToInt32(wav, 40));
        Assert.Equal(exportPath, Assert.Single(Directory.GetFiles(exportDirectory)));
    }

    /* Verifies an export over an existing file replaces its content */
    [Fact]
    public async Task SpeakAsync_WithExportPathToExistingFile_OverwritesFile()
    {
        // Arrange
        string exportPath = Path.Combine(_paths.RootDirectory, "existing.wav");
        File.WriteAllBytes(exportPath, new byte[] { 9, 9, 9 });
        var options = new SpeechOptions { ExportPath = exportPath, RecordHistory = false };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(WavWriter.CreateWav(new byte[] { 1, 2, 3, 4 }, _engine.OutputFormat), File.ReadAllBytes(exportPath));
    }

    /* Verifies EnablePlayback=false still synthesizes and reports bytes but never touches the player stream */
    [Fact]
    public async Task SpeakAsync_WithPlaybackDisabled_NeverStreamsToPlayer()
    {
        // Arrange
        bool streamCalled = false;
        _player.OnStreamPcmAsync = (_, _, _) =>
        {
            streamCalled = true;
            return Task.FromResult(Result.Success());
        };
        var options = new SpeechOptions { EnablePlayback = false };

        // Act
        var speech = Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.False(streamCalled);
        Assert.Null(_player.LastStreamFormat);
        Assert.Empty(_player.PlayPcmCalls);
        Assert.Equal(0, _player.SetOutputDevicesCount);
        Assert.Equal(4, speech.TotalPcmBytes);
        Assert.Single(_engine.SynthesizedTexts);
    }

    /* Verifies an identical second utterance replays the history WAV instead of calling the engine */
    [Fact]
    public async Task SpeakAsync_WithMatchingHistoryEntry_ReplaysViaPlayPcmWithoutSynthesizing()
    {
        // Arrange
        var format = new AudioFormat(16000, 1, 16);
        _engine.OutputFormat = format;
        Succeeded(await SpeakAsync(ShortText));
        int synthesizedBefore = _engine.SynthesizedTexts.Count;
        int streamedBefore = _player.StreamedChunks.Count;

        // Act
        var replay = Succeeded(await SpeakAsync(ShortText));

        // Assert
        Assert.Equal(synthesizedBefore, _engine.SynthesizedTexts.Count);
        Assert.Equal(streamedBefore, _player.StreamedChunks.Count);
        Assert.True(_player.PlayPcmCalls.TryPeek(out var call));
        Assert.Single(_player.PlayPcmCalls);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, call.Pcm);
        Assert.Equal(format, call.Format);
        Assert.Equal(4, replay.TotalPcmBytes);
        Assert.Equal(format.GetDuration(4), replay.AudioDuration);
        Assert.Single(_repo.HistoryEntries);
    }

    /* Verifies export, disabled history recording and disabled playback each bypass the replay shortcut */
    [Theory]
    [InlineData("export")]
    [InlineData("noHistory")]
    [InlineData("noPlayback")]
    public async Task SpeakAsync_WhenReplayIsNotApplicable_SynthesizesAgain(string variant)
    {
        // Arrange
        Succeeded(await SpeakAsync(ShortText));
        var options = variant switch
        {
            "export" => new SpeechOptions { ExportPath = Path.Combine(_paths.RootDirectory, "again.wav") },
            "noHistory" => new SpeechOptions { RecordHistory = false },
            _ => new SpeechOptions { EnablePlayback = false }
        };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.Equal(2, _engine.SynthesizedTexts.Count);
        Assert.Empty(_player.PlayPcmCalls);
    }

    /* Verifies Pause does nothing without an active session */
    [Fact]
    public void Pause_WhenNotSpeaking_IsNoOp()
    {
        // Arrange
        int events = 0;
        _pipeline.PlaybackStateChanged += () => Interlocked.Increment(ref events);

        // Act
        _pipeline.Pause();

        // Assert
        Assert.False(_pipeline.IsPaused);
        Assert.Equal(0, _player.PauseCount);
        Assert.Equal(0, events);
    }

    /* Verifies Pause during a session flags IsPaused, delegates to the player once and notifies */
    [Fact]
    public async Task Pause_WhileSpeaking_PausesPlayerAndRaisesEvent()
    {
        // Arrange
        var (speak, release) = await StartBlockedSessionAsync();
        int events = 0;
        _pipeline.PlaybackStateChanged += () => Interlocked.Increment(ref events);

        // Act
        _pipeline.Pause();
        _pipeline.Pause();

        // Assert
        Assert.True(_pipeline.IsSpeaking);
        Assert.True(_pipeline.IsPaused);
        Assert.Equal(1, _player.PauseCount);
        Assert.Equal(1, events);

        release.SetResult();
        Succeeded(await speak);
        Assert.False(_pipeline.IsPaused);
    }

    /* Verifies Resume is ignored while the session is not paused */
    [Fact]
    public async Task Resume_WhileSpeakingButNotPaused_IsNoOp()
    {
        // Arrange
        var (speak, release) = await StartBlockedSessionAsync();

        // Act
        _pipeline.Resume();

        // Assert
        Assert.Equal(0, _player.ResumeCount);
        Assert.False(_pipeline.IsPaused);

        release.SetResult();
        Succeeded(await speak);
    }

    /* Verifies Resume after Pause clears IsPaused, delegates to the player and notifies */
    [Fact]
    public async Task Resume_WhilePaused_ResumesPlayerAndRaisesEvent()
    {
        // Arrange
        var (speak, release) = await StartBlockedSessionAsync();
        _pipeline.Pause();
        int events = 0;
        _pipeline.PlaybackStateChanged += () => Interlocked.Increment(ref events);

        // Act
        _pipeline.Resume();

        // Assert
        Assert.False(_pipeline.IsPaused);
        Assert.True(_pipeline.IsSpeaking);
        Assert.Equal(1, _player.ResumeCount);
        Assert.Equal(1, events);

        release.SetResult();
        Succeeded(await speak);
    }

    /* Verifies Stop with no session only delegates to the player */
    [Fact]
    public void Stop_WhenIdle_DelegatesToPlayerWithoutStateChange()
    {
        // Arrange
        int events = 0;
        _pipeline.PlaybackStateChanged += () => Interlocked.Increment(ref events);

        // Act
        _pipeline.Stop();

        // Assert
        Assert.Equal(1, _player.StopCount);
        Assert.False(_pipeline.IsSpeaking);
        Assert.False(_pipeline.IsPaused);
        Assert.Equal(0, events);
    }

    /* Verifies Stop cancels the active synthesis, which reports the cancellation message */
    [Fact]
    public async Task Stop_WhileSpeaking_CancelsSynthesisAndReturnsCancelledMessage()
    {
        // Arrange
        var (speak, _) = await StartBlockedSessionAsync();

        // Act
        _pipeline.Stop();
        var result = await speak;

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(SpeechPipeline.CancelledMessage, result.ErrorMessage);
        Assert.False(_pipeline.IsSpeaking);
        Assert.False(_pipeline.IsPaused);
        Assert.True(_player.StopCount >= 1);
    }

    /* Verifies Stop while paused resets both flags */
    [Fact]
    public async Task Stop_WhilePaused_ClearsPausedAndSpeakingState()
    {
        // Arrange
        var (speak, _) = await StartBlockedSessionAsync();
        _pipeline.Pause();

        // Act
        _pipeline.Stop();

        // Assert
        Assert.False(_pipeline.IsPaused);
        Assert.False(_pipeline.IsSpeaking);
        var result = await speak;
        Assert.Equal(SpeechPipeline.CancelledMessage, result.ErrorMessage);
    }

    /* Verifies queue mode runs a second concurrent call only after the first finished instead of interrupting it */
    [Fact]
    public async Task SpeakAsync_WithQueueEnabled_SerializesConcurrentCalls()
    {
        // Arrange
        _repo.AppConfig.QueueSpeech = true;
        var log = new ConcurrentQueue<string>();
        var gate = new object();
        int active = 0;
        int maxActive = 0;
        int calls = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.OnStreamPcmAsync = async (chunks, _, ct) =>
        {
            int id = Interlocked.Increment(ref calls);
            lock (gate)
            {
                active++;
                maxActive = Math.Max(maxActive, active);
            }
            log.Enqueue($"start-{id}");
            if (id == 1)
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(ct);
            }
            await DrainAsync(chunks, ct);
            log.Enqueue($"end-{id}");
            lock (gate)
            {
                active--;
            }
            return Result.Success();
        };
        var options = new SpeechOptions { RecordHistory = false };

        // Act
        var first = SpeakAsync("The first utterance is queued first.", options);
        await firstEntered.Task.WaitAsync(TestTimeout);
        var second = SpeakAsync("The second utterance waits for its turn.", options);
        await WaitUntilAsync(() => _provider.GetEngineCallCount >= 2);
        releaseFirst.SetResult();
        var firstResult = await first;
        var secondResult = await second;

        // Assert
        Assert.True(firstResult.IsSuccess, firstResult.ErrorMessage);
        Assert.True(secondResult.IsSuccess, secondResult.ErrorMessage);
        Assert.Equal(new[] { "start-1", "end-1", "start-2", "end-2" }, log.ToArray());
        Assert.Equal(1, maxActive);
    }

    /* Verifies cancellation of an interrupted session does not stop the audio player for a newer active session */
    [Fact]
    public async Task SpeakAsync_WhenInterruptedByNewSession_PreviousCancellationDoesNotStopNewPlayback()
    {
        // Arrange
        int calls = 0;
        var firstStreaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStreaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.OnStreamPcmAsync = async (chunks, _, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStreaming.TrySetResult();
                await Task.Delay(System.Threading.Timeout.Infinite, ct);
                return Result.Success();
            }

            secondStreaming.TrySetResult();
            await releaseSecond.Task.WaitAsync(ct);
            await DrainAsync(chunks, ct);
            return Result.Success();
        };
        var options = new SpeechOptions { RecordHistory = false };
        var first = SpeakAsync("The first session blocks until it is interrupted.", options);
        await firstStreaming.Task.WaitAsync(TestTimeout);

        // Act
        var second = SpeakAsync("The second session interrupts the first one.", options);
        await secondStreaming.Task.WaitAsync(TestTimeout);
        var firstResult = await first;
        int stopCountWhileSecondStillStreaming = _player.StopCount;
        bool secondStillSpeaking = _pipeline.IsSpeaking;
        releaseSecond.SetResult();
        var secondResult = await second;

        // Assert
        Assert.Equal(SpeechPipeline.CancelledMessage, firstResult.ErrorMessage);
        Assert.True(secondStillSpeaking);
        Assert.Equal(0, stopCountWhileSecondStillStreaming);
        Assert.True(secondResult.IsSuccess, secondResult.ErrorMessage);
    }

    /* Verifies SpeechOptions.Voice is applied to the engine for the session */
    [Fact]
    public async Task SpeakAsync_WithVoiceOptionOverride_AppliesVoiceToEngine()
    {
        // Arrange
        var options = new SpeechOptions { Voice = "custom_voice", RecordHistory = false };

        // Act
        Succeeded(await SpeakAsync(ShortText, options));

        // Assert
        Assert.NotEmpty(_engine.ObservedVoices);
        Assert.All(_engine.ObservedVoices, voice => Assert.Equal("custom_voice", voice));
    }

    /* Verifies SpeakAsync drains remaining channel items if the player returns early so the producer does not deadlock */
    [Fact]
    public async Task SpeakAsync_WhenAudioPlayerReturnsWithoutDrainingStream_DoesNotDeadlockProducer()
    {
        // Arrange
        Assert.True(TextSplitter.SplitIntoSentences(MultiText).Count >= 2);
        _engine.OnSynthesizeStreamAsync = (_, _, ct) => ManyChunks(ct);
        _player.OnStreamPcmAsync = (_, _, _) => Task.FromResult(Result.Success());
        var options = new SpeechOptions { RecordHistory = false };

        // Act
        try
        {
            await _pipeline.SpeakAsync(MultiText, options).WaitAsync(TimeSpan.FromMilliseconds(1500));
        }
        finally
        {
            /* Unblocks a producer stuck on the full channel so the test host never leaks a hung session */
            _pipeline.Stop();
        }

        // Assert
        Assert.False(_pipeline.IsSpeaking);
    }

    /* Verifies a missing file is reported as a failure */
    [Fact]
    public async Task PlayWavFileAsync_WithMissingFile_ReturnsFailure()
    {
        // Arrange
        string missing = Path.Combine(_paths.RootDirectory, "missing.wav");

        // Act
        var result = await _pipeline.PlayWavFileAsync(missing).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("not found", result.ErrorMessage);
        Assert.Empty(_player.PlayPcmCalls);
    }

    /* Verifies playing is skipped (zero duration and bytes) when both outputs are disabled */
    [Fact]
    public async Task PlayWavFileWithInfoAsync_WithBothOutputsDisabled_ReturnsZeroWithoutPlaying()
    {
        // Arrange
        string path = WriteWavFile("silent.wav", new byte[] { 1, 2, 3, 4 }, new AudioFormat(24000, 1, 16));
        _repo.AppConfig.EnablePrimaryPlayback = false;
        _repo.AppConfig.EnableMonitorPlayback = false;

        // Act
        var result = await _pipeline.PlayWavFileWithInfoAsync(path).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(TimeSpan.Zero, result.Value.Duration);
        Assert.Equal(0, result.Value.PcmBytes);
        Assert.Empty(_player.PlayPcmCalls);
        Assert.False(_pipeline.IsSpeaking);
    }

    /* Verifies a canonical WAV is played with the format read from its header and info reflects it */
    [Fact]
    public async Task PlayWavFileWithInfoAsync_WithValidWav_PlaysPcmWithDynamicFormatAndReportsInfo()
    {
        // Arrange
        var format = new AudioFormat(16000, 2, 16);
        byte[] pcm = Enumerable.Range(0, 48).Select(i => (byte)i).ToArray();
        string path = WriteWavFile("stereo.wav", pcm, format);
        _repo.AppConfig.PrimaryAudioDeviceId = "dev-primary";
        _repo.AppConfig.PrimaryVolume = 55;
        _repo.AppConfig.MonitorVolume = 45;
        bool speakingWhilePlaying = false;
        _player.OnPlayPcmAsync = (_, _, _) =>
        {
            speakingWhilePlaying = _pipeline.IsSpeaking;
            return Task.FromResult(Result.Success());
        };

        // Act
        var result = await _pipeline.PlayWavFileWithInfoAsync(path).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(format.GetDuration(pcm.Length), result.Value.Duration);
        Assert.Equal(pcm.Length, result.Value.PcmBytes);
        Assert.True(_player.PlayPcmCalls.TryPeek(out var call));
        Assert.Single(_player.PlayPcmCalls);
        Assert.Equal(pcm, call.Pcm);
        Assert.Equal(format, call.Format);
        Assert.Equal("dev-primary", _player.LastPrimaryDeviceId);
        Assert.Null(_player.LastMonitorDeviceId);
        Assert.Equal(55, _player.LastPrimaryVolume);
        Assert.Equal(45, _player.LastMonitorVolume);
        Assert.True(speakingWhilePlaying);
        Assert.False(_pipeline.IsSpeaking);
    }

    /* Verifies the plain overload maps a successful playback to Result.Success and ends the session */
    [Fact]
    public async Task PlayWavFileAsync_WithValidWav_ReturnsSuccessAndEndsSession()
    {
        // Arrange
        string path = WriteWavFile("ok.wav", new byte[] { 5, 6, 7, 8 }, new AudioFormat(24000, 1, 16));
        var states = new ConcurrentQueue<bool>();
        _pipeline.PlaybackStateChanged += () => states.Enqueue(_pipeline.IsSpeaking);

        // Act
        var result = await _pipeline.PlayWavFileAsync(path).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Single(_player.PlayPcmCalls);
        Assert.Equal(new[] { true, false }, states.ToArray());
    }

    /* Verifies a player failure is propagated with its message */
    [Fact]
    public async Task PlayWavFileAsync_WhenPlayerFails_ReturnsPlayerError()
    {
        // Arrange
        string path = WriteWavFile("fail.wav", new byte[] { 5, 6, 7, 8 }, new AudioFormat(24000, 1, 16));
        _player.OnPlayPcmAsync = (_, _, _) => Task.FromResult(Result.Failure("device busy"));

        // Act
        var result = await _pipeline.PlayWavFileAsync(path).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("device busy", result.ErrorMessage);
        Assert.False(_pipeline.IsSpeaking);
    }

    /* Verifies PlayWavCoreAsync extracts the data chunk payload and fmt metadata when non-canonical chunks precede them */
    [Fact]
    public async Task PlayWavFileWithInfoAsync_WithLeadingJunkChunk_StreamsOnlyDataPayload()
    {
        // Arrange
        var format = new AudioFormat(22050, 1, 16);
        byte[] payload = { 9, 8, 7, 6 };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(4 + (8 + 4) + (8 + 16) + (8 + payload.Length));
            writer.Write("WAVE"u8);
            writer.Write("JUNK"u8);
            writer.Write(4);
            writer.Write(new byte[4]);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(format.Channels);
            writer.Write(format.SampleRate);
            writer.Write(format.BytesPerSecond);
            writer.Write((short)format.FrameSize);
            writer.Write(format.BitDepth);
            writer.Write("data"u8);
            writer.Write(payload.Length);
            writer.Write(payload);
        }
        string directory = Path.Combine(_paths.RootDirectory, "wavs");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "junk.wav");
        File.WriteAllBytes(path, stream.ToArray());

        // Act
        var result = await _pipeline.PlayWavFileWithInfoAsync(path).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(_player.PlayPcmCalls.TryPeek(out var call));
        Assert.Equal(payload, call.Pcm);
        Assert.Equal(format, call.Format);
        Assert.Equal(payload.Length, result.Value.PcmBytes);
    }
}
