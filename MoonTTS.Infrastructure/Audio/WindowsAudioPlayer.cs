using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - WindowsAudioPlayer()
        - WindowsWasapiBackend : IAudioBackend
            - GetAvailableDevices() : Result<List<AudioDeviceInfo>>
            - EnumerateDevicesOnMta() : Result<List<AudioDeviceInfo>>
            - OpenSinkSession(string? targetSinkId, AudioFormat format) : Result<IAudioSinkSession>
        - WasapiSinkSession : IAudioSinkSession
            - IsActive : bool
            - InitializeAsync/Wait : Result
            - WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken) : Task<Result>
            - CompleteAsync(CancellationToken cancellationToken) : Task<Result>
            - Pause() : Result
            - Resume() : Result
            - Dispose() : void
            - RunMtaLoop() : void
            - OpenTarget(...) : Result<WasapiClientState>
            - ResolveEndpoint(nint enumerator, string deviceId) : nint
            - WriteFramesDirectly(WasapiClientState state, ReadOnlySpan<byte> pcmSlice, int frames) : int
            - DisposeClient(WasapiClientState state) : void
        - LibWasapi
*/

/* Windows audio player delegating dual-sink orchestration to DualSinkAudioPlayer over dedicated-MTA WASAPI sessions */
public partial class WindowsAudioPlayer : DualSinkAudioPlayer
{
    /* Initializes the Windows audio player backed by WASAPI COM on dedicated MTA threads */
    public WindowsAudioPlayer()
        : base(new WindowsWasapiBackend(), "Failed to initialize any Windows WASAPI audio output targets.")
    {
    }

    /* Windows WASAPI backend ensuring all COM calls execute on dedicated MTA threads to avoid STA/MTA mismatches */
    private sealed class WindowsWasapiBackend : IAudioBackend
    {
        private const string DefaultDeviceId = "-1";

        /* Enumerates active render endpoints on a dedicated MTA thread so STA callers never hit RPC_E_CHANGED_MODE */
        public Result<List<AudioDeviceInfo>> GetAvailableDevices()
        {
            Result<List<AudioDeviceInfo>>? result = null;
            var thread = new Thread(() => result = EnumerateDevicesOnMta())
            {
                IsBackground = true,
                Name = "MoonTTS-WASAPI-Enum"
            };
            if (OperatingSystem.IsWindows())
                thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
            thread.Join();

            return result ?? Result<List<AudioDeviceInfo>>.Failure("WASAPI device enumeration thread terminated without a result.");
        }

        /* Performs WASAPI IMMDeviceEnumerator queries inside a balanced MTA COM scope */
        private static Result<List<AudioDeviceInfo>> EnumerateDevicesOnMta()
        {
            bool uninitCom = EnsureComInitialized();
            nint enumerator = 0;
            nint collection = 0;

            try
            {
                var devices = new List<AudioDeviceInfo>
                {
                    new AudioDeviceInfo
                    {
                        DeviceId = DefaultDeviceId,
                        DeviceName = "Default System Device",
                    }
                };

                enumerator = CreateDeviceEnumerator();
                if (enumerator == 0)
                    return Result<List<AudioDeviceInfo>>.Failure("Failed to create WASAPI IMMDeviceEnumerator.");

                int hr = LibWasapi.EnumAudioEndpoints(enumerator, LibWasapi.EDataFlowRender, LibWasapi.DeviceStateActive, out collection);
                if (hr < 0 || collection == 0)
                    return Result<List<AudioDeviceInfo>>.Failure($"WASAPI EnumAudioEndpoints failed (HRESULT 0x{hr:X8}).");

                hr = LibWasapi.CollectionGetCount(collection, out uint count);
                if (hr < 0)
                    return Result<List<AudioDeviceInfo>>.Failure($"WASAPI GetCount failed (HRESULT 0x{hr:X8}).");

                for (uint i = 0; i < count; i++)
                {
                    if (LibWasapi.CollectionItem(collection, i, out nint device) < 0 || device == 0)
                        continue;

                    try
                    {
                        string? id = ReadDeviceId(device);
                        if (string.IsNullOrWhiteSpace(id))
                            continue;

                        string name = ReadFriendlyName(device, (int)i);
                        devices.Add(new AudioDeviceInfo
                        {
                            DeviceId = id,
                            DeviceName = name
                        });
                    }
                    finally
                    {
                        LibWasapi.Release(device);
                    }
                }

                return Result<List<AudioDeviceInfo>>.Success(devices);
            }
            catch (Exception ex)
            {
                return Result<List<AudioDeviceInfo>>.Failure(
                    $"Failed to retrieve Windows WASAPI audio devices: {ex.Message}", ex);
            }
            finally
            {
                if (collection != 0) LibWasapi.Release(collection);
                if (enumerator != 0) LibWasapi.Release(enumerator);
                if (uninitCom) LibWasapi.CoUninitialize();
            }
        }

