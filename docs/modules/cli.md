# MoonTTS.CLI

> **Project / Scope:** `MoonTTS.CLI` (Native AOT executable `mtts`, `net10.0`) — 28 source/project files
> **Target Doc:** `docs/modules/cli.md`
> **Inbound Consumers:** Terminal users, shell scripts, and the daemon auto-spawn flow (invoking hidden `mtts daemon run`); `InternalsVisibleTo` exposes internals to `MoonTTS.Tests`
> **Outbound Dependencies:** [domain.md](domain.md), [core/speech-and-engine.md](core/speech-and-engine.md), [core/managers-and-utilities.md](core/managers-and-utilities.md), [infrastructure/audio.md](infrastructure/audio.md), [infrastructure/daemon.md](infrastructure/daemon.md), [infrastructure/engine-host.md](infrastructure/engine-host.md), [infrastructure/persistence.md](infrastructure/persistence.md)

---

## 1. Purpose & Boundaries

### Owns
- Native AOT command-line entry point (`mtts`) and DI container wiring for CLI invocations ([`MoonTTS.CLI/Program.cs`](../../MoonTTS.CLI/Program.cs)).
- Hierarchical `System.CommandLine` command tree for playback, model management, voice selection, audio output configuration, Linux virtual microphone management, and background daemon lifecycle.
- Cross-process CLI playback control over the `DaemonIpcProtocol.PlaybackControlPipeName` named pipe (`pause` and `stop` commands).
- Responsive, zero-dependency terminal UI rendering (colored status lines, auto-shrinking tables with card-view fallback, progress bar, confirmation prompt) in [`MoonTTS.CLI/Utilities/Terminal.cs`](../../MoonTTS.CLI/Utilities/Terminal.cs).
- Audio device lookup helper (`DeviceFinder`) matching by ID, exact name, or name substring.

