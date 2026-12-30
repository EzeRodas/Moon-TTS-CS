# MoonTTS.Tests — Testing Overview

> **Project / Scope:** `MoonTTS.Tests` (xUnit test suite, `net10.0`, non-AOT runner)
> **Target Doc:** `docs/testing.md`
> **Inbound Consumers:** Developers, CI pipelines, and mutation-testing runs
> **Outbound Dependencies:** `MoonTTS.Domain`, `MoonTTS.Core`, `MoonTTS.Engine.Protocol`, `MoonTTS.Infrastructure`, `MoonTTS.CLI`, `MoonTTS.Avalonia`, and compile-linked pure C# engine files

---

## 1. Purpose & Boundaries

**Owns:**
- Automated verification of domain invariants, core managers, utilities, DSP, binary IPC protocols, persistence, engine discovery, HTTP downloads, OS audio/shortcut/overlay adapter pure logic, host-OS platform suites (`Linux`, `Windows`, `MacOS`), CLI commands, Avalonia ViewModels/localization, and pure C# engine worker helpers.
- Shared hand-written in-memory test doubles under `MoonTTS.Tests/Fakes/` and OS-aware execution attributes under `MoonTTS.Tests/Attributes/`.
- Regression coverage for previously tracked `KnownBug` defects, mutation-hardening fixes, and behavioral hardening fixes.

**Does NOT Own:**
- Per-test documentation or enumeration of individual unit test methods (overview only).
- Native AOT publication checks (the test runner runs on standard `net10.0`).
- Live GUI rendering or native ONNX/`libespeak-ng` inference.

---

## 2. Suite Structure & Key Artifacts

`MoonTTS.Tests/` contains **58 files**: `MoonTTS.Tests.csproj`, **2 OS-attribute infrastructure files** in `Attributes/`, **46 test files** across 8 directories (including `Platforms/{Linux,Windows,MacOS}/`, `Avalonia/Wave5AvaloniaTests.cs`, `Avalonia/SettingsChildViewModelsTests.cs`, `Engines/KokoroDirectOnnxTests.cs`, and `Engines/SanoEngineTests.cs`), and **9 hand-written fakes** in `Fakes/`.

### Test Directories

| Directory | Files | Primary Targets & Sibling Docs |
| :--- | :---: | :--- |
| `Attributes/` | 2 | [`TargetOs.cs`](../MoonTTS.Tests/Attributes/TargetOs.cs), [`OsFactAttribute.cs`](../MoonTTS.Tests/Attributes/OsFactAttribute.cs) — OS-gated `[OsFact]`/`[OsTheory]` attributes and `OsTraitDiscoverer` |
| `Domain/` | 5 | [modules/domain.md](modules/domain.md) — `Result`, `AudioFormat`, `ModelId`, `ShortcutCombo`, entities & value objects |
| `EngineProtocol/` | 3 | [modules/engine-protocol.md](modules/engine-protocol.md) — `AudioDsp`, `EngineIpcProtocol`, `EngineWorkerBase` |
| `Core/` | 12 | [modules/core/speech-and-engine.md](modules/core/speech-and-engine.md), [modules/core/managers-and-utilities.md](modules/core/managers-and-utilities.md) — pipeline, provider, managers, `TextSplitter`, `PathSanitizer`, `PlatformPathProvider`, `WavWriter`/`FormatReader` |
| `Infrastructure/` | 9 | [modules/infrastructure/audio.md](modules/infrastructure/audio.md), [modules/infrastructure/engine-host.md](modules/infrastructure/engine-host.md), [modules/infrastructure/daemon.md](modules/infrastructure/daemon.md), [modules/infrastructure/persistence.md](modules/infrastructure/persistence.md), [modules/infrastructure/os-integration.md](modules/infrastructure/os-integration.md) — IPC, catalog, voice store, downloader, JSON repo, Linux audio, SIMD, and cross-platform OS-adapter pure logic |
| `CLI/` | 2 | [modules/cli.md](modules/cli.md) — CLI commands and `DeviceFinder` |
| `Avalonia/` | 6 | [modules/avalonia/viewmodels.md](modules/avalonia/viewmodels.md) — ViewModels, `LocalizationService`, `SettingsChildViewModelsTests`, and `Wave5AvaloniaTests` (`TransientStatusBanner`, `SettingsTheme`, `SettingsViewModel` clone/save & async device loading) |
| `Engines/` | 6 | [modules/engines/kitten.md](modules/engines/kitten.md), [modules/engines/kokoro.md](modules/engines/kokoro.md), [modules/engines/mbrola.md](modules/engines/mbrola.md), [modules/engines/sano.md](modules/engines/sano.md) — compile-linked pure C# helpers including `KokoroDirectOnnxTests` and `SanoEngineTests` |
| `Platforms/{Linux,Windows,MacOS}/` | 3 | Host-OS suites for OS-native factories, `LinuxProcessRunner`, WASAPI/Win32 hook/`.exe` lookup, and macOS CoreAudio/Carbon TIS |

