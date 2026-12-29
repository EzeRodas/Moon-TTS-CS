using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.Audio.Linux;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - LinuxAudioPlayerTests (Class)
            - GetAvailableDevices_WhenBackendSucceeds_ReturnsExactDevices()
            - GetAvailableDevices_WhenBackendFails_ReturnsBackendFailure()
            - SetOutputDevices_KeepCurrent_PreservesExistingDevices()
            - SetOutputDevices_NullOrWhitespace_DisablesTargetSink(string? disabledValue)
            - SetOutputDevices_ValidIds_UpdatesPrimaryAndMonitorIndependently()
            - SetVolume_ClampsRangeAndScalesPrimaryAndMonitorIndependently(int primaryVol, int monitorVol, short expectedPrimary, short expectedMonitor)
            - StreamPcmAsync_WhenBothOutputsDisabled_ReturnsSuccessWithoutOpeningAnySink()
            - StreamPcmAsync_WithPrimaryAndMonitor_OpensBothDeliversAlignedChunksCompletesAndDisposes()
            - StreamPcmAsync_WhenPrimaryWriteFails_MonitorContinuesAndCompletesSuccessfully()
            - StreamPcmAsync_WhenAllSinksFailWrite_ReturnsFailureWithErrorMessage()
            - StreamPcmAsync_WhenAllOpenSinkSessionsFail_ReturnsFailureWithBackendError()
            - PlayPcmAsync_WithSingleBuffer_StreamsBufferCompletesAndDisposes()
            - PauseResumeStop_DuringActivePlayback_DelegateToActiveSinkSessions()
            - StreamPcmAsync_WhenInterruptedByNewSession_PreviousFinallyDoesNotKillNewSession()
            - StreamPcmAsync_With8BitPcmAndNonUnityVolume_DoesNotCorruptWith16BitSimdScaling()
            - StreamPcmAsync_WhenCompleteAsyncFails_ReturnsFailure()
            - StreamPcmAsync_With24BitPcmAndNonUnityVolume_DoesNotCorruptWith16BitSimdScaling()
            - StreamPcmAsync_WithTrailingUnalignedPartialFrame_DoesNotWriteUnalignedBytes()
            - YieldChunks(ReadOnlyMemory<byte>[] chunks) : IAsyncEnumerable<ReadOnlyMemory<byte>>
            - ToPcm16Bytes(short[] samples) : byte[]
            - ReadPcm16Samples(IReadOnlyList<byte> bytes) : short[]
            - FakeLinuxAudioBackend (Nested Class)
            - FakeAudioSinkSession (Nested Class)
*/

/* Unit tests for LinuxAudioPlayer orchestration, dual-sink isolation, volume scaling, and lifecycle */
public sealed class LinuxAudioPlayerTests
{
    /* Standard test timeout preventing hangs in asynchronous assertions */
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /* Default 16kHz mono 16-bit PCM format used across unit tests */
    private static readonly AudioFormat DefaultFormat = new(16000, 1, 16);