### Does NOT Own
- Domain entities, value objects, `Result`/`Result<T>`, or core interfaces — owned by [domain.md](domain.md).
- Speech synthesis pipeline, engine provider/caching, settings/download/history/dictionary managers, or WAV encoding — owned by [core/speech-and-engine.md](core/speech-and-engine.md) and [core/managers-and-utilities.md](core/managers-and-utilities.md).
- Platform audio playback backends and Linux virtual microphone creation (`LinuxVirtualMicService`) — owned by [infrastructure/audio.md](infrastructure/audio.md).
- Background daemon IPC server/client and binary framing (`DaemonIpcProtocol`) — owned by [infrastructure/daemon.md](infrastructure/daemon.md).
- TTS engine host/factory (`TtsEngineFactory`) and JSON/file persistence (`JsonConfigurationRepository`, `EngineCatalog`, `EngineVoiceStore`, `PlatformPathProvider`) — owned by [infrastructure/engine-host.md](infrastructure/engine-host.md) and [infrastructure/persistence.md](infrastructure/persistence.md).

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Type / Role | Command Verb, Arguments & Options |
|---|---|---|
| [`MoonTTS.CLI/MoonTTS.CLI.csproj`](../../MoonTTS.CLI/MoonTTS.CLI.csproj) | Project manifest (`Exe`, `net10.0`, `AssemblyName=mtts`, `PublishAot=true`, `InvariantGlobalization=false`, `StackTraceSupport=true`) | References `System.CommandLine` `2.0.12`, `Microsoft.Extensions.DependencyInjection` `9.0.2`, `InternalsVisibleTo("MoonTTS.Tests")` |
| [`MoonTTS.CLI/Program.cs`](../../MoonTTS.CLI/Program.cs) | `Program` (`Main`, `ConfigureServices`, `BuildRootCommand`) | Root command `mtts` with branches: `play`, `pause`, `stop`, `model`, `voice`, `output`, `mic` (Linux only), `daemon` |
| [`MoonTTS.CLI/Utilities/Terminal.cs`](../../MoonTTS.CLI/Utilities/Terminal.cs) | `Terminal` (`Info`, `Success`, `Warning`, `Error`, `Muted`, `Table`, `RenderProgressBar`, `Confirm`) | Terminal UI utility (not a command) |
| [`MoonTTS.CLI/Commands/Playback/PlayCommand.cs`](../../MoonTTS.CLI/Commands/Playback/PlayCommand.cs) | `PlayCommand` (`Build`, `ExecuteAsync`, `ListenForControlCommandsAsync`) | `mtts play <text>` — options: `-v`/`--volume <int?>`, `-p`/`--primary-volume <int?>`, `-m`/`--monitor-volume <int?>`, `-s`/`--speed <float?>`, `-o`/`--output <string?>` |
| [`MoonTTS.CLI/Commands/Playback/PauseCommand.cs`](../../MoonTTS.CLI/Commands/Playback/PauseCommand.cs) | `PauseCommand` (`Build`, `SendPauseAsync`) | `mtts pause` (no args/options) |
| [`MoonTTS.CLI/Commands/Playback/StopCommand.cs`](../../MoonTTS.CLI/Commands/Playback/StopCommand.cs) | `StopCommand` (`Build`, `SendStopAsync`) | `mtts stop` (no args/options) |
| [`MoonTTS.CLI/Commands/Models/ListModelsCommand.cs`](../../MoonTTS.CLI/Commands/Models/ListModelsCommand.cs) | `ListModelsCommand` (`Build`) | `mtts model list` |
| [`MoonTTS.CLI/Commands/Models/SetModelCommand.cs`](../../MoonTTS.CLI/Commands/Models/SetModelCommand.cs) | `SetModelCommand` (`Build`) | `mtts model set <model>` |
| [`MoonTTS.CLI/Commands/Models/DownloadModelCommand.cs`](../../MoonTTS.CLI/Commands/Models/DownloadModelCommand.cs) | `DownloadModelCommand` (`Build`) | `mtts model download <model>` |
| [`MoonTTS.CLI/Commands/Models/DeleteModelCommand.cs`](../../MoonTTS.CLI/Commands/Models/DeleteModelCommand.cs) | `DeleteModelCommand` (`Build`) | `mtts model delete <model>` — option: `-s`/`--skip` (`bool`) |
| [`MoonTTS.CLI/Commands/Voices/ListVoicesCommand.cs`](../../MoonTTS.CLI/Commands/Voices/ListVoicesCommand.cs) | `ListVoicesCommand` (`Build`) | `mtts voice list [filter]` (`ZeroOrOne`) |
| [`MoonTTS.CLI/Commands/Voices/SetVoiceCommand.cs`](../../MoonTTS.CLI/Commands/Voices/SetVoiceCommand.cs) | `SetVoiceCommand` (`Build`) | `mtts voice set <voice>` |
| [`MoonTTS.CLI/Commands/Output/DeviceFinder.cs`](../../MoonTTS.CLI/Commands/Output/DeviceFinder.cs) | `DeviceFinder` (`internal static`, `FindDevice`) | Shared lookup helper (not a command): ID → exact name → name substring (case-insensitive) |
| [`MoonTTS.CLI/Commands/Output/ListOutputsCommand.cs`](../../MoonTTS.CLI/Commands/Output/ListOutputsCommand.cs) | `ListOutputsCommand` (`Build`) | `mtts output list` |
| [`MoonTTS.CLI/Commands/Output/VirtualMicCreateCommand.cs`](../../MoonTTS.CLI/Commands/Output/VirtualMicCreateCommand.cs) | `VirtualMicCreateCommand` (`Build`) | `mtts mic create` (Linux only) |
| [`MoonTTS.CLI/Commands/Output/VirtualMicStatusCommand.cs`](../../MoonTTS.CLI/Commands/Output/VirtualMicStatusCommand.cs) | `VirtualMicStatusCommand` (`Build`) | `mtts mic status` (Linux only) |
| [`MoonTTS.CLI/Commands/Output/Main/SetMainOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Main/SetMainOutputCommand.cs) | `SetMainOutputCommand` (`Build`) | `mtts output main set <device>` |
| [`MoonTTS.CLI/Commands/Output/Main/EnableMainOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Main/EnableMainOutputCommand.cs) | `EnableMainOutputCommand` (`Build`) | `mtts output main enable` |
| [`MoonTTS.CLI/Commands/Output/Main/DisableMainOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Main/DisableMainOutputCommand.cs) | `DisableMainOutputCommand` (`Build`) | `mtts output main disable` |
| [`MoonTTS.CLI/Commands/Output/Main/SetMainVolumeCommand.cs`](../../MoonTTS.CLI/Commands/Output/Main/SetMainVolumeCommand.cs) | `SetMainVolumeCommand` (`Build`) | `mtts output main vol [level]` (`ZeroOrOne`; omits to display current volume, clamps to `0..100`) |
| [`MoonTTS.CLI/Commands/Output/Monitor/SetMonitorOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Monitor/SetMonitorOutputCommand.cs) | `SetMonitorOutputCommand` (`Build`) | `mtts output monitor set <device>` |
| [`MoonTTS.CLI/Commands/Output/Monitor/EnableMonitorOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Monitor/EnableMonitorOutputCommand.cs) | `EnableMonitorOutputCommand` (`Build`) | `mtts output monitor enable` |
| [`MoonTTS.CLI/Commands/Output/Monitor/DisableMonitorOutputCommand.cs`](../../MoonTTS.CLI/Commands/Output/Monitor/DisableMonitorOutputCommand.cs) | `DisableMonitorOutputCommand` (`Build`) | `mtts output monitor disable` |
| [`MoonTTS.CLI/Commands/Output/Monitor/SetMonitorVolumeCommand.cs`](../../MoonTTS.CLI/Commands/Output/Monitor/SetMonitorVolumeCommand.cs) | `SetMonitorVolumeCommand` (`Build`) | `mtts output monitor vol [level]` (`ZeroOrOne`; omits to display current volume, clamps to `0..100`) |
| [`MoonTTS.CLI/Commands/Daemon/DaemonStartCommand.cs`](../../MoonTTS.CLI/Commands/Daemon/DaemonStartCommand.cs) | `DaemonStartCommand` (`Build`) | `mtts daemon start` |
| [`MoonTTS.CLI/Commands/Daemon/DaemonKillCommand.cs`](../../MoonTTS.CLI/Commands/Daemon/DaemonKillCommand.cs) | `DaemonKillCommand` (`Build`) | `mtts daemon kill` |
| [`MoonTTS.CLI/Commands/Daemon/DaemonStatusCommand.cs`](../../MoonTTS.CLI/Commands/Daemon/DaemonStatusCommand.cs) | `DaemonStatusCommand` (`Build`) | `mtts daemon status` |
| [`MoonTTS.CLI/Commands/Daemon/DaemonRunCommand.cs`](../../MoonTTS.CLI/Commands/Daemon/DaemonRunCommand.cs) | `DaemonRunCommand` (`Build`) | `mtts daemon run` (`Hidden = true`; internal background daemon loop) |

---

## 3. Data & Control Flow

### DI Setup & Command Tree
1. `Program.Main` creates a `ServiceCollection`, registers singletons via `ConfigureServices`, builds the `ServiceProvider`, and eagerly resolves `IConfigurationRepository` so `JsonConfigurationRepository` loads configuration on startup.
2. `ConfigureServices` registers: `IAudioPlayer` (via `AudioPlayerManager.Create()`), `IPathProvider`, `IConfigurationRepository`, `SettingsManager`, `IModelRegistry` (`EngineCatalog`), `EngineVoiceStore`, `IModelDownloader` (`HttpModelDownloader`), `DownloadManager`, `HistoryManager`, `DictionaryManager`, a configured `HttpClient` (`ConnectTimeout = 15s`, `PooledConnectionLifetime = 2m`, `Timeout = InfiniteTimeSpan`), `DaemonClient`, `DaemonServer`, `ITtsEngineFactory`, `ITtsEngineProvider`, and `ISpeechPipeline`.
3. `BuildRootCommand` assembles the `System.CommandLine` tree (`play`, `pause`, `stop`, `model`, `voice`, `output` with `main`/`monitor` sub-branches, Linux-guarded `mic`, and `daemon`).
4. `rootCommand.Parse(args).InvokeAsync()` dispatches the matched command action and returns its exit code.

### `PlayCommand` (Daemon-First vs. Local Fallback & Control Pipe)
1. Resolves `primaryVol` and `monitorVol` by falling back to `-v`/`--volume` when `-p`/`-m` are omitted.
2. Links a `playbackCts` to the parser's `cancellationToken` and creates a separate `controlStopCts`.
3. Spawns `ListenForControlCommandsAsync` on a background `Task`, hosting a `NamedPipeServerStream` on `DaemonIpcProtocol.PlaybackControlPipeName` (`PipeDirection.In`, `MaxAllowedServerInstances`, `PipeTransmissionMode.Byte`, `Asynchronous | CurrentUserOnly`).
4. Checks `await daemonClient.IsRunningAsync(150)`.
   - **Daemon path:** calls `daemonClient.StreamSpeechAsync(text, speed, playbackCts.Token)`. On success, reads `(format, chunks)`, applies primary/monitor device IDs and volumes from `SettingsManager` (overridden by CLI flags), wraps `chunks` in a local `CaptureAndStream` async iterator that writes `chunk.Span` to a `MemoryStream` while yielding `ReadOnlyMemory<byte>` to `audioPlayer.StreamPcmAsync`. If `-o`/`--output` is set and PCM bytes were captured, encodes WAV via `WavWriter.CreateWav` and writes it with `File.WriteAllBytesAsync`. Prints duration from `format.GetDuration((int)pcmAccumulator.Length)`.
   - **Local fallback:** sets `usingPipeline = true` and invokes `pipeline.SpeakAsync(text, options, playbackCts.Token)` with `SpeechOptions` (`Speed`, `PrimaryVolume`, `MonitorVolume`, `ExportPath`).
5. On `finally`, cancels `controlStopCts` and awaits `controlListenerTask`.

### `PauseCommand` & `StopCommand`
- **`PauseCommand`:** connects as a `NamedPipeClientStream` to `.` / `DaemonIpcProtocol.PlaybackControlPipeName` with a `200ms` timeout, writes `"pause"` via `StreamWriter.WriteLineAsync`, and flushes. The listener toggles `pipeline.Pause()`/`Resume()` when `usingPipeline` is true, or flips a local `isPaused` flag calling `audioPlayer.Pause()`/`Resume()` for daemon playback.
- **`StopCommand`:** attempts the same `200ms` pipe connect and sends `"stop"`, which stops `pipeline` or `audioPlayer` and cancels `playbackCts`. Independently checks `daemonClient.IsRunningAsync(150)` and calls `daemonClient.StopSynthesisAsync(ct)`. Succeeds (`0`) if either stopped playback or daemon synthesis.

### Model, Voice, Output & Virtual Mic Commands
- **Models:** `ListModelsCommand` reads `DownloadManager.GetAvailableModels()` and `IsModelDownloaded` and renders a 7-column table. `SetModelCommand` validates model existence via `IModelRegistry.FindModel`, ensures it is downloaded, then calls `ITtsEngineProvider.SwitchModelAsync`. `DownloadModelCommand` streams download progress via `Progress<double>` into `Terminal.RenderProgressBar`. `DeleteModelCommand` prompts via `Terminal.Confirm` (unless `-s`/`--skip` is passed), switches active model to `ModelId.Unselected` if deleting the active model, and calls `DownloadManager.DeleteModel`.
- **Voices:** `ListVoicesCommand` obtains the active engine via `ITtsEngineProvider.GetEngineAsync`, verifies `engine.IsAvailable`, optionally filters by ID/name/language (case-insensitive), and renders a 4-column table. `SetVoiceCommand` resolves the voice ID case-insensitively and assigns `engine.ActiveVoice`.
- **Outputs:** `ListOutputsCommand` queries `IAudioPlayer.GetAvailableDevices()` and annotates each row as `main`, `monitor`, `main, monitor`, or `-`. `SetMainOutputCommand`/`SetMonitorOutputCommand` resolve the target via `DeviceFinder.FindDevice` and persist via `SettingsManager.SaveAppConfig`. Enable/disable commands toggle `EnablePrimaryPlayback`/`EnableMonitorPlayback`. Volume commands clamp input to `0..100` when supplied, or print the current value when omitted.
- **Virtual Mic (Linux only):** `VirtualMicCreateCommand` checks `LinuxVirtualMicService.Exists()` (returning `1` if already active) and calls `LinuxVirtualMicService.EnsureCreated()`. `VirtualMicStatusCommand` prints active/inactive status.
- **Daemon:** `DaemonStartCommand` checks `IsRunningAsync()`, calls `EnsureRunningAsync()`, and re-checks `IsRunningAsync()`. `DaemonKillCommand` calls `KillDaemonAsync`. `DaemonStatusCommand` displays `RUNNING`, active model, and remaining idle time (`Xm Ys`), or warns `STOPPED`. `DaemonRunCommand` (hidden) runs `DaemonServer.RunAsync`.

### `Terminal` Responsive Rendering
- Queries `Console.WindowWidth` when `!Console.IsOutputRedirected && Console.WindowWidth > 20`, falling back to `120`.
- Computes natural column widths, then iteratively shrinks the widest column (down to `max(header.Length, 6)`) until total width fits `termWidth`.
- If `termWidth < 50` or columns still overflow, delegates to `RenderCardView` (vertical bullet/key-value layout).
- Highlights `ACTIVE`, `Yes`, and strings containing `Enabled` in green; `No` and `Disabled` in red.

---

## 4. Domain & Technical Invariants

- **Native AOT & zero reflection:** Compiled with `<PublishAot>true</PublishAot>` using `System.CommandLine` `2.0.12` imperative API (`Command`, `Argument<T>`, `Option<T>`, `SetAction`) with no reflection-based command discovery.
- **`Result` / `Result<T>` handling:** Commands inspect `IsSuccess` / `IsFailure` on `DaemonClient`, `DownloadManager`, `ITtsEngineProvider`, `IAudioPlayer`, and `SettingsManager` calls rather than catching business exceptions.
- **Dynamic `AudioFormat`:** `PlayCommand` receives `AudioFormat` from `DaemonClient.StreamSpeechAsync`, passes it to `audioPlayer.StreamPcmAsync`, `WavWriter.CreateWav`, and `format.GetDuration(...)` without hardcoding sample rates.
- **`ReadOnlyMemory<byte>` streaming:** Daemon PCM chunks are streamed directly as `ReadOnlyMemory<byte>` via `CaptureAndStream` and written using `chunk.Span`.
- **`PlaybackControlPipeName` protocol:** Line-delimited plain-text commands (`"pause"`, `"stop"`, matched case-insensitively) over a `CurrentUserOnly` byte-mode named pipe; client connect timeout is `200ms`.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Ctrl+C / CancellationToken:** `System.CommandLine` passes a `CancellationToken` to every async `SetAction`. `PlayCommand` links it with `playbackCts` so either Ctrl+C or a remote `"stop"` cancels daemon streaming, `StreamPcmAsync`, `WriteAllBytesAsync`, or `pipeline.SpeakAsync`.
- **Background control pipe listener:** `PlayCommand` runs `ListenForControlCommandsAsync` concurrently until `controlStopCts` is cancelled in the `finally` block; `controlListenerTask` is awaited with a catch-all to ignore shutdown races.
- **Daemon spawning:** `DaemonStartCommand` delegates background process launching to `DaemonClient.EnsureRunningAsync()`, which invokes the hidden `mtts daemon run` command in a separate process.
- **Disposal:** `Program.Main` disposes `ServiceProvider` (`using var`). `PlayCommand` disposes `playbackCts`, `controlStopCts`, `pcmAccumulator`, and each `NamedPipeServerStream` (`await using`). `PauseCommand` and `StopCommand` dispose `NamedPipeClientStream` and `StreamWriter` (`await using`).

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
|---|---|---|
| Unknown model (`set`, `download`, `delete`) | `modelRegistry.FindModel(modelInput) == null` | Prints error + valid model list; returns exit code `1`. |
| Uninstalled model on `model set` | `!downloadManager.IsModelDownloaded(model.Id)` | Prints error + `mtts model download <id>` hint; returns `1`. |
| Model already downloaded / not downloaded | `downloadManager.IsModelDownloaded(modelId)` | Prints warning; returns `0`. |
| No loaded model on `voice list`/`set` | `!engine.IsAvailable` | Prints error (and `model set`/`list` hint on `list`); returns `1`. |
| Unknown voice on `voice set` | `targetVoice == null` | Prints error + `mtts voice list` hint; returns `1`. |
| Daemon absent on `play` | `IsRunningAsync(150)` false or `StreamSpeechAsync` fails | Silently falls back to local `ISpeechPipeline.SpeakAsync`. |
| Daemon absent on `daemon status` | `client.GetStatusAsync` returns `null` | Prints warning `STOPPED`; returns `0`. |
| Daemon start/kill failure | `res.IsFailure` or post-start `IsRunningAsync()` false | Prints error/warning; returns `1`. |
| Unknown audio device (`main`/`monitor set`) | `DeviceFinder.FindDevice` returns `null` | Prints error + `mtts output list` hint; returns `1`. |
| Device enumeration / settings save failure | `devicesResult.IsFailure` / `saveResult.IsFailure` | Prints error message; returns `1`. |
| Out-of-range volume (`main`/`monitor vol`) | `level.Value` outside `0..100` | Clamped via `Math.Clamp(level.Value, 0, 100)`; saved and returns `0`. |
| No active `mtts play` pipe listener (`pause`/`stop`) | `NamedPipeClientStream.ConnectAsync(200)` throws | `pause` warns and returns `1`; `stop` still attempts `daemonClient.StopSynthesisAsync`, returning `0` if that succeeds or `1` otherwise. |
| Transient control pipe error in `play` | Exception in `ListenForControlCommandsAsync` | Swallowed to keep active audio playback alive. |
| Playback cancelled (`OperationCanceledException`) | Ctrl+C or `"stop"` command | Prints `"Playback stopped."`; returns `0`. |
| Virtual mic already exists / not active (Linux) | `LinuxVirtualMicService.Exists()` | `create` prints a warning and returns `1` (or prints success and returns `0` after creating); `status` warns and returns `1`. |

---

## 7. External & OS Dependencies

- **`System.CommandLine` (`2.0.12`):** Command parsing, option/argument binding, help generation, and async invocation.
- **`Microsoft.Extensions.DependencyInjection` (`9.0.2`):** Singleton service registration and resolution.
- **`System.IO.Pipes`:** `NamedPipeServerStream` / `NamedPipeClientStream` (`CurrentUserOnly`, async byte-mode) for `PlaybackControlPipeName`.
- **Console / ANSI:** `Console.ForegroundColor`, `Console.ResetColor`, `Console.IsOutputRedirected`, `Console.WindowWidth`, `\r` carriage-return progress bar updates, and `Console.ReadLine` confirmations.
- **OS Guard:** `OperatingSystem.IsLinux()` conditionally registers the `mic` command branch (`VirtualMicCreateCommand`, `VirtualMicStatusCommand`).

---

## 8. Cross-References & Implementation Notes

- **End-to-End CLI & Daemon Flows:** See [Cross-Cutting IPC Architecture](../architecture/ipc-protocols.md) and [Background IPC Daemon](infrastructure/daemon.md) for the full `mtts play` / `pause` / `stop` ↔ `DaemonClient` / `DaemonServer` / `PlaybackControlPipeName` sequence.
- **Verified Save & Command Handling:** All primary/monitor output configuration commands (`enable`, `disable`, `set`, `vol`) inspect `settingsManager.SaveAppConfig(config)` and return exit code `1` on failure. `DisableMainOutputCommand` reports `"Disables the primary audio output."`.
- **Pause Toggle Note:** On the daemon streaming path inside `PlayCommand.ListenForControlCommandsAsync`, the local `isPaused` toggle mirrors `IAudioPlayer.Pause()` / `Resume()` (both of which are idempotent across Linux, Windows, and macOS players).
