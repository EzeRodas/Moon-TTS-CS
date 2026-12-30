using System.Collections.Concurrent;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - FakeAudioPlayer (Class)
            - LastPrimaryDeviceId, LastMonitorDeviceId, LastPrimaryVolume, LastMonitorVolume
            - PauseCount, ResumeCount, StopCount, SetOutputDevicesCount
            - PlayPcmCalls, StreamedChunks, LastStreamFormat
            - OnPlayPcmAsync, OnStreamPcmAsync, OnStop
            - GetAvailableDevices() : Result<List<AudioDeviceInfo>>
            - SetOutputDevices(string? primaryDeviceId, string? monitorDeviceId) : Result
            - SetVolume(int? primaryVolume, int? monitorVolume) : void
            - PlayPcmAsync(...) : Task<Result>
            - StreamPcmAsync(...) : Task<Result>
            - Pause() / Resume() / Stop() / Dispose() : void
*/

/* Recording IAudioPlayer fake with overridable playback behavior */
public sealed class FakeAudioPlayer : IAudioPlayer
{
    private int _pauseCount;
    private int _resumeCount;
    private int _stopCount;
    private int _disposeCount;
    private int _setOutputDevicesCount;

    /* Primary device id passed to the last SetOutputDevices call */
    public string? LastPrimaryDeviceId { get; private set; }

    /* Monitor device id passed to the last SetOutputDevices call */
    public string? LastMonitorDeviceId { get; private set; }

    /* Primary volume passed to the last SetVolume call */
    public int? LastPrimaryVolume { get; private set; }

    /* Monitor volume passed to the last SetVolume call */
    public int? LastMonitorVolume { get; private set; }

    /* Number of Pause calls */
    public int PauseCount => Volatile.Read(ref _pauseCount);

    /* Number of Resume calls */
    public int ResumeCount => Volatile.Read(ref _resumeCount);

    /* Number of Stop calls */
    public int StopCount => Volatile.Read(ref _stopCount);

    /* Number of Dispose calls */
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /* Number of SetOutputDevices calls */
    public int SetOutputDevicesCount => Volatile.Read(ref _setOutputDevicesCount);

    /* Buffers received by PlayPcmAsync */
    public ConcurrentQueue<(byte[] Pcm, AudioFormat Format)> PlayPcmCalls { get; } = new();

    /* Chunks drained by the default StreamPcmAsync */
    public ConcurrentQueue<byte[]> StreamedChunks { get; } = new();

    /* Format passed to the last StreamPcmAsync call */
    public AudioFormat? LastStreamFormat { get; private set; }

    /* Overrides PlayPcmAsync behavior when set */
    public Func<ReadOnlyMemory<byte>, AudioFormat, CancellationToken, Task<Result>>? OnPlayPcmAsync { get; set; }

    /* Overrides StreamPcmAsync behavior when set */
    public Func<IAsyncEnumerable<ReadOnlyMemory<byte>>, AudioFormat, CancellationToken, Task<Result>>? OnStreamPcmAsync { get; set; }

    /* Invoked on every Stop call */
    public Action? OnStop { get; set; }

    /* Returns a single default device */
    public Result<List<AudioDeviceInfo>> GetAvailableDevices() =>
        Result<List<AudioDeviceInfo>>.Success(new List<AudioDeviceInfo>
        {
            new() { DeviceId = "-1", DeviceName = "Default" }
        });

    /* Records the requested devices */
    public Result SetOutputDevices(string? primaryDeviceId = IAudioPlayer.KeepCurrent, string? monitorDeviceId = IAudioPlayer.KeepCurrent)
    {
        Interlocked.Increment(ref _setOutputDevicesCount);
        LastPrimaryDeviceId = primaryDeviceId;
        LastMonitorDeviceId = monitorDeviceId;
        return Result.Success();
    }

    /* Records the requested volumes */
    public void SetVolume(int? primaryVolume = null, int? monitorVolume = null)
    {
        LastPrimaryVolume = primaryVolume;
        LastMonitorVolume = monitorVolume;
    }

    /* Records the buffer unless a custom handler is installed */
    public Task<Result> PlayPcmAsync(ReadOnlyMemory<byte> pcmBytes, AudioFormat format, CancellationToken cancellationToken = default)
    {
        PlayPcmCalls.Enqueue((pcmBytes.ToArray(), format));
        if (OnPlayPcmAsync != null)
            return OnPlayPcmAsync(pcmBytes, format, cancellationToken);

        return Task.FromResult(Result.Success());
    }

    /* Drains and records every chunk unless a custom handler is installed */
    public async Task<Result> StreamPcmAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> pcmChunks, AudioFormat format, CancellationToken cancellationToken = default)
    {
        LastStreamFormat = format;
        if (OnStreamPcmAsync != null)
            return await OnStreamPcmAsync(pcmChunks, format, cancellationToken);

        await foreach (var chunk in pcmChunks.WithCancellation(cancellationToken))
            StreamedChunks.Enqueue(chunk.ToArray());

        return Result.Success();
    }

    /* Counts the pause */
    public void Pause() => Interlocked.Increment(ref _pauseCount);

    /* Counts the resume */
    public void Resume() => Interlocked.Increment(ref _resumeCount);

    /* Counts the stop and runs the hook */
    public void Stop()
    {
        Interlocked.Increment(ref _stopCount);
        OnStop?.Invoke();
    }

    /* Counts disposal without throwing */
    public void Dispose() => Interlocked.Increment(ref _disposeCount);
}
