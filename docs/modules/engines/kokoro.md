# Engine Worker — Kokoro (Direct ONNX + MisakiSharp)

> **Project / Scope:** `Engines/Kokoro/` (`MoonTTS.Engine.Kokoro.csproj`, assembly `kokoro-worker`, `net10.0`, Native AOT) — standalone out-of-process worker, intentionally excluded from `MoonTTS.slnx`.
> **Target Doc:** `docs/modules/engines/kokoro.md`
> **Inbound Consumers:** Host engine subsystem ([Engine Host](../infrastructure/engine-host.md)) launching `kokoro-worker` as a child process over the binary frame protocol ([Engine Protocol](../engine-protocol.md)).
> **Outbound Dependencies:** [`MoonTTS.Engine.Protocol`](../../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj), `Microsoft.ML.OnnxRuntime` (`1.22.0`), `MisakiSharp` (`2.1.1`).

---

## 1. Purpose & Boundaries

### Owns
- Declaring the `kokoro` engine manifest, its three downloadable ONNX model variants (`kokoro-v1.0`, `kokoro-v1.0-fp16`, `kokoro-v1.1-zh-fp16`), on-demand voice archives (`voices-v1.0.bin`, `voices-v1.1-zh.bin`), and real SHA-256 `fileChecksums` in [`engine.json`](../../../Engines/Kokoro/engine.json).
- Hosting the `kokoro-worker` Native AOT executable entrypoint that hands control to `EngineWorkerRunner.RunAsync`.
- Loading a requested `.onnx` model directly via `Microsoft.ML.OnnxRuntime.InferenceSession` (auto-detecting `"input_ids"` vs `"tokens"` input metadata) with tuned single-utterance CPU `SessionOptions` and a non-fatal warm-up pass.
- Zero-dependency parsing of NumPy `.npy` (v1/v2) and `.bin`/`.npz` ZIP speaker style archives (`KokoroVoiceLoader`) with zero-copy `ReadOnlyMemory<float>` style slicing.
- Exact Kokoro v1.0 IPA and v1.1-zh Zhuyin/tone tokenization and boundary-aware chunking capped at 510 inner phoneme tokens (`KokoroTokenizer`).
- Thread-safe lazy G2P phonemization across all 9 Kokoro language prefixes via `MisakiSharp` (`KokoroPhonemizer`).
- True native cancellation via `RunOptions.Terminate = true`, `ArrayPool<byte>` PCM allocation, NaN-safe SIMD conversion (`AudioDsp.ConvertFloatToPcm16`), and boundary de-clicking (`AudioDsp.ApplyDeClickingInPlace`).

