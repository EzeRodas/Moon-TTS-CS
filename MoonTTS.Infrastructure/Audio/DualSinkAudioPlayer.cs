using System.Buffers;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - DualSinkAudioPlayer(IAudioBackend backend, string emptyOpenError)
        - GetAvailableDevices() : Result<List<AudioDeviceInfo>>
        - SetOutputDevices(string? primaryDeviceId, string? monitorDeviceId) : Result
        - SetVolume(int? primaryVolume, int? monitorVolume) : void
        - PlayPcmAsync(ReadOnlyMemory<byte> pcmBytes, AudioFormat format, CancellationToken cancellationToken) : Task<Result>
        - StreamPcmAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> pcmChunks, AudioFormat format, CancellationToken cancellationToken) : Task<Result>
        - WriteSliceToTargetsAsync(List<ActiveSinkTarget> sessionTargets, byte[][] scratchBuffers, ReadOnlyMemory<byte> slice, short bitDepth, CancellationToken token) : Task<Result>
        - DrainTargetsAsync(List<ActiveSinkTarget> sessionTargets, CancellationToken token) : Task<Result>
        - Pause() : void
        - Resume() : void
        - Stop() : void
        - Dispose() : void
        - ActiveSinkTarget(IAudioSinkSession Session, bool IsPrimary)
*/

/* Shared dual-sink streaming audio player orchestrating primary and monitor sessions over any IAudioBackend.
   Provides pooled 50ms block-aligned slicing, lock-free live volume reads, concurrent sink writes/drains,
   per-sink error isolation, and session-scoped cleanup so interrupting playback never kills a newer session */
public class DualSinkAudioPlayer : IAudioPlayer
{
    private const string DefaultDeviceId = "-1";

    private readonly IAudioBackend _backend;
    private readonly string _emptyOpenError;

    private string? _primaryDeviceId = DefaultDeviceId;
    private string? _monitorDeviceId;

    private float _primaryVolume = 1.0f;
    private float _monitorVolume = 1.0f;

    private readonly Lock _sessionLock = new();
    private readonly List<ActiveSinkTarget> _activeTargets = new(2);

    private CancellationTokenSource? _playbackCts;
    private bool _isPaused;
    private int _disposed;

    /* Initializes the dual-sink player with the platform audio backend and default open-failure message */
    public DualSinkAudioPlayer(
        IAudioBackend backend,
        string emptyOpenError = "Failed to initialize any audio output stream targets.")
    {
        _backend = backend;
        _emptyOpenError = emptyOpenError;
    }

    /* Returns all output devices reported by the underlying platform audio backend */
    public Result<List<AudioDeviceInfo>> GetAvailableDevices() => _backend.GetAvailableDevices();

    /* Sets the primary and monitor output device IDs independently ("-1" for default, null/empty to disable) */
    public Result SetOutputDevices(
        string? primaryDeviceId = IAudioPlayer.KeepCurrent,
        string? monitorDeviceId = IAudioPlayer.KeepCurrent)
    {
        lock (_sessionLock)
        {
            if (primaryDeviceId != IAudioPlayer.KeepCurrent)
                _primaryDeviceId = !string.IsNullOrWhiteSpace(primaryDeviceId) ? primaryDeviceId.Trim() : null;

            if (monitorDeviceId != IAudioPlayer.KeepCurrent)
                _monitorDeviceId = !string.IsNullOrWhiteSpace(monitorDeviceId) ? monitorDeviceId.Trim() : null;
        }
        return Result.Success();
    }

    /* Updates live primary and monitor volume levels (0-100) for lock-free reading on the streaming hot path */
    public void SetVolume(int? primaryVolume = null, int? monitorVolume = null)
    {
        if (primaryVolume.HasValue)
            Volatile.Write(ref _primaryVolume, Math.Clamp(primaryVolume.Value, 0, 100) / 100.0f);

        if (monitorVolume.HasValue)
            Volatile.Write(ref _monitorVolume, Math.Clamp(monitorVolume.Value, 0, 100) / 100.0f);
    }

    /* Plays a single buffer of raw PCM audio through StreamPcmAsync */
    public async Task<Result> PlayPcmAsync(
        ReadOnlyMemory<byte> pcmBytes,
        AudioFormat format,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Result.Failure("Audio player has been disposed.");

        if (pcmBytes.IsEmpty)
        {
            bool anyEnabled;
            lock (_sessionLock)
                anyEnabled = !string.IsNullOrEmpty(_primaryDeviceId) || !string.IsNullOrEmpty(_monitorDeviceId);

            return anyEnabled ? Result.Failure("PCM buffer is empty.") : Result.Success();
        }

        async IAsyncEnumerable<ReadOnlyMemory<byte>> SingleChunk()
        {
            yield return pcmBytes;
            await Task.CompletedTask;
        }

        return await StreamPcmAsync(SingleChunk(), format, cancellationToken).ConfigureAwait(false);
    }

