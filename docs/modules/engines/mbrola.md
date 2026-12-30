# Engine Worker — MBROLA (eSpeak NG + MBROLA Diphone)

> **Project / Scope:** `Engines/Mbrola` (`MoonTTS.Engine.Mbrola.csproj`, assembly `mbrola-worker`, Native AOT)
> **Target Doc:** `docs/modules/engines/mbrola.md`
> **Inbound Consumers:** Out-of-process worker spawned over stdio by the host ([Engine Host](../infrastructure/engine-host.md)) using the binary protocol in [Engine Protocol](../engine-protocol.md)
> **Outbound Dependencies:** `MoonTTS.Engine.Protocol`, bundled native `libespeak-ng` (with `numediart/MBROLA` `LibOneChannel` statically linked in-memory), staged `espeak-ng-data/`, OS C runtime (`libc` / `ucrtbase`)

---

## 1. Purpose & Boundaries

### Owns
- Standalone Native AOT worker executable (`mbrola-worker`) implementing the Moon-TTS engine protocol over stdio using eSpeak NG for grapheme-to-phoneme (G2P) front-end processing and `numediart/MBROLA` (`LibOneChannel`) for in-memory diphone synthesis.
- Engine manifest ([`engine.json`](../../../Engines/Mbrola/engine.json)) declaring the `mbrola` engine ID, `mbrola-diphone` model metadata, 30 language labels, and 49 downloadable diphone voice database URLs.
- Curated static voice catalog ([`MbrolaVoices.cs`](../../../Engines/Mbrola/MbrolaVoices.cs)) of 49 MBROLA voice presets across 36 BCP-47 locale tags.
- Native AOT P/Invoke bindings and runtime library resolver for `libespeak-ng` ([`EspeakMbrolaNative.cs`](../../../Engines/Mbrola/EspeakMbrolaNative.cs)), using exported `moon_set_mbrola_dir` (bounded `snprintf`) with `MOON_MBROLA_DIR` fallback.
- Synchronous callback-based synthesis with cached `_activeVoiceId`/`_activeNativeRate`, 8-tap Lanczos-4 windowed-sinc resampling (`ResamplePcm16Sinc`) to `22050 Hz` when a voice's native frequency differs, and invocation of shared de-clicking before returning streamed PCM chunks ([`MbrolaWorker.cs`](../../../Engines/Mbrola/MbrolaWorker.cs)).
- Reproducible native build scripts ([`build-native.sh`](../../../Engines/Mbrola/build-native.sh), [`build-native.ps1`](../../../Engines/Mbrola/build-native.ps1)) and MSBuild auto-provisioning target `EnsureNativeEspeakAssets` ([`MoonTTS.Engine.Mbrola.csproj`](../../../Engines/Mbrola/MoonTTS.Engine.Mbrola.csproj)).

