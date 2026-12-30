# MoonTTS.Core — Speech & Engine Orchestration

> - **Project / Scope:** `MoonTTS.Core` (Speech pipeline, engine provider, null-object engine, text splitting, and RIFF/WAVE header utilities)
> - **Target Doc:** `docs/modules/core/speech-and-engine.md`
> - **Inbound Consumers:** [`MoonTTS.Avalonia` ViewModels](../avalonia/viewmodels.md), [`MoonTTS.CLI`](../cli.md), [`DaemonServer`](../infrastructure/daemon.md), [`HotkeyManager` & `HistoryManager`](managers-and-utilities.md)
> - **Outbound Dependencies:** [`MoonTTS.Domain`](../domain.md), [`MoonTTS.Core` Managers & Utilities](managers-and-utilities.md), [`IAudioPlayer`](../infrastructure/audio.md), [`ITtsEngineFactory` / `IModelRegistry`](../infrastructure/engine-host.md)

---

## 1. Purpose & Boundaries

### Owns
- Unified speech synthesis, queueing, streaming playback, history cache replay, WAV export, and pre-rendered WAV file playback lifecycle (`SpeechPipeline`).
- Single source of truth for active playback state (`IsSpeaking`, `IsPaused`, `PlaybackStateChanged`) and session-scoped `Pause` / `Resume` / `Stop` coordination.
- Lazy loading, serialized model switching, validation, volatile publication, and off-thread disposal of the active `ITtsEngine` (`TtsEngineProvider`).
- Null-object `ITtsEngine` fallback (`EmptyTtsEngine`) when no model is selected or engine loading fails.
- Language-agnostic, AOT-safe sentence boundary detection and clause chunking (`TextSplitter`).
- Dynamic RIFF/WAVE header inspection (`FormatReader`) and single-pass 44-byte RIFF/WAVE header encoding (`WavWriter`).

### Does NOT Own
- Domain entities, value objects (`ModelId`, `AudioFormat`, `SpeechOptions`, `SpeechResult`), `Result` types, or service interfaces — see [`MoonTTS.Domain`](../domain.md).
- Settings persistence, dictionary compilation, history storage/pruning, hotkey bindings, profiles, model downloads, path resolution, or file logging — see [Managers & Utilities](managers-and-utilities.md).
- OS audio sink enumeration, dual-sink playback processes, or SIMD volume scaling — see [Infrastructure: Audio](../infrastructure/audio.md).
- Engine worker process hosting, binary IPC framing, or model registry discovery — see [Infrastructure: Engine Host](../infrastructure/engine-host.md).
- Background daemon IPC server/client transport — see [Infrastructure: Daemon](../infrastructure/daemon.md).
- UI state presentation or CLI command dispatch — see [Avalonia ViewModels](../avalonia/viewmodels.md) and [CLI](../cli.md).

---

## 2. Key Types, Interfaces & Entry Points

| Type / File | Role & Key Entry Points |
| --- | --- |
| [`MoonTTS.Core.csproj`](../../../MoonTTS.Core/MoonTTS.Core.csproj) | `net10.0` AOT-compatible class library (`<IsAotCompatible>true</IsAotCompatible>`), references `MoonTTS.Domain`, exposes internals to `MoonTTS.Tests`. |
| [`SpeechPipeline`](../../../MoonTTS.Core/Services/SpeechPipeline.cs) | Implements `ISpeechPipeline`. Entry points: `SpeakAsync(string, CancellationToken)`, `SpeakAsync(string, SpeechOptions, CancellationToken)`, `PlayWavFileAsync`, `PlayWavFileWithInfoAsync`, `Pause`, `Resume`, `Stop`; state: `IsSpeaking`, `IsPaused`, `PlaybackStateChanged`. |
| [`TtsEngineProvider`](../../../MoonTTS.Core/Services/TtsEngineProvider.cs) | Implements `ITtsEngineProvider`, `IDisposable`. Entry points: `CurrentEngine`, `CurrentModel`, `GetEngineAsync`, `SetEngineAsync`, `SwitchModelAsync`, `ReloadFromSettingsAsync`, `Dispose`; event: `OnEngineChanged`. |
| [`EmptyTtsEngine`](../../../MoonTTS.Core/Helpers/EmptyTtsEngine.cs) | Null-object `ITtsEngine` (`IsAvailable == false`, placeholder `24000 Hz / 1 ch / 16-bit` `OutputFormat`, empty voice list, empty stream). |
| [`TextSplitter`](../../../MoonTTS.Core/Utilities/TextSplitter.cs) | `static partial` AOT-compiled sentence splitter. Entry point: `SplitIntoSentences(string) : List<string>`. |
| [`FormatReader`](../../../MoonTTS.Core/Utilities/FormatReader.cs) | RIFF/WAVE subchunk reader. Entry points: `GetFormatFromWavHeader(byte[])`, `GetFormatFromWavHeader(ReadOnlySpan<byte>)`, `TryGetDataChunk(ReadOnlySpan<byte>, out int, out int)`, `TryReadWavMetadata(Stream, out AudioFormat, out long, out long)`. |
| [`WavWriter`](../../../MoonTTS.Core/Utilities/WavWriter.cs) | `static` 44-byte RIFF/WAVE header writer (`HeaderSize = 44`). Entry points: `CreateWav(ReadOnlySpan<byte>, AudioFormat)`, `WriteWavHeader(Span<byte>, int, AudioFormat)`. |

