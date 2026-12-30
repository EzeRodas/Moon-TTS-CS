# MoonTTS.Infrastructure — Audio Subsystem

> - **Project / Scope:** `MoonTTS.Infrastructure` — Cross-Platform Audio Output, Device Discovery, Virtual Mic & SIMD Volume DSP (`MoonTTS.Infrastructure/Audio/**`)
> - **Target Doc:** `docs/modules/infrastructure/audio.md`
> - **Inbound Consumers:** [Core Speech & Engine](../core/speech-and-engine.md) (`SpeechPipeline`), [Core Managers & Utilities](../core/managers-and-utilities.md) (`HistoryManager`, `SettingsManager`), [CLI](../cli.md) (`PlayCommand`, DI composition), [Avalonia ViewModels](../avalonia/viewmodels.md) (device selection, volume & transport controls)
> - **Outbound Dependencies:** [Domain](../domain.md) (`IAudioPlayer`, `AudioFormat`, `AudioDeviceInfo`, `Result`, `Result<T>`), [Core Managers & Utilities](../core/managers-and-utilities.md) (`AppLogger`), OS audio stacks (Linux PulseAudio/PipeWire CLI + `libc`, Windows WASAPI COM via `ole32.dll`, macOS CoreAudio/AudioToolbox/CoreFoundation frameworks)

---

## 1. Purpose & Boundaries

### Owns
- **OS-specific `IAudioPlayer` factory & implementations**: Selecting and instantiating the platform audio player (`WindowsAudioPlayer`, `MacAudioPlayer`, `LinuxAudioPlayer`) at runtime via `AudioPlayerManager.Create()`.
- **Dual-sink audio playback & live volume control**: Streaming raw PCM (`ReadOnlyMemory<byte>` / `IAsyncEnumerable<ReadOnlyMemory<byte>>`) to independent Primary and Monitor output targets with live volume attenuation, pause/resume, and immediate stop/cancellation.
- **In-place SIMD PCM volume scaling**: Zero-allocation volume scaling across 8-bit, 16-bit (hardware SIMD Q15), 24-bit, and 32-bit PCM buffers via `SimdAudioProcessor`.
- **OS audio device enumeration & endpoint resolution**: Discovering active output devices on Windows (WASAPI `IMMDeviceEnumerator`), Linux (`pactl` / `wpctl`), and macOS (CoreAudio HAL), including default-device sentinel (`"-1"`) and fallback resolution.
- **Linux virtual microphone lifecycle**: Provisioning and detecting the PulseAudio/PipeWire null sink (`Moon-TTS_Sink`) and remapped monitor source (`Moon-TTS_Mic`).
- **Testable Linux backend/process ports**: Isolating CLI process spawning, POSIX signaling, and sink sessions behind `ILinuxAudioBackend`, `ILinuxCommandRunner`, and `IAudioSinkSession`.

### Does NOT Own
- **Domain contracts & value types**: `IAudioPlayer`, `AudioFormat`, `AudioDeviceInfo`, and `Result` / `Result<T>` live in [Domain](../domain.md).
- **TTS synthesis, sentence chunking, or WAV header encoding/decoding**: Owned by [Core Speech & Engine](../core/speech-and-engine.md) (`SpeechPipeline`, `TextSplitter`, `FormatReader`, `WavWriter`) and the out-of-process engine host.
- **Settings persistence, audio history, or soundboard profile management**: Owned by [Core Managers & Utilities](../core/managers-and-utilities.md) (`SettingsManager`, `HistoryManager`, `HotkeyManager`).
- **CLI daemon IPC & playback control pipes**: Owned by [CLI](../cli.md).
- **UI device dropdowns, volume sliders, or transport bindings**: Owned by [Avalonia ViewModels](../avalonia/viewmodels.md).

---

## 2. Key Types, Interfaces & Entry Points

