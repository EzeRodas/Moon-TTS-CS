# MoonTTS.Infrastructure — Background IPC Daemon

> - **Project / Scope:** `MoonTTS.Infrastructure/Daemon` (CLI-only background synthesis daemon, client, and binary IPC DTOs)
> - **Target Doc:** `docs/modules/infrastructure/daemon.md`
> - **Inbound Consumers:** `MoonTTS.CLI` (`PlayCommand`, `StopCommand`, `Daemon/*` — see [cli.md](../cli.md))
> - **Outbound Dependencies:** [domain.md](../domain.md) (`AudioFormat`, `Result`, `ITtsEngineProvider`, `IPathProvider`), [speech-and-engine.md](../core/speech-and-engine.md) (`DictionaryManager`, `SettingsManager`, `TextSplitter`, `WavWriter`), [persistence.md](persistence.md) (`AppJsonContext`, `PlatformPathProvider`)

---

## 1. Purpose & Boundaries

### Owns
- Binary-framed, user-scoped Named Pipe IPC protocol (`DaemonIpcProtocol`, `DaemonOpcode`) for communication between CLI invocations and the long-lived daemon process.
- Control-plane DTOs (`DaemonRequest`, `DaemonResponse`) serialized via AOT source generation (`AppJsonContext`).
- Background server lifecycle (`DaemonServer`): model prewarming, concurrent pipe accept loop, config/dictionary hot-reload checks, serialized engine access, sentence-pipelined raw PCM streaming, active synthesis cancellation, and 5-minute idle auto-shutdown.
- Client transport (`DaemonClient`): daemon probing, opportunistic background process spawning (`mtts daemon run`), streaming synthesis, accumulated WAV synthesis, status queries, active synthesis cancellation, and daemon termination.

### Does NOT Own
- CLI command parsing, user output, or playback control pipe server hosting (`PlaybackControlPipeName` is defined here, but hosted/consumed by CLI commands — see [cli.md](../cli.md)).
- Audio device playback (`IAudioPlayer`) or WAV header parsing.
- Neural TTS inference, engine lifecycle/caching, or model downloads (`ITtsEngineProvider` — see [speech-and-engine.md](../core/speech-and-engine.md)).
- Text normalization rules or sentence-splitting heuristics (`DictionaryManager`, `TextSplitter` — see [speech-and-engine.md](../core/speech-and-engine.md)).
- JSON serialization context definitions or atomic file persistence (`AppJsonContext`, `IConfigurationRepository` — see [persistence.md](persistence.md)).
- Desktop GUI single-instance IPC (the Avalonia app does not use this daemon).

---

## 2. Key Types, Interfaces & Entry Points

| Type | File | Role & Key Members |
| :--- | :--- | :--- |
| `DaemonServer` | [DaemonServer.cs](../../../MoonTTS.Infrastructure/Daemon/DaemonServer.cs) | Hosts the Named Pipe server (`RunAsync`), handles client frames (`HandleClientAsync`), manages synthesis execution and streaming (`HandleSynthesizeAsync`), cancels active jobs (`CancelActiveSynthesis`), and checks disk timestamps (`ReloadConfigIfChanged`). |
| `DaemonClient` | [DaemonClient.cs](../../../MoonTTS.Infrastructure/Daemon/DaemonClient.cs) | Connects to the daemon pipe: `IsRunningAsync`, `EnsureRunningAsync`, `StreamSpeechAsync`, `SynthesizeAsync`, `StopSynthesisAsync`, `KillDaemonAsync`, `GetStatusAsync`. |
| `DaemonIpcProtocol` | [DaemonIpcProtocol.cs](../../../MoonTTS.Infrastructure/Daemon/DTOs/DaemonIpcProtocol.cs) | Static protocol constants (`PipeName`, `PlaybackControlPipeName`, `SanitizePipeUserSegment`, `ActionSynthesize`, `ActionKill`, `ActionStatus`, `ActionStop`, `HeaderSize = 5`, `MaxPayloadSize = 32 * 1024 * 1024`) and framing helpers (`WriteFrameAsync`, `ReadFrameAsync`). |
| `DaemonOpcode` | [DaemonOpcode.cs](../../../MoonTTS.Infrastructure/Daemon/DTOs/DaemonOpcode.cs) | `byte` enum of frame types: `Request = 0x01`, `Response = 0x10`, `AudioChunk = 0x11`, `AudioEnd = 0x12`, `Error = 0x13`. |
| `DaemonRequest` | [DaemonRequest.cs](../../../MoonTTS.Infrastructure/Daemon/DTOs/DaemonRequest.cs) | JSON control request DTO: `Action` (default `"synthesize"`), `Text` (default `""`), `Speed` (`float?`). |
| `DaemonResponse` | [DaemonResponse.cs](../../../MoonTTS.Infrastructure/Daemon/DTOs/DaemonResponse.cs) | JSON control response DTO: `Success` (`bool`), `ErrorMessage` (`string?`), `ActiveModel` (`string?`), `IdleSecondsRemaining` (`int`), `Format` (`AudioFormat?`). |

