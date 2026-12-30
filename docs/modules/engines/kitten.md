# Engine Worker — Kitten (KittenTTS 2.0 ONNX)

> - **Project / Scope:** `Engines/Kitten` (`MoonTTS.Engine.Kitten.csproj`, executable `kitten-worker`, Native AOT, intentionally excluded from `MoonTTS.slnx`)
> - **Target Doc:** `docs/modules/engines/kitten.md`
> - **Inbound Consumers:** Out-of-process host via `EngineWorkerRunner` / `ExternalTtsEngine` (see [engine-host.md](../infrastructure/engine-host.md)) and the binary IPC contract in [engine-protocol.md](../engine-protocol.md)
> - **Outbound Dependencies:** `MoonTTS.Engine.Protocol`, `Microsoft.ML.OnnxRuntime` (`1.22.0`), native `libespeak-ng` + `espeak-ng-data` (sourced at build time from `Engines/Mbrola`; see [mbrola.md](mbrola.md)), and sibling worker context in [kokoro.md](kokoro.md)

## 1. Purpose & Boundaries

`kitten-worker` is an out-of-process, CPU-optimized multilingual neural TTS worker implementing the Moon-TTS engine protocol for KittenTTS 2.0 Tiny INT8 ONNX models (`pico`, `nano`, and `mini`). It runs compiled with Native AOT (`<PublishAot>true</PublishAot>`) so the host process never links ONNX Runtime or native `libespeak-ng` directly.

### Owns

- Manifest declaration (`engine.json`) for the `kitten` engine (`2.0.0`) and its three Hugging Face model variants (`kitten-tts-2-pico`, `kitten-tts-2-nano`, `kitten-tts-2-mini`).
- Parsing model-scoped `config.json` and `vocab.json` files via source-generated JSON serialization (`KittenJsonContext`).
- Building the runtime multilingual voice catalog (`lang:key` IDs and native display names) from `config.json` entries whose ONNX graph and `.npz` archive exist on disk.
- Zero-dependency parsing of NumPy `.npz` / `.npy` (v1 and v2) float style-embedding archives and row-clamped style-vector extraction (`NpzVoiceLoader`).
- Native `libespeak-ng` initialization, voice switching, clause-level IPA phonemization, Misaki/KittenTTS 2.0 post-processing (`v1` and `v2`), Hindi flap rules, and `vocab.json` tokenization (`EspeakPhonemizer`).
- Lazy per-language `InferenceSession` and voice-pack caching, session warm-up, ONNX inference, duration-tensor tail trimming, and PCM16 emission via `AudioDsp` (`KittenWorker`).

### Does NOT Own

- Engine protocol wire framing, `EngineWorkerBase` command dispatch loop, `EngineWorkerRunner` hosting, or `AudioDsp` DSP implementations — owned by `MoonTTS.Engine.Protocol` ([engine-protocol.md](../engine-protocol.md)).
- Worker process spawning, model downloading, manifest discovery, or audio playback — owned by host infrastructure ([engine-host.md](../infrastructure/engine-host.md)).
- Building or shipping the native `libespeak-ng` binaries and `espeak-ng-data` scripts — reused from `Engines/Mbrola` ([mbrola.md](mbrola.md)).
- Alternative neural ONNX workers such as Kokoro ([kokoro.md](kokoro.md)).

## 2. Key Types, Interfaces & Entry Points