### Hand-Written Fakes (`MoonTTS.Tests/Fakes/`)

| Fake Class | Implements | Role |
| :--- | :--- | :--- |
| [`FakeAudioPlayer.cs`](../MoonTTS.Tests/Fakes/FakeAudioPlayer.cs) | `IAudioPlayer` | Records device, volume, pause/resume/stop counts, `PlayPcmAsync`, and `StreamPcmAsync` calls with optional delegates |
| [`FakeModelDownloader.cs`](../MoonTTS.Tests/Fakes/FakeModelDownloader.cs) | `IModelDownloader` | Captures call count, model, destination, progress sink, and cancellation token with an overridable handler |
| [`FakeModelRegistry.cs`](../MoonTTS.Tests/Fakes/FakeModelRegistry.cs) | `IModelRegistry` | In-memory `Engines`/`Models` lists with lookup and `RefreshCount` tracking |
| [`FakeSpeechPipeline.cs`](../MoonTTS.Tests/Fakes/FakeSpeechPipeline.cs) | `ISpeechPipeline` | Records speak/play calls and writes a valid 4-byte-PCM WAV when `ExportPath` is requested |
| [`FakeTtsEngine.cs`](../MoonTTS.Tests/Fakes/FakeTtsEngine.cs) | `ITtsEngine` | Yields a deterministic 4-byte PCM chunk per sentence and tracks voices, speeds, and `DisposeCount` |
| [`FakeTtsEngineFactory.cs`](../MoonTTS.Tests/Fakes/FakeTtsEngineFactory.cs) | `ITtsEngineFactory` | Tracks requested `ModelId` values and delegates engine creation via `CreateHandler` |
| [`FakeTtsEngineProvider.cs`](../MoonTTS.Tests/Fakes/FakeTtsEngineProvider.cs) | `ITtsEngineProvider` | Returns a configured `EngineToReturn`, tracks `GetEngineCallCount`, and raises `OnEngineChanged` |
| [`InMemoryConfigurationRepository.cs`](../MoonTTS.Tests/Fakes/InMemoryConfigurationRepository.cs) | `IConfigurationRepository` | Stores configs/lists in memory, seeds a `"Default"` profile, counts saves, and raises change events |
| [`TestPathProvider.cs`](../MoonTTS.Tests/Fakes/TestPathProvider.cs) | `IPathProvider`, `IDisposable` | Roots all paths in a unique temp directory, supports forced `FailureMessage`, and deletes on dispose |

---

## 3. Testing Conventions & Commands

- **Zero Reflection Mocking:** All doubles are hand-written in `Fakes/` to stay aligned with the solution's AOT-friendly design and avoid mocking-framework dependencies.
- **Compile-Linked Engine Sources:** [`MoonTTS.Tests.csproj`](../MoonTTS.Tests/MoonTTS.Tests.csproj) links 16 pure C# files directly under `EngineSources\` (without referencing native ONNX/`libespeak-ng` projects):
  - Kitten: `NpzVoiceLoader.cs`, `KittenModelConfig.cs`, `KittenVoices.cs`, `EspeakPhonemizer.cs`
  - Kokoro: `KokoroVoices.cs`, `KokoroTokenizer.cs`, `KokoroVoiceLoader.cs`
  - Mbrola: `MbrolaVoices.cs`, `EspeakMbrolaNative.cs`, `MbrolaWorker.cs`
  - Sano: `SanoModelConfig.cs`, `SanoVoices.cs`, `SanoPhonemizer.cs`, `SanoNanoFront.cs`, `SanoNanoDsp.cs`, `SanoWorker.cs`