    /* Streams raw PCM chunks concurrently to configured primary and monitor sinks with pooled scratch buffers */
    public async Task<Result> StreamPcmAsync(
        IAsyncEnumerable<ReadOnlyMemory<byte>> pcmChunks,
        AudioFormat format,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Result.Failure("Audio player has been disposed.");

        string? primaryId;
        string? monitorId;
        lock (_sessionLock)
        {
            primaryId = _primaryDeviceId;
            monitorId = _monitorDeviceId;
        }

        bool playPrimary = !string.IsNullOrEmpty(primaryId);
        bool playMonitor = !string.IsNullOrEmpty(monitorId);
        if (!playPrimary && !playMonitor)
            return Result.Success();

        Stop();

        CancellationTokenSource sessionCts;
        CancellationToken linkedToken;
        lock (_sessionLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return Result.Failure("Audio player has been disposed.");

            sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _playbackCts = sessionCts;
            linkedToken = sessionCts.Token;
            _isPaused = false;
        }

        var sessionTargets = new List<ActiveSinkTarget>(2);
        string? lastOpenError = null;

        if (playPrimary)
        {
            var session = _backend.OpenSinkSession(primaryId, format);
            if (session.IsSuccess && session.Value != null)
            {
                var target = new ActiveSinkTarget(session.Value, IsPrimary: true);
                lock (_sessionLock) { _activeTargets.Add(target); }
                sessionTargets.Add(target);
            }
            else
            {
                lastOpenError = session.ErrorMessage;
            }
        }

        if (playMonitor)
        {
            var session = _backend.OpenSinkSession(monitorId, format);
            if (session.IsSuccess && session.Value != null)
            {
                var target = new ActiveSinkTarget(session.Value, IsPrimary: false);
                lock (_sessionLock) { _activeTargets.Add(target); }
                sessionTargets.Add(target);
            }
            else
            {
                lastOpenError = session.ErrorMessage;
            }
        }

        if (sessionTargets.Count == 0)
        {
            lock (_sessionLock)
            {
                if (ReferenceEquals(_playbackCts, sessionCts))
                    _playbackCts = null;
            }
            sessionCts.Dispose();
            return Result.Failure(lastOpenError ?? _emptyOpenError);
        }

        int bytesPerSample = Math.Max(format.BitDepth / 8, 1);
        int blockAlign = Math.Max(format.Channels * bytesPerSample, 1);
        int bytesPerSecond = Math.Max(format.SampleRate * blockAlign, blockAlign);
        int sliceSize = Math.Max((bytesPerSecond / 20) / blockAlign * blockAlign, blockAlign);

        byte[][] scratchBuffers = new byte[sessionTargets.Count][];
        for (int i = 0; i < sessionTargets.Count; i++)
            scratchBuffers[i] = ArrayPool<byte>.Shared.Rent(sliceSize);

        try
        {
            await foreach (var chunk in pcmChunks.WithCancellation(linkedToken).ConfigureAwait(false))
            {
                if (chunk.IsEmpty)
                    continue;

                int remaining = chunk.Length;
                int currentPos = 0;

                while (remaining >= blockAlign && !linkedToken.IsCancellationRequested)
                {
                    int bytesToWrite = Math.Min(remaining, sliceSize);
                    bytesToWrite -= bytesToWrite % blockAlign;

                    Result writeResult = await WriteSliceToTargetsAsync(
                        sessionTargets,
                        scratchBuffers,
                        chunk.Slice(currentPos, bytesToWrite),
                        format.BitDepth,
                        linkedToken).ConfigureAwait(false);

                    if (writeResult.IsFailure)
                        return writeResult;

                    currentPos += bytesToWrite;
                    remaining -= bytesToWrite;
                }
            }

            return await DrainTargetsAsync(sessionTargets, linkedToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result.Failure("Playback cancelled");
        }
        catch (Exception ex)
        {
            return Result.Failure($"Streaming audio failed: {ex.Message}", ex);
        }
        finally
        {
            for (int i = 0; i < scratchBuffers.Length; i++)
            {
                if (scratchBuffers[i] != null)
                    ArrayPool<byte>.Shared.Return(scratchBuffers[i]);
            }

            lock (_sessionLock)
            {
                foreach (var target in sessionTargets)
                {
                    _activeTargets.Remove(target);
                    try { target.Session.Dispose(); } catch { }
                }

                if (ReferenceEquals(_playbackCts, sessionCts))
                {
                    _playbackCts = null;
                    _isPaused = false;
                }
            }
            sessionCts.Dispose();
        }
    }

    /* Scales and writes one block-aligned PCM slice to all active targets concurrently with deterministic error precedence */
    private async Task<Result> WriteSliceToTargetsAsync(
        List<ActiveSinkTarget> sessionTargets,
        byte[][] scratchBuffers,
        ReadOnlyMemory<byte> slice,
        short bitDepth,
        CancellationToken token)
    {
        int bytesToWrite = slice.Length;
        int count = sessionTargets.Count;
        string? lastWriteError = null;
        int activeCount = 0;

        if (count == 1)
        {
            ActiveSinkTarget single = sessionTargets[0];
            if (!single.Session.IsActive)
                return Result.Failure("All audio output sinks terminated during playback.");

            float vol = single.IsPrimary
                ? Volatile.Read(ref _primaryVolume)
                : Volatile.Read(ref _monitorVolume);

            Span<byte> dest = scratchBuffers[0].AsSpan(0, bytesToWrite);
            slice.Span.CopyTo(dest);
            SimdAudioProcessor.ScaleVolumeInPlace(dest, vol, bitDepth);

            Result res = await single.Session.WriteAsync(scratchBuffers[0].AsMemory(0, bytesToWrite), token)
                .ConfigureAwait(false);
            if (res.IsFailure)
            {
                lastWriteError = res.ErrorMessage;
                single.Session.Dispose();
                return Result.Failure(lastWriteError ?? "All audio output sinks terminated during playback.");
            }
            return Result.Success();
        }

        Task<Result>?[] writeTasks = new Task<Result>?[count];
        for (int i = 0; i < count; i++)
        {
            ActiveSinkTarget target = sessionTargets[i];
            if (!target.Session.IsActive)
                continue;

            float vol = target.IsPrimary
                ? Volatile.Read(ref _primaryVolume)
                : Volatile.Read(ref _monitorVolume);

            Span<byte> dest = scratchBuffers[i].AsSpan(0, bytesToWrite);
            slice.Span.CopyTo(dest);
            SimdAudioProcessor.ScaleVolumeInPlace(dest, vol, bitDepth);

            writeTasks[i] = target.Session.WriteAsync(scratchBuffers[i].AsMemory(0, bytesToWrite), token);
        }

        var pending = new List<Task<Result>>(count);
        for (int i = 0; i < count; i++)
        {
            if (writeTasks[i] != null)
                pending.Add(writeTasks[i]!);
        }

        if (pending.Count == 0)
            return Result.Failure("All audio output sinks terminated during playback.");

        await Task.WhenAll(pending).ConfigureAwait(false);

        for (int i = 0; i < count; i++)
        {
            Task<Result>? task = writeTasks[i];
            if (task == null)
                continue;

            Result res = task.Result;
            if (res.IsFailure)
            {
                lastWriteError = res.ErrorMessage;
                sessionTargets[i].Session.Dispose();
            }
            else
            {
                activeCount++;
            }
        }

        return activeCount > 0
            ? Result.Success()
            : Result.Failure(lastWriteError ?? "All audio output sinks terminated during playback.");
    }

    /* Drains all still-active sink sessions concurrently while preserving deterministic error precedence */
    private static async Task<Result> DrainTargetsAsync(List<ActiveSinkTarget> sessionTargets, CancellationToken token)
    {
        int count = sessionTargets.Count;
        Task<Result>?[] drainTasks = new Task<Result>?[count];
        var pending = new List<Task<Result>>(count);

        for (int i = 0; i < count; i++)
        {
            if (!sessionTargets[i].Session.IsActive)
                continue;

            Task<Result> task = sessionTargets[i].Session.CompleteAsync(token);
            drainTasks[i] = task;
            pending.Add(task);
        }

        if (pending.Count == 0)
            return Result.Success();

        if (pending.Count == 1)
            await pending[0].ConfigureAwait(false);
        else
            await Task.WhenAll(pending).ConfigureAwait(false);

        bool anySucceeded = false;
        string? lastError = null;
        for (int i = 0; i < count; i++)
        {
            Task<Result>? task = drainTasks[i];
            if (task == null)
                continue;

            Result res = task.Result;
            if (res.IsFailure)
                lastError = res.ErrorMessage;
            else
                anySucceeded = true;
        }

        return anySucceeded
            ? Result.Success()
            : Result.Failure(lastError ?? "Failed to finalize audio playback.");
    }

    /* Pauses playback on all active sink sessions */
    public void Pause()
    {
        lock (_sessionLock)
        {
            if (_isPaused)
                return;

            foreach (var target in _activeTargets)
            {
                if (target.Session.IsActive)
                    target.Session.Pause();
            }
            _isPaused = true;
        }
    }

    /* Resumes playback on all paused sink sessions */
    public void Resume()
    {
        lock (_sessionLock)
        {
            if (!_isPaused)
                return;

            foreach (var target in _activeTargets)
            {
                if (target.Session.IsActive)
                    target.Session.Resume();
            }
            _isPaused = false;
        }
    }

    /* Cancels active playback and disposes all currently active sink sessions */
    public void Stop()
    {
        lock (_sessionLock)
        {
            _playbackCts?.Cancel();

            foreach (var target in _activeTargets)
            {
                try { target.Session.Dispose(); } catch { }
            }
            _activeTargets.Clear();
            _isPaused = false;
        }
    }

    /* Stops any active playback and releases the underlying platform audio backend */
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();
        _backend.Dispose();
        GC.SuppressFinalize(this);
    }

    /* Binds an active audio sink session to its primary/monitor volume channel */
    private sealed record ActiveSinkTarget(IAudioSinkSession Session, bool IsPrimary);
}