### Does NOT Own
- Binary frame I/O, stdout-to-stderr redirection, message dispatch loop, or `EngineWorkerBase` / `EngineWorkerRunner` lifecycle — owned by [Engine Protocol](../engine-protocol.md).
- Worker process spawning, IPC client management, model downloading, or `voices.json` caching — owned by [Engine Host](../infrastructure/engine-host.md).
- Sibling engine worker implementations — see [Kitten](kitten.md) and [MBROLA](mbrola.md).
- Audio playback, resampling, or queuing of returned PCM chunks.

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Symbol(s) | Role |
| :--- | :--- | :--- |
| [`MoonTTS.Engine.Kokoro.csproj`](../../../Engines/Kokoro/MoonTTS.Engine.Kokoro.csproj) | `kokoro-worker` | `net10.0` Native AOT executable referencing `MoonTTS.Engine.Protocol`, `Microsoft.ML.OnnxRuntime`, and `MisakiSharp` (versions managed in `Directory.Packages.props`). Zero bundled `.npy` voice files or pruning targets; copies only `engine.json`. |
| [`engine.json`](../../../Engines/Kokoro/engine.json) | `kokoro`, `kokoro-v1.0`, `kokoro-v1.0-fp16`, `kokoro-v1.1-zh-fp16` | Engine manifest placed alongside `kokoro-worker`; declares tagged ONNX model URLs (`Lyrcaxis/KokoroSharpBinaries` `v2.0.0`), voice archives (`thewh1teagle/kokoro-onnx` `model-files-v1.1`), and SHA-256 `fileChecksums` for every file. |
| [`Program.cs`](../../../Engines/Kokoro/Program.cs) | Top-level entrypoint | Invokes `EngineWorkerRunner.RunAsync(output => new KokoroWorker(output))` and returns its exit code. |
| [`KokoroWorker.cs`](../../../Engines/Kokoro/KokoroWorker.cs) | `KokoroWorker : EngineWorkerBase` | Manages `InferenceSession`, loaded voice matrices, auto-detected token input name, warm-up, chunked cancellable inference (`RunOptions.Terminate`), pooled PCM conversion, and clean disposal under `_sessionLock`. |
| [`KokoroVoices.cs`](../../../Engines/Kokoro/KokoroVoices.cs) | `KokoroVoices` (`Ids`, `ZhV11Ids`, `IsZhV11Model`, `GetIds`, `Describe(modelId)`) | Static catalog of 54 standard v1.0 voice IDs plus 11 curated v1.1-zh voice IDs; maps leading letter prefix to BCP-47 language code and formats readable display names. |
| [`KokoroTokenizer.cs`](../../../Engines/Kokoro/KokoroTokenizer.cs) | `KokoroTokenizer` (`BaseVocab`, `ZhV11Vocab`, `Tokenize`, `ChunkTokens`) | Maps v1.0 IPA (117 entries) and v1.1-zh Zhuyin/Hanzi/tone overrides (66 entries) into token IDs and splits long sequences into `[0, ...slice, 0]` chunks (`<= 510` inner tokens) along punctuation/space boundaries. |
| [`KokoroVoiceLoader.cs`](../../../Engines/Kokoro/KokoroVoiceLoader.cs) | `KokoroVoiceLoader` (`LoadArchive`, `LoadNpyFile`, `ParseNpyFloat32`, `LoadFromDirectoryAndManifest`, `GetStyleVectorMemory`) | Parses `.bin`/`.npz` ZIP archives and standalone `.npy` (v1/v2) float32 embeddings with bounds validation and zero-copy 256-float row-clamped slicing. |
| [`KokoroPhonemizer.cs`](../../../Engines/Kokoro/KokoroPhonemizer.cs) | `KokoroPhonemizer` (`Phonemize`) | Lazy thread-safe wrapper over `MisakiSharp` (`EnglishG2P`, `JapaneseG2P`, `ChineseG2P` v1.1/legacy, `EspeakG2P`) covering all 9 Kokoro language prefixes without requiring native `libespeak-ng`. |

---

## 3. Data & Control Flow

1. **Manifest & Models ([`engine.json`](../../../Engines/Kokoro/engine.json))**:
   - `kokoro-v1.0` (`kokoro.onnx` + `voices-v1.0.bin`, 338 MB, 650 MB RAM, `cpuUsage: "high"`, 8 languages).
   - `kokoro-v1.0-fp16` (`kokoro-v1.0-fp16.onnx` + `voices-v1.0.bin`, 197 MB, 400 MB RAM, `cpuUsage: "medium"`, 8 languages).
   - `kokoro-v1.1-zh-fp16` (`kokoro-zh-fp16.onnx` + `voices-v1.1-zh.bin`, 223 MB, 400 MB RAM, `cpuUsage: "medium"`, 2 languages: Chinese, English).
   - Every file has a verified 64-char SHA-256 checksum in `fileChecksums`.