---

## 3. Data & Control Flow

### Wire Frame Layout & Pipe Names
Every IPC message uses a 5-byte big-endian length-prefixed binary header followed immediately by the payload bytes:

```text
+------------------+----------------------------------+--------------------+
| Byte 0 (1 byte)  | Bytes 1..4 (4 bytes, Big-Endian) | Bytes 5..5+N-1     |
| DaemonOpcode     | Payload Length (int32, 0..32MiB) | Payload (UTF-8/PCM)|
+------------------+----------------------------------+--------------------+
```

- **Daemon pipe name:** `Moon-TTS_Daemon_{SanitizePipeUserSegment(Environment.UserName)}` (`DaemonIpcProtocol.PipeName`).
- **Playback control pipe name:** `Moon-TTS_Playback_{SanitizePipeUserSegment(Environment.UserName)}` (`DaemonIpcProtocol.PlaybackControlPipeName`), declared here for cross-process CLI pause/stop control.
- **Action strings:** `"synthesize"`, `"kill"`, `"status"`, `"stop"`.

### Server Loop (`DaemonServer`)
1. **Startup & prewarm:** `RunAsync` resets `_lastActivityTick` to `Environment.TickCount64`, seeds file timestamps for `settings.json`, `dictionary.json`, and the active model's `EngineConfig` JSON via `CaptureConfigTimestamps()`, and awaits `_engineProvider.GetEngineAsync(cancellationToken)` so the model is resident before accepting connections.
2. **Idle watchdog:** A background task polls every `5000 ms`; when `Environment.TickCount64 - _lastActivityTick >= 300000 ms` (5 minutes), it sets `_stopRequested = true` and exits.
3. **Accept loop:** Repeatedly creates a `NamedPipeServerStream` with `PipeDirection.InOut`, `NamedPipeServerStream.MaxAllowedServerInstances`, `PipeTransmissionMode.Byte`, and `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`. Applies exponential backoff (`50..2000 ms`) with `AppLogger.Warning` on repeated accept errors. Each `WaitForConnectionAsync` uses a 2-second timeout CTS so the loop periodically observes `_stopRequested` and `cancellationToken`. Accepted pipes are dispatched to `Task.Run(() => HandleClientAsync(...))`.
4. **Request dispatch (`HandleClientAsync`):** Reads a single frame, ignores non-`Request` opcodes or null deserialization results, and switches on `request.Action`:
   - `ActionKill` (`"kill"`): calls `CancelActiveSynthesis()`, sets `_stopRequested = true`, replies `Response { Success = true }`.
   - `ActionStop` (`"stop"`): calls `CancelActiveSynthesis()`, replies `Response { Success = true }`.
   - `ActionStatus` (`"status"`): calls `ReloadConfigIfChanged()`, computes elapsed seconds since `_lastActivityTick`, and replies `Response { Success = true, ActiveModel, IdleSecondsRemaining }`.
   - `ActionSynthesize` (`"synthesize"`): delegates to `HandleSynthesizeAsync`.
   - `default` (unknown action): replies with `Response { Success = false, ErrorMessage = "Unknown daemon action: ..." }` without triggering synthesis.