### Does NOT Own
- Binary frame I/O, stdout/stderr redirection, worker command loop, error frame serialization, or `AudioDsp.ApplyDeClickingInPlace` implementation (owned by [Engine Protocol](../engine-protocol.md)).
- Process spawning, lifecycle supervision, model downloading, or audio playback in the host application (owned by [Engine Host](../infrastructure/engine-host.md)).
- Solution compilation membership: `MoonTTS.Engine.Mbrola.csproj` is intentionally excluded from `MoonTTS.slnx`; the host never links it.
- Other out-of-process workers ([Kokoro](kokoro.md), [Kitten](kitten.md)).

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Symbol(s) | Responsibility |
| --- | --- | --- |
| [`MoonTTS.Engine.Mbrola.csproj`](../../../Engines/Mbrola/MoonTTS.Engine.Mbrola.csproj) | `mbrola-worker`, `EnsureNativeEspeakAssets` | .NET 10 Native AOT Exe (`AllowUnsafeBlocks=true`, `InvariantGlobalization=false`, `StackTraceSupport=true`). References `MoonTTS.Engine.Protocol`, copies `engine.json`, `runtimes\**\native\*`, and `espeak-ng-data\**\*` to output/publish directories, and invokes `build-native.ps1` / `build-native.sh` when staged assets are missing. |
| [`engine.json`](../../../Engines/Mbrola/engine.json) | `mbrola`, `mbrola-diphone` | Engine manifest (`version: "1.0.0"`, `executable: "mbrola-worker"`). Declares 1 model (`size: 307`, `ramUsage: 15`, `cpuUsage: "low"`), 30 language names, and 49 `downloadFiles` entries fetched from `numediart/MBROLA-voices` (`master` branch). |
| [`Program.cs`](../../../Engines/Mbrola/Program.cs) | Top-level entry point | Calls `EngineWorkerRunner.RunAsync(output => new MbrolaWorker(output))` to redirect console output and run the protocol loop. |
| [`MbrolaWorker.cs`](../../../Engines/Mbrola/MbrolaWorker.cs) | `MbrolaWorker : EngineWorkerBase` | Implements `GetMetadata`, `ListVoices`, `LoadModelAsync`, `SynthesizeAsync`, `EnsureEspeakInitialized`, `RenderUtterance`, unmanaged `OnSynthCallback`, cached `_activeVoiceId`/`_activeNativeRate`, and `internal static ResamplePcm16Sinc`. |
| [`MbrolaVoices.cs`](../../../Engines/Mbrola/MbrolaVoices.cs) | `MbrolaVoices.Entries`, `Ids`, `Describe()` | Static catalog of 49 `VoiceEntry` records (`mb-af1` through `mb-cn1`) across 36 BCP-47 locale tags, with case-insensitive `HashSet<string> Ids` lookup and `"{nativeLanguageName} · {gender}"` display names. |
| [`EspeakMbrolaNative.cs`](../../../Engines/Mbrola/EspeakMbrolaNative.cs) | `EspeakMbrolaNative` | `[LibraryImport("espeak-ng")]` bindings (`espeak_Initialize`, `espeak_SetSynthCallback`, `espeak_SetVoiceByName`, `espeak_SetParameter`, `espeak_Synth`, `getFreq_MBR`, `moon_set_mbrola_dir`), `DllImportResolver` (`ResolveLibrary`), and fallback environment variable helper. |
| [`build-native.sh`](../../../Engines/Mbrola/build-native.sh) | Bash native build script | Downloads eSpeak NG `1.52.0` and `numediart/MBROLA` (`master`), patches `input_fifo.c`, `onechannel.c`, `compilembrola.c`, `synth_mbrola.c`, and headers (exporting `moon_set_mbrola_dir` with bounded `snprintf`), generates aligned `mbrowrap.{h,c}` stubs, compiles `libmbr.a` and `libespeak-ng.{so,dylib,dll}` via autotools, builds `mbrola_ph` + 35 language dictionaries, and stages pruned `espeak-ng-data/` + stripped native library. |
| [`build-native.ps1`](../../../Engines/Mbrola/build-native.ps1) | PowerShell MSVC build script | Windows x64 equivalent using `vswhere.exe` and `cl.exe` with dynamic CRT `/MD` (matching host/runtime CRT), aligned `mbrowrap.h`, and exported `moon_set_mbrola_dir`. Links `lib1.obj`, `ucd-tools`, and `libespeak-ng` into `runtimes/win-x64/native/libespeak-ng.dll` (exporting `getFreq_MBR` and `moon_set_mbrola_dir`), compiles phoneme/intonation/`mbrola_ph` tables and 35 dictionaries, and stages `espeak-ng-data/`. |

---

## 3. Data & Control Flow

1. **Manifest & Asset Layout:**
   - [`engine.json`](../../../Engines/Mbrola/engine.json) declares one model (`mbrola-diphone`) with 49 diphone voice database files (`af1` through `vz1`).
   - Next to the published `mbrola-worker` binary sit `engine.json`, `runtimes/<rid>/native/libespeak-ng.{so,dylib,dll}`, and `espeak-ng-data/` (core tables `phontab`, `phonindex`, `phondata`, `phondata-manifest`, `intonations`, compiled `*_dict`, `lang/`, `voices/mb/`, `mbrola_ph/`, empty `mbrola/` fallback directory, and license files).

2. **Startup & Native Library Resolution:**
   - [`Program.cs`](../../../Engines/Mbrola/Program.cs) delegates startup and stdio framing to `EngineWorkerRunner.RunAsync`.
   - On first `LoadModelAsync`, `EnsureEspeakInitialized()` registers `EspeakMbrolaNative.ResolveLibrary` once per process via `Interlocked.Exchange` + `NativeLibrary.SetDllImportResolver`.
   - `ResolveLibrary` matches only library name `"espeak-ng"` (`StringComparison.Ordinal`), probing:
     1. `<AppContext.BaseDirectory>/runtimes/<rid>/native/<fileName>` (`win-x64`/`win-arm64` → `libespeak-ng.dll`, `osx-x64`/`osx-arm64` → `libespeak-ng.dylib`, `linux-x64`/`linux-arm64` → `libespeak-ng.so`).
     2. `<AppContext.BaseDirectory>/<fileName>` (flat fallback).
     3. Returns `IntPtr.Zero` to let default OS loading proceed.