| Type / File | Namespace / Role | Key Entry Points |
|---|---|---|
| [MoonTTS.Infrastructure.csproj](../../../MoonTTS.Infrastructure/MoonTTS.Infrastructure.csproj) | Project configuration (`net10.0`, `IsAotCompatible=true`, `AllowUnsafeBlocks=true`) | References `MoonTTS.Domain`, `MoonTTS.Core`, `MoonTTS.Engine.Protocol`, `Tmds.DBus.Protocol`, `Microsoft.Extensions.DependencyInjection.Abstractions` |
| [AudioPlayerManager](../../../MoonTTS.Infrastructure/Audio/AudioPlayerManager.cs) | `MoonTTS.Infrastructure.Audio` — Runtime OS factory | `Create() : IAudioPlayer` |
| [SimdAudioProcessor](../../../MoonTTS.Infrastructure/Audio/SimdAudioProcessor.cs) | `MoonTTS.Infrastructure.Audio` — Static in-place PCM volume DSP | `ScaleVolumeInPlace(Span<byte>, float, short bitDepth = 16)` |
| [IAudioBackend](../../../MoonTTS.Infrastructure/Audio/IAudioBackend.cs) | `MoonTTS.Infrastructure.Audio` — Platform sink/device adapter contract | `GetAvailableDevices()`, `OpenSinkSession(...)` |
| [DualSinkAudioPlayer](../../../MoonTTS.Infrastructure/Audio/DualSinkAudioPlayer.cs) | `MoonTTS.Infrastructure.Audio` — Shared dual-sink `IAudioPlayer : IDisposable` base class | `ArrayPool<byte>.Shared` scratch buffers, `Volatile` live volumes, concurrent Primary+Monitor writes/drains, per-sink error isolation, session-scoped `finally`, `Dispose()` |
| [WindowsAudioPlayer](../../../MoonTTS.Infrastructure/Audio/WindowsAudioPlayer.cs) | `MoonTTS.Infrastructure.Audio` — `partial` `DualSinkAudioPlayer` adapter over WASAPI COM | Dedicated MTA thread for device enumeration & per-sink `WasapiSinkSession` (`WaitHandle.WaitAny`), `[LibraryImport]` `ole32.dll` |
| [IAudioSinkSession](../../../MoonTTS.Infrastructure/Audio/Linux/IAudioSinkSession.cs) | `MoonTTS.Infrastructure.Audio.Linux` — Single-sink streaming session port (`IDisposable`) | `IsActive`, `WriteAsync(...)`, `CompleteAsync(...)`, `Pause()`, `Resume()` |
| [ILinuxAudioBackend](../../../MoonTTS.Infrastructure/Audio/Linux/ILinuxAudioBackend.cs) | `MoonTTS.Infrastructure.Audio.Linux` — Linux device discovery & sink session factory port | `GetAvailableDevices()`, `OpenSinkSession(string?, AudioFormat)` |
| [ILinuxCommandRunner](../../../MoonTTS.Infrastructure/Audio/Linux/ILinuxCommandRunner.cs) | `MoonTTS.Infrastructure.Audio.Linux` — Linux CLI command & subprocess port | `RunCommand(string, string, int = 1000)`, `StartStreamingSession(string, string)` |
| [LinuxAudioPlayer](../../../MoonTTS.Infrastructure/Audio/Linux/LinuxAudioPlayer.cs) | `MoonTTS.Infrastructure.Audio` — Linux `DualSinkAudioPlayer` adapter over `ILinuxAudioBackend` | `LinuxAudioPlayer(ILinuxAudioBackend? = null)`, `IAudioPlayer` methods |
| [LinuxAudioStreamer](../../../MoonTTS.Infrastructure/Audio/Linux/LinuxAudioStreamer.cs) | `MoonTTS.Infrastructure.Audio.Linux` — `ILinuxAudioBackend` implementation (`ArgumentList`, `pw-play` preferred for numeric WirePlumber IDs) | `GetAvailableDevices()`, `OpenSinkSession(...)`, `StartSinkSession(...)` |
| [LinuxDeviceEnumerator](../../../MoonTTS.Infrastructure/Audio/Linux/LinuxDeviceEnumerator.cs) | `MoonTTS.Infrastructure.Audio.Linux` — `pactl` / `wpctl` sink parser (`LinuxSink` record) | `GetSinks(...)`, `ParsePactlSinks(string)`, `ParseWpctlSinks(string)` |
| [LinuxProcessRunner](../../../MoonTTS.Infrastructure/Audio/Linux/LinuxProcessRunner.cs) | `MoonTTS.Infrastructure.Audio.Linux` — `partial` `ILinuxCommandRunner` singleton (`Instance`), `[LibraryImport]` POSIX signals, `LinuxProcessSinkSession` (512-char stderr drain, 35 ms early-exit check, `ExitCode` inspection) | `RunCommand(...)`, `StartStreamingSession(...)`, `SendPauseSignal(int)`, `SendResumeSignal(int)` |
| [LinuxVirtualMicService](../../../MoonTTS.Infrastructure/Audio/Linux/LinuxVirtualMicService.cs) | `MoonTTS.Infrastructure.Audio.Linux` — PulseAudio/PipeWire virtual mic manager | `SinkName`, `SourceName`, `VirtualDeviceId`, `Exists(...)`, `EnsureCreated(...)` |
| [MacAudioPlayer](../../../MoonTTS.Infrastructure/Audio/MacOS/MacAudioPlayer.cs) | `MoonTTS.Infrastructure.Audio.MacOS` — macOS `DualSinkAudioPlayer` adapter (`MacAudioQueueSinkSession`, 4-buffer zero-copy streaming) | `GetAvailableDevices()`, `SetOutputDevices(...)`, `SetVolume(...)`, `PlayPcmAsync(...)`, `StreamPcmAsync(...)`, `Pause()`, `Resume()`, `Stop()`, `Dispose()` |
| [MacCoreAudioApi](../../../MoonTTS.Infrastructure/Audio/MacOS/MacCoreAudioApi.cs) | `MoonTTS.Infrastructure.Audio` — `[LibraryImport]` + `delegate* unmanaged[Cdecl]` CoreAudio/AudioToolbox/CoreFoundation helpers | `AudioObjectGetPropertyData*`, `AudioQueue*`, `CFStringToString`, `StringToCFString` |

