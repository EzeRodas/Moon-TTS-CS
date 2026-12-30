using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.Infrastructure.Audio.MacOS;

/* File Structure:
        - MacDevice(string Uid, string Name)
        - MacAudioPlayer()
        - MacCoreAudioBackend : IAudioBackend
            - GetAvailableDevices() : Result<List<AudioDeviceInfo>>
            - OpenSinkSession(string? targetSinkId, AudioFormat format) : Result<IAudioSinkSession>
            - EnumerateOutputDevices() : List<MacDevice>
            - ResolveDeviceUid(string? deviceId) : string?
        - MacAudioQueueSinkSession : IAudioSinkSession
            - Create(AudioFormat format, string? deviceUid) : Result<IAudioSinkSession>
            - IsActive : bool
            - WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken) : Task<Result>
            - CompleteAsync(CancellationToken cancellationToken) : Task<Result>
            - Pause() : Result
            - Resume() : Result
            - Dispose() : void
            - OnBufferCompleted(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer) : void
*/

/* macOS CoreAudio player delegating dual-sink orchestration to DualSinkAudioPlayer over gapless AudioQueue sessions */
public class MacAudioPlayer : DualSinkAudioPlayer
{
    /* Describes a discovered macOS CoreAudio output endpoint */
    public record MacDevice(string Uid, string Name);

    /* Initializes the macOS audio player backed by CoreAudio multi-buffer AudioQueue sessions */
    public MacAudioPlayer()
        : base(new MacCoreAudioBackend(), "Failed to initialize any macOS CoreAudio output targets.")
    {
    }

    /* CoreAudio backend providing bounds-checked device enumeration and gapless AudioQueue sink sessions */
    private sealed class MacCoreAudioBackend : IAudioBackend
    {
        /* Enumerates active macOS CoreAudio output devices */
        public Result<List<AudioDeviceInfo>> GetAvailableDevices()
        {
            var devices = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo { DeviceId = "-1", DeviceName = "Default System Device" }
            };

            try
            {
                var macDevices = EnumerateOutputDevices();
                int index = 1;
                foreach (var dev in macDevices)
                {
                    devices.Add(new AudioDeviceInfo
                    {
                        DeviceId = (index++).ToString(),
                        DeviceName = dev.Name
                    });
                }

                return Result<List<AudioDeviceInfo>>.Success(devices);
            }
            catch (Exception ex)
            {
                return Result<List<AudioDeviceInfo>>.Failure($"Failed to retrieve macOS CoreAudio devices: {ex.Message}", ex);
            }
        }

        /* Opens a gapless multi-buffer AudioQueue streaming session for the resolved CoreAudio device UID */
        public Result<IAudioSinkSession> OpenSinkSession(string? targetSinkId, AudioFormat format)
        {
            string? targetUid = ResolveDeviceUid(targetSinkId);
            return MacAudioQueueSinkSession.Create(format, targetUid);
        }