---

## 3. Data & Control Flow

### 3.1 `SpeechPipeline.SpeakAsync`
1. **Pre-flight Validation:** Rejects empty/whitespace `rawText` and unselected `AppConfig.ActiveModel` (`NoModelSelectedMessage`) before requesting an engine. Resolves `engine = await _engineProvider.GetEngineAsync(ct)` and rejects if `!engine.IsAvailable`.
2. **Optional Speech Queueing:** When `options.EnablePlayback && config.QueueSpeech`, the caller waits on `_queueLock` (`SemaphoreSlim(1, 1)`) using a token linked to `cancellationToken` and the current `_queueCts.Token`. When queueing is disabled (or `options.EnablePlayback == false`, e.g., hotkey pre-rendering), the new session cancels any active session immediately.
3. **Session Activation & Voice Override:** Under `_sessionLock`, creates `sessionCts` linked to `cancellationToken` and `_queueCts.Token`, stores `_activeCts = sessionCts`, sets `IsSpeaking = true`, `IsPaused = false`, and raises `PlaybackStateChanged` outside the lock. If `options.Voice` is non-empty and differs from `engine.ActiveVoice`, temporarily overrides `engine.ActiveVoice` (restored in `finally`).
4. **Preprocessing & History Cache Replay:** Applies `DictionaryManager.ReplaceText(rawText)` when `options.ApplyDictionary` is true, snapshots `ActiveModel` and `engine.ActiveVoice` before synthesis for history lookup/insert, and resolves `effectiveSpeed = options.Speed ?? engine.Speed`. For interactive playback with history enabled and no export path (`EnablePlayback && RecordHistory && ExportPath is null/whitespace`), queries `HistoryManager.FindMatchingEntry(rawText, processedText, snapshotModel, snapshotVoice, effectiveSpeed)`. On a match with a valid `GetEntryWavPath`, replays the cached WAV via `PlayWavCoreAsync` (streaming 64 KiB frame-aligned chunks via `FormatReader.TryReadWavMetadata` + `StreamPcmAsync`) without invoking the TTS engine; if `GetEntryWavPath` fails, it falls through to fresh synthesis.
5. **Chunked Producer / Consumer Streaming:**
   - Splits `processedText` via `TextSplitter.SplitIntoSentences`.
   - Captures `format = engine.OutputFormat`. Determines `needHistory = options.RecordHistory && config.SaveHistory`, `needExport = !string.IsNullOrWhiteSpace(options.ExportPath)`, and `needWavCapture = needHistory || needExport`.
   - If `options.EnablePlayback`, configures `_audioPlayer.SetOutputDevices` (using `EnablePrimaryPlayback` / `EnableMonitorPlayback` guards) and `_audioPlayer.SetVolume` (applying `options.PrimaryVolume ?? config.PrimaryVolume` and `options.MonitorVolume ?? config.MonitorVolume`).
   - Creates a bounded `Channel<ReadOnlyMemory<byte>>` (`Capacity = 2`, `SingleWriter = true`, `SingleReader = true`) and starts `producerTask = Task.Run(..., sessionToken)` iterating sentences and streaming `engine.SynthesizeStreamAsync(sentence, options.Speed, sessionToken)`, recording `firstChunkLatency` on the first yielded chunk.
   - If `needWavCapture`, allocates a `MemoryStream` and pre-writes 44 zeroed bytes (`WavWriter.HeaderSize`) via `stackalloc`.
   - When `options.EnablePlayback` is true, passes `ReadAndCaptureStream()` (which accumulates `totalPcmBytes` and writes `chunk.Span` to `pcmAccumulator`) to `_audioPlayer.StreamPcmAsync`. If the player returns early while `!producerTask.IsCompleted`, drains the remaining channel items so the producer cannot deadlock. When `options.EnablePlayback` is false (pre-rendering), drains the channel directly without invoking `_audioPlayer`.
   - Awaits `producerTask` to surface any synthesis error.