    /* Verifies GetAvailableDevices delegates to the backend and preserves exact device entries */
    [Fact]
    public void GetAvailableDevices_WhenBackendSucceeds_ReturnsExactDevices()
    {
        // Arrange
        var expected = new List<AudioDeviceInfo>
        {
            new() { DeviceId = "-1", DeviceName = "Default system device" },
            new() { DeviceId = "sink.headphones", DeviceName = "Headphones" }
        };
        var backend = new FakeLinuxAudioBackend
        {
            AvailableDevicesResult = Result<List<AudioDeviceInfo>>.Success(expected)
        };
        var player = new LinuxAudioPlayer(backend);

        // Act
        var result = player.GetAvailableDevices();

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, backend.GetAvailableDevicesCallCount);
        Assert.NotNull(result.Value);
        Assert.Equal(2, result.Value.Count);
        Assert.Equal("-1", result.Value[0].DeviceId);
        Assert.Equal("Default system device", result.Value[0].DeviceName);
        Assert.Equal("sink.headphones", result.Value[1].DeviceId);
        Assert.Equal("Headphones", result.Value[1].DeviceName);
    }

    /* Verifies GetAvailableDevices propagates backend failure messages verbatim */
    [Fact]
    public void GetAvailableDevices_WhenBackendFails_ReturnsBackendFailure()
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend
        {
            AvailableDevicesResult = Result<List<AudioDeviceInfo>>.Failure("pactl unavailable")
        };
        var player = new LinuxAudioPlayer(backend);

        // Act
        var result = player.GetAvailableDevices();

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(1, backend.GetAvailableDevicesCallCount);
        Assert.Equal("pactl unavailable", result.ErrorMessage);
    }

    /* Verifies KeepCurrent sentinel preserves existing primary and monitor device selections */
    [Fact]
    public async Task SetOutputDevices_KeepCurrent_PreservesExistingDevices()
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend();
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("sink-primary", "sink-monitor");

        // Act
        player.SetOutputDevices(primaryDeviceId: "sink-primary-v2", monitorDeviceId: IAudioPlayer.KeepCurrent);
        player.SetOutputDevices(primaryDeviceId: IAudioPlayer.KeepCurrent, monitorDeviceId: "sink-monitor-v2");
        var result = await player.PlayPcmAsync(new byte[4], DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, backend.OpenedSinks.Count);
        Assert.Equal("sink-primary-v2", backend.OpenedSinks[0].SinkId);
        Assert.Equal("sink-monitor-v2", backend.OpenedSinks[1].SinkId);
    }

    /* Verifies null, empty, or whitespace device IDs disable only the targeted sink */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SetOutputDevices_NullOrWhitespace_DisablesTargetSink(string? disabledValue)
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend();
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("sink-primary", "sink-monitor");

        // Act
        player.SetOutputDevices(primaryDeviceId: disabledValue, monitorDeviceId: IAudioPlayer.KeepCurrent);
        var result = await player.PlayPcmAsync(new byte[4], DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Single(backend.OpenedSinks);
        Assert.Equal("sink-monitor", backend.OpenedSinks[0].SinkId);
    }

    /* Verifies valid IDs update primary and monitor outputs independently */
    [Fact]
    public async Task SetOutputDevices_ValidIds_UpdatesPrimaryAndMonitorIndependently()
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend();
        var player = new LinuxAudioPlayer(backend);

        // Act
        var setFirst = player.SetOutputDevices("primary-a", "monitor-a");
        var firstPlay = await player.PlayPcmAsync(new byte[4], DefaultFormat).WaitAsync(TestTimeout);
        var setSecond = player.SetOutputDevices(monitorDeviceId: "monitor-b");
        var secondPlay = await player.PlayPcmAsync(new byte[4], DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(setFirst.IsSuccess);
        Assert.True(firstPlay.IsSuccess);
        Assert.True(setSecond.IsSuccess);
        Assert.True(secondPlay.IsSuccess);
        Assert.Equal(4, backend.OpenedSinks.Count);
        Assert.Equal("primary-a", backend.OpenedSinks[0].SinkId);
        Assert.Equal("monitor-a", backend.OpenedSinks[1].SinkId);
        Assert.Equal("primary-a", backend.OpenedSinks[2].SinkId);
        Assert.Equal("monitor-b", backend.OpenedSinks[3].SinkId);
    }

    /* Verifies SetVolume clamps inputs to 0..100 and scales primary and monitor 16-bit PCM independently */
    [Theory]
    [InlineData(-25, 150, 0, 10000)]
    [InlineData(0, 100, 0, 10000)]
    [InlineData(50, 25, 5000, 2500)]
    public async Task SetVolume_ClampsRangeAndScalesPrimaryAndMonitorIndependently(
        int primaryVol,
        int monitorVol,
        short expectedPrimary,
        short expectedMonitor)
    {
        // Arrange
        var primarySession = new FakeAudioSinkSession();
        var monitorSession = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) => sinkId == "primary"
                ? Result<IAudioSinkSession>.Success(primarySession)
                : Result<IAudioSinkSession>.Success(monitorSession)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");
        player.SetVolume(primaryVol, monitorVol);

        short[] inputSamples = Enumerable.Repeat((short)10000, 16).ToArray();
        byte[] inputBytes = ToPcm16Bytes(inputSamples);

        // Act
        var result = await player.PlayPcmAsync(inputBytes, DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        short[] actualPrimary = ReadPcm16Samples(primarySession.SnapshotWrittenBytes());
        short[] actualMonitor = ReadPcm16Samples(monitorSession.SnapshotWrittenBytes());
        Assert.Equal(inputSamples.Length, actualPrimary.Length);
        Assert.Equal(inputSamples.Length, actualMonitor.Length);
        Assert.All(actualPrimary, s => Assert.Equal(expectedPrimary, s));
        Assert.All(actualMonitor, s => Assert.Equal(expectedMonitor, s));
    }

    /* Verifies disabling both primary and monitor sinks returns success without opening any session */
    [Fact]
    public async Task StreamPcmAsync_WhenBothOutputsDisabled_ReturnsSuccessWithoutOpeningAnySink()
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend();
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices(null, null);

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(new byte[] { 1, 2, 3, 4 }),
            DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Empty(backend.OpenedSinks);
    }

    /* Verifies dual-sink streaming opens both sinks, delivers block-aligned bytes, completes, and disposes */
    [Fact]
    public async Task StreamPcmAsync_WithPrimaryAndMonitor_OpensBothDeliversAlignedChunksCompletesAndDisposes()
    {
        // Arrange
        var format = new AudioFormat(16000, 2, 16);
        int blockAlign = format.FrameSize;
        var primarySession = new FakeAudioSinkSession();
        var monitorSession = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) => sinkId == "primary"
                ? Result<IAudioSinkSession>.Success(primarySession)
                : Result<IAudioSinkSession>.Success(monitorSession)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");

        byte[] chunk1 = Enumerable.Range(0, 4000).Select(i => (byte)(i % 251)).ToArray();
        byte[] chunk2 = Enumerable.Range(0, 2400).Select(i => (byte)((i * 3) % 251)).ToArray();
        byte[] expectedBytes = [.. chunk1, .. chunk2];

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(Array.Empty<byte>(), chunk1, ReadOnlyMemory<byte>.Empty, chunk2),
            format).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(2, backend.OpenedSinks.Count);
        Assert.Equal(("primary", format), backend.OpenedSinks[0]);
        Assert.Equal(("monitor", format), backend.OpenedSinks[1]);

        Assert.NotEmpty(primarySession.SnapshotWriteSizes());
        Assert.All(primarySession.SnapshotWriteSizes(), size => Assert.Equal(0, size % blockAlign));
        Assert.All(monitorSession.SnapshotWriteSizes(), size => Assert.Equal(0, size % blockAlign));

        Assert.Equal(expectedBytes, primarySession.SnapshotWrittenBytes());
        Assert.Equal(expectedBytes, monitorSession.SnapshotWrittenBytes());

        Assert.Equal(1, primarySession.CompleteCount);
        Assert.Equal(1, monitorSession.CompleteCount);
        Assert.True(primarySession.DisposeCount >= 1);
        Assert.True(monitorSession.DisposeCount >= 1);
        Assert.False(primarySession.IsActive);
        Assert.False(monitorSession.IsActive);
    }

    /* Verifies a write failure on the primary sink isolates the error so the monitor sink finishes cleanly */
    [Fact]
    public async Task StreamPcmAsync_WhenPrimaryWriteFails_MonitorContinuesAndCompletesSuccessfully()
    {
        // Arrange
        var primarySession = new FakeAudioSinkSession
        {
            WriteResult = Result.Failure("primary broken pipe")
        };
        var monitorSession = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) => sinkId == "primary"
                ? Result<IAudioSinkSession>.Success(primarySession)
                : Result<IAudioSinkSession>.Success(monitorSession)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");

        byte[] chunk1 = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        byte[] chunk2 = Enumerable.Range(64, 64).Select(i => (byte)i).ToArray();
        byte[] expectedBytes = [.. chunk1, .. chunk2];

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(chunk1, chunk2),
            DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(1, primarySession.WriteAttemptCount);
        Assert.Equal(0, primarySession.CompleteCount);
        Assert.False(primarySession.IsActive);
        Assert.True(primarySession.DisposeCount >= 1);

        Assert.Equal(expectedBytes, monitorSession.SnapshotWrittenBytes());
        Assert.Equal(1, monitorSession.CompleteCount);
        Assert.True(monitorSession.DisposeCount >= 1);
    }

    /* Verifies streaming returns failure with the backend write error when every active sink fails */
    [Fact]
    public async Task StreamPcmAsync_WhenAllSinksFailWrite_ReturnsFailureWithErrorMessage()
    {
        // Arrange
        var primarySession = new FakeAudioSinkSession
        {
            WriteResult = Result.Failure("primary write failed")
        };
        var monitorSession = new FakeAudioSinkSession
        {
            WriteResult = Result.Failure("monitor write failed")
        };
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) => sinkId == "primary"
                ? Result<IAudioSinkSession>.Success(primarySession)
                : Result<IAudioSinkSession>.Success(monitorSession)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(new byte[] { 1, 2, 3, 4 }),
            DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("monitor write failed", result.ErrorMessage);
        Assert.Equal(0, primarySession.CompleteCount);
        Assert.Equal(0, monitorSession.CompleteCount);
        Assert.False(primarySession.IsActive);
        Assert.False(monitorSession.IsActive);
    }

    /* Verifies streaming fails with the backend error message when no sink session can be opened */
    [Fact]
    public async Task StreamPcmAsync_WhenAllOpenSinkSessionsFail_ReturnsFailureWithBackendError()
    {
        // Arrange
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) =>
                Result<IAudioSinkSession>.Failure($"Cannot open {sinkId}")
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(new byte[] { 1, 2, 3, 4 }),
            DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Cannot open monitor", result.ErrorMessage);
        Assert.Equal(2, backend.OpenedSinks.Count);
    }

    /* Verifies PlayPcmAsync streams a single buffer through StreamPcmAsync completely */
    [Fact]
    public async Task PlayPcmAsync_WithSingleBuffer_StreamsBufferCompletesAndDisposes()
    {
        // Arrange
        var session = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(session)
        };
        var player = new LinuxAudioPlayer(backend);
        byte[] payload = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();

        // Act
        var result = await player.PlayPcmAsync(payload, DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Single(backend.OpenedSinks);
        Assert.Equal("-1", backend.OpenedSinks[0].SinkId);
        Assert.Equal(payload, session.SnapshotWrittenBytes());
        Assert.Equal(1, session.CompleteCount);
        Assert.True(session.DisposeCount >= 1);
    }

    /* Verifies Pause, Resume, and Stop delegate to active sinks and ignore redundant state transitions */
    [Fact]
    public async Task PauseResumeStop_DuringActivePlayback_DelegateToActiveSinkSessions()
    {
        // Arrange
        var primaryEnteredWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePrimaryWrite = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var primarySession = new FakeAudioSinkSession
        {
            OnWriteAsync = (_, _) =>
            {
                primaryEnteredWrite.TrySetResult();
                return releasePrimaryWrite.Task;
            }
        };
        var monitorSession = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (sinkId, _) => sinkId == "primary"
                ? Result<IAudioSinkSession>.Success(primarySession)
                : Result<IAudioSinkSession>.Success(monitorSession)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetOutputDevices("primary", "monitor");

        var streamTask = player.StreamPcmAsync(
            YieldChunks(new byte[] { 1, 2, 3, 4 }),
            DefaultFormat);

        await primaryEnteredWrite.Task.WaitAsync(TestTimeout);

        // Act
        player.Resume();
        player.Pause();
        player.Pause();
        player.Resume();
        player.Resume();
        player.Stop();

        releasePrimaryWrite.TrySetResult(Result.Success());
        var streamResult = await streamTask.WaitAsync(TestTimeout);

        // Assert
        Assert.Equal(1, primarySession.PauseCount);
        Assert.Equal(1, primarySession.ResumeCount);
        Assert.True(primarySession.DisposeCount >= 1);
        Assert.False(primarySession.IsActive);

        Assert.Equal(1, monitorSession.PauseCount);
        Assert.Equal(1, monitorSession.ResumeCount);
        Assert.True(monitorSession.DisposeCount >= 1);
        Assert.False(monitorSession.IsActive);
        Assert.True(streamResult.IsSuccess);
    }

    /* Verifies an interrupted session's finally block cleans up only its own targets and preserves the new session */
    [Fact]
    public async Task StreamPcmAsync_WhenInterruptedByNewSession_PreviousFinallyDoesNotKillNewSession()
    {
        // Arrange
        var session1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session1Gate = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session2Gate = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);

        var session1 = new FakeAudioSinkSession
        {
            OnWriteAsync = (_, _) =>
            {
                session1Entered.TrySetResult();
                return session1Gate.Task;
            }
        };
        var session2 = new FakeAudioSinkSession
        {
            OnWriteAsync = (_, _) =>
            {
                session2Entered.TrySetResult();
                return session2Gate.Task;
            }
        };

        int openCount = 0;
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) =>
            {
                int current = Interlocked.Increment(ref openCount);
                return Result<IAudioSinkSession>.Success(current == 1 ? session1 : session2);
            }
        };
        var player = new LinuxAudioPlayer(backend);

        var session1Task = player.StreamPcmAsync(YieldChunks(new byte[] { 1, 2, 3, 4 }), DefaultFormat);
        await session1Entered.Task.WaitAsync(TestTimeout);

        var session2Task = player.StreamPcmAsync(YieldChunks(new byte[] { 5, 6, 7, 8 }), DefaultFormat);
        await session2Entered.Task.WaitAsync(TestTimeout);

        // Act
        session1Gate.TrySetResult(Result.Success());
        await session1Task.WaitAsync(TestTimeout);

        bool session2StillActive = session2.IsActive;
        int session2DisposeCount = session2.DisposeCount;

        session2Gate.TrySetResult(Result.Success());
        await session2Task.WaitAsync(TestTimeout);

        // Assert
        Assert.True(session2StillActive);
        Assert.Equal(0, session2DisposeCount);
    }

    /* Verifies 8-bit unsigned PCM scaling respects format bit depth around midpoint 0x80 */
    [Fact]
    public async Task StreamPcmAsync_With8BitPcmAndNonUnityVolume_DoesNotCorruptWith16BitSimdScaling()
    {
        // Arrange
        var format8Bit = new AudioFormat(16000, 1, 8);
        var session = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(session)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetVolume(primaryVolume: 50);

        byte[] silence8Bit = Enumerable.Repeat((byte)0x80, 64).ToArray();

        // Act
        var result = await player.PlayPcmAsync(silence8Bit, format8Bit).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        byte[] written = session.SnapshotWrittenBytes();
        Assert.Equal(silence8Bit.Length, written.Length);
        Assert.All(written, b => Assert.Equal((byte)0x80, b));
    }

    /* Verifies StreamPcmAsync returns failure when CompleteAsync fails on all drained sinks */
    [Fact]
    public async Task StreamPcmAsync_WhenCompleteAsyncFails_ReturnsFailure()
    {
        // Arrange
        var session = new FakeAudioSinkSession
        {
            CompleteResult = Result.Failure("drain failed")
        };
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(session)
        };
        var player = new LinuxAudioPlayer(backend);

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(new byte[] { 1, 2, 3, 4 }),
            DefaultFormat).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(1, session.CompleteCount);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("drain failed", result.ErrorMessage);
    }

    /* Verifies 24-bit signed PCM scaling respects format bit depth without 16-bit corruption */
    [Fact]
    public async Task StreamPcmAsync_With24BitPcmAndNonUnityVolume_DoesNotCorruptWith16BitSimdScaling()
    {
        // Arrange
        var format24Bit = new AudioFormat(16000, 1, 24);
        var session = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(session)
        };
        var player = new LinuxAudioPlayer(backend);
        player.SetVolume(primaryVolume: 50);

        byte[] pcm24Bit = [0x00, 0x80, 0x00, 0x00, 0x00, 0x40];
        byte[] expectedScaled = [0x00, 0x40, 0x00, 0x00, 0x00, 0x20];
        byte[] expectedUnchanged = [0x00, 0x80, 0x00, 0x00, 0x00, 0x40];

        // Act
        var result = await player.PlayPcmAsync(pcm24Bit, format24Bit).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        byte[] written = session.SnapshotWrittenBytes();
        Assert.Equal(pcm24Bit.Length, written.Length);
        Assert.True(
            written.SequenceEqual(expectedScaled) || written.SequenceEqual(expectedUnchanged),
            $"Expected 24-bit PCM to be scaled properly or unchanged, got [{string.Join(", ", written.Select(b => $"0x{b:X2}"))}].");
    }

    /* Verifies trailing partial frames smaller than blockAlign are never written to sink sessions */
    [Fact]
    public async Task StreamPcmAsync_WithTrailingUnalignedPartialFrame_DoesNotWriteUnalignedBytes()
    {
        // Arrange
        var stereo16Bit = new AudioFormat(16000, 2, 16);
        int blockAlign = stereo16Bit.FrameSize;
        var session = new FakeAudioSinkSession();
        var backend = new FakeLinuxAudioBackend
        {
            OpenSessionHandler = (_, _) => Result<IAudioSinkSession>.Success(session)
        };
        var player = new LinuxAudioPlayer(backend);
        byte[] unalignedChunk = [1, 2, 3, 4, 5, 6];

        // Act
        var result = await player.StreamPcmAsync(
            YieldChunks(unalignedChunk),
            stereo16Bit).WaitAsync(TestTimeout);

        // Assert
        Assert.True(result.IsSuccess);
        int[] writeSizes = session.SnapshotWriteSizes();
        Assert.NotEmpty(writeSizes);
        Assert.All(writeSizes, size => Assert.Equal(0, size % blockAlign));
    }

    /* Yields the supplied PCM byte buffers asynchronously */
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> YieldChunks(params ReadOnlyMemory<byte>[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
            await Task.Yield();
        }
    }

    /* Converts 16-bit signed PCM samples into little-endian raw bytes */
    private static byte[] ToPcm16Bytes(short[] samples)
    {
        byte[] bytes = new byte[samples.Length * sizeof(short)];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    /* Converts little-endian raw bytes back into 16-bit signed PCM samples */
    private static short[] ReadPcm16Samples(IReadOnlyList<byte> bytes)
    {
        byte[] copy = bytes.ToArray();
        short[] samples = new short[copy.Length / sizeof(short)];
        Buffer.BlockCopy(copy, 0, samples, 0, samples.Length * sizeof(short));
        return samples;
    }

    /* Fake ILinuxAudioBackend recording opened sink requests and returning configurable sessions */
    private sealed class FakeLinuxAudioBackend : ILinuxAudioBackend
    {
        /* Synchronizes access to recorded sink openings */
        private readonly Lock _lock = new();

        /* Stores every sink session open request in call order */
        public List<(string? SinkId, AudioFormat Format)> OpenedSinks { get; } = new();

        /* Counts invocations of GetAvailableDevices */
        public int GetAvailableDevicesCallCount { get; private set; }

        /* Configured return value for GetAvailableDevices */
        public Result<List<AudioDeviceInfo>> AvailableDevicesResult { get; set; } =
            Result<List<AudioDeviceInfo>>.Success([]);

        /* Optional custom factory for OpenSinkSession */
        public Func<string?, AudioFormat, Result<IAudioSinkSession>>? OpenSessionHandler { get; set; }

        /* Returns the configured device list result and increments the call counter */
        public Result<List<AudioDeviceInfo>> GetAvailableDevices()
        {
            GetAvailableDevicesCallCount++;
            return AvailableDevicesResult;
        }

        /* Records the open request and delegates to OpenSessionHandler or returns a default fake session */
        public Result<IAudioSinkSession> OpenSinkSession(string? targetSinkId, AudioFormat format)
        {
            lock (_lock)
            {
                OpenedSinks.Add((targetSinkId, format));
            }

            if (OpenSessionHandler != null)
                return OpenSessionHandler(targetSinkId, format);

            return Result<IAudioSinkSession>.Success(new FakeAudioSinkSession());
        }
    }

    /* Fake IAudioSinkSession recording written PCM data, lifecycle counts, and supporting async gates */
    private sealed class FakeAudioSinkSession : IAudioSinkSession
    {
        /* Synchronizes access to recorded byte and size buffers */
        private readonly Lock _lock = new();

        /* Stores all written raw PCM bytes copied immediately upon WriteAsync */
        private readonly List<byte> _writtenBytes = new();

        /* Stores the length of each WriteAsync slice */
        private readonly List<int> _writeSizes = new();

        /* Indicates whether the session remains open and active */
        public bool IsActive { get; private set; } = true;

        /* Counts total WriteAsync invocations including failed attempts */
        public int WriteAttemptCount { get; private set; }

        /* Counts total CompleteAsync invocations */
        public int CompleteCount { get; private set; }

        /* Counts total Pause invocations */
        public int PauseCount { get; private set; }

        /* Counts total Resume invocations */
        public int ResumeCount { get; private set; }

        /* Counts total Dispose invocations */
        public int DisposeCount { get; private set; }

        /* Default result returned by WriteAsync when OnWriteAsync is null */
        public Result WriteResult { get; set; } = Result.Success();

        /* Result returned by CompleteAsync */
        public Result CompleteResult { get; set; } = Result.Success();

        /* Optional async callback overriding WriteAsync behavior for gating tests */
        public Func<ReadOnlyMemory<byte>, CancellationToken, Task<Result>>? OnWriteAsync { get; set; }

        /* Records a copy of the PCM slice and invokes OnWriteAsync or returns WriteResult */
        public async Task<Result> WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                WriteAttemptCount++;
                _writeSizes.Add(pcmSlice.Length);
                _writtenBytes.AddRange(pcmSlice.ToArray());
            }

            if (OnWriteAsync != null)
                return await OnWriteAsync(pcmSlice, cancellationToken);

            return WriteResult;
        }

        /* Increments CompleteCount and returns CompleteResult */
        public Task<Result> CompleteAsync(CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                CompleteCount++;
            }

            return Task.FromResult(CompleteResult);
        }

        /* Increments PauseCount and returns success */
        public Result Pause()
        {
            lock (_lock)
            {
                PauseCount++;
            }

            return Result.Success();
        }

        /* Increments ResumeCount and returns success */
        public Result Resume()
        {
            lock (_lock)
            {
                ResumeCount++;
            }

            return Result.Success();
        }

        /* Marks the session inactive and increments DisposeCount */
        public void Dispose()
        {
            lock (_lock)
            {
                DisposeCount++;
                IsActive = false;
            }
        }

        /* Returns a snapshot copy of all written PCM bytes */
        public byte[] SnapshotWrittenBytes()
        {
            lock (_lock)
            {
                return _writtenBytes.ToArray();
            }
        }

        /* Returns a snapshot copy of all WriteAsync slice sizes */
        public int[] SnapshotWriteSizes()
        {
            lock (_lock)
            {
                return _writeSizes.ToArray();
            }
        }
    }
}
