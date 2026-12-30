# MoonTTS.Infrastructure — Engine Host & Model Downloader

> - **Project / Scope:** `MoonTTS.Infrastructure/Tts/` (out-of-process TTS engine discovery, worker hosting, voice caching, and HTTP model downloading)
> - **Target Doc:** `docs/modules/infrastructure/engine-host.md`
> - **Inbound Consumers:** [Core — Speech & Engine](../core/speech-and-engine.md) (`TtsEngineProvider`, `SpeechPipeline`), [Core — Managers & Utilities](../core/managers-and-utilities.md) (`DownloadManager`, `SettingsManager`), DI composition roots (`MoonTTS.Avalonia`, `MoonTTS.CLI`)
> - **Outbound Dependencies:** [Domain](../domain.md) (`ITtsEngine`, `ITtsEngineFactory`, `IModelRegistry`, `IModelDownloader`, `IPathProvider`, `Result`, `ModelId`, `ModelMetadata`, `EngineDescriptor`, `VoiceInfo`, `AudioFormat`), [Engine Protocol](../engine-protocol.md) (`EngineIpcProtocol`, `EngineOpcode`, `EngineFrame`, `EngineProtocolJsonContext`, manifest/message DTOs), [Infrastructure — Persistence](persistence.md) (`PlatformPathProvider`), [Core — Managers & Utilities](../core/managers-and-utilities.md) (`SettingsManager`, `DownloadManager`, `AppLogger`, `WavWriter`, `EmptyTtsEngine`)

---

## 1. Purpose & Boundaries

### Owns
- **Plugin-style engine discovery (`EngineCatalog`)**: Scans the engines directory for `<engine>/engine.json` manifests, validates schema and executable containment (path traversal and symlink checks), and exposes installed `EngineDescriptor` and `ModelMetadata` records via `IModelRegistry`.
- **Per-engine voice cache (`EngineVoiceStore`)**: Reads and atomically writes per-engine `voices.json` files alongside `engine.json` so model voice lists avoid redundant worker round-trips.
- **Worker process & binary IPC channel ownership (`EngineProcess`, `EngineWorkerException`)**: Spawns out-of-process engine executables, drains stderr into `AppLogger`, attaches Windows workers to a kill-on-close Job Object, enforces single-exchange-at-a-time binary framing over stdin/stdout, handles streaming `Cancel` + anti-desync draining, and terminates unresponsive workers.
- **Generic out-of-process `ITtsEngine` adapter (`ExternalTtsEngine`, `TtsEngineFactory`)**: Bridges any protocol-compliant worker into `ITtsEngine` without engine-specific host code; handles startup handshake (`GetMetadata` → `LoadModel` → voices), dynamic `AudioFormat`, per-`ModelId` voice/speed settings, PCM streaming, WAV synthesis, and crash-loop-protected auto-restart.
- **Resumable model downloader (`HttpModelDownloader`)**: Implements `IModelDownloader` with `HEAD`/`GET` size probing, existing-file skip + optional SHA-256 verification, HTTP `Range` resumption (`206 Partial Content`), `416` reset, transient retry/backoff, truncation detection, path-traversal validation, atomic `.part` → `File.Move` promotion, and 50 ms throttled progress reporting.

### Does NOT Own
- **Engine worker internals & inference runtimes**: Owned by each standalone worker executable ([Kitten](../engines/kitten.md), [Kokoro](../engines/kokoro.md), [MBROLA](../engines/mbrola.md)) and the shared wire/worker contract in [Engine Protocol](../engine-protocol.md).
- **Active engine switching, model lifecycle orchestration, or sentence splitting**: Owned by `TtsEngineProvider` and `SpeechPipeline` in [Core — Speech & Engine](../core/speech-and-engine.md).
- **Model installation state, deletion safety (shared-file checks), or settings persistence**: Owned by `DownloadManager` and `SettingsManager` in [Core — Managers & Utilities](../core/managers-and-utilities.md) and repositories in [Infrastructure — Persistence](persistence.md).
- **Audio playback or device routing**: Owned by `IAudioPlayer` implementations in `MoonTTS.Infrastructure/Audio/`.