---

## 3. Data & Control Flow

### 3.1 Platform Selection
`AudioPlayerManager.Create()` checks `OperatingSystem.IsWindows()` -> `WindowsAudioPlayer`, `OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()` -> `MacAudioPlayer`, `OperatingSystem.IsLinux()` -> `LinuxAudioPlayer`, and throws `PlatformNotSupportedException` on unsupported platforms.

### 3.2 Linux Dual-Sink Streaming, Fallback, Virtual Mic & Device Discovery
1. **Device Discovery (`LinuxAudioStreamer.GetAvailableDevices`)**:
   - Prepends the system default entry (`DeviceId = "-1"`, `DeviceName = "Default system device"`).
   - Calls `LinuxVirtualMicService.EnsureCreated(_commandRunner)`:
     - `Exists()` probes `pactl list sinks short` for `Moon-TTS_Sink` (case-insensitive), falling back to `wpctl status`.
     - If absent, runs `pactl load-module module-null-sink sink_name=Moon-TTS_Sink sink_properties=device.description="Moon-TTS Virtual Sink"` followed by `pactl load-module module-remap-source master=Moon-TTS_Sink.monitor source_name=Moon-TTS_Mic source_properties=device.description="Moon-TTS Virtual Microphone"`.
     - If `pactl` null-sink creation fails, falls back to `pw-cli create-node adapter { factory.name=support.null-audio-sink node.name="Moon-TTS_Sink" node.description="Moon-TTS Virtual Sink" media.class="Audio/Sink" object.linger=true }`.
     - When `EnsureCreated` succeeds, appends `DeviceId = "Moon-TTS_Sink"` (`"Moon-TTS Virtual Microphone"`).
   - Calls `LinuxDeviceEnumerator.GetSinks(_commandRunner)` and appends sinks not already present by `DeviceId`:
     - First runs `pactl list sinks` (with `LC_ALL=C`, `LANG=C`) and parses `Sink #` blocks for `Name:` (`RealName`) and `Description:` (`DisplayName`).
     - If `pactl` fails or yields 0 sinks, falls back to `wpctl status`, locates the `Sinks:` section (stripping box-drawing characters `│├└─`), stops at the next section header ending in `:`, and extracts numeric node ID + description via source-generated `WpctlSinkLineRegex()`.
2. **Sink Session Opening (`LinuxAudioStreamer.StartSinkSession`)**:
   - Normalizes `null`, whitespace, or `"-1"` to `null` (system default). Clamps `sampleRate >= 8000` and `channels >= 1`, escapes `\` and `"` in target sink names, and maps `AudioFormat.BitDepth` to format flags (`paplay`: `8 -> u8`, `24 -> s24le`, `32 -> s32le`, default `s16le`; `pw-play`: `8 -> u8`, `24 -> s24`, `32 -> s32`, default `s16`).
   - Attempts `paplay --raw --rate={rate} --channels={ch} --latency-msec=50 --format={fmt} [-d "{sink}"] /dev/stdin`.
   - On failure, falls back to `pw-play --raw --rate {rate} --channels {ch} --format {fmt} [--target "{sink}"] -`.
   - Wraps the spawned `Process` and its `StandardInput.BaseStream` in `LinuxProcessSinkSession` (stdin redirected; stdout/stderr not redirected to avoid child pipe stalls).