3. **Model Directory Resolution (`LoadModelAsync`):**
   - If `request.ModelDirectory` is non-whitespace, `EspeakMbrolaNative.SetNativeEnvironmentVariable("MOON_MBROLA_DIR", request.ModelDirectory)` updates both the managed environment (`Environment.SetEnvironmentVariable`) and the native C runtime (`setenv` on POSIX, `_putenv_s` on Windows) so the patched `synth_mbrola.c` `getenv("MOON_MBROLA_DIR")` fallback sees it.
   - For each file listed in `request.Files`, `LoadModelAsync` verifies it exists in either `request.ModelDirectory` or `<AppContext.BaseDirectory>/espeak-ng-data/mbrola`; otherwise it throws `WorkerErrorException("model_not_found", ...)`.
   - `synth_mbrola.c` checks `<path_home>/mbrola/<voice>` first and falls back to `$MOON_MBROLA_DIR/<voice>` when the bundled file is absent or empty.
   - `EnsureEspeakInitialized()` verifies `<AppContext.BaseDirectory>/espeak-ng-data` exists, calls `espeak_Initialize(AudioOutputSynchronous, 500, dataRoot, 0)`, checks `rate > 0`, and registers `&OnSynthCallback` via `espeak_SetSynthCallback`.

4. **Synchronous Callback Synthesis (`SynthesizeAsync` → `RenderUtterance`):**
   - Validates `_modelLoaded`, verifies `request.VoiceId` is in `MbrolaVoices.Ids` (case-insensitive), and returns early for null/whitespace `request.Text`.
   - Defaults non-positive `request.Speed` to `1.0f`, computes `wpm = Math.Clamp((int)Math.Round(175 * speed), 80, 450)`, and calls `espeak_SetVoiceByName(voiceId)` and `espeak_SetParameter(EspeakRate, wpm, 0)`.
   - Queries `nativeRate = getFreq_MBR()`, defaulting to `22050` if `<= 0`.
   - Points process-static `s_activeBuffer` and `s_activeCancellationToken` at a local `MemoryStream` and token, pins null-terminated UTF-8 text (`text + "\0"`), and calls `espeak_Synth(..., PosCharacter, 0, EspeakCharsUtf8, null, null)`.
   - `OnSynthCallback` (`[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]`) appends incoming 16-bit PCM sample spans to `s_activeBuffer`, returning `1` on cancellation or caught exception and `0` to continue.
   - The `finally` block always clears `s_activeBuffer = null` and `s_activeCancellationToken = CancellationToken.None`.

5. **Resampling & Post-Processing:**
   - If `rawBytes.Length > 0` and `nativeRate != 22050`, `ResamplePcm16Sinc` casts `rawBytes` to `ReadOnlySpan<short>` and resamples to `22050 Hz` using an **8-tap Lanczos-4 windowed-sinc filter** with anti-aliasing cutoff scaling (clamping edge tap indices to `[0, input.Length - 1]` and rounding/clamping output samples to `[short.MinValue, short.MaxValue]`).
   - Wait for cancellation check after `RenderUtterance`.
   - When `pcmBytes.Length > 0`, applies `AudioDsp.ApplyDeClickingInPlace(pcmBytes, OutputSampleRate)` in place and emits a single chunk via `SendAudioChunkAsync(pcmBytes)` (`SupportsStreaming = false`).

---

## 4. Domain & Technical Invariants