6. **In-Place WAV Finalization, History & Atomic Export:** If `pcmAccumulator != null && totalPcmBytes > 0`, seeks to offset `0`, writes the 44-byte RIFF header in place via `WavWriter.WriteWavHeader`, and slices `pcmAccumulator.GetBuffer().AsMemory(0, (int)pcmAccumulator.Length)` without copying. Persists to `HistoryManager.AddEntry` when `needHistory` is true, and writes via `AtomicFileWriter.WriteAtomicAsync` when `needExport` is true.

### 3.2 Pre-Rendered WAV Playback (`PlayWavFileAsync` / `PlayWavFileWithInfoAsync`)
- Validates `File.Exists(wavPath)` and short-circuits with `Success((TimeSpan.Zero, 0))` if both `EnablePrimaryPlayback` and `EnableMonitorPlayback` are false.
- Acquires `_sessionLock`, cancels any active session (does not wait on `_queueLock`), registers `sessionCts`, sets `IsSpeaking = true`, `IsPaused = false`, and fires `PlaybackStateChanged`.
- `PlayWavCoreAsync` opens the file as a stream, parses `AudioFormat` and payload bounds via `FormatReader.TryReadWavMetadata`, configures output devices/volumes from `AppConfig`, and streams 64 KiB frame-aligned chunks via `_audioPlayer.StreamPcmAsync`.

### 3.3 `TtsEngineProvider` Engine Lifecycle & Switching
- **`GetEngineAsync`:** Double-checked locking over `_currentEngine` (`volatile`) and `_loadLock` (`SemaphoreSlim(1, 1)`). Lazily loads `SettingsManager.CurrentAppConfig.ActiveModel` on first call; returns `EmptyEngine` if loading fails while leaving `_currentEngine` null so subsequent calls retry.
- **`SwitchModelAsync`:** When `!modelId.IsUnselected`, validates that `_modelRegistry?.GetModelMetadata(modelId)` exists and `_downloadManager?.IsModelDownloaded(modelId)` is true. Calls `SetEngineAsync(modelId)` and only persists `config.ActiveModel = modelId` via `SettingsManager.SaveAppConfig` after engine activation succeeds.
- **`SetEngineAsync` / `SetEngineLockedAsync`:** Creates the candidate via `ITtsEngineFactory.CreateAsync` under `_loadLock`, rejects and disposes unavailable candidates for non-unselected models, swaps `_currentEngine` and `CurrentModel`, releases `_loadLock`, disposes the previous engine off-thread (`Task.Run`), and invokes `OnEngineChanged`.
- **`ReloadFromSettingsAsync`:** Delegates to `SetEngineAsync(_settingsManager.CurrentAppConfig.ActiveModel, ct)`.

### 3.4 `TextSplitter` Heuristics
1. Normalizes trimmed text by collapsing `\s+` to a single space.
2. Scans with `CandidateBoundaryRegex` for three boundary classes:
   - `global` (`[。！？；।؟؛]+`): unconditional split.
   - `strong` (`[!?]+` before optional closing quotes/brackets + whitespace): splits when the next letter (`FindFirstLetter`, skipping punctuation and stopping on digits) is absent or non-lowercase.
   - `period` (`\.+` before optional closing quotes/brackets + whitespace): splits unless protected by `IsProtectedPeriodBoundary`:
     1. Lowercase continuation letter after the period.
     2. Multi-dot ellipsis (`..`) with remaining text after the match.
     3. Single-letter initials or dotted acronyms (`SingleInitialOrAcronymRegex`: `(?:^|[^\p{L}])\p{L}\.$`).
     4. Short title/honorific signature (`TitleSignatureShortRegex`: `\b\p{Lu}\p{Ll}{1,2}\.$`, e.g., `Dr.`, `Sr.`, `Mme.`).
     5. Long title signature (`TitleSignatureLongRegex`: `\b\p{Lu}\p{Ll}{3}\.$`, e.g., `Prof.`) when `upToDot.Length < TitleLongWindowCutoff` (`40`).