3. **Dual-Sink Playback (`LinuxAudioPlayer.StreamPcmAsync` / `PlayPcmAsync`)**:
   - `PlayPcmAsync` wraps the single `ReadOnlyMemory<byte>` in a one-element `IAsyncEnumerable` and delegates to `StreamPcmAsync`.
   - Snapshots `_primaryDeviceId` and `_monitorDeviceId`; returns `Result.Success()` immediately if both are disabled. Calls `Stop()` to clear prior sessions, creates a linked `CancellationTokenSource`, and opens Primary and/or Monitor `IAudioSinkSession` instances.
   - Computes frame alignment (`bytesPerSample = max(BitDepth / 8, 1)`, `blockAlign = max(Channels * bytesPerSample, 1)`) and a ~50 ms aligned slice size (`sliceSize = max((bytesPerSecond / 20) / blockAlign * blockAlign, blockAlign)`), allocating one reusable `scratchBuffer`.
   - For each incoming chunk, loops while `remaining >= blockAlign`, trims `bytesToWrite` to a multiple of `blockAlign`, and for each active target: copies the slice into `scratchBuffer`, applies `SimdAudioProcessor.ScaleVolumeInPlace(scratchBuffer.AsSpan(0, bytesToWrite), liveVolume, format.BitDepth)`, and awaits `target.Session.WriteAsync(...)` (kernel pipe backpressure paces delivery).
   - After the stream ends, awaits `CompleteAsync(linkedToken)` on each remaining active target (closes stdin and awaits `process.WaitForExitAsync`).

### 3.3 Windows WASAPI COM Event-Driven Buffer Pumping
1. **Device Discovery (`WindowsAudioPlayer.GetAvailableDevices`)**:
   - Initializes COM (`COINIT_MULTITHREADED`), instantiates `IMMDeviceEnumerator` via `CoCreateInstance`, enumerates active render endpoints (`EDataFlowRender`, `DeviceStateActive`), and reads stable endpoint GUIDs (`IMMDevice::GetId`) and untruncated `PKEY_Device_FriendlyName` strings from `IPropertyStore`. Prepends `"-1"` (`"Default System Device"`).
2. **Endpoint Resolution & Initialization (`OpenTarget` / `ResolveEndpoint`)**:
   - Resolves `null`/whitespace/`"-1"` to default console render endpoint (`GetDefaultAudioEndpoint`). Otherwise tries direct `GetDevice` + `DeviceStateActive` check; falls back to legacy WinMM numeric index or case-insensitive friendly-name match; finally falls back to default console render endpoint if unplugged.
   - Activates `IAudioClient`, constructs `WAVEFORMATEX` (`WAVE_FORMAT_PCM = 1`) from `AudioFormat` (`channels >= 1`, `bitDepth >= 8`, `sampleRate >= 8000`), and calls `IAudioClient::Initialize` in `AUDCLNT_SHAREMODE_SHARED` with a 100 ms buffer (`SharedBufferDuration100Ns = 100 * 10_000`) and flags `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY | EVENTCALLBACK`.
   - If the driver rejects `EVENTCALLBACK`, retries without `EVENTCALLBACK` (polling mode). When event-driven mode succeeds, binds an `AutoResetEvent(false)` via `AudioClientSetEventHandle`. Queries `GetBufferSize`, obtains `IAudioRenderClient`, and calls `AudioClientStart`.