        /* Opens a dedicated MTA WASAPI streaming session for the requested endpoint ID */
        public Result<IAudioSinkSession> OpenSinkSession(string? targetSinkId, AudioFormat format)
        {
            string normalizedId = string.IsNullOrWhiteSpace(targetSinkId) ? DefaultDeviceId : targetSinkId.Trim();
            var session = new WasapiSinkSession(normalizedId, format);
            Result initResult = session.WaitForInitialization();
            if (initResult.IsFailure)
            {
                session.Dispose();
                return Result<IAudioSinkSession>.Failure(initResult.ErrorMessage ?? "Failed to initialize WASAPI sink.");
            }
            return Result<IAudioSinkSession>.Success(session);
        }
    }

    /* Owns one WASAPI render client and its entire COM lifetime on a single dedicated MTA thread */
    private sealed class WasapiSinkSession : IAudioSinkSession
    {
        private const long SharedBufferDuration100Ns = 100 * 10_000; /* 100ms shared-mode ring buffer */
        private const int WaitTimeoutMs = 15;
        private const int ThreadJoinTimeoutMs = 2000;

        private readonly string _deviceId;
        private readonly AudioFormat _format;
        private readonly ManualResetEventSlim _initDone = new(false);
        private readonly AutoResetEvent _wakeEvent = new(false);
        private readonly ConcurrentQueue<WriteWorkItem> _writeQueue = new();
        private readonly Thread _workerThread;

        private Result _initResult = Result.Failure("WASAPI session did not initialize.");
        private int _isActive;
        private int _stopRequested;
        private int _disposed;
        private int _desiredPaused;
        private int _completeRequested;
        private TaskCompletionSource<Result>? _completeTcs;

        /* Indicates whether the dedicated WASAPI MTA thread is initialized and accepting audio */
        public bool IsActive => Volatile.Read(ref _isActive) != 0 && Volatile.Read(ref _stopRequested) == 0;

        /* Spawns the dedicated MTA thread that owns COM initialization, streaming, and teardown */
        public WasapiSinkSession(string deviceId, AudioFormat format)
        {
            _deviceId = deviceId;
            _format = format;
            _workerThread = new Thread(RunMtaLoop)
            {
                IsBackground = true,
                Name = "MoonTTS-WASAPI-Sink"
            };
            if (OperatingSystem.IsWindows())
                _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
        }

        /* Blocks until the MTA thread finishes opening the WASAPI client */
        public Result WaitForInitialization()
        {
            _initDone.Wait();
            return _initResult;
        }

        /* Queues an already volume-scaled PCM slice for synchronous writing on the MTA thread */
        public Task<Result> WriteAsync(ReadOnlyMemory<byte> pcmSlice, CancellationToken cancellationToken = default)
        {
            if (pcmSlice.IsEmpty)
                return Task.FromResult(Result.Success());

            if (!IsActive)
                return Task.FromResult(Result.Failure("WASAPI audio output target was closed."));

            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<Result>(cancellationToken);

            var item = new WriteWorkItem(pcmSlice, cancellationToken);
            _writeQueue.Enqueue(item);
            SafeSetEvent(_wakeEvent);
            return item.Tcs.Task;
        }

        /* Signals end-of-stream and waits for the MTA thread to drain all queued hardware frames */
        public Task<Result> CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (!IsActive)
                return Task.FromResult(Result.Success());