---

## 2. Key Types, Interfaces & Entry Points

| Type | Role & Contract | Key Entry Points | Source |
| :--- | :--- | :--- | :--- |
| `EngineCatalog` | `IModelRegistry` implementation; lazily scans and caches `engine.json` manifests with path/symlink validation | `GetAvailableModels()`, `GetEngines()`, `GetModelMetadata(ModelId)`, `FindModel(string)`, `GetEngine(string)`, `Refresh()` | [EngineCatalog.cs](../../../MoonTTS.Infrastructure/Tts/EngineCatalog.cs) |
| `EngineVoiceStore` | Reads and atomically persists per-engine `voices.json` caches next to `engine.json` | `TryGetVoices(EngineDescriptor, string)`, `SaveVoices(EngineDescriptor, string, IReadOnlyList<VoiceInfo>)` | [EngineVoiceStore.cs](../../../MoonTTS.Infrastructure/Tts/EngineVoiceStore.cs) |
| `EngineProcess` | `IDisposable` owner of one worker `Process` and its binary stdin/stdout channel + Windows Job Object | `Start(EngineDescriptor)`, `HasExited`, `RequestAsync(...)`, `RequestJsonAsync<T>(...)`, `StreamAsync(...)`, `Dispose()` | [EngineProcess.cs](../../../MoonTTS.Infrastructure/Tts/EngineProcess.cs) |
| `EngineWorkerException` | Sealed exception for worker `Error` frames (with `Code`), crashes, timeouts, and protocol violations | `Code`, `EngineWorkerException(string, string, Exception?)` | [EngineWorkerException.cs](../../../MoonTTS.Infrastructure/Tts/EngineWorkerException.cs) |
| `ExternalTtsEngine` | `ITtsEngine` adapter backed by `EngineProcess`; dynamic `OutputFormat`, settings-backed voice/speed, auto-restart | `CreateAsync(...)`, `OutputFormat`, `IsAvailable`, `ActiveVoice`, `Speed`, `ListVoices()`, `SynthesizeStreamAsync(...)`, `SynthesizeAsync(...)`, `Dispose()` | [ExternalTtsEngine.cs](../../../MoonTTS.Infrastructure/Tts/ExternalTtsEngine.cs) |
| `TtsEngineFactory` | `ITtsEngineFactory` implementation; validates registry + download state and returns `ExternalTtsEngine` or `EmptyTtsEngine` | `CreateAsync(ModelId, CancellationToken)` | [TtsEngineFactory.cs](../../../MoonTTS.Infrastructure/Tts/TtsEngineFactory.cs) |
| `HttpModelDownloader` | `IModelDownloader` implementation; resumable, retrying, checksum-verifying HTTP downloader | `HttpModelDownloader(HttpClient)`, `DownloadModelAsync(ModelMetadata, string, IProgress<double>?, CancellationToken)` | [HttpModelDownloader.cs](../../../MoonTTS.Infrastructure/Tts/HttpModelDownloader.cs) |

---

## 3. Data & Control Flow

### 3.1 `EngineCatalog` Discovery & Symlink Containment
1. **Directory resolution**: Uses the explicit `enginesDirectory` constructor override when provided; otherwise queries `_pathProvider.GetEnginesDirectory()` (defaulting to `PlatformPathProvider.Default`). Failure logs via `AppLogger.Error` and yields an empty list.
2. **Deterministic scan**: `ScanEngines` enumerates immediate subdirectories ordered by `StringComparer.Ordinal`. Each subdirectory is probed for `engine.json` (`EngineManifest.FileName`).
3. **Manifest validation**: Deserializes via `EngineProtocolJsonContext.Default.EngineManifest`. Rejects manifests with blank `Id`, `Id` containing `ModelId.Separator`, blank `Executable`, null `Models`, or any non-blank model with null `DownloadFiles`. Duplicate engine IDs are skipped (first directory wins).
4. **Executable containment (`TryResolveExecutable`)**:
   - Normalizes `engineDirectory` with a trailing `Path.DirectorySeparatorChar` and resolves `Path.GetFullPath(Path.Combine(engineDirectory, executable))`.
   - Verifies prefix containment using `OrdinalIgnoreCase` on Windows and `Ordinal` on Unix.
   - On Windows, if the resolved path does not exist but `<path>.exe` exists, appends `.exe`.
   - Resolves symlinks via `File.ResolveLinkTarget(path, returnFinalTarget: true)` and re-checks that the final target remains inside `normalizedRoot` (`FileNotFoundException`/`DirectoryNotFoundException` are ignored here because executable existence is enforced at `EngineProcess.Start`).