5. **Sentence-pipelined streaming (`HandleSynthesizeAsync`):**
   - Updates `_lastActivityTick`, cancels any previous `_activeSynthesisCts`, and links a fresh CTS for the request.
   - Acquires `_engineLock` (`SemaphoreSlim(1, 1)`), checks `settings.json`, `dictionary.json`, and active `EngineConfig` JSON write timestamps via `ReloadConfigIfChanged()`, switches engine if `CurrentModel != targetModel` (surfacing `SetEngineAsync` failures in `Response`), and validates `engine.IsAvailable`.
   - Writes an initial JSON `Response` frame containing `Success = true`, `Format = engine.OutputFormat`, and `ActiveModel`.
   - Runs `DictionaryManager.ReplaceText` and `TextSplitter.SplitIntoSentences`. For each sentence, iterates `engine.SynthesizeStreamAsync(sentence, request.Speed, linkedToken)` and writes raw PCM frames with `DaemonOpcode.AudioChunk`.
   - On completion, writes an empty `DaemonOpcode.AudioEnd` frame. On non-cancellation exception, writes UTF-8 message bytes with `DaemonOpcode.Error`.

### Client Workflow (`DaemonClient`)
- **Probe (`IsRunningAsync`):** Connects a `NamedPipeClientStream` to `"."` / `PipeName` with default `200 ms` timeout; returns `true` on connect, `false` on any exception.
- **Auto-spawn (`EnsureRunningAsync`):** If not running, starts `Environment.ProcessPath ?? "mtts"` via `ProcessStartInfo.ArgumentList` (`"daemon"`, `"run"`, prefixed by `"<AppContext.BaseDirectory>/mtts.dll"` when launched via `dotnet`), `UseShellExecute = false`, `CreateNoWindow = true`, redirecting and immediately closing stdio streams and disposing `Process`. All client pipes pass `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`. Polls `IsRunningAsync(100)` up to 100 times with `Task.Delay(100)` (~10 s model load window).
- **Stream (`StreamSpeechAsync`):** Connects with a `2000 ms` timeout, sends `ActionSynthesize` JSON inside a `Request` frame, validates the initial `Response` (`Success` and non-null `Format`), and returns `(AudioFormat Format, IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks)`. `ReadStreamChunksAsync` owns and disposes the pipe, yielding `AudioChunk` payloads, terminating on `AudioEnd` / `OperationCanceledException` / `EndOfStreamException` / unexpected opcodes, and throwing `InvalidOperationException` on `Error`.
- **Accumulated WAV (`SynthesizeAsync`):** Consumes `StreamSpeechAsync` into a `MemoryStream` and wraps the PCM bytes with `WavWriter.CreateWav(pcm, format)`.
- **Control (`StopSynthesisAsync`, `KillDaemonAsync`, `GetStatusAsync`):** Each checks `IsRunningAsync()` first, then calls `SendControlRequestAsync` (`2000 ms` connect timeout, single `Request`/`Response` exchange). Note: `StopSynthesisAsync` returns `Result.Success()` when the daemon is not running; `KillDaemonAsync` returns `Result.Failure("Daemon is not running.")`.

---

## 4. Domain & Technical Invariants