| File | Key Types / Entry Points | Role |
| --- | --- | --- |
| [MoonTTS.Engine.Kitten.csproj](../../../Engines/Kitten/MoonTTS.Engine.Kitten.csproj) | `kitten-worker` (`net10.0`, `PublishAot=true`, `AllowUnsafeBlocks=true`, `InvariantGlobalization=false`, `StackTraceSupport=true`), `EnsureNativeEspeakAssets` target | Configures Native AOT build, links `MoonTTS.Engine.Protocol` and `Microsoft.ML.OnnxRuntime` `1.22.0`, copies `engine.json`, and pulls `libespeak-ng` runtimes and `espeak-ng-data` from `../Mbrola`. |
| [engine.json](../../../Engines/Kitten/engine.json) | Engine manifest (`id: "kitten"`, `version: "2.0.0"`, `executable: "kitten-worker"`) | Declares `kitten-tts-2-pico`, `kitten-tts-2-nano`, and `kitten-tts-2-mini` with resource hints (`size`, `ramUsage`, `cpuUsage`), supported languages, and prefixed `downloadFiles` URLs. |
| [Program.cs](../../../Engines/Kitten/Program.cs) | Top-level entrypoint | Calls `EngineWorkerRunner.RunAsync(output => new KittenWorker(output))`. |
| [KittenWorker.cs](../../../Engines/Kitten/KittenWorker.cs) | `KittenWorker : EngineWorkerBase` | Implements `GetMetadata`, `ListVoices`, `LoadModelAsync`, `SynthesizeAsync`, `DisposeResources`; manages lazy session/voice caching, warm-up, ONNX execution, and duration-based tail trimming. |
| [KittenModelConfig.cs](../../../Engines/Kitten/KittenModelConfig.cs) | `KittenRepoConfig`, `KittenLanguageEntry`, `KittenVoiceDescriptor`, `KittenJsonContext` | Defines `config.json` DTOs with case-insensitive dictionary normalization, `ResolveOnnxFile(string weights)`, and AOT JSON serialization context for `KittenRepoConfig` and `Dictionary<string, int>`. |
| [KittenVoices.cs](../../../Engines/Kitten/KittenVoices.cs) | `KittenVoiceItem`, `KittenVoices` (`BuildCatalog`, `Describe`, `ResolveVoice`) | Filters `config.json` voices against `EspeakPhonemizer.IsLanguageSupported` and on-disk files, sorts English first then native language name and speaker name, maps to protocol `VoiceEntry`, and resolves IDs/names/keys. |
| [NpzVoiceLoader.cs](../../../Engines/Kitten/NpzVoiceLoader.cs) | `NpzVoiceLoader` (`Load`, `GetStyleVector`) | Opens `.npz` ZIP archives, parses little-endian NPY v1/v2 float32 arrays, and extracts a 256-float style vector clamped by `tokenCount`. |
| [EspeakPhonemizer.cs](../../../Engines/Kitten/EspeakPhonemizer.cs) | `EspeakPhonemizer` (`IsLanguageSupported`, `EnsureInitialized`, `Phonemize`, `Tokenize`) | P/Invoke wrapper (`[LibraryImport]`) around `libespeak-ng` with custom `DllImportResolver`, clause-level `[GeneratedRegex]` splitting, Misaki E2M tables, `v1`/`v2` folding, Hindi flap rules, and `[0] + ids + [10, 0]` tokenization. |

## 3. Data & Control Flow

### Manifest & Models Summary

`engine.json` declares three INT8 KittenTTS 2.0 Tiny models hosted on Hugging Face (`KittenML/...`), using model-scoped filename prefixes so multiple variants can coexist in a single directory:

| Model ID | Prefix | Size | RAM | CPU | Languages | ONNX Layout |
| --- | --- | --- | --- | --- | --- | --- |
| `kitten-tts-2-pico` | `pico_` | 76 | 55 | `low` | 8 (`en`, `fr`, `de`, `hi`, `it`, `pt`, `ru`, `es`) | Per-language (`kitten_tts_2_pico_<lang>.onnx` + `pico_voices_<lang>.npz`) |
| `kitten-tts-2-nano` | `nano_` | 151 | 85 | `medium` | 8 (`en`, `fr`, `de`, `hi`, `it`, `pt`, `ru`, `es`) | Per-language (`kitten_tts_2_nano_<lang>.onnx` + `nano_voices_<lang>.npz`) |
| `kitten-tts-2-mini` | `mini_` | 135 | 210 | `medium` | 15 (`da`, `nl`, `en`, `fi`, `fr`, `de`, `hi`, `it`, `ko`, `pt`, `ru`, `es`, `sw`, `sv`, `tr`) | Single shared graph (`kitten_tts_2_mini.onnx`) + per-language `mini_voices_<lang>.npz` |

### Startup & `LoadModelAsync`

