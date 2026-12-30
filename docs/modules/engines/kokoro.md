# Engine Worker — Kokoro (Kokoro ONNX)

> **Project / Scope:** `Engines/Kokoro/` (`MoonTTS.Engine.Kokoro.csproj`, assembly `kokoro-worker`, `net10.0`, Native AOT) — standalone out-of-process worker, intentionally excluded from `MoonTTS.slnx`.
> **Target Doc:** `docs/modules/engines/kokoro.md`
> **Inbound Consumers:** Host engine subsystem ([Engine Host](../infrastructure/engine-host.md)) launching `kokoro-worker` as a child process over the binary frame protocol ([Engine Protocol](../engine-protocol.md)).
> **Outbound Dependencies:** [`MoonTTS.Engine.Protocol`](../../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj), `KokoroSharp` (`0.8.4`), `Microsoft.ML.OnnxRuntime` (`1.22.0`).

---

## 1. Purpose & Boundaries

### Owns
- Declaring the `kokoro` engine manifest and its three downloadable ONNX model variants (`kokoro-v1.0`, `kokoro-v1.0-fp16`, `kokoro-v1.1-zh-fp16`) in [`engine.json`](../../../Engines/Kokoro/engine.json).
- Hosting the `kokoro-worker` Native AOT executable entrypoint that hands control to `EngineWorkerRunner.RunAsync`.
- Loading a requested `.onnx` model into `KokoroWavSynthesizer` with tuned single-utterance CPU `SessionOptions` and running a non-fatal warm-up pass.
- Exposing the 54-entry Kokoro voice catalog (`KokoroVoices`) with display names and BCP-47 language codes derived from each voice ID prefix.
- Executing serialized ONNX synthesis requests with cancellation safety, in-place de-clicking (`AudioDsp.ApplyDeClickingInPlace`), and returning a single 24 kHz mono 16-bit PCM chunk per request.
- Pruning unexposed `voices-zh` speaker embeddings (~51.5 MB) during build and publish via the `PruneUnusedKokoroVoices` MSBuild target.

### Does NOT Own
- Binary frame I/O, stdout-to-stderr redirection, message dispatch loop, or `EngineWorkerBase` / `EngineWorkerRunner` lifecycle — owned by [Engine Protocol](../engine-protocol.md).
- Worker process spawning, IPC client management, model downloading, or `voices.json` caching — owned by [Engine Host](../infrastructure/engine-host.md).
- Sibling engine worker implementations — see [Kitten](kitten.md) and [MBROLA](mbrola.md).
- Audio playback, resampling, or queuing of returned PCM chunks.

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Symbol(s) | Role |
| :--- | :--- | :--- |
| [`MoonTTS.Engine.Kokoro.csproj`](../../../Engines/Kokoro/MoonTTS.Engine.Kokoro.csproj) | `kokoro-worker`, `PruneUnusedKokoroVoices` | `net10.0` Native AOT executable project referencing `MoonTTS.Engine.Protocol`, `KokoroSharp` `0.8.4`, and `Microsoft.ML.OnnxRuntime` `1.22.0`; copies `engine.json` and removes `voices\voices-zh` from build/publish outputs. |
| [`engine.json`](../../../Engines/Kokoro/engine.json) | `kokoro`, `kokoro-v1.0`, `kokoro-v1.0-fp16`, `kokoro-v1.1-zh-fp16` | Engine manifest placed alongside `kokoro-worker`; declares metadata, executable name, and model download URLs (`Lyrcaxis/KokoroSharpBinaries` `v2.0.0`). |
| [`Program.cs`](../../../Engines/Kokoro/Program.cs) | Top-level entrypoint | Invokes `EngineWorkerRunner.RunAsync(output => new KokoroWorker(output))` and returns its exit code. |
| [`KokoroWorker.cs`](../../../Engines/Kokoro/KokoroWorker.cs) | `KokoroWorker : EngineWorkerBase` | Implements `GetMetadata`, `ListVoices`, `LoadModelAsync`, `WarmUpSynthesizerAsync`, `SynthesizeAsync`, and `DisposeResources` around `KokoroWavSynthesizer` and `_inferenceGate`. |
| [`KokoroVoices.cs`](../../../Engines/Kokoro/KokoroVoices.cs) | `KokoroVoices` (`Ids`, `Describe`, `GetLanguage`, `GetName`) | Static catalog of 54 voice preset IDs; maps leading letter prefix to BCP-47 language code and formats the suffix after `_` as a title-cased display name. |

---

## 3. Data & Control Flow

1. **Manifest & Models ([`engine.json`](../../../Engines/Kokoro/engine.json))**: Declares engine ID `kokoro` (`version` `1.0.0`, `executable` `kokoro-worker`) and three ONNX models hosted on `https://github.com/Lyrcaxis/KokoroSharpBinaries/releases/download/v2.0.0/`:
   - `kokoro-v1.0` (`kokoro.onnx`, 310 MB, 650 MB RAM, `cpuUsage: "high"`, 8 languages: Chinese, English, French, Hindi, Italian, Japanese, Portuguese, Spanish).
   - `kokoro-v1.0-fp16` (`kokoro-v1.0-fp16.onnx`, downloaded from `kokoro-fp16.onnx`, 169 MB, 400 MB RAM, `cpuUsage: "medium"`, same 8 languages).
   - `kokoro-v1.1-zh-fp16` (`kokoro-zh-fp16.onnx`, 169 MB, 400 MB RAM, `cpuUsage: "medium"`, 2 languages: Chinese, English).