- **Binary IPC Framing:** All pipe traffic strictly uses the 5-byte `[opcode][big-endian int32 length]` header via `DaemonIpcProtocol.WriteFrameAsync` and `ReadFrameAsync`. `WriteFrameAsync` flushes after every frame.
- **Payload Size Guard:** `MaxPayloadSize` (`32 * 1024 * 1024` bytes / 32 MiB) is enforced on both write (`payload.Length > MaxPayloadSize`) and read (`payloadLength < 0 || payloadLength > MaxPayloadSize`), throwing `InvalidOperationException` on violation. Zero-length payloads (e.g. `AudioEnd`) return `Array.Empty<byte>()`.
- **No Base64 Audio in JSON:** `DaemonResponse` carries only control metadata and `AudioFormat`. Raw PCM bytes travel exclusively in `DaemonOpcode.AudioChunk` frame payloads.
- **Native AOT Serialization:** All JSON serialization/deserialization uses `AppJsonContext.Default.DaemonRequest` and `AppJsonContext.Default.DaemonResponse` — zero reflection.
- **Dynamic Audio Format:** Sample rate, channels, and bit depth are never hardcoded. The server reads `engine.OutputFormat` per synthesis and returns it in the initial `DaemonResponse`; the client rejects responses where `Format == null`.
- **Memory-Sliced Streaming:** Both server writes and client `IAsyncEnumerable` yields use `ReadOnlyMemory<byte>` end-to-end without intermediate WAV headers on the wire.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Concurrent Pipe Instances:** `DaemonServer` creates pipes with `NamedPipeServerStream.MaxAllowedServerInstances`, allowing control requests (`ActionStop`, `ActionStatus`, `ActionKill`) to arrive concurrently while a synthesis pipe is actively streaming.
- **Serialized Engine Access:** `_engineLock` (`SemaphoreSlim(1, 1)`) guarantees only one `HandleSynthesizeAsync` invocation accesses, reloads, or switches the TTS engine at a time.
- **Superseded Synthesis Cancellation:** `_synthLock` (`System.Threading.Lock`) guards the `_activeSynthesisCts` field. When a new synthesis starts or `CancelActiveSynthesis()` is called (`ActionStop` / `ActionKill`), the existing CTS is cancelled (not disposed by the canceller). Each `HandleSynthesizeAsync` invocation owns and disposes its own linked CTS in `finally`, clearing `_activeSynthesisCts` only if `ReferenceEquals(_activeSynthesisCts, synthCts)` is still true.
- **Idle Auto-Shutdown:** `_lastActivityTick` uses `Environment.TickCount64` with `Interlocked.Exchange` / `Interlocked.Read`. Idle timeout is `TimeSpan.FromMinutes(5)` (300 s), polled every `5 s` by a background watchdog task. Wait loops wake every `2 s` to observe `_stopRequested`.
- **Connection Disposal:** Both `DaemonServer.HandleClientAsync` and `DaemonClient.ReadStreamChunksAsync` / `SendControlRequestAsync` dispose pipe streams via `await using`. On early failure in `StreamSpeechAsync`, the client explicitly disposes the pipe before returning `Result.Failure`.
- **Client Cancellation & Timeouts:** `IsRunningAsync` defaults to `200 ms`; `StreamSpeechAsync` and `SendControlRequestAsync` use a `2000 ms` connect timeout. During streaming, `ct` cancels `ReadFrameAsync` and exits the `IAsyncEnumerable` cleanly (`yield break`).

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| **Oversized or negative frame length** | `length < 0` or `length > MaxPayloadSize` (32 MiB) in `ReadFrameAsync` / `WriteFrameAsync` | Throws `InvalidOperationException`. Server swallows the exception in `HandleClientAsync` and closes the pipe; client surfaces failure in `Result.Failure`. |
| **Unexpected EOF during read** | `ReadExactlyAsync` throws `EndOfStreamException` | Server returns from `HandleClientAsync` and disposes the pipe. Client `ReadStreamChunksAsync` breaks cleanly (`yield break`); `StreamSpeechAsync` header read returns `Result.Failure`. |
| **Client disconnects mid-stream** | `OperationCanceledException` or `IOException` on `WriteFrameAsync` | `OperationCanceledException` is caught and ignored cleanly; non-cancellation exceptions attempt to send `DaemonOpcode.Error` inside a nested `try/catch` so a broken client pipe exits cleanly without faulting the background task. |
| **Daemon not running** | `NamedPipeClientStream.ConnectAsync` times out or throws | `IsRunningAsync` returns `false`. `EnsureRunningAsync` spawns a background daemon process and polls up to ~10 s. `StopSynthesisAsync` succeeds no-op; `KillDaemonAsync` returns `Result.Failure`; `GetStatusAsync` returns `null`. |
| **Engine unavailable / model missing** | `!engine.IsAvailable` in `HandleSynthesizeAsync` | Server writes `Response { Success = false, ErrorMessage = "TTS Model not loaded or downloaded." }` and returns. Client disposes pipe and returns `Result.Failure`. |
| **Missing `AudioFormat` in response** | `response.Format == null` in `StreamSpeechAsync` | Client disposes pipe and returns `Result.Failure("Daemon did not provide dynamic AudioFormat specification.")`. |
| **Synthesis cancelled (`ActionStop` / superseded)** | `linkedToken` triggered via `_activeSynthesisCts.Cancel()` | Waiting calls return immediately; active streaming exits via `OperationCanceledException`, releases `_engineLock`, and disposes its CTS. |
| **Runtime synthesis error** | Non-cancellation `Exception` during text splitting or inference | Server sends `DaemonOpcode.Error` with UTF-8 `ex.Message` using `CancellationToken.None`. Client throws `InvalidOperationException("Daemon streaming error: ...")` inside `ReadStreamChunksAsync` (caught and wrapped in `SynthesizeAsync`). |
| **Control request failure** | Non-`Response` opcode, timeout, or exception in `SendControlRequestAsync` | Returns `null`. `KillDaemonAsync` / `StopSynthesisAsync` map `null` to `Result.Failure`. |