3. **Short-Segment Merging (`MergeShortSegments`):** Joins raw segments with `' '` until `buffer.Length >= MinChunkLength` (`25`). A trailing fragment `< 25` chars is merged into the last emitted segment if combined length `<= 140`.
4. **Long-Clause Splitting (`SplitLongClause`):** Segments exceeding `MaxSentenceLength` (`100`) are split on the earliest delimiter in `[", ", "; ", " — ", " – ", "、", "，"]` where both sides are `>= MinClauseLength` (`30`). If no delimiter qualifies and remaining length exceeds `MaxHardChunkLength` (`180`), falls back to the last space before `start + 100` (if `> start + 30`), else hard-cuts at `start + 180`.

### 3.5 `FormatReader` & `WavWriter`
- **`FormatReader`:** Validates the 12-byte `RIFF`/`WAVE` signature, then walks subchunks from offset `12`, advancing by `8 + chunkSize + (chunkSize & 1u)` (RIFF 2-byte word alignment) with overflow/bounds guards.
  - `GetFormatFromWavHeader` locates `"fmt "`, requires `chunkSize >= 16`, reads little-endian `channels` (+2), `sampleRate` (+4), and `bitDepth` (+14), and returns `DefaultFormat` (`24000 Hz / 1 ch / 16-bit`) if missing, truncated, or non-positive.
  - `TryGetDataChunk` locates `"data"` and outputs `dataOffset` and buffer-clamped `dataLength`.
- **`WavWriter`:** Writes a standard 44-byte little-endian PCM RIFF/WAVE header (`AudioFormat = 1`, `Subchunk1Size = 16`, `Channels`, `SampleRate`, `BytesPerSecond`, `FrameSize`, `BitDepth`, `data` size) directly into a caller-provided `Span<byte>`, enabling zero-copy header backfilling in `SpeechPipeline`.

---

## 4. Domain & Technical Invariants

- **Result Pattern at Service Boundaries:** `SpeechPipeline` and `TtsEngineProvider` return `Result` / `Result<T>` for expected operational failures (empty text, unselected model, missing files, cancellation, playback/factory errors) instead of throwing business exceptions.
- **Native AOT Compatibility:** `MoonTTS.Core.csproj` enables `<IsAotCompatible>true</IsAotCompatible>`. All five regexes in `TextSplitter` use `[GeneratedRegex]` source generation; `FormatReader` and `WavWriter` use `BinaryPrimitives` and UTF-8 string literals (`"RIFF"u8`, `"WAVE"u8`, `"fmt "u8`, `"data"u8`) with zero reflection.
- **Dynamic Audio Geometry:** `SpeechPipeline` queries `engine.OutputFormat` for live synthesis and `FormatReader.GetFormatFromWavHeader` + `TryGetDataChunk` for WAV playback; all PCM transport uses `ReadOnlyMemory<byte>`. Hardcoded `24000 Hz / 1 ch / 16-bit` appears only in two explicit, documented fallbacks: `FormatReader.DefaultFormat` (invalid/malformed WAV headers) and `EmptyTtsEngine.OutputFormat` (inert placeholder when no engine is loaded).
- **Null-Object Engine Guarantee:** `TtsEngineProvider.CurrentEngine` never returns `null`; callers always receive a valid `ITtsEngine` (`EmptyTtsEngine` singleton when unloaded), preventing null-reference checks across ViewModels and services.
- **Atomic File Export:** `SpeechPipeline` writes exported WAVs to a unique `.tmp` sibling file, flushes, and atomically replaces the target via `File.Move(..., overwrite: true)`.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