2. **Startup & stdout→stderr Redirect ([`Program.cs`](../../../Engines/Kokoro/Program.cs))**: Calls `EngineWorkerRunner.RunAsync(output => new KokoroWorker(output))`. The shared runner in [Engine Protocol](../engine-protocol.md) redirects `Console.Out` to stderr and runs the binary frame loop over the original stdout stream until `Shutdown` or EOF on stdin.
3. **Metadata & Voice Catalog Derivation ([`KokoroWorker.cs`](../../../Engines/Kokoro/KokoroWorker.cs), [`KokoroVoices.cs`](../../../Engines/Kokoro/KokoroVoices.cs))**:
   - `GetMetadata()` reports `EngineId = "kokoro"`, `EngineName = "Kokoro ONNX Neural Synthesizer"`, `Version = "1.0.0"`, `Author = "Moon-TTS"`, `AudioFormat = { SampleRate = 24000, Channels = 1, BitDepth = 16 }`, `SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, `SupportsPitchAdjustment = false`.
   - `ListVoices()` delegates to `KokoroVoices.Describe()`, converting all 54 IDs into `VoiceEntry` records.
4. **Model Loading & Warm-Up (`LoadModelAsync`)**:
   - Selects the first entry in `request.Files` ending in `.onnx` (case-insensitive) that exists under `request.ModelDirectory`.
   - Constructs ONNX Runtime `SessionOptions` tuned for single-utterance CPU execution: `LogSeverityLevel = ORT_LOGGING_LEVEL_ERROR`, `GraphOptimizationLevel = ORT_ENABLE_ALL`, `ExecutionMode = ORT_SEQUENTIAL`, `EnableCpuMemArena = true`, `EnableMemoryPattern = true`, `InterOpNumThreads = 1`, `IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4)`.
   - Calls `KokoroWavSynthesizer.LoadModel(modelFile, options)` and runs `WarmUpSynthesizerAsync` with `"Hi."` using `KokoroVoices.Ids.FirstOrDefault()` and `Speed = 1.0f` to pre-allocate the CPU memory arena.
   - Acquires `_inferenceGate`, disposes any previous `_synthesizer`, swaps in the new instance, and releases the gate.
5. **Synthesis Streaming & De-Clicking (`SynthesizeAsync`)**:
   - Validates that `_synthesizer` is loaded and `request.VoiceId` is present in `KokoroVoices.Ids`; returns immediately on whitespace-only text.
   - Acquires `_inferenceGate`, resolves `KokoroVoiceManager.GetVoice(request.VoiceId)`, and sets `KokoroTTSPipelineConfig.Speed` (`request.Speed > 0 ? request.Speed : 1.0f`).
   - Awaits `_synthesizer.SynthesizeAsync(request.Text, voice, pipelineConfig).WaitAsync(cancellationToken)`.
   - On success (and after checking cancellation), calls `AudioDsp.ApplyDeClickingInPlace(rawPcmBytes, SampleRate)` (24000 Hz) and transmits the entire utterance in one call to `SendAudioChunkAsync(rawPcmBytes)`, then releases `_inferenceGate`.

---

## 4. Domain & Technical Invariants

- **Native AOT Packaging**: [`MoonTTS.Engine.Kokoro.csproj`](../../../Engines/Kokoro/MoonTTS.Engine.Kokoro.csproj) sets `<PublishAot>true</PublishAot>`, `<InvariantGlobalization>false</InvariantGlobalization>`, and `<StackTraceSupport>true</StackTraceSupport>`. The worker is intentionally excluded from `MoonTTS.slnx` and published standalone via `dotnet publish Engines/Kokoro -o "<data>/Moon-TTS/engines/Kokoro"`.
- **Voice Asset Pruning**: `PruneUnusedKokoroVoices` runs `AfterTargets="CopyContent;CopyVoicesToPublish"` and removes `$(TargetDir)voices\voices-zh` and `$(PublishDir)voices\voices-zh` (~51.5 MB of unexposed embeddings).
- **`EngineWorkerBase` Contract**: `KokoroWorker` inherits `EngineWorkerBase` and overrides `GetMetadata`, `ListVoices`, `LoadModelAsync`, `SynthesizeAsync`, and `DisposeResources`.
- **Declared PCM Format**: Fixed at 24,000 Hz, 1 channel (mono), 16-bit signed PCM (`SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, `SupportsPitchAdjustment = false`).
- **Voice ID & Language Prefix Rules**: Every ID in `KokoroVoices.Ids` uses `<lang><gender>_<name>`. `GetLanguage` maps `voiceId[0]` to BCP-47: `'a'` → `en-US`, `'b'` → `en-GB`, `'e'` → `es`, `'f'` → `fr`, `'h'` → `hi`, `'i'` → `it`, `'j'` → `ja`, `'p'` → `pt-BR`, `'z'` → `zh`, default `null`. `GetName` extracts the substring after the first `_` and uppercases its first character.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Single-Flight Inference Gate**: `_inferenceGate` (`new SemaphoreSlim(1, 1)`) serializes both model swaps in `LoadModelAsync` and inference calls in `SynthesizeAsync`, preventing concurrent access to the underlying `KokoroWavSynthesizer`.
- **Cancellation Safety Without Overlapping Inference**: Because `KokoroWavSynthesizer.SynthesizeAsync` does not accept a `CancellationToken`, `KokoroWorker` wraps it with `.WaitAsync(cancellationToken)`. If `OperationCanceledException` fires while ONNX inference is still running, the catch block intentionally does **not** release `_inferenceGate` immediately; instead it attaches `synthTask.ContinueWith(_ => _inferenceGate.Release(), TaskScheduler.Default)` so the next request waits until the abandoned ONNX call finishes.
- **Thread Settings**: `SessionOptions` pins `ExecutionMode = ORT_SEQUENTIAL`, `InterOpNumThreads = 1`, and `IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4)`.
- **Disposal**: `DisposeResources()` disposes `_synthesizer` (if `IDisposable`), sets it to `null`, and disposes `_inferenceGate`.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| Missing `.onnx` file in `LoadModelAsync` | No `.onnx` entry in `request.Files` exists inside `request.ModelDirectory` | Throws `WorkerErrorException("model_not_found", ...)` before modifying `_synthesizer`. |
| Warm-up synthesis failure | Any exception thrown inside `WarmUpSynthesizerAsync` | Swallowed; warm-up is explicitly non-fatal and model loading proceeds. |
| Synthesis before model load | `_synthesizer == null` | Throws `WorkerErrorException("model_not_loaded", "No model is loaded.")`. |
| Unknown voice ID | `!KokoroVoices.Ids.Contains(request.VoiceId)` | Throws `WorkerErrorException("unknown_voice", ...)`. |
| Empty or whitespace text | `string.IsNullOrWhiteSpace(request.Text)` | Returns early with no audio chunk sent. |
| Non-positive speed | `request.Speed <= 0` | Falls back to `1.0f` in `KokoroTTSPipelineConfig`. |
| Cancellation during ONNX inference | `OperationCanceledException` from `synthTask.WaitAsync(cancellationToken)` | Defers `_inferenceGate.Release()` to `synthTask.ContinueWith(...)` and rethrows `OperationCanceledException`. |
| Other exception during synthesis | General `catch` inside `_inferenceGate` block | Releases `_inferenceGate` and rethrows so `EngineWorkerBase` reports the error frame. |