3. **Chunk Pumping & Draining (`StreamPcmAsync` / `WriteChunkToTargetAsync` / `DrainTargetAsync`)**:
   - `PlayPcmAsync` delegates to `StreamPcmAsync`. Both Primary and Monitor targets are opened; chunks are written directly to a single target or concurrently via `Task.WhenAll` when both targets are active.
   - `WriteChunkToTargetAsync` pumps `chunk.Length / blockAlign` frames: under `_processLock`, queries `AudioClientGetCurrentPadding`, computes `availableFrames = BufferFrameCount - padding`, acquires the native render pointer via `RenderClientGetBuffer`, copies PCM directly into `Span<byte>((void*)dataPtr, len)`, scales volume in-place when `target.BitDepth == 16` via `SimdAudioProcessor.ScaleVolumeInPlace` (reading `Volatile.Read` volume), and calls `RenderClientReleaseBuffer`.
   - When the ring buffer is full or `_isPaused` is true, awaits `WaitForBufferSpaceAsync`: non-blocking `ThreadPool.RegisterWaitForSingleObject` on `BufferEvent` with `WaitTimeoutMs = 15` ms, or `Task.Delay(15, token)` in polling fallback.
   - After all chunks are written, `DrainTargetAsync` waits concurrently on all active targets until `AudioClientGetCurrentPadding == 0` (or bounded `maxWaitIterations`, resetting the counter while paused).

### 3.4 macOS CoreAudio AudioQueue Pumping
1. **Device Discovery (`MacAudioPlayer.GetAvailableDevices` / `EnumerateOutputDevices`)**:
   - Prepends `"-1"` (`"Default System Device"`). Queries `kAudioHardwarePropertyDevices` on `kAudioObjectSystemObject`, filters to devices whose output `kAudioDevicePropertyStreamConfiguration` reports `mNumberBuffers > 0 && mBuffers.mNumberChannels > 0`, reads `kAudioDevicePropertyDeviceNameCFString` and `kAudioDevicePropertyDeviceUID`, and assigns 1-based string indices (`"1"`, `"2"`, ...) as `DeviceId`.
2. **Playback (`PlayPcmAsync` / `StreamPcmAsync` / `PlayQueueStreamAsync`)**:
   - `StreamPcmAsync` iterates `pcmChunks` and awaits `PlayPcmAsync(chunk, format, cancellationToken)` sequentially per chunk.
   - `PlayPcmAsync` snapshots devices/volumes, rejects empty buffers, calls `Stop()`, copies `pcmBytes.ToArray()`, resolves CoreAudio UIDs (`ResolveDeviceUid` supports `"-1"`, 1-based index, UID, or name), and runs `PlayQueueStreamAsync` via `Task.WhenAll` for Primary and/or Monitor.
   - `PlayQueueStreamAsync` populates `AudioStreamBasicDescription` (`kAudioFormatLinearPCM`, `kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked`) from `AudioFormat`, roots an `AudioQueueOutputCallback` delegate with `GCHandle.Alloc`, calls `AudioQueueNewOutput`, routes to `kAudioQueueProperty_CurrentDevice` via `CFString` if a UID is specified, sets `kAudioQueueParam_Volume`, allocates one `AudioQueueBuffer`, copies PCM into `mAudioData`, enqueues and starts the queue, and awaits completion of the callback's `TaskCompletionSource<Result>`.
   - `SetVolume` updates live playback immediately via `AudioQueueSetParameter(..., kAudioQueueParam_Volume, ...)` rather than software PCM scaling.

### 3.5 `SimdAudioProcessor` Bit-Depth Paths
`ScaleVolumeInPlace(Span<byte> pcmBytes, float volume, short bitDepth = 16)` exits early if `pcmBytes.IsEmpty` or `|volume - 1.0f| < 0.001f`, clamps `volume` to `[0.0f, 2.0f]`, and dispatches by `bitDepth`:
- **8-bit (`8`)**: Unsigned samples centered at `128`; scalar round & clamp to `[0, 255]`.
- **16-bit (`16`)**: Reinterprets bytes as `Span<short>` via `MemoryMarshal.Cast`. When `Vector.IsHardwareAccelerated` and `samples.Length >= Vector<short>.Count`, converts volume to Q15 fixed-point (`round(vol * 32768)`), widens `Vector<short>` to low/high `Vector<int>`, multiplies and arithmetic-shifts right by 15, clamps to `[short.MinValue, short.MaxValue]`, narrows back to `Vector<short>`, and finishes any remainder with a scalar loop.
- **24-bit (`24`)**: Reads 3-byte signed little-endian samples, sign-extends bit 23 (`0x800000` -> `0xFF000000`), scales and clamps to `[-8388608, 8388607]`, writes 3 LE bytes back.
- **32-bit (`32`)**: Reinterprets bytes as `Span<int>`, scales in `double` precision, clamps to `[int.MinValue, int.MaxValue]`.