2. **Startup & Metadata**: `EngineWorkerRunner.RunAsync` redirects stdout to stderr and starts the binary frame loop. `GetMetadata()` declares `EngineId = "kokoro"`, `Version = "2.0.0"`, `24000 Hz`, mono, 16-bit PCM (`SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, `SupportsPitchAdjustment = false`).
3. **Model & Voice Loading (`LoadModelAsync`)**:
   - Finds the first existing `.onnx` file listed in `request.Files`.
   - Loads voice style matrices via `KokoroVoiceLoader.LoadFromDirectoryAndManifest` (manifest `.bin`/`.npz`/`.npy`, then fallback `voices/` directories); throws `WorkerErrorException("voices_not_found", ...)` if empty.
   - Creates CPU-tuned `SessionOptions`, loads `InferenceSession`, detects `"input_ids"` vs `"tokens"` from `session.InputMetadata`, and runs a tiny 3-token warm-up pass.
   - Acquires `_sessionLock`, disposes any prior session, and swaps in the new session/voice map.
4. **Synthesis Pipeline (`SynthesizeAsync`)**:
   - Validates loaded model and voice membership in both `KokoroVoices.GetIds(_loadedModelId)` and `_voices`.
   - Converts text to phonemes via `KokoroPhonemizer.Phonemize`, tokenizes via `KokoroTokenizer.Tokenize`, and chunks via `KokoroTokenizer.ChunkTokens`.
   - For each chunk under `_sessionLock`, executes `session.Run` with `RunOptions.Terminate = true` wired to `cancellationToken`, converts float32 waveform samples via `ArrayPool<byte>.Shared` + `AudioDsp.ConvertFloatToPcm16` + `AudioDsp.ApplyDeClickingInPlace`, and emits each chunk through `SendAudioChunkAsync`.

---

## 4. Domain & Technical Invariants

- **100% Native AOT, Zero Wrapper Bloat:** Eliminates `KokoroSharp`, `NumSharp`, `NAudio`, and `OpenTK.Audio.OpenAL` along with bundled `.npy` build assets.
- **Safe Cancellation:** `RunOptions.Terminate = true` interrupts native ONNX Runtime calls cooperatively without leaking semaphore gates or risking use-after-free on disposal.
- **Dynamic Input Compatibility:** Inspects `session.InputMetadata` to bind either `"input_ids"` or `"tokens"` automatically.
- **Fixed Output Format:** 24,000 Hz, mono, 16-bit PCM (`AudioDsp.ConvertFloatToPcm16` includes branchless SIMD `NaN → 0` clamping).
- **Token Framing Limit:** Every chunk is framed as `[0, ...slice, 0]` with `slice.Length <= 510`.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- `_sessionLock` serializes session swaps, inference calls, `ListVoices()` filtering, and `DisposeResources()`.
- `CancellationTokenRegistration` sets `runOptions.Terminate = true` for immediate native abort; `OnnxRuntimeException` raised after cancellation is translated to `OperationCanceledException`.
- Pooled `byte[]` buffers rented from `ArrayPool<byte>.Shared` are always returned in `finally` blocks.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| Missing `.onnx` file | No `.onnx` entry exists under `request.ModelDirectory` | Throws `WorkerErrorException("model_not_found", ...)`. |
| Missing voice pack | `voices.Count == 0` after `LoadFromDirectoryAndManifest` | Throws `WorkerErrorException("voices_not_found", ...)`. |
| Synthesis before load | `_session == null` | Throws `WorkerErrorException("model_not_loaded", ...)`. |
| Unknown voice ID | Not in `KokoroVoices.GetIds(_loadedModelId)` or `_voices` | Throws `WorkerErrorException("unknown_voice", ...)`. |
| Empty/whitespace text or no tokens | `IsNullOrWhiteSpace` or `chunks.Count == 0` | Returns cleanly with no audio emitted. |
| Cancelled inference | `CancellationToken` triggers `RunOptions.Terminate = true` | Throws `OperationCanceledException`. |

---

## 7. External & OS Dependencies

- **`Microsoft.ML.OnnxRuntime` (`1.22.0`)**: Native CPU ONNX inference runtime.
- **`MisakiSharp` (`2.1.1`)**: Zero-dependency C# G2P engine (Apache-2.0) embedding lexicons for English, Japanese, Chinese, Spanish, French, Hindi, Italian, and Portuguese.
- **[`MoonTTS.Engine.Protocol`](../engine-protocol.md)**: Shared protocol runner and `AudioDsp`.

---

## 8. Cross-References & Implementation Notes

- **Protocol & Guides:** See [`IPC-engine-model.md`](../../IPC-engine-model.md), [Implementing Engines Guide](../../guides/Implementing-Engines.md), and [Building Guide](../../guides/Building.md).
- **Direct Unit Tests:** `KokoroVoices.cs`, `KokoroTokenizer.cs`, and `KokoroVoiceLoader.cs` are compile-linked directly into `MoonTTS.Tests` (`KokoroAndMbrolaTests.cs`, `KokoroDirectOnnxTests.cs`).