---

## 7. External & OS Dependencies

- **`KokoroSharp` (`0.8.4`)**: Provides `KokoroWavSynthesizer`, `KokoroVoiceManager`, and `KokoroTTSPipelineConfig`, plus bundled speaker embedding `.npy` assets under `voices/`.
- **`Microsoft.ML.OnnxRuntime` (`1.22.0`)**: Native ONNX Runtime CPU inference engine configured via `SessionOptions`.
- **[`MoonTTS.Engine.Protocol`](../engine-protocol.md)**: Shared protocol library providing `EngineWorkerRunner`, `EngineWorkerBase`, `WorkerErrorException`, `EngineMetadataMessage`, `EngineAudioFormat`, `VoiceEntry`, `LoadModelRequest`, `SynthesizeRequest`, and `AudioDsp.ApplyDeClickingInPlace`.
- **Voice `.npy` Assets**: Shipped by `KokoroSharp` alongside the executable; `PruneUnusedKokoroVoices` deletes `voices\voices-zh` during build/publish.

---

## 8. Cross-References & Implementation Notes

- **Protocol & Installation:** See [`IPC-engine-model.md`](../../IPC-engine-model.md), [Implementing Engines Guide](../../guides/Implementing-Engines.md), and [Building Guide](../../guides/Building.md) for worker packaging and deployment into `<data>/Moon-TTS/engines/Kokoro`.
- **Runtime Redirection Ownership:** `Program.cs` is a one-line delegation to `EngineWorkerRunner.RunAsync` in [`MoonTTS.Engine.Protocol`](../engine-protocol.md), which owns `Console.SetOut(Console.Error)` and the frame dispatch loop.
- **Metadata Synchronization:** `EngineId` (`"kokoro"`), `EngineName`, and `Version` (`"1.0.0"`) are declared in both [`engine.json`](../../../Engines/Kokoro/engine.json) and `KokoroWorker.GetMetadata()` and must stay synchronized.
- **`voices-zh` Pruning Note:** `PruneUnusedKokoroVoices` deletes `voices\voices-zh` (~51.5 MB of extra `v1.1-zh` speaker embeddings), keeping the 8 top-level `zf_*.npy` / `zm_*.npy` embeddings in `voices/` that match [`KokoroVoices.cs`](../../../Engines/Kokoro/KokoroVoices.cs).