---

## 4. Domain & Technical Invariants

- **Dynamic `AudioFormat`**: No player hardcodes sample rate, channel count, or bit depth. `WindowsAudioPlayer` fills `WAVEFORMATEX`, `LinuxAudioStreamer` resolves `paplay`/`pw-play` CLI flags, and `MacAudioPlayer` fills `AudioStreamBasicDescription` from the `AudioFormat` passed per playback call (clamping `SampleRate >= 8000`, `Channels >= 1`, `BitDepth >= 8` where applicable).
- **Frame Alignment**: Both `LinuxAudioPlayer` (`blockAlign = max(Channels * max(BitDepth / 8, 1), 1)`, trimming slices via `bytesToWrite -= bytesToWrite % blockAlign`) and `WindowsAudioPlayer` (`totalFrames = chunk.Length / blockAlign`) ensure partial multi-byte frames are never written to OS buffers or pipes.
- **Zero-Copy / Low-Allocation Streaming**:
  - `WindowsAudioPlayer` copies `ReadOnlyMemory<byte>` slices directly into WASAPI's native `IAudioRenderClient` buffer and applies `SimdAudioProcessor` in-place on that native span (zero managed buffer allocations per chunk).
  - `LinuxAudioPlayer` reuses a single ~50 ms `scratchBuffer` per stream for in-place SIMD scaling before writing to `IAudioSinkSession`.
  - `MacAudioPlayer` deviates from zero-copy by calling `pcmBytes.ToArray()` per `PlayPcmAsync` invocation and marshaling into a freshly allocated `AudioQueueBuffer`.
- **Native AOT Safety**:
  - `WindowsAudioPlayer.LibWasapi` invokes COM interfaces directly through unmanaged `delegate* unmanaged[Stdcall]` vtable pointers with explicit `[StructLayout]` structs (`WAVEFORMATEX`, `PROPERTYKEY`, `PROPVARIANT`) and zero reflection or runtime RCW generation.
  - `LinuxDeviceEnumerator` uses `[GeneratedRegex]` for AOT-compiled WirePlumber output parsing.
  - `MacAudioPlayer` roots native callback delegates with `GCHandle.Alloc` for the lifetime of each `AudioQueue` and pins managed arrays during CoreAudio property reads.
- **In-Place SIMD Scaling**: `SimdAudioProcessor.ScaleVolumeInPlace` mutates caller-provided `Span<byte>` in-place with zero heap allocations and bypasses work entirely at unity gain (`|volume - 1.0f| < 0.001f`).

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