            var tcs = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref _completeTcs, tcs, null) != null)
                return _completeTcs!.Task;

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(static state =>
                {
                    var s = (WasapiSinkSession)state!;
                    Interlocked.Exchange(ref s._stopRequested, 1);
                    s._completeTcs?.TrySetCanceled();
                    SafeSetEvent(s._wakeEvent);
                }, this);
            }

            Volatile.Write(ref _completeRequested, 1);
            SafeSetEvent(_wakeEvent);
            return tcs.Task;
        }

        /* Requests IAudioClient.Stop on the owning MTA thread */
        public Result Pause()
        {
            if (!IsActive)
                return Result.Failure("WASAPI audio output target is not active.");

            Volatile.Write(ref _desiredPaused, 1);
            SafeSetEvent(_wakeEvent);
            return Result.Success();
        }

        /* Requests IAudioClient.Start on the owning MTA thread */
        public Result Resume()
        {
            if (!IsActive)
                return Result.Failure("WASAPI audio output target is not active.");

            Volatile.Write(ref _desiredPaused, 0);
            SafeSetEvent(_wakeEvent);
            return Result.Success();
        }

        /* Stops the MTA loop, waits for COM teardown on the owning thread, and releases wait handles */
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Volatile.Write(ref _stopRequested, 1);
            Volatile.Write(ref _isActive, 0);
            SafeSetEvent(_wakeEvent);

            DrainPendingQueuesAsFailed("WASAPI audio output target was closed.");
            _completeTcs?.TrySetResult(Result.Success());

            if (_workerThread.IsAlive && !ReferenceEquals(Thread.CurrentThread, _workerThread))
                _workerThread.Join(ThreadJoinTimeoutMs);

            _initDone.Dispose();
            _wakeEvent.Dispose();
        }

        /* Dedicated MTA thread body owning balanced CoInitializeEx/CoUninitialize and all WASAPI COM calls */
        private void RunMtaLoop()
        {
            bool uninitCom = EnsureComInitialized();
            WasapiClientState? state = null;

            try
            {
                Result<WasapiClientState> openResult = OpenTarget(_deviceId, _format);
                if (openResult.IsFailure || openResult.Value == null)
                {
                    _initResult = Result.Failure(openResult.ErrorMessage ?? "Failed to open WASAPI audio target.");
                    _initDone.Set();
                    return;
                }

                state = openResult.Value;
                Volatile.Write(ref _isActive, 1);
                _initResult = Result.Success();
                _initDone.Set();

                WaitHandle[] waitHandles = state.BufferEvent != null
                    ? [state.BufferEvent, _wakeEvent]
                    : [_wakeEvent];

                bool isCurrentlyPaused = false;
                WriteWorkItem? currentItem = null;
                int frameOffset = 0;

                while (Volatile.Read(ref _stopRequested) == 0)
                {
                    bool wantPaused = Volatile.Read(ref _desiredPaused) != 0;
                    if (wantPaused != isCurrentlyPaused)
                    {
                        if (wantPaused)
                            LibWasapi.AudioClientStop(state.AudioClient);
                        else
                            LibWasapi.AudioClientStart(state.AudioClient);
                        isCurrentlyPaused = wantPaused;
                    }

                    if (isCurrentlyPaused)
                    {
                        WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
                        continue;
                    }

                    if (currentItem == null && _writeQueue.TryDequeue(out WriteWorkItem? nextItem))
                    {
                        currentItem = nextItem;
                        frameOffset = 0;
                    }

                    if (currentItem != null)
                    {
                        if (currentItem.Token.IsCancellationRequested)
                        {
                            currentItem.Tcs.TrySetCanceled(currentItem.Token);
                            currentItem = null;
                            continue;
                        }

                        int blockAlign = state.BlockAlign;
                        int totalFrames = currentItem.PcmSlice.Length / blockAlign;
                        if (frameOffset >= totalFrames)
                        {
                            currentItem.Tcs.TrySetResult(Result.Success());
                            currentItem = null;
                            continue;
                        }

                        int padHr = LibWasapi.AudioClientGetCurrentPadding(state.AudioClient, out uint padding);
                        if (padHr < 0)
                        {
                            var fail = Result.Failure($"WASAPI GetCurrentPadding failed (HRESULT 0x{padHr:X8}).");
                            currentItem.Tcs.TrySetResult(fail);
                            currentItem = null;
                            DrainPendingQueuesAsFailed(fail.ErrorMessage!);
                            _completeTcs?.TrySetResult(fail);
                            return;
                        }

                        uint availableFrames = state.BufferFrameCount > padding
                            ? state.BufferFrameCount - padding
                            : 0;

                        if (availableFrames > 0)
                        {
                            int framesToWrite = (int)Math.Min(availableFrames, (uint)(totalFrames - frameOffset));
                            int writeHr = WriteFramesDirectly(
                                state,
                                currentItem.PcmSlice.Span.Slice(frameOffset * blockAlign, framesToWrite * blockAlign),
                                framesToWrite);

                            if (writeHr < 0)
                            {
                                var fail = Result.Failure($"WASAPI buffer write failed (HRESULT 0x{writeHr:X8}).");
                                currentItem.Tcs.TrySetResult(fail);
                                currentItem = null;
                                DrainPendingQueuesAsFailed(fail.ErrorMessage!);
                                _completeTcs?.TrySetResult(fail);
                                return;
                            }

                            frameOffset += framesToWrite;
                            if (frameOffset >= totalFrames)
                            {
                                currentItem.Tcs.TrySetResult(Result.Success());
                                currentItem = null;
                            }
                            continue;
                        }

                        WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
                        continue;
                    }

                    if (Volatile.Read(ref _completeRequested) != 0 && _writeQueue.IsEmpty)
                    {
                        DrainHardwareBuffer(state, waitHandles);
                        _completeTcs?.TrySetResult(Result.Success());
                        return;
                    }

                    WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
                }

                if (currentItem != null)
                    currentItem.Tcs.TrySetResult(Result.Failure("Playback cancelled."));
                DrainPendingQueuesAsFailed("Playback cancelled.");
                _completeTcs?.TrySetResult(Result.Success());
            }
            catch (Exception ex)
            {
                if (!_initDone.IsSet)
                {
                    _initResult = Result.Failure($"WASAPI session failed: {ex.Message}", ex);
                    _initDone.Set();
                }
                else
                {
                    var fail = Result.Failure($"WASAPI streaming failed: {ex.Message}", ex);
                    DrainPendingQueuesAsFailed(fail.ErrorMessage!);
                    _completeTcs?.TrySetResult(fail);
                }
            }
            finally
            {
                Volatile.Write(ref _isActive, 0);
                if (state != null)
                    DisposeClient(state);
                if (uninitCom)
                    LibWasapi.CoUninitialize();
            }
        }

        /* Waits on the WASAPI buffer event until queued hardware frames finish playing or pause/stop occurs */
        private void DrainHardwareBuffer(WasapiClientState state, WaitHandle[] waitHandles)
        {
            int maxWaitIterations = Math.Max(
                20,
                (int)(state.BufferFrameCount * 1000 / Math.Max(state.SampleRate, 8000) / WaitTimeoutMs) + 40);

            for (int iter = 0; iter < maxWaitIterations && Volatile.Read(ref _stopRequested) == 0; iter++)
            {
                if (Volatile.Read(ref _desiredPaused) != 0)
                {
                    iter = 0;
                    LibWasapi.AudioClientStop(state.AudioClient);
                    while (Volatile.Read(ref _desiredPaused) != 0 && Volatile.Read(ref _stopRequested) == 0)
                        WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
                    if (Volatile.Read(ref _stopRequested) != 0)
                        return;
                    LibWasapi.AudioClientStart(state.AudioClient);
                    continue;
                }

                int hr = LibWasapi.AudioClientGetCurrentPadding(state.AudioClient, out uint padding);
                if (hr < 0 || padding == 0)
                    return;

                WaitHandle.WaitAny(waitHandles, WaitTimeoutMs);
            }
        }

        /* Completes any queued write work items with a failure result during shutdown or error */
        private void DrainPendingQueuesAsFailed(string message)
        {
            while (_writeQueue.TryDequeue(out WriteWorkItem? pending))
                pending.Tcs.TrySetResult(Result.Failure(message));
        }

        /* Safely signals an AutoResetEvent without throwing if concurrently disposed */
        private static void SafeSetEvent(AutoResetEvent evt)
        {
            try { evt.Set(); } catch (ObjectDisposedException) { }
        }

        /* Holds one pending PCM slice queued for the WASAPI MTA thread */
        private sealed class WriteWorkItem(ReadOnlyMemory<byte> pcmSlice, CancellationToken token)
        {
            public ReadOnlyMemory<byte> PcmSlice { get; } = pcmSlice;
            public CancellationToken Token { get; } = token;
            public TaskCompletionSource<Result> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /* Opens and starts a shared-mode WASAPI render client on the calling MTA thread */
    private static unsafe Result<WasapiClientState> OpenTarget(string deviceId, AudioFormat format)
    {
        nint enumerator = 0;
        nint device = 0;
        nint audioClient = 0;
        nint renderClient = 0;
        AutoResetEvent? bufferEvent = null;

        try
        {
            enumerator = CreateDeviceEnumerator();
            if (enumerator == 0)
                return Result<WasapiClientState>.Failure("Failed to create WASAPI IMMDeviceEnumerator.");

            device = ResolveEndpoint(enumerator, deviceId);
            if (device == 0)
                return Result<WasapiClientState>.Failure($"Failed to resolve Windows audio endpoint '{deviceId}'.");

            Guid iidAudioClient = LibWasapi.IID_IAudioClient;
            int hr = LibWasapi.DeviceActivate(device, ref iidAudioClient, LibWasapi.CLSCTX_ALL, 0, out audioClient);
            if (hr < 0 || audioClient == 0)
                return Result<WasapiClientState>.Failure($"WASAPI IMMDevice.Activate failed (HRESULT 0x{hr:X8}).");

            int channels = Math.Max((int)format.Channels, 1);
            int bitDepth = Math.Max((int)format.BitDepth, 8);
            int sampleRate = Math.Max(format.SampleRate, 8000);
            int bytesPerSample = Math.Max(bitDepth / 8, 1);
            ushort blockAlign = (ushort)Math.Max(channels * bytesPerSample, 1);

            var wfx = new LibWasapi.WAVEFORMATEX
            {
                wFormatTag = LibWasapi.WAVE_FORMAT_PCM,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)sampleRate,
                nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
                nBlockAlign = blockAlign,
                wBitsPerSample = (ushort)bitDepth,
                cbSize = 0
            };

            const long sharedBufferDuration100Ns = 100 * 10_000;
            uint baseFlags = LibWasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | LibWasapi.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            bool useEventCallback = true;

            hr = LibWasapi.AudioClientInitialize(
                audioClient,
                LibWasapi.AUDCLNT_SHAREMODE_SHARED,
                baseFlags | LibWasapi.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                sharedBufferDuration100Ns,
                0,
                ref wfx,
                0);

            if (hr < 0)
            {
                useEventCallback = false;
                hr = LibWasapi.AudioClientInitialize(
                    audioClient,
                    LibWasapi.AUDCLNT_SHAREMODE_SHARED,
                    baseFlags,
                    sharedBufferDuration100Ns,
                    0,
                    ref wfx,
                    0);
            }

            if (hr < 0)
                return Result<WasapiClientState>.Failure($"WASAPI IAudioClient.Initialize failed (HRESULT 0x{hr:X8}).");

            if (useEventCallback)
            {
                bufferEvent = new AutoResetEvent(false);
                hr = LibWasapi.AudioClientSetEventHandle(audioClient, bufferEvent.SafeWaitHandle.DangerousGetHandle());
                if (hr < 0)
                {
                    bufferEvent.Dispose();
                    bufferEvent = null;
                }
            }

            hr = LibWasapi.AudioClientGetBufferSize(audioClient, out uint bufferFrameCount);
            if (hr < 0 || bufferFrameCount == 0)
                return Result<WasapiClientState>.Failure($"WASAPI GetBufferSize failed (HRESULT 0x{hr:X8}).");

            Guid iidRenderClient = LibWasapi.IID_IAudioRenderClient;
            hr = LibWasapi.AudioClientGetService(audioClient, ref iidRenderClient, out renderClient);
            if (hr < 0 || renderClient == 0)
                return Result<WasapiClientState>.Failure($"WASAPI GetService(IAudioRenderClient) failed (HRESULT 0x{hr:X8}).");

            hr = LibWasapi.AudioClientStart(audioClient);
            if (hr < 0)
                return Result<WasapiClientState>.Failure($"WASAPI IAudioClient.Start failed (HRESULT 0x{hr:X8}).");

            var state = new WasapiClientState(audioClient, renderClient, bufferEvent, bufferFrameCount, blockAlign, sampleRate);
            audioClient = 0;
            renderClient = 0;
            bufferEvent = null;
            return Result<WasapiClientState>.Success(state);
        }
        catch (Exception ex)
        {
            return Result<WasapiClientState>.Failure($"Failed to open WASAPI audio target: {ex.Message}", ex);
        }
        finally
        {
            bufferEvent?.Dispose();
            if (renderClient != 0) LibWasapi.Release(renderClient);
            if (audioClient != 0) LibWasapi.Release(audioClient);
            if (device != 0) LibWasapi.Release(device);
            if (enumerator != 0) LibWasapi.Release(enumerator);
        }
    }

    /* Resolves a WASAPI endpoint ID, legacy numeric index, or display name, falling back to system default */
    private static unsafe nint ResolveEndpoint(nint enumerator, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId == "-1")
        {
            LibWasapi.GetDefaultAudioEndpoint(enumerator, LibWasapi.EDataFlowRender, LibWasapi.ERoleConsole, out nint defDev);
            return defDev;
        }

        fixed (char* idPtr = deviceId)
        {
            if (LibWasapi.GetDevice(enumerator, idPtr, out nint directDev) >= 0 && directDev != 0)
            {
                if (LibWasapi.DeviceGetState(directDev, out uint state) >= 0 && state == LibWasapi.DeviceStateActive)
                    return directDev;

                LibWasapi.Release(directDev);
            }
        }

        if (LibWasapi.EnumAudioEndpoints(enumerator, LibWasapi.EDataFlowRender, LibWasapi.DeviceStateActive, out nint collection) >= 0
            && collection != 0)
        {
            try
            {
                if (LibWasapi.CollectionGetCount(collection, out uint count) >= 0)
                {
                    if (int.TryParse(deviceId, out int legacyIdx) && legacyIdx >= 0 && legacyIdx < count)
                    {
                        if (LibWasapi.CollectionItem(collection, (uint)legacyIdx, out nint byIndex) >= 0 && byIndex != 0)
                            return byIndex;
                    }

                    for (uint i = 0; i < count; i++)
                    {
                        if (LibWasapi.CollectionItem(collection, i, out nint candidate) < 0 || candidate == 0)
                            continue;

                        string name = ReadFriendlyName(candidate, (int)i);
                        if (string.Equals(name, deviceId, StringComparison.OrdinalIgnoreCase))
                            return candidate;

                        LibWasapi.Release(candidate);
                    }
                }
            }
            finally
            {
                LibWasapi.Release(collection);
            }
        }

        LibWasapi.GetDefaultAudioEndpoint(enumerator, LibWasapi.EDataFlowRender, LibWasapi.ERoleConsole, out nint fallback);
        return fallback;
    }

    /* Copies pre-scaled PCM frames directly into the WASAPI native render buffer */
    private static unsafe int WriteFramesDirectly(WasapiClientState state, ReadOnlySpan<byte> pcmSlice, int frames)
    {
        int hr = LibWasapi.RenderClientGetBuffer(state.RenderClient, (uint)frames, out nint dataPtr);
        if (hr < 0 || dataPtr == 0)
            return hr < 0 ? hr : unchecked((int)0x80004005);

        pcmSlice.CopyTo(new Span<byte>((void*)dataPtr, pcmSlice.Length));
        return LibWasapi.RenderClientReleaseBuffer(state.RenderClient, (uint)frames, 0);
    }

    /* Stops, resets, and releases all COM objects owned by a WasapiClientState on its owning MTA thread */
    private static void DisposeClient(WasapiClientState state)
    {
        if (state.AudioClient != 0)
        {
            LibWasapi.AudioClientStop(state.AudioClient);
            LibWasapi.AudioClientReset(state.AudioClient);
        }

        if (state.RenderClient != 0)
        {
            LibWasapi.Release(state.RenderClient);
            state.RenderClient = 0;
        }

        if (state.AudioClient != 0)
        {
            LibWasapi.Release(state.AudioClient);
            state.AudioClient = 0;
        }

        state.BufferEvent?.Dispose();
    }

    /* Instantiates IMMDeviceEnumerator via ole32 CoCreateInstance */
    private static nint CreateDeviceEnumerator()
    {
        Guid clsid = LibWasapi.CLSID_MMDeviceEnumerator;
        Guid iid = LibWasapi.IID_IMMDeviceEnumerator;
        int hr = LibWasapi.CoCreateInstance(ref clsid, 0, LibWasapi.CLSCTX_ALL, ref iid, out nint instance);
        return hr >= 0 ? instance : 0;
    }

    /* Reads the stable Windows endpoint GUID string from IMMDevice::GetId */
    private static string? ReadDeviceId(nint device)
    {
        if (LibWasapi.DeviceGetId(device, out nint idPtr) < 0 || idPtr == 0)
            return null;

        try
        {
            return Marshal.PtrToStringUni(idPtr);
        }
        finally
        {
            LibWasapi.CoTaskMemFree(idPtr);
        }
    }

    /* Reads the full untruncated PKEY_Device_FriendlyName string from IMMDevice::OpenPropertyStore */
    private static string ReadFriendlyName(nint device, int fallbackIndex)
    {
        if (LibWasapi.DeviceOpenPropertyStore(device, LibWasapi.STGM_READ, out nint propStore) < 0 || propStore == 0)
            return $"Audio Output Device {fallbackIndex}";

        try
        {
            LibWasapi.PROPERTYKEY key = LibWasapi.PKEY_Device_FriendlyName;
            if (LibWasapi.PropertyStoreGetValue(propStore, ref key, out LibWasapi.PROPVARIANT pv) < 0)
                return $"Audio Output Device {fallbackIndex}";

            try
            {
                if (pv.vt == LibWasapi.VT_LPWSTR && pv.pwszVal != 0)
                {
                    string? name = Marshal.PtrToStringUni(pv.pwszVal)?.Trim();
                    if (!string.IsNullOrEmpty(name))
                        return name;
                }
            }
            finally
            {
                LibWasapi.PropVariantClear(ref pv);
            }
        }
        finally
        {
            LibWasapi.Release(propStore);
        }

        return $"Audio Output Device {fallbackIndex}";
    }

    /* Initializes COM as MTA on the calling thread; returns true when caller must balance with CoUninitialize */
    private static bool EnsureComInitialized()
    {
        int hr = LibWasapi.CoInitializeEx(0, LibWasapi.COINIT_MULTITHREADED);
        return hr == 0 || hr == 1; /* S_OK or S_FALSE */
    }

    /* Holds active COM interface pointers owned strictly by a single MTA sink thread */
    private sealed class WasapiClientState(
        nint audioClient,
        nint renderClient,
        AutoResetEvent? bufferEvent,
        uint bufferFrameCount,
        int blockAlign,
        int sampleRate)
    {
        public nint AudioClient { get; set; } = audioClient;
        public nint RenderClient { get; set; } = renderClient;
        public AutoResetEvent? BufferEvent { get; } = bufferEvent;
        public uint BufferFrameCount { get; } = bufferFrameCount;
        public int BlockAlign { get; } = blockAlign;
        public int SampleRate { get; } = sampleRate;
    }

    /* Zero-reflection COM vtable wrappers and [LibraryImport] declarations for Windows WASAPI (ole32.dll) */
    private static unsafe partial class LibWasapi
    {
        public const uint COINIT_MULTITHREADED = 0x0;
        public const uint CLSCTX_ALL = 0x17;
        public const uint EDataFlowRender = 0;
        public const uint ERoleConsole = 0;
        public const uint DeviceStateActive = 0x00000001;
        public const uint STGM_READ = 0;
        public const ushort VT_LPWSTR = 31;

        public const ushort WAVE_FORMAT_PCM = 1;
        public const uint AUDCLNT_SHAREMODE_SHARED = 0;
        public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
        public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;

        public static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        public static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        public static readonly Guid IID_IAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

        public static readonly PROPERTYKEY PKEY_Device_FriendlyName = new()
        {
            fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            pid = 14
        };

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public nint pwszVal;
        }

        [LibraryImport("ole32.dll")]
        public static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

        [LibraryImport("ole32.dll")]
        public static partial void CoUninitialize();

        [LibraryImport("ole32.dll")]
        public static partial int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint instance);

        [LibraryImport("ole32.dll")]
        public static partial void CoTaskMemFree(nint pv);

        [LibraryImport("ole32.dll")]
        public static partial int PropVariantClear(ref PROPVARIANT pvar);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Release(nint comObj)
        {
            nint* vtbl = *(nint**)comObj;
            return ((delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2])(comObj);
        }

        /* IMMDeviceEnumerator */
        public static int EnumAudioEndpoints(nint enumerator, uint dataFlow, uint stateMask, out nint devices)
        {
            nint* vtbl = *(nint**)enumerator;
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, out nint, int>)vtbl[3])(enumerator, dataFlow, stateMask, out devices);
        }

        public static int GetDefaultAudioEndpoint(nint enumerator, uint dataFlow, uint role, out nint endpoint)
        {
            nint* vtbl = *(nint**)enumerator;
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, out nint, int>)vtbl[4])(enumerator, dataFlow, role, out endpoint);
        }

        public static int GetDevice(nint enumerator, char* id, out nint device)
        {
            nint* vtbl = *(nint**)enumerator;
            return ((delegate* unmanaged[Stdcall]<nint, char*, out nint, int>)vtbl[5])(enumerator, id, out device);
        }

        /* IMMDeviceCollection */
        public static int CollectionGetCount(nint collection, out uint count)
        {
            nint* vtbl = *(nint**)collection;
            return ((delegate* unmanaged[Stdcall]<nint, out uint, int>)vtbl[3])(collection, out count);
        }

        public static int CollectionItem(nint collection, uint index, out nint device)
        {
            nint* vtbl = *(nint**)collection;
            return ((delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)vtbl[4])(collection, index, out device);
        }

        /* IMMDevice */
        public static int DeviceActivate(nint device, ref Guid iid, uint clsCtx, nint activationParams, out nint iface)
        {
            nint* vtbl = *(nint**)device;
            return ((delegate* unmanaged[Stdcall]<nint, ref Guid, uint, nint, out nint, int>)vtbl[3])(device, ref iid, clsCtx, activationParams, out iface);
        }

        public static int DeviceOpenPropertyStore(nint device, uint stgmAccess, out nint propStore)
        {
            nint* vtbl = *(nint**)device;
            return ((delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)vtbl[4])(device, stgmAccess, out propStore);
        }

        public static int DeviceGetId(nint device, out nint ppstrId)
        {
            nint* vtbl = *(nint**)device;
            return ((delegate* unmanaged[Stdcall]<nint, out nint, int>)vtbl[5])(device, out ppstrId);
        }

        public static int DeviceGetState(nint device, out uint state)
        {
            nint* vtbl = *(nint**)device;
            return ((delegate* unmanaged[Stdcall]<nint, out uint, int>)vtbl[6])(device, out state);
        }

        /* IPropertyStore */
        public static int PropertyStoreGetValue(nint propStore, ref PROPERTYKEY key, out PROPVARIANT pv)
        {
            nint* vtbl = *(nint**)propStore;
            return ((delegate* unmanaged[Stdcall]<nint, ref PROPERTYKEY, out PROPVARIANT, int>)vtbl[5])(propStore, ref key, out pv);
        }

        /* IAudioClient */
        public static int AudioClientInitialize(
            nint client,
            uint shareMode,
            uint streamFlags,
            long bufferDuration,
            long periodicity,
            ref WAVEFORMATEX format,
            nint sessionGuid)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, long, long, ref WAVEFORMATEX, nint, int>)vtbl[3])(
                client, shareMode, streamFlags, bufferDuration, periodicity, ref format, sessionGuid);
        }

        public static int AudioClientGetBufferSize(nint client, out uint frameCount)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, out uint, int>)vtbl[4])(client, out frameCount);
        }

        public static int AudioClientGetCurrentPadding(nint client, out uint paddingFrames)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, out uint, int>)vtbl[6])(client, out paddingFrames);
        }

        public static int AudioClientStart(nint client)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[10])(client);
        }

        public static int AudioClientStop(nint client)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[11])(client);
        }

        public static int AudioClientReset(nint client)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[12])(client);
        }

        public static int AudioClientSetEventHandle(nint client, nint eventHandle)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, nint, int>)vtbl[13])(client, eventHandle);
        }

        public static int AudioClientGetService(nint client, ref Guid riid, out nint service)
        {
            nint* vtbl = *(nint**)client;
            return ((delegate* unmanaged[Stdcall]<nint, ref Guid, out nint, int>)vtbl[14])(client, ref riid, out service);
        }

        /* IAudioRenderClient */
        public static int RenderClientGetBuffer(nint renderClient, uint numFramesRequested, out nint data)
        {
            nint* vtbl = *(nint**)renderClient;
            return ((delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)vtbl[3])(renderClient, numFramesRequested, out data);
        }

        public static int RenderClientReleaseBuffer(nint renderClient, uint numFramesWritten, uint flags)
        {
            nint* vtbl = *(nint**)renderClient;
            return ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)vtbl[4])(renderClient, numFramesWritten, flags);
        }
    }
}