5. **Model lookup**: `FindModel(query)` trims `query`, attempts an exact case-insensitive match on `ModelId.ToString()` (`<engine>/<model>`), and falls back to an unambiguous case-insensitive match on `ModelId.ModelName` (returning `null` if zero or multiple models match).

### 3.2 `EngineVoiceStore` Read / Write
- **Read (`TryGetVoices`)**: Acquires `_fileLock`, deserializes `<engine.RootDirectory>/voices.json` (`VoiceCatalogFile.FileName`) via `EngineProtocolJsonContext.Default.VoiceCatalogFile`, looks up `modelName`, filters out entries with blank `Id`, and returns `null` if missing or empty.
- **Write (`SaveVoices`)**: Acquires `_fileLock`, loads any existing `VoiceCatalogFile` (preserving other models' entries), sets `catalog.Models[modelName]` (case-insensitive dictionary), serializes to `voices.json.tmp` (`FileMode.Create`, `FileShare.None`), and atomically replaces the target via `File.Move(tempPath, path, overwrite: true)`.

### 3.3 `EngineProcess` Binary Framing & Stream Drain
- **Startup (`Start`)**: Verifies `File.Exists(engine.ExecutablePath)`, launches with `UseShellExecute = false`, `CreateNoWindow = true`, `WorkingDirectory = engine.RootDirectory`, and redirected stdin/stdout/stderr. Subscribes `ErrorDataReceived` → `AppLogger.Info($"engine:{engine.Id}", ...)` and calls `BeginErrorReadLine()`. On Windows, registers the child process in a shared kill-on-close Job Object.
- **Request/Response (`RequestAsync` / `RequestJsonAsync`)**: Acquires `_exchangeLock`, writes `[opcode, payload]` via `EngineIpcProtocol.WriteFrameAsync`, reads one reply frame under a linked timeout token, and validates `expectedOpcode` (converting `EngineOpcode.Error` via `ToWorkerException`).
- **Streaming (`StreamAsync`)**: Acquires `_exchangeLock`, writes the request with `CancellationToken.None`, and loops reading frames with `ReadFrameAsync(CancellationToken.None).WaitAsync(cancellationToken)`. Non-empty `AudioChunk` payloads are yielded; `EndOfStream` completes normally; `Error` throws `EngineWorkerException`; any other opcode kills the worker and throws.
- **Anti-desync drain (`AbortStreamAsync`)**: If `StreamAsync` exits its `try` block before seeing a terminal frame (due to cancellation or consumer `break`/exception), `finally` sends `EngineOpcode.Cancel` and drains frames (starting with any in-flight `pendingRead`) until `null`, `EndOfStream`, or `Error` within `CancelDrainTimeout` (5 s). Any timeout or I/O error triggers `Kill()`.

### 3.4 `ExternalTtsEngine` Lifecycle & Synthesis
1. **Creation (`CreateAsync`)**: Runs `StartWorkerAsync` followed by `LoadVoicesAsync`; on worker/JSON/I/O/`Win32Exception` failure, disposes the instance and returns `Result<ITtsEngine>.Failure`.
2. **Handshake (`StartWorkerAsync`)**:
   - Spawns `EngineProcess.Start(_engine)`.
   - Sends `GetMetadata` → expects `MetadataResponse` (15 s timeout). Validates `metadata.EngineId == _engine.Id` (`Ordinal`) and `AudioFormat` (`SampleRate > 0`, `Channels > 0`, `BitDepth > 0`, `BitDepth % 8 == 0`).
   - Sends `LoadModel` (`ModelId = _model.Id.ModelName`, `ModelDirectory = _settings.GetModelDirectory(_model.Id)`, `Files = _model.DownloadFiles.Keys`) → expects `ModelLoaded` (2 min timeout).
3. **Voice resolution (`LoadVoicesAsync`)**: Reads `EngineVoiceStore.TryGetVoices` first; on cache miss, sends `ListVoices` → `VoicesResponse` (15 s timeout) and persists non-empty results back to `voices.json`.
4. **Synthesis**:
   - `SynthesizeStreamAsync`: Validates non-blank text, `IsAvailable`, and `ResolveVoice()` (configured voice if present in `_voices`, else `_voices[0]`). Serializes `SynthesizeRequest`, obtains a live worker via `EnsureWorkerAsync`, and streams `EngineOpcode.Synthesize` chunks. Resets `_consecutiveRestarts = 0` as soon as a chunk is yielded.
   - `SynthesizeAsync`: Validates text, `IsAvailable` (`InvalidEngineException`), and voice (`InvalidVoiceException`), collects `SynthesizeStreamAsync` into a `MemoryStream`, wraps with `WavWriter.CreateWav(pcm, OutputFormat)`, and catches `EngineWorkerException` into `Result<byte[]>.Failure`.
5. **Auto-restart (`EnsureWorkerAsync`)**: If `_process` is null or `HasExited`, acquires `_workerLock`, enforces crash-loop protection (`MaxConsecutiveRestarts = 3` within `RestartWindowMs = 15_000` ms using `Environment.TickCount64`), disposes the dead `EngineProcess`, and runs `StartWorkerAsync`.

### 3.5 `TtsEngineFactory`
`CreateAsync(ModelId)` short-circuits `modelId.IsUnselected` to `Result.Success(new EmptyTtsEngine())`, then verifies in order: `IModelRegistry.GetModelMetadata`, `IModelRegistry.GetEngine`, and `DownloadManager.IsModelDownloaded`, before delegating to `ExternalTtsEngine.CreateAsync`.

### 3.6 `HttpModelDownloader` Download Pipeline
1. **Pre-flight probe & skip**: For each `(fileName, url)` in `model.DownloadFiles`:
   - Validates `fileName` via `TryResolveSafeDestinationPath` (rejects blank, `\`, rooted paths, and traversal outside `destinationFolder`).
   - Calls `ProbeRemoteLengthAsync`: issues `HEAD` (`ResponseHeadersRead`), falling back to header-only `GET` (`ResponseHeadersRead`) if `HEAD` fails or omits `Content-Length`.
   - If the destination file already exists with `Length > 0`, matches `remoteLength` (when known), and passes `VerifyChecksumAsync` (when `model.FileChecksums` contains the file), it is counted toward `totalDownloaded`/`totalExpectedBytes` and skipped.
2. **Resumable transfer (`DownloadFileWithRetryAsync`)**: Rents one 64 KB buffer from `ArrayPool<byte>.Shared` for the batch. For each remaining file (up to `MaxRetryAttempts = 3`):
   - Inspects `<finalPath>.part`; if non-empty, sends `Range: bytes=<existingPartLength>-`.
   - **HTTP 416 handling**: If the server responds `416 RequestedRangeNotSatisfiable` on a ranged request, deletes `.part`, sets `rangeResetPerformed = true`, decrements `attempt--` (does not consume a retry), and retries once from byte 0.
   - **Streaming & progress**: Opens `.part` with `FileMode.Append` on `206 Partial Content` (or `FileMode.Create` on `200 OK`), streams 64 KB chunks, flushes, and throttles `IProgress<double>.Report` to at most once every 50 ms (`Stopwatch.GetTimestamp()`), clamping to `100.0` rounded to 2 decimal places.
   - **Integrity & atomic promotion**: Rejects truncated responses (`bytesReadThisResponse < response.Content.Headers.ContentLength` or `totalFileBytes < expectedRemoteLength`), verifies SHA-256 via `SHA256.HashDataAsync` when configured, and atomically promotes via `File.Move(tempFilePath, finalFilePath, overwrite: true)`.

---

## 4. Domain & Technical Invariants

- **Binary IPC framing**: All host↔worker communication uses `EngineIpcProtocol` frames over redirected stdin/stdout; PCM audio streams strictly as raw `ReadOnlyMemory<byte>` payloads in `AudioChunk` frames (never Base64 or JSON-wrapped).
- **Zero-reflection AOT JSON**: Every JSON serialization/deserialization in this subsystem uses source-generated `EngineProtocolJsonContext.Default.*` (`EngineManifest`, `VoiceCatalogFile`, `EngineMetadataMessage`, `LoadModelRequest`, `VoicesResponse`, `SynthesizeRequest`, `EngineErrorMessage`).
- **`Result` at boundaries vs `EngineWorkerException` internally**: `EngineProcess` throws `EngineWorkerException` for worker errors, crashes, timeouts, and protocol violations. `ExternalTtsEngine.CreateAsync`, `ExternalTtsEngine.SynthesizeAsync`, `TtsEngineFactory.CreateAsync`, `EngineVoiceStore.SaveVoices`, and `HttpModelDownloader.DownloadModelAsync` convert expected failures into `Result` / `Result<T>`. (`SynthesizeStreamAsync` propagates `EngineWorkerException` to its `IAsyncEnumerable` consumer.)
- **Dynamic path resolution**: `EngineCatalog` resolves the engines root through `IPathProvider.GetEnginesDirectory()` (defaulting to `PlatformPathProvider.Default`), never hardcoding OS paths.
- **Atomic file replacement**: Both `EngineVoiceStore` (`.tmp` → `File.Move(..., overwrite: true)`) and `HttpModelDownloader` (`.part` → `File.Move(..., overwrite: true)`) write to a sibling temp file before atomic move.
- **Path-traversal & symlink containment**: `EngineCatalog.TryResolveExecutable` enforces root-prefix containment on both the lexical full path and the resolved symlink target (`File.ResolveLinkTarget`). `HttpModelDownloader.TryResolveSafeDestinationPath` rejects backslashes, rooted paths, and `..` escapes.
- **Pooled I/O buffers**: `HttpModelDownloader` rents a single `65536`-byte buffer from `ArrayPool<byte>.Shared` per `DownloadModelAsync` call and returns it in `finally`.
- **Dynamic `AudioFormat`**: `ExternalTtsEngine.OutputFormat` is populated exclusively from the worker's `MetadataResponse` (validated for positive sample rate, channel count, and byte-aligned bit depth), never hardcoded.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

| Synchronization Primitive | Owner | Scope & Behavior |
| :--- | :--- | :--- |
| `Lock _cacheLock` | `EngineCatalog` | Guards lazy initialization and swap of `_cachedEngines`. `Refresh()` scans disk outside `_cacheLock` and swaps the reference under the lock; `GetCachedEngines()` scans inside `_cacheLock` on first access. |
| `Lock _fileLock` | `EngineVoiceStore` | Serializes read/modify/write access to `voices.json` within the process. |
| `SemaphoreSlim _exchangeLock (1, 1)` | `EngineProcess` | Enforces the **one-exchange-at-a-time** rule across `RequestAsync` and `StreamAsync` so stdin/stdout frames never interleave. |
| `SemaphoreSlim _workerLock (1, 1)` | `ExternalTtsEngine` | Serializes crash-recovery restarts in `EnsureWorkerAsync` (fast path reads `_process` lock-free when alive). |

- **Streaming cancellation & anti-desync**: `EngineProcess.StreamAsync` never cancels `ReadFrameAsync` mid-frame (which would leave partial bytes in the pipe); instead it awaits `pendingRead.WaitAsync(cancellationToken)`. On cancellation or early exit, `AbortStreamAsync` sends `EngineOpcode.Cancel` and drains up to `CancelDrainTimeout` (5 s) until `EndOfStream`, `Error`, or EOF; failure to comply kills the worker.
- **Request timeouts & cancellation**: `RequestAsync` links caller cancellation with a per-operation timeout (`MetadataTimeout = 15 s`, `LoadModelTimeout = 2 min`, `VoicesTimeout = 15 s`). Either timeout or caller cancellation kills the worker because channel framing state is no longer known.
- **Stderr reader**: `Process.BeginErrorReadLine()` drains stderr asynchronously on a thread-pool callback so verbose workers cannot deadlock on a full OS pipe buffer.
- **Graceful shutdown & disposal**: `EngineProcess.Dispose()` is idempotent, sends a best-effort `EngineOpcode.Shutdown` frame (300 ms timeout), closes stdin (`_input.Dispose()`), waits up to `ShutdownTimeout` (2 s) for process exit, and falls back to `_process.Kill(entireProcessTree: true)` before disposing `_process` and `_exchangeLock`. On Windows, `WindowsJobObject` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) ensures child workers terminate even if the host crashes hard.
- **`HttpModelDownloader` cancellation & retries**: `OperationCanceledException` during probing or streaming leaves `.part` on disk so subsequent runs resume via `Range`. Transient HTTP statuses (`429`, `>= 500`), `HttpRequestException`, and `IOException` retry up to `MaxRetryAttempts = 3` with quadratic backoff `500 * attempt * attempt` ms (500 ms, 2000 ms). `416` resets `.part` once without decrementing remaining attempts; per-file `reportedForThisFile` tracking rolls back progress whenever a `416` reset or non-resuming `200 OK` restarts from byte 0.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior & Recovery |
| :--- | :--- | :--- |
| Invalid/corrupt `engine.json` or missing fields | `JsonException`, `IOException`, null/blank `Id`/`Executable`/`Models`/`DownloadFiles`, or `Id` containing `ModelId.Separator` | Logged via `AppLogger.Warning`/`Error`; folder is skipped so other engines remain discoverable. |
| Duplicate engine ID | Another scanned directory already registered the same `EngineDescriptor.Id` | Logged as warning; duplicate folder skipped (ordinal-first wins). |
| Executable path traversal or symlink escape | `TryResolveExecutable` prefix check fails on path or `File.ResolveLinkTarget` final target | Logged as warning; engine skipped. |
| Missing worker executable at startup | `!File.Exists(engine.ExecutablePath)` in `EngineProcess.Start` | Throws `EngineWorkerException`; `ExternalTtsEngine.CreateAsync` returns `Result.Failure`. |
| Worker `Error` frame | `frame.Opcode == EngineOpcode.Error` | Deserialized into `EngineWorkerException(message, error.Code)` (falls back to generic message if JSON is unreadable). |
| Worker metadata mismatch or invalid PCM format | `metadata.EngineId != _engine.Id` or non-positive/non-byte-aligned `AudioFormat` | Throws `EngineWorkerException`; worker process is disposed; `CreateAsync` fails. |
| Worker timeout or unexpected opcode | `timeoutCts` fires or opcode != `expectedOpcode` | Worker is killed (`entireProcessTree: true`); `EngineWorkerException` thrown. |
| Worker crash between requests | `_process.HasExited` detected in `EnsureWorkerAsync` | Auto-restarts under `_workerLock` up to 3 times per 15 s window; resets counter once a synthesis chunk succeeds. Exceeding limit throws `EngineWorkerException`. |
| Unreadable/corrupt `voices.json` | `IOException`/`UnauthorizedAccessException`/`JsonException` in `EngineVoiceStore.Load` | Logs to `Console.Error`, treats cache as empty; `ExternalTtsEngine` queries `ListVoices` and regenerates the file. |
| `voices.json` write failure | `IOException`/`UnauthorizedAccessException` in `SaveVoices` | Best-effort deletes `.tmp` file and returns `Result.Failure` (`ExternalTtsEngine` logs to `Console.Error` and still returns the in-memory voices). |
| Manifest download path traversal | `TryResolveSafeDestinationPath` rejects `\`, rooted path, or `..` escape | `DownloadModelAsync` immediately returns `Result.Failure` before any network I/O. |
| HTTP `416 RequestedRangeNotSatisfiable` | Server rejects `Range` offset on existing `.part` | Deletes `.part`, resets once (`rangeResetPerformed = true`) without burning a retry attempt, restarts from byte 0. |
| Transient HTTP (`429`, `5xx`) or network/I/O error | `IsTransientStatus`, `HttpRequestException`, `IOException` | Retries up to 3 attempts with `500 * attempt^2` ms delay; `.part` kept for `Range` resume. |
| Non-transient HTTP `4xx` | `400..499` (non-429, or 416 after reset) | Deletes `.part` file and returns `Result.Failure`. |
| Truncated download stream or SHA-256 mismatch | Received bytes < response `Content-Length` or probed length, or `VerifyChecksumAsync` returns `false` | Deletes `.part` file and immediately returns `Result.Failure` (no retry). |
| Download cancellation | `OperationCanceledException` | Keeps `.part` on disk for future `Range` resume; returns `Result.Failure("Model download was canceled.")`. |

---

## 7. External & OS Dependencies

- **`System.Net.Http.HttpClient`**: Injected into `HttpModelDownloader` to share connection pools; uses `HttpCompletionOption.ResponseHeadersRead`, `HEAD`/`GET`, and `RangeHeaderValue`.
- **`System.Diagnostics.Process`**: Used by `EngineProcess` for child worker spawning, redirected binary stdin/stdout streams, async stderr reading, and `Kill(entireProcessTree: true)`.
- **Win32 `kernel32.dll` Job Objects (Windows only)**: `EngineProcess.WindowsJobObject` P/Invokes `CreateJobObjectW`, `SetInformationJobObject` (`JobObjectExtendedLimitInformation = 9`, `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000`), `AssignProcessToJobObject`, and `CloseHandle` so worker processes cannot outlive a crashed host.
- **Windows `.exe` resolution & case sensitivity**: `EngineCatalog.TryResolveExecutable` appends `.exe` fallback on Windows; both `EngineCatalog` and `HttpModelDownloader` switch path-prefix comparison between `OrdinalIgnoreCase` (Windows) and `Ordinal` (Linux/macOS).
- **`MoonTTS.Engine.Protocol`**: Shared AOT-safe binary framing (`EngineIpcProtocol`), opcodes (`EngineOpcode`), and source-generated JSON context (`EngineProtocolJsonContext`).
- **Filesystem**: Requires read access to `<data>/Moon-TTS/engines/<Name>/`, execute permission on the worker binary, write/rename permission in the engine folder for `voices.json.tmp` → `voices.json`, and write/rename permission in the model destination folder for `<file>.part` → `<file>`.

---

## 8. Cross-References & Architecture Notes

- **End-to-End Flows:** See [Cross-Cutting IPC Architecture](../../architecture/ipc-protocols.md) (engine worker protocol & crash recovery) and [Native AOT, Persistence & Model Lifecycle](../../architecture/native-aot-and-persistence.md) (catalog discovery, resumable download, hot-swap, and safe deletion).
- **Logging Sink Note:** `EngineVoiceStore.Load` and `ExternalTtsEngine.LoadVoicesAsync` write non-fatal voice-cache warnings to `Console.Error.WriteLine`, whereas all other classes in `MoonTTS.Infrastructure/Tts/` log via `AppLogger`.
- **Download Verification Boundary:** `DownloadManager.IsModelDownloaded` checks file presence (not full SHA-256 recomputation on every UI refresh), while `HttpModelDownloader` verifies optional `FileChecksums` on download completion and before skipping existing files. Leftover `.part` files are retained on cancellation to allow `Range` resumption.
- **Engine Disposal Coordination:** `TtsEngineProvider` disposes superseded `ExternalTtsEngine` instances asynchronously via `DisposeEngineOffThread` after switching `_currentEngine`; `ExternalTtsEngine` recovers from crashes up to `MaxConsecutiveRestarts = 3` within 15 s before surfacing failure to callers.