| Subsystem | Synchronization | Pause / Resume | Cancellation & Teardown |
|---|---|---|---|
| **Linux** (`LinuxAudioPlayer`, `LinuxProcessRunner`) | `LinuxAudioPlayer` guards device IDs, volumes, `_activeTargets`, `_playbackCts`, and `_isPaused` with `Lock _sessionLock`. `LinuxProcessSinkSession` guards `_isDisposed` and `Process` access with `Lock _stateLock`. | `Pause()` / `Resume()` iterate active sessions under `_sessionLock` and invoke `libc` `kill(pid, 19)` (`SIGSTOP`) / `kill(pid, 18)` (`SIGCONT`). | `Stop()` cancels `_playbackCts` and disposes all `_activeTargets` (`standardInput.Close()`, `process.Kill(entireProcessTree: true)`, `process.Dispose()`). `StreamPcmAsync` links caller token with `_playbackCts`, disposes session targets in `finally`, and disposes `sessionCts` only after clearing `_playbackCts` if still current. `RunCommand` drains stdout/stderr asynchronously with a timeout `CancellationTokenSource` before `WaitForExit(timeoutMs)` and kills the process tree on timeout. |
| **Windows** (`WindowsAudioPlayer`) | Single `Lock _processLock` protects device IDs, volumes, `_activeTargets`, `_playbackCts`, `_isPaused`, and COM buffer/state calls. Live volumes are read lock-free inside `WriteFramesDirectly` via `Volatile.Read`. | `Pause()` calls `AudioClientStop`; `Resume()` calls `AudioClientStart` and signals `BufferEvent?.Set()`. While paused, `WriteChunkToTargetAsync` treats `availableFrames = 0` and `DrainTargetAsync` resets its iteration counter so drain never times out. | `Stop()` cancels `_playbackCts` (never disposes it—the owning `StreamPcmAsync` disposes `sessionCts` in `finally`) and calls `DisposeTarget` (`AudioClientStop`, `AudioClientReset`, `Release` on `RenderClient` and `AudioClient`, `BufferEvent.Set()` + `Dispose()`). `WaitHandleAsync` uses `ThreadPool.RegisterWaitForSingleObject` with `WaitHandleState` and `Interlocked.Exchange` to race event completion, timeout, and cancellation cleanly without blocking ThreadPool threads. |
| **macOS** (`MacAudioPlayer`) | `Lock _processLock` guards device IDs, volumes, `_primaryQueue`, `_monitorQueue`, and `_playbackCts`. | `Pause()` calls `AudioQueuePause`; `Resume()` calls `AudioQueueStart` on active queue handles. | `Stop()` cancels `_playbackCts`, calls `AudioQueueStop(q, true)` and `AudioQueueDispose(q, true)`, and zeroes handles. `PlayPcmAsync` links caller token, registers `token.Register(() => tcs.TrySetCanceled(token))` in `PlayQueueStreamAsync`, frees the callback `GCHandle` in `finally`, and calls `Stop()` + disposes `sessionCts` in `PlayPcmAsync`'s `finally`. |

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
|---|---|---|
| **Unsupported OS** | `AudioPlayerManager.Create()` on non-Windows/macOS/Linux | Throws `PlatformNotSupportedException`. |
| **Both outputs disabled** | `_primaryDeviceId` and `_monitorDeviceId` both null/empty | `StreamPcmAsync` / `PlayPcmAsync` returns `Result.Success()` without opening devices. |
| **Primary or Monitor fails to open (Windows / Linux)** | `OpenTarget` / `OpenSinkSession` returns failure | Continues with the remaining active sink; returns `Result.Failure(lastOpenError)` only if 0 sinks opened. |
| **Mid-stream sink write failure (Linux)** | `IAudioSinkSession.WriteAsync` returns failure (e.g. broken pipe) | Disposes the failed sink (`per-sink error isolation`) and keeps writing to remaining active sinks; returns `Result.Failure` only when `activeCount == 0`. |
| **Mid-stream write failure (Windows)** | `WriteChunkToTargetAsync` returns failure (`HRESULT < 0` or closed target) | With 1 target, aborts immediately; with 2 targets (`Task.WhenAll`), fails only if `succeeded == 0`. |
| **Drain failure on `CompleteAsync` (Linux)** | `CompleteAsync` returns failure | Tracks `anyCompleteAttempted` / `anyCompleteSucceeded`; returns `Result.Failure` only if all attempted drains failed. |
| **One target fails on macOS** | Either Primary or Monitor `PlayQueueStreamAsync` returns failure (including `AudioQueueEnqueueBuffer` / `AudioQueueStart` non-zero `OSStatus`) | Per-sink error isolation: succeeds if at least one active sink succeeds; returns failure only when all active sinks fail. |
| **Missing Linux audio tools** | `paplay` fails to start -> tries `pw-play`; `pactl` fails -> tries `wpctl` / `pw-cli` | Automatic fallback between PulseAudio and PipeWire tools; returns combined error message if both playback tools fail. `LinuxDeviceEnumerator.GetSinks` returns empty list if both `pactl` and `wpctl` fail (keeping default device entry). |
| **Unplugged / legacy Windows endpoint** | `IMMDeviceEnumerator::GetDevice` fails or state != `DeviceStateActive` | Falls back to legacy numeric index, then case-insensitive friendly name, then system default console render endpoint. |
| **Windows driver rejects `EVENTCALLBACK`** | `IAudioClient::Initialize` returns `HRESULT < 0` with `EVENTCALLBACK` | Automatically retries `Initialize` without `EVENTCALLBACK` and falls back to 15 ms `Task.Delay` polling. |
| **Cancellation (`Stop()` or caller token)** | `OperationCanceledException` caught in `StreamPcmAsync` / `PlayPcmAsync` | Returns `Result.Failure("Playback cancelled")` (macOS: `"Playback cancelled."`) and cleans up OS resources in `finally`. |
| **CLI command timeout (Linux)** | `proc.WaitForExit(timeoutMs)` returns `false` in `LinuxProcessRunner.RunCommand` | Cancels async stream reads, kills entire process tree, returns `Result<string>.Failure`. |

