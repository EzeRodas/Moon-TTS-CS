# Inter-Process Communication (IPC) Protocols

> **Scope:** All four IPC channels used across Moon-TTS (Host ↔ Engine Worker, CLI ↔ Daemon, CLI Playback Control, Desktop Single-Instance)  
> **Related Specs & Modules:** [Engine IPC Specification (`IPC-engine-model.md`)](../IPC-engine-model.md) · [Implementing Engines Guide](../guides/Implementing-Engines.md) · [MoonTTS.Engine.Protocol](../modules/engine-protocol.md) · [Engine Host](../modules/infrastructure/engine-host.md) · [Daemon](../modules/infrastructure/daemon.md) · [CLI](../modules/cli.md) · [Avalonia Shell](../modules/avalonia/shell-and-services.md)

---

## 1. IPC Channel Matrix

Moon-TTS enforces **binary-framed raw PCM streaming** on both audio-bearing channels (zero Base64 audio inside JSON) and uses lightweight per-user named pipes for control signaling.

| Channel | Transport & Scope | Framing / Wire Format | Audio Transport | Max Payload |
| :--- | :--- | :--- | :--- | :---: |
| **1. Host ↔ Engine Worker** | Child process binary `stdin` / `stdout` (`stderr` → host log) | 8-byte header: `'M' 'T'` (`0x4D 0x54`) + `Opcode` (1B) + `Flags` (1B) + `Length` (uint32 BE) | Raw PCM in `AudioChunk` (`0x21`) | 32 MiB |
| **2. CLI ↔ Background Daemon** | `NamedPipeServerStream` (`Moon-TTS_Daemon_<user>`, `CurrentUserOnly`, `MaxAllowedServerInstances`) | 5-byte header: `Opcode` (1B) + `Length` (int32 BE) | Raw PCM in `AudioChunk` (`0x04`) | 32 MiB |
| **3. CLI Playback Control** | `NamedPipeServerStream` (`Moon-TTS_Playback_<user>`, `CurrentUserOnly`) | Line-delimited UTF-8 text (`"pause"`, `"stop"`) | None (control only) | N/A |
| **4. Desktop Single-Instance** | `NamedPipeServerStream` (`Moon-TTS_SingleInstance_Pipe_<user>`, `CurrentUserOnly`) | Line-delimited UTF-8 text (`"toggle"`) | None (control only) | N/A |

---

## 2. Host ↔ Out-of-Process Engine Worker Protocol

For the complete contributor-facing wire spec and Python reference template, see [`IPC-engine-model.md`](../IPC-engine-model.md).

```mermaid
sequenceDiagram
    autonumber
    participant Host as ExternalTtsEngine / EngineProcess
    participant Worker as EngineWorkerBase (Child Process)

    Host->>Worker: Spawn executable (cwd = engine folder, Win32 Job Object)
    Host->>Worker: 0x10 GetMetadata (15 s timeout)
    Worker-->>Host: 0x11 MetadataResponse (engineId, AudioFormat)
    Host->>Worker: 0x14 LoadModel (modelId, modelDirectory, files - 2 min timeout)
    Worker-->>Host: 0x15 ModelLoaded (or 0xFE Error)

    opt Model missing from voices.json
        Host->>Worker: 0x12 ListVoices (15 s timeout)
        Worker-->>Host: 0x13 VoicesResponse -> atomic voices.json save
    end

    loop Per Sentence (serialized under _exchangeLock)
        Host->>Worker: 0x20 Synthesize (text, voiceId, speed, pitch)
        loop Streaming Audio
            Worker-->>Host: 0x21 AudioChunk (raw PCM bytes)
        end
        alt Normal Completion
            Worker-->>Host: 0x22 EndOfStream
        else Host Cancels Mid-Stream
            Host->>Worker: 0x23 Cancel (no direct reply)
            Worker-->>Host: 0x22 EndOfStream (drained up to 5 s)
        else Worker Failure
            Worker-->>Host: 0xFE Error (code, message)
        end
    end

    Host->>Worker: 0xFF Shutdown (300 ms best-effort) + close stdin
    Worker-->>Host: WaitForIdleAsync() -> exit (2 s timeout, else Kill tree)
```

### Protocol Invariants & Anti-Desync Rules
- **One Exchange at a Time:** `EngineProcess._exchangeLock` (`SemaphoreSlim(1, 1)`) guarantees requests never overlap on `stdin`/`stdout`. `EngineWorkerBase` enforces single-flight safety on the worker side by rejecting overlapping `Synthesize` or `LoadModel` frames with `Error("busy", ...)`.
- **Never Cancel Mid-Frame Read:** `EngineProcess.StreamAsync` awaits `pendingRead.WaitAsync(ct)` instead of passing `ct` into `ReadFrameAsync`, preventing partial-byte stream corruption. On cancellation or abandoned enumeration, `AbortStreamAsync` sends `Cancel` (`0x23`) and drains incoming frames for up to `5 s` until `EndOfStream`, `Error`, or EOF; non-compliant workers are killed immediately.
- **Crash Isolation & Loop Protection:** Worker crashes never crash the host. `ExternalTtsEngine.EnsureWorkerAsync` automatically restarts a dead worker on the next request, capped at `MaxConsecutiveRestarts = 3` within a `15 s` window (resetting once synthesis succeeds). On Windows, `WindowsJobObject` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) ensures workers cannot outlive a crashed host.
- **Stdout Exclusivity:** `EngineWorkerRunner.RunAsync` redirects `Console.SetOut(Console.Error)` before processing frames; `EngineProcess` asynchronously drains worker `stderr` into `AppLogger` as `[engine:<id>]`.