1. `Program.cs` hands control to `EngineWorkerRunner.RunAsync`, which instantiates `KittenWorker(output)`.
2. `GetMetadata()` reports `EngineId = "kitten"`, `EngineName = "Kitten TTS 2.0 ONNX Synthesizer"`, `Version = "2.0.0"`, `Author = "Moon-TTS"`, `AudioFormat = { SampleRate = 24000, Channels = 1, BitDepth = 16 }`, `SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, and `SupportsPitchAdjustment = false`.
3. `LoadModelAsync(LoadModelRequest request)` resolves `config.json` and `vocab.json` by suffix from `request.Files` (falling back to unprefixed `"config.json"` / `"vocab.json"`), and extracts `_filePrefix` (e.g., `"pico_"`) from the matched config filename via `ExtractFilePrefix`.
4. Both JSON files are deserialized with `KittenJsonContext.Default`. `weights` is chosen as `"int4"` when `request.ModelId` contains `"int4"` (case-insensitive), otherwise `config.DefaultWeights` (defaulting to `"int8"`).
5. `KittenVoices.BuildCatalog` inspects `config.Languages` and `config.Voices`, keeping only languages supported by `EspeakPhonemizer.IsLanguageSupported` whose resolved ONNX graph and `${filePrefix}${langEntry.Voices}` archive both exist on disk.
6. `EspeakPhonemizer.EnsureInitialized()` registers the native resolver and initializes `libespeak-ng` (selecting `"en-us"`).
7. Any prior `_activeSession` and cached paths/voices are disposed/cleared, model state is stored (`_defaultLanguage` falls back to `catalog[0].Language`), and `EnsureLanguageLoaded(catalog[0].Language)` preloads and warms up the first catalog entry's language.

### Lazy Per-Language Caching & Session Warm-Up

- `EnsureLanguageLoaded(string language)` resolves `onnxPath = Path.Combine(_modelDirectory, langEntry.ResolveOnnxFile(_weights))` and `npzPath = Path.Combine(_modelDirectory, $"{_filePrefix}{langEntry.Voices}")`.
- Voice packs and ONNX sessions are tracked independently (`_activeVoicesPath` vs `_activeOnnxPath`), so models like `kitten-tts-2-mini` that share one `kitten_tts_2_mini.onnx` across 15 languages swap only `_activeVoices` when changing languages without reloading the ONNX session.
- `CreateSessionOptions()` sets `LogSeverityLevel = ORT_LOGGING_LEVEL_ERROR`, `GraphOptimizationLevel = ORT_ENABLE_ALL`, `ExecutionMode = ORT_SEQUENTIAL`, `EnableCpuMemArena = true`, `EnableMemoryPattern = true`, `InterOpNumThreads = 1`, and `IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4)`.
- `WarmUpSession` runs a single 3-token pass (`input_ids = [0, 10, 0]`, `style` shape `[1, 256]`, `speed = [1.0f]`) using the first available voice key so ONNX Runtime pre-allocates its CPU memory arena at load time.

### Synthesis Pipeline (`SynthesizeAsync`)

1. Validates model loaded (`_config`, `_vocab`, `_voiceCatalog.Count > 0`), returns immediately for whitespace-only text, and checks `cancellationToken.ThrowIfCancellationRequested()`.
2. Resolves `request.VoiceId` via `KittenVoices.ResolveVoice`, calls `EnsureLanguageLoaded(voice.Language)`, and computes `effectiveSpeed = request.Speed > 0 ? request.Speed : 1.0f`.
3. `EspeakPhonemizer.Phonemize(text, voice.Language, _config.Phonemizer)`:
   - Maps the language code to an eSpeak voice (`s_espeakVoices`, 17 entries covering the 15 languages plus `en-us`/`en-gb`).
   - For `v2` Hindi (`"hi"`), replaces danda punctuation (`।`, `॥`) with `.`. For non-English languages, temporarily converts parentheses to `«`/`»` (and existing guillemets to typographic quotes) so eSpeak preserves them.
   - Splits text with `ClauseOrTokenRegex()` into contiguous word/number clauses, whitespace, and punctuation. Each word clause is passed as UTF-8 to `espeak_TextToPhonemes` with `EspeakCharsUtf8 = 1` and `EspeakPhonemesIpaWithTie = ('^' << 8) | 0x80 | 0x02`.
   - Applies Misaki `s_englishE2m` + `SyllabicRegex()` + vowel/flap replacements for English (`en`, `en-us`, `en-gb`), or `s_genericE2m` + delimiter restoration for non-English languages.
   - Applies `s_foldV1` unconditionally, and for `v2` applies `s_foldExtraV2` plus Hindi retroflex flap normalization (`r.h` -> `ɽʰ`, `HindiFlapInsideWordRegex()`, `HindiFlapWordRegex()`).
4. `EspeakPhonemizer.Tokenize(phonemes, _vocab)` wraps mapped character IDs as `[0] + ids + [10, 0]` (`EndToken = 10`). Unknown `'('` / `')'` characters fall back to `","`'s token ID if present and `> 0`.
5. `NpzVoiceLoader.GetStyleVector` slices a 256-float row from `_activeVoices` at `tokenCount <= 1 ? 0 : Math.Min(tokenCount - 1, maxIndex)`.
6. Builds three ONNX input tensors: `input_ids` (`[1, tokens.Length]`, `long`), `style` (`[1, 256]`, `float`), and `speed` (`[1]`, `float`), runs `_activeSession.Run(inputs)`, and checks `cancellationToken.ThrowIfCancellationRequested()`.
7. Extracts waveform samples from `results[0]` (zero-copy `DenseTensor<float>.Buffer.Span` when dense, otherwise `ToArray()`). If `results.Count > 1`, reads duration frames from `results[1]` (zero-copy `DenseTensor<long>.Buffer.Span` when dense) and calls `ComputeTailTrimSamples`:
   - `totalFrames = sum(durations)`
   - `spf = Math.Max(1, (int)Math.Round((double)waveform.Length / Math.Max(totalFrames, 1)))`
   - `trail = Math.Max(0, (int)durations[^1] - 1) * spf`
   - Returns `trail` if `trail + spf < waveform.Length`, otherwise `0`.
8. For non-empty `validSamples`, allocates `pcmBytes` (`validSamples.Length * sizeof(short)`), converts with `AudioDsp.ConvertFloatToPcm16(validSamples, pcmBytes)`, applies `AudioDsp.ApplyDeClickingInPlace(pcmBytes, OutputSampleRate)`, and emits a single chunk via `SendAudioChunkAsync(pcmBytes)`.

## 4. Domain & Technical Invariants

- **Native AOT Compatibility:** `PublishAot=true` requires zero reflection-based JSON or regex compilation. `KittenJsonContext` (`[JsonSerializable]`) covers `KittenRepoConfig` and `Dictionary<string, int>`. `EspeakPhonemizer` uses `[LibraryImport]` (with `StringMarshalling.Utf8` for `espeak_Initialize` and `espeak_SetVoiceByName`) and `[GeneratedRegex]` for all four regexes.
- **Protocol Contract:** `KittenWorker` subclasses `EngineWorkerBase` and reports `SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, `SupportsPitchAdjustment = false`, emitting PCM only through `SendAudioChunkAsync` after full utterance synthesis.
- **Declared Output Audio Format:** `24000` Hz, mono (`Channels = 1`), 16-bit PCM (`BitDepth = 16`). `OutputSampleRate` (`24000`) is used consistently in both `GetMetadata()` and `AudioDsp.ApplyDeClickingInPlace`.
- **NPY v1/v2 Parsing & Bounds Clamping:** `NpzVoiceLoader.Load` validates the 6-byte magic header (`0x93 "NUMPY"`), supports `major == 1` (uint16 LE header length at offset 8, data at `10 + headerLen`) and `major >= 2` (uint32 LE header length at offset 8, data at `12 + headerLen`), rejects out-of-bounds offsets, and copies raw little-endian bytes via `Buffer.BlockCopy` into `float[]`. `GetStyleVector` clamps row index to `[0, maxIndex]` where `maxIndex = (matrix.Length / 256) - 1` and returns a zero-filled `float[256]` if no matrix has at least `256` floats.
- **Zero-Copy Tensor Extraction:** Both `results[0]` (`Tensor<float>`) and `results[1]` (`Tensor<long>`) fast-path through `DenseTensor<T>.Buffer.Span` before falling back to `.ToArray()`.
- **Case-Insensitive Config Keys:** `KittenRepoConfig.Languages`, `KittenRepoConfig.Voices`, and `KittenLanguageEntry.ModelFiles` normalize incoming dictionaries to `StringComparer.OrdinalIgnoreCase` without throwing on case-variant duplicate keys.

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Session & Cache Lifecycle:** `KittenWorker` keeps at most one active `_activeSession` and one active `_activeVoices` dictionary in memory at a time. Switching ONNX graphs disposes the previous session only *after* the new session is constructed and warmed up; `LoadModelAsync` disposes the previous session before updating config state. `DisposeResources()` disposes `_activeSession` and nulls `_activeOnnxPath`, `_activeVoices`, and `_activeVoicesPath`.
- **Phonemizer Thread Safety:** `EspeakPhonemizer` guards both one-time native library initialization (`EnsureInitialized`) and voice-switching + `espeak_TextToPhonemes` calls (`Phonemize`) under a single `s_initLock` monitor, ensuring the native global voice state cannot race across threads. Resolver registration uses `Interlocked.Exchange(ref s_resolverRegistered, 1)`.
- **Cancellation:** `SynthesizeAsync` calls `cancellationToken.ThrowIfCancellationRequested()` before voice resolution/inference and again immediately after `_activeSession.Run(inputs)` returns. Because `session.Run` is synchronous, cancellation cannot interrupt an in-flight ONNX Runtime pass; it prevents post-inference DSP/emission or stops work before inference starts.
- **Idle / Disposal Coordination:** `KittenWorker` does not override `WaitForIdleAsync` or manage its own request queue; serialization and shutdown draining are governed by `EngineWorkerBase` ([engine-protocol.md](../engine-protocol.md)). `EspeakPhonemizer` holds static process-lifetime state and never calls `espeak_Terminate`.

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| --- | --- | --- |
| Missing `config.json` or `vocab.json` | `!File.Exists(configPath)` / `!File.Exists(vocabPath)` in `LoadModelAsync` | Throws `WorkerErrorException("model_not_found", ...)`. |
| Invalid or empty `config.json` / `vocab.json` | Null result or `Count == 0` after `JsonSerializer.Deserialize` | Throws `WorkerErrorException("model_load_failed", ...)`. |
| No usable ONNX/NPZ pairs for any supported language | `catalog.Count == 0` after `KittenVoices.BuildCatalog` | Throws `WorkerErrorException("model_not_found", ...)`. |
| Synthesis requested before load | `_config == null \|\| _vocab == null \|\| _voiceCatalog.Count == 0` (or null session/voices) | Throws `WorkerErrorException("model_not_loaded", ...)`. |
| Unsupported language on disk/config | `!_config.Languages.TryGetValue(language, ...)` in `EnsureLanguageLoaded` | Throws `WorkerErrorException("unsupported_language", ...)`. Note: `EspeakPhonemizer.Phonemize` alone falls back to `"en-us"` for unmapped languages. |
| Missing ONNX graph at language switch | `!File.Exists(onnxPath)` in `EnsureLanguageLoaded` | Throws `WorkerErrorException("model_not_found", ...)`. |
| Missing `.npz` archive at language switch | `!File.Exists(npzPath)` in `EnsureLanguageLoaded` | Throws `WorkerErrorException("voices_not_found", ...)`. |
| Malformed / non-NPY entry inside `.npz` | Missing `.npy` extension, bad `0x93NUMPY` magic, `major == 0`, short buffer, or invalid `dataOffset` | Entry is silently skipped in `NpzVoiceLoader.Load`. If a requested voice key is missing or shorter than `256` floats, `GetStyleVector` falls back to the first valid archive entry or a zero vector. |
| Missing `libespeak-ng` or failed init | `NativeLibrary.TryLoad` returns false / OS loader fails, or `espeak_Initialize` returns `<= 0` | `DllImportException` or `InvalidOperationException("espeak_Initialize failed with code ...")` propagates out of `EnsureInitialized`. Missing `espeak-ng-data` passes `null` to `espeak_Initialize`, deferring to system data paths. |
| Voice switch failure in eSpeak | `espeak_SetVoiceByName` returns non-zero | Throws `InvalidOperationException`. |
| Unknown voice ID | `KittenVoices.ResolveVoice` | Returns `null` only if `catalog.Count == 0`; otherwise falls back to `catalog[0]` (so `unknown_voice` in `SynthesizeAsync` is unreachable for a loaded model). |
| Warm-up inference failure | Exception inside `WarmUpSession` | Swallowed silently; real runtime errors surface on the next `SynthesizeAsync` call. |
| Cancellation requested | `cancellationToken.ThrowIfCancellationRequested()` pre/post `session.Run` | Throws `OperationCanceledException` cooperatively before inference or before DSP/chunk send. |