---

## 7. External & OS Dependencies

- **Project / NuGet (`MoonTTS.Infrastructure.csproj`)**:
  - `net10.0`, `IsAotCompatible = true`, `AllowUnsafeBlocks = true`.
  - Project references: `MoonTTS.Domain`, `MoonTTS.Core`, `MoonTTS.Engine.Protocol`.
  - NuGet packages in project (shared with non-audio infrastructure): `Tmds.DBus.Protocol` `0.95.0`, `Microsoft.Extensions.DependencyInjection.Abstractions` `9.0.2`.
- **Linux OS Dependencies**:
  - Playback binaries: `paplay` (PulseAudio / `pipewire-pulse`, preferred) with `pw-play` (PipeWire) fallback.
  - Device enumeration & virtual mic binaries: `pactl` (preferred) with `wpctl` (WirePlumber enumeration/detection) and `pw-cli` (PipeWire null-sink fallback).
  - Native library: `libc` (`kill` P/Invoke for `SIGSTOP` = 19 / `SIGCONT` = 18).
- **Windows OS Dependencies**:
  - `ole32.dll` (`CoInitializeEx`, `CoUninitialize`, `CoCreateInstance`, `CoTaskMemFree`, `PropVariantClear`).
  - WASAPI COM interfaces via vtable dispatch: `IMMDeviceEnumerator`, `IMMDeviceCollection`, `IMMDevice`, `IPropertyStore`, `IAudioClient`, `IAudioRenderClient`.
- **macOS OS Dependencies**:
  - `/System/Library/Frameworks/CoreAudio.framework/CoreAudio` (`AudioObjectGetPropertyDataSize`, `AudioObjectGetPropertyData`).
  - `/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox` (`AudioQueueNewOutput`, `AudioQueueAllocateBuffer`, `AudioQueueEnqueueBuffer`, `AudioQueueStart`, `AudioQueuePause`, `AudioQueueStop`, `AudioQueueDispose`, `AudioQueueSetParameter`, `AudioQueueSetProperty`).
  - `/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation` (`CFStringGetLength`, `CFStringGetCharacters`, `CFStringCreateWithCharacters`, `CFRelease`).

---

## 8. Cross-References & Platform Caveats

- **End-to-End Audio Flow:** See [Speech & Audio Pipeline Architecture](../../architecture/speech-and-audio-pipeline.md) for dual-sink routing, SIMD scaling, and Linux virtual microphone integration.
- **Multi-Bit-Depth Scaling & Format Flags:** `SimdAudioProcessor.ScaleVolumeInPlace` supports 8/16/24/32-bit PCM and is invoked with dynamic `BitDepth` by both `LinuxAudioPlayer` and `WindowsAudioPlayer.WriteFramesDirectly`; `MacAudioPlayer` selects unsigned packed flags for 8-bit PCM and signed packed flags for 16/24/32-bit PCM.
- **Wave 2 Refactors Applied:**
  - All 3 platform players inherit `DualSinkAudioPlayer` (`IAudioPlayer : IDisposable`) with `ArrayPool<byte>.Shared` buffers, `Volatile` live volumes, concurrent Primary+Monitor writes/drains, session-scoped `finally`, and empty-buffer guard in `PlayPcmAsync`.
  - Linux commands migrated to `ProcessStartInfo.ArgumentList`, preferring `pw-play` for numeric WirePlumber IDs, draining 512 chars of stderr, checking 35 ms immediate exit & `ExitCode`, and using `[LibraryImport]` for POSIX `kill`.
  - Windows runs device enumeration and per-sink `WasapiSinkSession` (`WaitHandle.WaitAny` pump) on a dedicated MTA thread with `[LibraryImport]` `ole32.dll` and `OperatingSystem.IsWindows()` guards.
  - macOS uses `[LibraryImport]` + `delegate* unmanaged[Cdecl]`, fixes `AudioBufferList` over-read, and runs a 4-buffer zero-copy `MacAudioQueueSinkSession` stopped/disposed synchronously before `GCHandle.Free`.
  - `LinuxAudioPlayer.cs` and `MacCoreAudioApi.cs` declare namespace `MoonTTS.Infrastructure.Audio`; `LinuxVirtualMicService.VirtualDeviceId = "mtts_mic"` is a retained public constant.