### `SpeechPipeline`
| Primitive / Field | Purpose & Ownership Rules |
| --- | --- |
| `_sessionLock` (`System.Threading.Lock`) | Guards `_activeCts`, `_queueCts`, `IsSpeaking`, and `IsPaused`. Never held across `await`, `_audioPlayer` calls, or `PlaybackStateChanged?.Invoke()`. |
| `_queueLock` (`SemaphoreSlim(1, 1)`) | Serializes concurrent `SpeakAsync` sessions when `options.EnablePlayback && config.QueueSpeech`. Released in `finally` only if `queueAcquired` is true. |
| `_activeCts` (`CancellationTokenSource?`) | Points to the currently executing session's CTS. Previous sessions are **cancelled only** on interruption; each session owns and disposes its own `sessionCts` in `finally`. |
| `_queueCts` (`CancellationTokenSource`) | Linked into both queued wait tokens and active session tokens. `Stop()` swaps in a fresh `CancellationTokenSource`, then cancels and disposes the old one outside `_sessionLock` to flush all queued and active work. |
| `Channel<ReadOnlyMemory<byte>>` | Bounded capacity `2` (`SingleWriter = true`, `SingleReader = true`) per synthesis session. On `StreamPcmAsync` failure, `sessionCts.Cancel()` + `await producerTask` prevents producer deadlock; on early player return, the consumer drains remaining items. |

- **Queue-Wait CTS & Epoch Safety:** When `useQueue` is enabled, `SpeakAsync` captures `capturedQueueCts = _queueCts` and creates its linked `waitCts` *inside* `_sessionLock` while `_queueCts` is guaranteed alive. `Stop()` cancels `oldQueueCts` *before* `activeCtsToCancel` so releasing `_queueLock` cannot wake a stale waiter first, and `SpeakAsync` re-verifies `ReferenceEquals(capturedQueueCts, _queueCts)` inside `_sessionLock` after waking up from `_queueLock.WaitAsync`, immediately releasing `_queueLock` and returning `CancelledMessage` if `Stop()` rotated the queue epoch.
- **Session-Scoped `StopPlayerIfSessionActive`:** Catch blocks check `ReferenceEquals(_activeCts, sessionCts)` under `_sessionLock` before calling `_audioPlayer.Stop()`, preventing an interrupted older session from terminating a newer session's audio.
- **Re-entrancy Prevention:** `PlaybackStateChanged` is always invoked outside `_sessionLock`, and `_audioPlayer.Pause()` / `Resume()` / `Stop()` are called outside `_sessionLock`.
- **Non-Playback Pre-rendering:** `SpeakAsync` with `EnablePlayback = false` sets `useQueue = false`, intentionally cancelling `_activeCts` so pre-rendering does not contend with active engine synthesis.
- **Session-Safe Voice Override Restoration:** `SpeakAsync` restores `engine.ActiveVoice = previousVoice` in `finally` only when `_activeCts == null || ReferenceEquals(_activeCts, sessionCts)` (verified inside `_sessionLock`), preventing an interrupted session from clobbering an incoming session's voice override.