---

## 7. External & OS Dependencies

- **`System.IO.Pipes`:** `NamedPipeServerStream` / `NamedPipeClientStream`. On Linux, .NET maps named pipes to Unix domain sockets in `/tmp`; on Windows, to `\\.\pipe\`.
- **`PipeOptions.CurrentUserOnly`:** Applied on `DaemonServer` to restrict pipe access to the current OS user alongside the per-user pipe name suffix (`Environment.UserName`).
- **`System.Buffers.Binary`:** `BinaryPrimitives.WriteInt32BigEndian` / `ReadInt32BigEndian` for endian-safe frame lengths.
- **`System.Diagnostics.Process`:** Used by `DaemonClient.EnsureRunningAsync` to spawn the background daemon executable (`mtts daemon run`).
- **`System.Text.Json`:** Source-generated serialization via `AppJsonContext` (Native AOT safe).

---

## 8. Notes & Cross-References

- **End-to-End Daemon & CLI Control Flow:** See [Cross-Cutting IPC Architecture](../../architecture/ipc-protocols.md) and [MoonTTS.CLI](../cli.md) for how `PlayCommand`, `PauseCommand`, and `StopCommand` coordinate `DaemonClient` with `PlaybackControlPipeName`.
- **Idle-Reset Semantics:** `_lastActivityTick` (`Environment.TickCount64`) is reset on startup (`RunAsync`) and on every synthesis request (`HandleSynthesizeAsync`). Status probes (`ActionStatus`), stops (`ActionStop`), and kills (`ActionKill`) intentionally do not extend the idle lifetime.
- **Hot-Reload Coverage:** `ReloadConfigIfChanged` detects write-time changes on `settings.json`, `dictionary.json`, and the active model's `EngineConfig` JSON (seeded by `CaptureConfigTimestamps()` and also checked on `ActionStatus`), invoking `SettingsManager.ReloadAppConfig()`.
- **Removed `DaemonOpcode.Cancel`:** The unused `Cancel = 0x02` opcode was removed; active cancellation uses `DaemonOpcode.Request` with `Action = "stop"` (invoked explicitly by `mtts stop` via `DaemonClient.StopSynthesisAsync()`).
- **Watchdog Shutdown:** The idle watchdog catches `OperationCanceledException` cleanly when `RunAsync` cancels `timerCts` on exit.