        /* Queries CoreAudio for output-capable devices with bounds-checked AudioBufferList inspection */
        private static unsafe List<MacDevice> EnumerateOutputDevices()
        {
            var result = new List<MacDevice>();

            var address = new MacCoreAudioApi.AudioObjectPropertyAddress
            {
                mSelector = MacCoreAudioApi.kAudioHardwarePropertyDevices,
                mScope = MacCoreAudioApi.kAudioObjectPropertyScopeGlobal,
                mElement = MacCoreAudioApi.kAudioObjectPropertyElementMain
            };

            if (MacCoreAudioApi.AudioObjectGetPropertyDataSize(
                    MacCoreAudioApi.kAudioObjectSystemObject, ref address, 0, IntPtr.Zero, out uint dataSize) != 0)
            {
                return result;
            }

            int count = (int)(dataSize / sizeof(uint));
            if (count <= 0)
                return result;

            uint[] deviceIds = new uint[count];
            fixed (uint* idsPtr = deviceIds)
            {
                if (MacCoreAudioApi.AudioObjectGetPropertyData(
                        MacCoreAudioApi.kAudioObjectSystemObject,
                        ref address,
                        0,
                        IntPtr.Zero,
                        ref dataSize,
                        (IntPtr)idsPtr) != 0)
                {
                    return result;
                }
            }

            foreach (uint devId in deviceIds)
            {
                var streamAddr = new MacCoreAudioApi.AudioObjectPropertyAddress
                {
                    mSelector = MacCoreAudioApi.kAudioDevicePropertyStreamConfiguration,
                    mScope = MacCoreAudioApi.kAudioObjectPropertyScopeOutput,
                    mElement = MacCoreAudioApi.kAudioObjectPropertyElementMain
                };

                if (MacCoreAudioApi.AudioObjectGetPropertyDataSize(
                        devId,
                        ref streamAddr,
                        0,
                        IntPtr.Zero,
                        out uint streamSize) != 0 || streamSize < sizeof(uint))
                {
                    continue;
                }

                bool hasOutputChannels = false;
                IntPtr bufferListPtr = Marshal.AllocHGlobal((int)streamSize);
                try
                {
                    if (MacCoreAudioApi.AudioObjectGetPropertyData(
                            devId, ref streamAddr, 0, IntPtr.Zero, ref streamSize, bufferListPtr) == 0
                        && streamSize >= sizeof(uint))
                    {
                        uint numBuffers = *(uint*)bufferListPtr;
                        nuint headerSize = (nuint)IntPtr.Size;
                        nuint entrySize = (nuint)sizeof(MacCoreAudioApi.AudioBuffer);
                        for (uint b = 0; b < numBuffers; b++)
                        {
                            nuint offset = headerSize + (b * entrySize);
                            if (offset + entrySize > streamSize)
                                break;

                            var buf = (MacCoreAudioApi.AudioBuffer*)((byte*)bufferListPtr + offset);
                            if (buf->mNumberChannels > 0)
                            {
                                hasOutputChannels = true;
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(bufferListPtr);
                }

                if (!hasOutputChannels)
                    continue;

                string name = $"Audio Device {devId}";
                var nameAddr = new MacCoreAudioApi.AudioObjectPropertyAddress
                {
                    mSelector = MacCoreAudioApi.kAudioDevicePropertyDeviceNameCFString,
                    mScope = MacCoreAudioApi.kAudioObjectPropertyScopeGlobal,
                    mElement = MacCoreAudioApi.kAudioObjectPropertyElementMain
                };

                uint ptrSize = (uint)IntPtr.Size;
                if (MacCoreAudioApi.AudioObjectGetPropertyDataPtr(
                        devId,
                        ref nameAddr,
                        0,
                        IntPtr.Zero,
                        ref ptrSize,
                        out IntPtr cfName) == 0)
                {
                    name = MacCoreAudioApi.CFStringToString(cfName) ?? name;
                }

                string uid = devId.ToString();
                var uidAddr = new MacCoreAudioApi.AudioObjectPropertyAddress
                {
                    mSelector = MacCoreAudioApi.kAudioDevicePropertyDeviceUID,
                    mScope = MacCoreAudioApi.kAudioObjectPropertyScopeGlobal,
                    mElement = MacCoreAudioApi.kAudioObjectPropertyElementMain
                };

                ptrSize = (uint)IntPtr.Size;
                if (MacCoreAudioApi.AudioObjectGetPropertyDataPtr(
                        devId,
                        ref uidAddr,
                        0,
                        IntPtr.Zero,
                        ref ptrSize,
                        out IntPtr cfUid) == 0)
                {
                    uid = MacCoreAudioApi.CFStringToString(cfUid) ?? uid;
                }

                result.Add(new MacDevice(uid, name));
            }

            return result;
        }

        /* Resolves a numeric index, UID, or friendly name to a CoreAudio device UID (null for system default) */
        private static string? ResolveDeviceUid(string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || deviceId == "-1")
                return null;

            var devices = EnumerateOutputDevices();
            if (int.TryParse(deviceId, out int index) && index >= 1 && index <= devices.Count)
                return devices[index - 1].Uid;

            var found = devices.FirstOrDefault(d =>
                string.Equals(d.Uid, deviceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Name, deviceId, StringComparison.OrdinalIgnoreCase));

            return found?.Uid ?? deviceId;
        }
    }

    /* Streaming macOS AudioQueue session using a 4-buffer ring and synchronous dispose before freeing callback GCHandle */
    private sealed class MacAudioQueueSinkSession : IAudioSinkSession
    {
        private const int BufferCount = 4;
        private const int MinBufferBytes = 16384;

        private readonly int _blockAlign;
        private readonly int _bufferCapacity;
        private readonly ConcurrentQueue<IntPtr> _freeBuffers = new();
        private readonly SemaphoreSlim _freeBufferSignal = new(0, BufferCount);
        private readonly TaskCompletionSource<Result> _drainTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private IntPtr _queue;
        private GCHandle _selfHandle;
        private int _started;
        private int _draining;
        private int _inFlightBuffers;
        private int _disposed;

        /* Indicates whether the AudioQueue is still open and accepting PCM frames */
        public bool IsActive => Volatile.Read(ref _disposed) == 0 && _queue != IntPtr.Zero;

        /* Creates a streaming AudioQueue and pre-allocates its reusable buffer ring */
        public static unsafe Result<IAudioSinkSession> Create(AudioFormat format, string? deviceUid)
        {
            int channels = Math.Max((short)1, format.Channels);
            int bytesPerSample = Math.Max(1, format.BitDepth / 8);
            int blockAlign = bytesPerSample * channels;
            int bytesPerSecond = Math.Max(format.SampleRate * blockAlign, blockAlign);
            int rawCapacity = Math.Max(MinBufferBytes, bytesPerSecond / 20);
            int bufferCapacity = Math.Max(blockAlign, (rawCapacity / blockAlign) * blockAlign);

            var session = new MacAudioQueueSinkSession(blockAlign, bufferCapacity);
            uint formatFlags = format.BitDepth == 8
                ? MacCoreAudioApi.kAudioFormatFlagIsPacked
                : MacCoreAudioApi.kAudioFormatFlagIsSignedInteger | MacCoreAudioApi.kAudioFormatFlagIsPacked;

            var asbd = new MacCoreAudioApi.AudioStreamBasicDescription
            {
                mSampleRate = format.SampleRate,
                mFormatID = MacCoreAudioApi.kAudioFormatLinearPCM,
                mFormatFlags = formatFlags,
                mBytesPerPacket = (uint)blockAlign,
                mFramesPerPacket = 1,
                mBytesPerFrame = (uint)blockAlign,
                mChannelsPerFrame = (uint)channels,
                mBitsPerChannel = (uint)format.BitDepth,
                mReserved = 0
            };

            session._selfHandle = GCHandle.Alloc(session);
            int status = MacCoreAudioApi.AudioQueueNewOutput(
                ref asbd,
                &OnBufferCompleted,
                GCHandle.ToIntPtr(session._selfHandle),
                IntPtr.Zero,
                IntPtr.Zero,
                0,
                out IntPtr queue);

            if (status != 0 || queue == IntPtr.Zero)
            {
                session._selfHandle.Free();
                session._freeBufferSignal.Dispose();
                return Result<IAudioSinkSession>.Failure($"Failed to create macOS AudioQueue (OSStatus {status}).");
            }

            session._queue = queue;

            if (!string.IsNullOrEmpty(deviceUid))
            {
                IntPtr cfUid = MacCoreAudioApi.StringToCFString(deviceUid);
                try
                {
                    MacCoreAudioApi.AudioQueueSetProperty(
                        queue,
                        MacCoreAudioApi.kAudioQueueProperty_CurrentDevice,
                        ref cfUid,
                        (uint)IntPtr.Size);
                }
                finally
                {
                    MacCoreAudioApi.CFRelease(cfUid);
                }
            }

            for (int i = 0; i < BufferCount; i++)
            {
                int allocStatus = MacCoreAudioApi.AudioQueueAllocateBuffer(queue, (uint)bufferCapacity, out IntPtr bufferPtr);
                if (allocStatus != 0 || bufferPtr == IntPtr.Zero)
                {
                    session.Dispose();
                    return Result<IAudioSinkSession>.Failure($"Failed to allocate AudioQueue buffer (OSStatus {allocStatus}).");
                }

                session._freeBuffers.Enqueue(bufferPtr);
                session._freeBufferSignal.Release();
            }

            return Result<IAudioSinkSession>.Success(session);
        }

        /* Stores immutable AudioQueue buffer geometry */
        private MacAudioQueueSinkSession(int blockAlign, int bufferCapacity)
        {
            _blockAlign = blockAlign;
            _bufferCapacity = bufferCapacity;
        }

        /* Copies PCM frames into reusable AudioQueue buffers for gapless streaming without ToArray allocations */
        public async Task<Result> WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken = default)
        {
            int offset = 0;
            while (offset < pcmSlice.Length)
            {
                if (!IsActive)
                    return Result.Failure("macOS AudioQueue session was closed.");

                try
                {
                    await _freeBufferSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    return Result.Failure("macOS AudioQueue session was closed.");
                }

                if (!IsActive)
                    return Result.Failure("macOS AudioQueue session was closed.");

                if (!_freeBuffers.TryDequeue(out IntPtr bufferPtr))
                    continue;

                int remaining = pcmSlice.Length - offset;
                int bytesToCopy = Math.Min(remaining, _bufferCapacity);
                bytesToCopy -= bytesToCopy % _blockAlign;
                if (bytesToCopy <= 0)
                {
                    _freeBuffers.Enqueue(bufferPtr);
                    _freeBufferSignal.Release();
                    break;
                }

                CopySliceToAudioQueueBuffer(bufferPtr, pcmSlice.Span.Slice(offset, bytesToCopy));

                Interlocked.Increment(ref _inFlightBuffers);
                int enqueueStatus = MacCoreAudioApi.AudioQueueEnqueueBuffer(_queue, bufferPtr, 0, IntPtr.Zero);
                if (enqueueStatus != 0)
                {
                    Interlocked.Decrement(ref _inFlightBuffers);
                    _freeBuffers.Enqueue(bufferPtr);
                    _freeBufferSignal.Release();
                    return Result.Failure($"Failed to enqueue AudioQueue buffer (OSStatus {enqueueStatus}).");
                }

                if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
                {
                    int startStatus = MacCoreAudioApi.AudioQueueStart(_queue, IntPtr.Zero);
                    if (startStatus != 0)
                    {
                        Volatile.Write(ref _started, 0);
                        return Result.Failure($"Failed to start AudioQueue (OSStatus {startStatus}).");
                    }
                }

                offset += bytesToCopy;
            }

            return Result.Success();
        }

        /* Copies a PCM span directly into a native AudioQueueBuffer without allocating a temporary array */
        private static unsafe void CopySliceToAudioQueueBuffer(IntPtr bufferPtr, ReadOnlySpan<byte> slice)
        {
            var aqBuf = (MacCoreAudioApi.AudioQueueBuffer*)bufferPtr;
            slice.CopyTo(new Span<byte>((void*)aqBuf->mAudioData, (int)aqBuf->mAudioDataBytesCapacity));
            aqBuf->mAudioDataByteSize = (uint)slice.Length;
        }

        /* Waits for all enqueued AudioQueue buffers to finish playing before stopping gracefully */
        public async Task<Result> CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (!IsActive)
                return Result.Success();

            Volatile.Write(ref _draining, 1);
            if (Volatile.Read(ref _inFlightBuffers) > 0)
            {
                try
                {
                    await _drainTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
            }

            if (_queue != IntPtr.Zero && Volatile.Read(ref _disposed) == 0)
                MacCoreAudioApi.AudioQueueStop(_queue, inImmediate: false);

            return Result.Success();
        }

        /* Pauses active AudioQueue playback */
        public Result Pause()
        {
            if (!IsActive)
                return Result.Failure("macOS AudioQueue session is closed.");

            int status = MacCoreAudioApi.AudioQueuePause(_queue);
            return status == 0 ? Result.Success() : Result.Failure($"AudioQueuePause failed (OSStatus {status}).");
        }

        /* Resumes paused AudioQueue playback */
        public Result Resume()
        {
            if (!IsActive)
                return Result.Failure("macOS AudioQueue session is closed.");

            int status = MacCoreAudioApi.AudioQueueStart(_queue, IntPtr.Zero);
            return status == 0 ? Result.Success() : Result.Failure($"AudioQueueStart failed (OSStatus {status}).");
        }

        /* Synchronously stops and disposes the AudioQueue BEFORE freeing the callback GCHandle to prevent UAF */
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _drainTcs.TrySetResult(Result.Success());

            IntPtr queue = Interlocked.Exchange(ref _queue, IntPtr.Zero);
            if (queue != IntPtr.Zero)
            {
                MacCoreAudioApi.AudioQueueStop(queue, inImmediate: true);
                MacCoreAudioApi.AudioQueueDispose(queue, inImmediate: true);
            }

            if (_selfHandle.IsAllocated)
                _selfHandle.Free();

            _freeBufferSignal.Dispose();
        }

        /* Unmanaged CoreAudio callback returning completed buffers to the ring without letting exceptions unwind */
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void OnBufferCompleted(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer)
        {
            try
            {
                if (inUserData == IntPtr.Zero)
                    return;

                var handle = GCHandle.FromIntPtr(inUserData);
                if (!handle.IsAllocated || handle.Target is not MacAudioQueueSinkSession session)
                    return;

                if (Volatile.Read(ref session._disposed) != 0)
                    return;

                session._freeBuffers.Enqueue(inBuffer);
                try { session._freeBufferSignal.Release(); } catch (ObjectDisposedException) { }

                int remaining = Interlocked.Decrement(ref session._inFlightBuffers);
                if (remaining <= 0 && Volatile.Read(ref session._draining) != 0)
                    session._drainTcs.TrySetResult(Result.Success());
            }
            catch
            {
                /* Never allow managed exceptions to cross back into CoreAudio */
            }
        }
    }
}