- **Unsafe Code:** `AllowUnsafeBlocks` is enabled in `MoonTTS.Tests.csproj` to support linked native interop/buffer helpers.
- **`InternalsVisibleTo`:** Production assemblies (`Core`, `Infrastructure`, `Avalonia`, `CLI`) expose internal helpers to `MoonTTS.Tests` where direct unit testing is required without widening public APIs.
- **Cross-Platform OS-Aware Execution (Hybrid Design):**
  - All platform test files (`Platforms/Linux/`, `Platforms/Windows/`, `Platforms/MacOS/`) compile on **every OS**, preventing silent compile rot during refactors.
  - OS-specific tests are decorated with `[OsFact(TargetOs.Linux | Windows | MacOS | Unix)]` or `[OsTheory(...)]`. `OsTraitDiscoverer` automatically emits `[Trait("OS", "<target>")]`, and [`MoonTTS.Tests.csproj`](../MoonTTS.Tests/MoonTTS.Tests.csproj) sets a default MSBuild `<VSTestTestCaseFilter>` by host OS (`Condition="'$(VSTestTestCaseFilter)' == ''"`):
    - **Linux:** `OS!=Windows&OS!=MacOS` (runs cross-platform + `Linux` + `Unix`, **0 Skipped**)
    - **Windows:** `OS!=Linux&OS!=MacOS&OS!=Unix` (runs cross-platform + `Windows`, **0 Skipped**)
    - **macOS:** `OS!=Linux&OS!=Windows` (runs cross-platform + `MacOS` + `Unix`, **0 Skipped**)
  - If an IDE runner (e.g., JetBrains Rider "Run All Tests"), Stryker.NET, or an explicit `--filter` invokes a non-host OS test directly, `[OsFact]`/`[OsTheory]` sets `Skip` cleanly instead of failing with `DllNotFoundException` or `PlatformNotSupportedException`.
  - [`.github/workflows/tests.yml`](../.github/workflows/tests.yml) runs the full build (`-warnaserror`) and test suite across `ubuntu-latest`, `windows-latest`, and `macos-latest` on every push and pull request.

### Commands

```bash
# Build solution
dotnet build MoonTTS.slnx

# Run full test suite (automatically runs cross-platform + current host OS, 0 Skipped)
dotnet test MoonTTS.Tests/MoonTTS.Tests.csproj

# Run only host-OS-tagged tests (overrides default MSBuild filter)
dotnet test MoonTTS.Tests/MoonTTS.Tests.csproj --no-build --filter "OS=Linux|OS=Unix"

# Run without rebuilding (ensure fresh build after Stryker)
dotnet test MoonTTS.Tests/MoonTTS.Tests.csproj --no-build
```

### Mutation Testing (Stryker.NET 5.2.0)

- Run from `MoonTTS.Tests/` using `-p` for a single target project or `-tp` when specifying the test project explicitly.
- Pass `-O <dir>` pointing **outside** the repository so Stryker reports/artifacts never pollute the working tree.
- Exclude `App.axaml.cs` (GUI bootstrap) from mutation scope.
- Always **rebuild** after a Stryker run before executing `dotnet test --no-build`, since Stryker mutates intermediate/build outputs.

---

## 4. Domain & Technical Invariants Verified