### `TtsEngineProvider`
| Primitive / Field | Purpose & Ownership Rules |
| --- | --- |
| `_loadLock` (`SemaphoreSlim(1, 1)`) | Serializes `GetEngineAsync` (slow path) and `SetEngineAsync` so concurrent callers never spawn duplicate engine workers. |
| `_currentEngine` (`volatile ITtsEngine?`) | Published atomically after candidate validation; read lock-free by `CurrentEngine` and `GetEngineAsync` fast path. |
| `DisposeEngineOffThread` | Disposes superseded engines via `Task.Run` after releasing `_loadLock` so UI/daemon callers do not block on worker process shutdown. Ignores `null` and `EmptyEngine`. |
| `OnEngineChanged` | Invoked strictly after releasing `_loadLock`. |
| `Dispose()` | Guarded by `_disposed` (non-interlocked), synchronously disposes active non-empty engine and `_loadLock`. |

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior & Recovery |
| --- | --- | --- |
| Empty or whitespace text | `string.IsNullOrWhiteSpace(rawText)` in `SpeakAsync` | Returns `Failure("Text to speech cannot be empty.")` before touching engine or locks. |
| No model selected | `ActiveModel.IsUnselected` in `SpeakAsync` | Returns `Failure(NoModelSelectedMessage)` before invoking `GetEngineAsync` (no worker spawned). |
| Engine unavailable / unloaded | `!engine.IsAvailable` in `SpeakAsync` | Returns `Failure("TTS model is not available or downloaded.")`. |
| Lazy engine load failure (`GetEngineAsync`) | `SetEngineLockedAsync` fails | Logs via `AppLogger.Error`, leaves `_currentEngine == null` so subsequent calls retry automatically, and returns `EmptyEngine`. |
| Model switch validation failure | Unknown model in `IModelRegistry` or missing files in `DownloadManager` | `SwitchModelAsync` returns `Failure` without modifying `_currentEngine` or `AppConfig.ActiveModel`. |
| Candidate engine creation / availability failure | `ITtsEngineFactory.CreateAsync` fails or `!candidate.IsAvailable` | Disposes failed candidate, preserves existing `_currentEngine`, and returns `Failure`. |
| Caller cancellation or `Stop()` | `OperationCanceledException` or `sessionToken.IsCancellationRequested` | Stops player only if session is still active, cleans up CTS/queue lock, returns `Failure(CancelledMessage)`. |
| `IAudioPlayer.StreamPcmAsync` failure | `playResult.IsFailure` | Cancels `sessionCts`, awaits `producerTask` (suppressing expected cancellation) to prevent channel deadlock, returns `Failure`. |
| Synthesis or export exception | Unhandled exception in `producerTask` or `FileStream`/`File.Move` | Cleans up `.tmp` export file (best effort), stops player if active, logs via `AppLogger.Error`, returns `Failure($"Speech error: {ex.Message}", ex)`. |
| Missing WAV file in `PlayWavFileWithInfoAsync` | `!File.Exists(wavPath)` | Returns `Failure($"Audio file '{wavPath}' was not found.")`. |
| Malformed / truncated WAV header | `FormatReader` fails RIFF/WAVE or `fmt ` validation | Falls back to `DefaultFormat` (`24000 Hz / 1 ch / 16-bit`); `PlayWavCoreAsync` falls back to skipping 44 bytes (or raw bytes if `<= 44`). |
| Both audio outputs disabled | `!EnablePrimaryPlayback && !EnableMonitorPlayback` | `PlayWavFileWithInfoAsync` and `PlayWavCoreAsync` return `Success((TimeSpan.Zero, 0))` without invoking `_audioPlayer`. |
| Superseded engine disposal throws | Exception in `DisposeEngineOffThread` | Caught and logged via `AppLogger.Warning`; does not crash background thread or caller. |

---

## 7. External & OS Dependencies

- **Target Framework:** `.NET 10.0` (`net10.0`), standard BCL only (`System.Buffers.Binary`, `System.Diagnostics`, `System.Text.RegularExpressions`, `System.Threading.Channels`).
- **NuGet Packages:** None (`MoonTTS.Core.csproj` has zero `<PackageReference>` entries).
- **Project References:** `MoonTTS.Domain` (`..\MoonTTS.Domain\MoonTTS.Domain.csproj`).
- **Friend Assemblies:** `<InternalsVisibleTo Include="MoonTTS.Tests" />`.
- **OS Dependencies:** None directly; filesystem writes use standard `System.IO`, and all OS audio/process operations are abstracted behind `IAudioPlayer` and `ITtsEngineFactory`.

---

## 8. Cross-References & Architecture Notes

- **End-to-End Flows:** See [Speech & Audio Pipeline Architecture](../../architecture/speech-and-audio-pipeline.md) for the full HUD/Hotkey/History sequence diagram and unified playback state machine.
- **WAV Replay vs. `QueueSpeech`:** `PlayWavFileWithInfoAsync` intentionally bypasses `_queueLock` so hotkey soundboard triggers and history previews interrupt active playback immediately.
- **Worker Crash Recovery Ownership:** `SpeechPipeline` does not implement a synthesis retry loop; worker crash detection and automatic restart (up to 3 restarts per 15 s window) are owned by [`ExternalTtsEngine`](../infrastructure/engine-host.md).
- **UI & Daemon Integration:** [`MainViewModel`](../avalonia/viewmodels.md) marshals `PlaybackStateChanged` onto Avalonia's `Dispatcher.UIThread`, and [`DaemonServer`](../infrastructure/daemon.md) serializes engine access via `_engineLock` while sharing `ITtsEngineProvider` lifecycle with DI container disposal.