- **Native AOT Compatibility:** Uses source-generated `[LibraryImport("espeak-ng")]`, `[LibraryImport("libc")]`, and `[LibraryImport("ucrtbase")]` with `StringMarshalling.Utf8` where strings cross the boundary. No reflection-based `DllImport` marshaling or dynamic delegates are used.
- **Unmanaged Callback Safety:** `OnSynthCallback` is decorated with `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` and wraps its entire body in `try { ... } catch { return 1; }` so managed exceptions can never unwind across the native C stack.
- **`EngineWorkerBase` Contract:** Inherits from `EngineWorkerBase` and exposes `EngineId = "mbrola"`, `Version = "1.0.0"`, `SupportsStreaming = false`, `SupportsSpeedAdjustment = true`, `SupportsPitchAdjustment = false`.
- **Declared PCM Format:** Always declares and outputs `22050 Hz`, 1 channel (mono), 16-bit signed PCM (`OutputSampleRate = 22050`).
- **Speaking Rate Bounds:** Speed scaling is relative to `DefaultWpm = 175`, clamped to `[MinWpm = 80, MaxWpm = 450]`.
- **Resampling Guards:** `ResamplePcm16Sinc` returns `Array.Empty<byte>()` if `input.IsEmpty`, `sourceRate <= 0`, `targetRate <= 0`, or computed `outputSamples <= 0`. Length calculation uses `long` multiplication before casting to `int` to avoid 32-bit overflow.
- **Native Environment Sync:** Both managed and native CRT environment tables must be updated when setting `MOON_MBROLA_DIR`, because `Environment.SetEnvironmentVariable` alone does not guarantee C `getenv()` visibility in statically linked runtimes.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Global Native State & Serialization:** `libespeak-ng` and `LibOneChannel` maintain global native state, and `MbrolaWorker` routes callback audio through two `static` fields (`s_activeBuffer`, `s_activeCancellationToken`). All calls to `espeak_SetVoiceByName`, `espeak_SetParameter`, `getFreq_MBR`, and `espeak_Synth` are serialized inside `lock (_synthLock)`.
- **Cancellation Behavior:**
  - Checked before acquiring native synthesis work inside `_synthLock`.
  - Checked inside `OnSynthCallback`: when `s_activeCancellationToken.IsCancellationRequested` is true, the callback returns `1` to abort `espeak_Synth` cooperatively.
  - Non-`EeOk` return values from `espeak_Synth` are ignored if cancellation was requested.
  - Checked again after `finally` resets the static fields and before `AudioDsp.ApplyDeClickingInPlace` / `SendAudioChunkAsync`.
- **Initialization & `Dispose`:** `_initialized` and `_modelLoaded` are guarded against re-initialization inside `EnsureEspeakInitialized()`. `MbrolaWorker` does **not** override `Dispose` and does not call `close_MBR()` or an eSpeak terminate function; native resources are reclaimed by OS process exit.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| --- | --- | --- |
| Missing MBROLA voice database file | `LoadModelAsync` checks `request.Files` against `ModelDirectory` and `espeak-ng-data/mbrola` | Throws `WorkerErrorException("model_not_found", ...)` before initializing eSpeak NG. |
| Missing `espeak-ng-data` directory | `Directory.Exists(dataRoot)` is false in `EnsureEspeakInitialized()` | Throws `DirectoryNotFoundException`. |
| Missing native `libespeak-ng` binary | `ResolveLibrary` cannot find bundled or flat file and returns `IntPtr.Zero` | OS dynamic loader fails P/Invoke with `DllNotFoundException` on first `espeak_Initialize` call. |
| `espeak_Initialize` failure | Returned base sample rate `<= 0` | Throws `InvalidOperationException` with error code; `_initialized` remains `false`. |
| Synthesis before model load | `!_modelLoaded` in `SynthesizeAsync` | Throws `WorkerErrorException("model_not_loaded", "No model is loaded.")`. |
| Unknown voice ID | `!MbrolaVoices.Ids.Contains(request.VoiceId)` | Throws `WorkerErrorException("unknown_voice", ...)`. |
| Empty or whitespace text | `string.IsNullOrWhiteSpace(request.Text)` | Returns cleanly without invoking native synthesis or sending an audio chunk. |
| `espeak_SetVoiceByName` failure | Return value `!= EeOk` (`0`) | Throws `InvalidOperationException` containing the eSpeak error code. |
| Invalid `getFreq_MBR()` sample rate | `nativeRate <= 0` | Falls back silently to `OutputSampleRate` (`22050 Hz`), skipping resampling. |
| `espeak_Synth` failure | Return value `!= EeOk` and cancellation not requested | Throws `InvalidOperationException` with the error code; `finally` still clears static buffer/token. |
| Cancellation during synthesis | `s_activeCancellationToken.IsCancellationRequested` in `OnSynthCallback` | Callback returns `1` to abort native loop; `espeak_Synth` error is suppressed; `ThrowIfCancellationRequested()` propagates cancellation after cleanup. |
| Managed exception inside callback | Any exception thrown inside `OnSynthCallback` | Swallowed by `catch` and returns `1` to halt synthesis cleanly without unwinding into native C code. |

---