## 7. External & OS Dependencies

- **Managed Project Reference:** `..\..\MoonTTS.Engine.Protocol\MoonTTS.Engine.Protocol.csproj` (provides `EngineWorkerRunner`, `EngineWorkerBase`, `EngineMetadataMessage`, `VoiceEntry`, `WorkerErrorException`, `AudioDsp`).
- **NuGet Package:** `Microsoft.ML.OnnxRuntime` `1.22.0` (CPU inference runtime and `DenseTensor<T>`).
- **Native Library (`libespeak-ng`):** Loaded via `NativeLibrary.SetDllImportResolver` in `EspeakPhonemizer.ResolveLibrary`, checking `<BaseDirectory>/runtimes/<rid>/native/<file>` then `<BaseDirectory>/<file>` for:
  - Windows (`win-x64`, `win-arm64`): `libespeak-ng.dll`
  - macOS (`osx-x64`, `osx-arm64`): `libespeak-ng.dylib`
  - Linux (`linux-x64`, `linux-arm64`): `libespeak-ng.so`
  - Returning `IntPtr.Zero` falls back to OS default library probing.
- **Native Data (`espeak-ng-data`):** Loaded from `<BaseDirectory>/espeak-ng-data` if present, otherwise `null` is passed to `espeak_Initialize`.
- **MSBuild Targets & Runtime Assets:** `MoonTTS.Engine.Kitten.csproj` copies `engine.json`, `..\Mbrola\runtimes\**\native\*`, and `..\Mbrola\espeak-ng-data\**\*` to both output and publish directories. The `EnsureNativeEspeakAssets` target (before `BeforeBuild;AssignTargetPaths`) runs `..\Mbrola\build-native.ps1` on Windows if `win-x64\native\libespeak-ng.dll` or `phontab` is missing, or `..\Mbrola\build-native.sh` on non-Windows if `espeak-ng-data\phontab` is missing, then adds the generated files as `<None>` copy items.