---

## 3. CLI ↔ Background Daemon & Playback Control Protocol

The CLI (`mtts`) eliminates 1–3 s model cold-start latency by delegating synthesis to an optional background daemon (`mtts daemon start` / `mtts daemon run`) over `DaemonIpcProtocol`.

```mermaid
sequenceDiagram
    autonumber
    participant User as Terminal (mtts play / pause / stop)
    participant Play as PlayCommand (CLI)
    participant Client as DaemonClient
    participant Server as DaemonServer (mtts daemon run)
    participant Engine as ITtsEngineProvider / Worker
    participant Player as IAudioPlayer

    Play->>Play: Start PlaybackControlPipeName listener (Moon-TTS_Playback_<user>)
    Play->>Client: IsRunningAsync(150 ms)

    alt Daemon is listening
        Play->>Client: StreamSpeechAsync(text, speed)
        Client->>Server: Request (0x01) action=synthesize, text, speed
        Server->>Server: ReloadConfigIfChanged() (settings.json + dictionary.json)
        Server->>Engine: Ensure model matches AppConfig.ActiveModel
        Server-->>Client: Response (0x03) Success=true, Format=AudioFormat, ActiveModel
        Client-->>Play: (AudioFormat, IAsyncEnumerable<ReadOnlyMemory<byte>>)
        loop Sentence chunks
            Server->>Engine: SynthesizeStreamAsync(sentence, speed)
            Server-->>Client: AudioChunk (0x04) [raw PCM]
            Client-->>Play: yield ReadOnlyMemory<byte>
            Play->>Player: StreamPcmAsync(chunks, Format)
        end
        Server-->>Client: AudioEnd (0x05) [empty]
    else Daemon absent or failed
        Play->>Play: Fall back to local ISpeechPipeline.SpeakAsync
    end

    opt Remote Control from another terminal
        User->>Play: mtts pause (sends "pause" over PlaybackControlPipeName)
        Play->>Player: Pause() / Resume()
        User->>Play: mtts stop (sends "stop" over PlaybackControlPipeName)
        User->>Client: StopSynthesisAsync() (Request action=stop)
        Client->>Server: CancelActiveSynthesis() (Response Success=true)
    end
```

### Daemon Protocol Details
- **Opcodes (`DaemonOpcode`):** `Request` (`0x01`), `Response` (`0x10`), `AudioChunk` (`0x11`), `AudioEnd` (`0x12`), `Error` (`0x13`). *(Legacy unused `Cancel = 0x02` was removed; active cancellation uses `Request` with `Action = "stop"`.)*
- **Control Actions (`DaemonRequest.Action`):** `"synthesize"`, `"status"`, `"stop"`, `"kill"`. Unrecognized actions return `Response { Success = false, ErrorMessage = "Unknown daemon action: ..." }` rather than triggering synthesis.
- **Idle Watchdog:** `DaemonServer` tracks `_lastActivityTick` (`Environment.TickCount64`), updated on startup and on every synthesis request. A background loop checks every `5 s` and sets `_stopRequested = true` after `5 minutes` (`300 s`) of synthesis inactivity.
- **Hot-Reload:** `DaemonServer.RunAsync` seeds timestamps via `CaptureConfigTimestamps()` and `ReloadConfigIfChanged()` checks `settings.json`, `dictionary.json`, and the active model's `EngineConfig` JSON timestamp (also checked on `ActionStatus`); any change triggers `SettingsManager.ReloadAppConfig()` → `_repo.LoadAll()`.
- **Broken Pipe & Accept-Loop Hardening:** If a client disconnects mid-stream, `OperationCanceledException` exits cleanly and any secondary `DaemonOpcode.Error` write is guarded so background handler tasks never fault unobserved. Server accept loops (`DaemonServer`, `SingleInstanceService`, `PlayCommand`) apply exponential backoff (`50..2000 ms`) with logging on repeated pipe errors, and all pipe names sanitize `Environment.UserName` via `DaemonIpcProtocol.SanitizePipeUserSegment`.

---

## 4. Desktop Single-Instance Pipe

Before initializing Avalonia, `MoonTTS.Avalonia/Program.cs` calls `SingleInstanceService.TryNotifyExistingInstance()`:
1. Connects a `NamedPipeClientStream` to `Moon-TTS_SingleInstance_Pipe_<Environment.UserName>` with a `150 ms` timeout.
2. If an instance is listening, writes `"toggle\n"`, flushes, and exits immediately (`< 5 ms`).
3. The running instance's background server loop (`PipeOptions.CurrentUserOnly`) receives `"toggle"` and posts `IWindowService.ShowMainWindow()` to `Dispatcher.UIThread`.