## 7. External & OS Dependencies

- **Managed Project Reference:** `MoonTTS.Engine.Protocol` (`EngineWorkerBase`, `EngineWorkerRunner`, `EngineMetadataMessage`, `EngineAudioFormat`, `VoiceEntry`, `LoadModelRequest`, `SynthesizeRequest`, `WorkerErrorException`, `AudioDsp`).
- **Native Libraries:**
  - Bundled `libespeak-ng` (`.so` on Linux, `.dylib` on macOS, `.dll` on Windows) built from eSpeak NG `1.52.0` with `numediart/MBROLA` `LibOneChannel/lib1.c` statically linked in-memory and configured with `--without-async --with-mbrola --without-pcaudiolib --without-sonic --without-klatt --without-speechplayer`.
  - OS C runtime: `libc` (`setenv`) on POSIX; `ucrtbase` (`_putenv_s`) on Windows.
- **Bundled Data (`espeak-ng-data/`):** `phontab`, `phonindex`, `phondata`, `phondata-manifest`, `intonations`, compiled `*_dict`, `lang/`, `voices/mb/`, `mbrola_ph/`, `mbrola/`, and eSpeak NG / MBROLA license files.
- **MSBuild Auto-Provisioning (`EnsureNativeEspeakAssets`):**
  - Runs `BeforeTargets="BeforeBuild;AssignTargetPaths"`.
  - On Windows: executes `build-native.ps1` if `runtimes\win-x64\native\libespeak-ng.dll` or `espeak-ng-data\phontab` is missing.
  - On non-Windows: executes `build-native.sh` if `espeak-ng-data\phontab` is missing.
  - Refreshes `None` item includes for `runtimes\**\native\*` and `espeak-ng-data\**\*` with `CopyToOutputDirectory`/`CopyToPublishDirectory="PreserveNewest"`.
- **Environment Variables:**
  - `MOON_MBROLA_DIR` (runtime): read by patched `synth_mbrola.c` as the fallback directory for MBROLA voice database files.
  - `ESPEAK_DATA_PATH` (build time): used by both native build scripts while compiling `mbrola_ph` and language dictionaries.
- **Build Script Toolchains:**
  - `build-native.sh`: `bash`, `curl`, `tar`, `python3`, `gcc`, `ar`, `strip`, autotools (`./autogen.sh`, `./configure`, `make`). On Windows/MSYS2 also `cygpath` and `-static -static-libgcc -ladvapi32`.
  - `build-native.ps1`: PowerShell, Visual Studio C++ Build Tools (`vswhere.exe` / `vcvars64.bat` / `cl.exe`), `curl.exe`, `tar.exe`.

---

## 8. Cross-References & Implementation Notes

- **Protocol & Build Guides:** Stdout/stderr redirection (`EngineWorkerRunner.RunAsync`) and 3 ms/5 ms boundary de-clicking (`AudioDsp.ApplyDeClickingInPlace`) live in [`MoonTTS.Engine.Protocol`](../engine-protocol.md) (see [`IPC-engine-model.md`](../../IPC-engine-model.md) and [Building Guide](../../guides/Building.md)). Shared native assets (`libespeak-ng` and `espeak-ng-data`) are also consumed by [`Engines/Kitten`](kitten.md).
- **Resampling & Voice Count Accuracy:** `MbrolaWorker.cs` uses **8-tap Lanczos-4 windowed-sinc resampling** (`ResamplePcm16Sinc`), replacing the earlier Catmull-Rom cubic resampler, and caches `_activeVoiceId`/`_activeNativeRate` to skip redundant voice DB reloads. `MbrolaVoices.cs` defines **49** curated voices across **36 BCP-47 locale tags** grouping into **30 primary languages** (matching `engine.json`).
- **Native Build Script Notes:**
  - Both `build-native.sh` and `build-native.ps1` pin eSpeak NG to `1.52.0`, fetch `numediart/MBROLA` from `master`, and compile `35` language dictionaries (`LANGS`).
  - Minor platform script differences remain between `build-native.sh` (MSYS2/POSIX) and `build-native.ps1` (MSVC: calls `close_MBR()` before voice load, copies `voices\!v` if present, uses `COPYING.espeak-ng` / `LICENSE.MBROLA` filenames).
  - Non-Windows `EnsureNativeEspeakAssets` checks `espeak-ng-data/phontab`, and `MbrolaWorker` relies on worker process exit rather than explicit `close_MBR()` teardown.