## 8. Cross-References & Implementation Notes

- **Protocol & Build Coupling:** Background task dispatch, `WaitForIdleAsync`, and SIMD `AudioDsp.ConvertFloatToPcm16` / `ApplyDeClickingInPlace` live in [`MoonTTS.Engine.Protocol`](../engine-protocol.md) (see also [`IPC-engine-model.md`](../../IPC-engine-model.md)). Native `libespeak-ng` and `espeak-ng-data` build assets are shared with [`Engines/Mbrola`](mbrola.md) (see [Building Guide](../../guides/Building.md)).
- **Host Integration:** [`EngineCatalog` & `ExternalTtsEngine`](../infrastructure/engine-host.md) pass the prefixed `downloadFiles` (`pico_`, `nano_`, `mini_`) in `LoadModel`, consume single-chunk non-streaming `AudioChunk` output (`SupportsStreaming = false`), and surface worker error codes as `EngineWorkerException`.
- **Implementation Notes:**
  - `NpzVoiceLoader` enforces `EmbeddingDim = 256` and accepts any row count `N`, clamping token index to `(matrix.Length / 256) - 1`.
  - `KittenWorker` fixes `OutputSampleRate = 24000` (ignoring `KittenRepoConfig.SampleRate`), warms up `catalog[0].Language` (English-first sort) on load, and swallows non-fatal warm-up errors.
  - `KittenVoices.ResolveVoice` falls back to `catalog[0]` on unmatched non-empty voice IDs (so `unknown_voice` only triggers if the catalog is empty). `EspeakPhonemizer` relies on worker process exit for native cleanup.