- **`Result` / `Result<T>` Contracts:** Failure/success propagation without leaking business exceptions across boundaries.
- **AOT JSON Serialization:** Round-trip serialization of persistent models and collections via `AppJsonContext`.
- **Atomic Persistence:** `.tmp` write + `File.Move` semantics for configuration and voice stores.
- **Dynamic Paths (`IPathProvider`):** Path resolution and sanitization independent of hardcoded user directories.
- **Dynamic Audio Formats:** `AudioFormat` and `FormatReader` header inspection rather than hardcoded sample rates.
- **Binary IPC Framing:** `DaemonIpcProtocol` and `EngineIpcProtocol` raw PCM framing without Base64 JSON embedding.
- **Resolved Defect History:** **1,313** tests pass on Linux with **0 Skipped**, 0 warnings, and 0 errors (plus compiled Windows and macOS host suites verified via `.github/workflows/tests.yml`), covering the 63 previously tracked `KnownBug` defects (71 failing cases), 6 mutation-hardening fixes, all 41/41 audit findings across Waves A–E, `ARCH-02`, `ARCH-03`, `SEC-01` (manifest SHA-256 integrity), `SEC-04` (direct ONNX Kokoro worker), and the `SpeechPipeline` queue-epoch `Stop()` race fix.

---

## 5. Concurrency, Timing & Isolation Notes

- **Filesystem Isolation:** Tests use `TestPathProvider`, which allocates a unique `moontts-tests-<guid>` temp root and performs best-effort recursive cleanup in `Dispose()`.
- **Parallel Safety:** Fakes (`FakeAudioPlayer`, `FakeSpeechPipeline`, `FakeTtsEngine`, `FakeTtsEngineFactory`, `FakeTtsEngineProvider`) use `ConcurrentQueue<T>` and `Interlocked`/`Volatile` counters for safe concurrent access.
- **Avoiding Global State Races:** Avoid mutating shared process environment variables in parallel tests; prefer injected `IPathProvider` and in-memory fakes.
- **Deterministic Progress:** Progress reporting and streaming tests use deterministic payloads (such as `FakeTtsEngine`'s 4-byte PCM chunk) rather than wall-clock sleeps.

---

## 6. Known Coverage Gaps & Boundaries

- **Avalonia GUI Bootstrap:** `App.axaml.cs` windowing/startup lifecycle is excluded from automated unit/mutation runs.
- **Hardware-Dependent Audio/Display Drivers:** Headless CI runners may lack physical audio endpoints or display servers (X11 `DISPLAY`); host-OS tests assert graceful `Result`/no-op handling in those environments.
- **Native Inference Runtimes:** Live ONNX Runtime inference and native `libespeak-ng` synthesis are outside this suite's boundary.
- **Stdio Worker Loop:** `EngineWorkerRunner`'s end-to-end stdio process loop is not exercised directly by unit tests.

---

## 7. External & Tooling Dependencies

| Package / Tool | Version | Role |
| :--- | :---: | :--- |
| `Microsoft.NET.Test.Sdk` | `17.13.0` | .NET test host and discovery |
| `xunit` | `2.9.3` | Test framework and assertions |
| `xunit.runner.visualstudio` | `3.0.2` | VSTest adapter (`PrivateAssets=all`) |
| Stryker.NET | `5.2.0` | External CLI tool for mutation testing (not a `.csproj` package reference) |

---

## 8. Cross-References & Notes

- **Documentation Index:** See [`docs/README.md`](README.md) and [`MoonTTS.md`](../MoonTTS.md) for the full architecture and module map.
- **Suite Inventory:** 57 files total (`MoonTTS.Tests.csproj`, 2 OS-attribute infrastructure files in `Attributes/`, 9 AOT-safe fakes in `MoonTTS.Tests/Fakes/`, and 45 test files spanning `Domain`, `EngineProtocol`, `Core`, `Infrastructure`, `CLI`, `Avalonia`, `Engines`, and `Platforms/{Linux,Windows,MacOS}`).
- **Compile-Linked Engine Coverage:** Pure C# logic from [`Engines/Kitten`](modules/engines/kitten.md), [`Engines/Kokoro`](modules/engines/kokoro.md), and [`Engines/Mbrola`](modules/engines/mbrola.md) is compile-linked directly into `MoonTTS.Tests` so unit and mutation tests run without requiring native `libespeak-ng` or ONNX Runtime binaries.
