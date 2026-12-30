# MoonTTS.Tests — Testing Overview

> **Project / Scope:** `MoonTTS.Tests` (xUnit test suite, `net10.0`, non-AOT runner)
> **Target Doc:** `docs/testing.md`
> **Inbound Consumers:** Developers, CI pipelines, and mutation-testing runs
> **Outbound Dependencies:** `MoonTTS.Domain`, `MoonTTS.Core`, `MoonTTS.Engine.Protocol`, `MoonTTS.Infrastructure`, `MoonTTS.CLI`, `MoonTTS.Avalonia`, and compile-linked pure C# engine files

---

## 1. Purpose & Boundaries

**Owns:**
- Automated verification of domain invariants, core managers, utilities, DSP, binary IPC protocols, persistence, engine discovery, HTTP downloads, Linux audio adapters, CLI commands, Avalonia ViewModels/localization, and pure C# engine worker helpers.
- Shared hand-written in-memory test doubles under `MoonTTS.Tests/Fakes/`.
- Regression coverage for previously tracked `KnownBug` defects and mutation-hardening fixes.

**Does NOT Own:**
- Per-test documentation or enumeration of individual unit test methods (overview only).
- Native AOT publication checks (the test runner runs on standard `net10.0`).
- Live GUI rendering, Windows/macOS OS-specific native adapter execution, or native ONNX/`libespeak-ng` inference.

---

## 2. Suite Structure & Key Artifacts

`MoonTTS.Tests/` contains **48 files**: `MoonTTS.Tests.csproj`, **38 test files** across 7 domain-aligned directories, and **9 hand-written fakes** in `Fakes/`.

### Test Directories

| Directory | Files | Primary Targets & Sibling Docs |
| :--- | :---: | :--- |
| `Domain/` | 5 | [modules/domain.md](modules/domain.md) — `Result`, `AudioFormat`, `ModelId`, `ShortcutCombo`, entities & value objects |
| `EngineProtocol/` | 3 | [modules/engine-protocol.md](modules/engine-protocol.md) — `AudioDsp`, `EngineIpcProtocol`, `EngineWorkerBase` |
| `Core/` | 12 | [modules/core/speech-and-engine.md](modules/core/speech-and-engine.md), [modules/core/managers-and-utilities.md](modules/core/managers-and-utilities.md) — pipeline, provider, managers, `TextSplitter`, `PathSanitizer`, `PlatformPathProvider`, `WavWriter`/`FormatReader` |
| `Infrastructure/` | 8 | [modules/infrastructure/audio.md](modules/infrastructure/audio.md), [modules/infrastructure/engine-host.md](modules/infrastructure/engine-host.md), [modules/infrastructure/daemon.md](modules/infrastructure/daemon.md), [modules/infrastructure/persistence.md](modules/infrastructure/persistence.md) — IPC, catalog, voice store, downloader, JSON repo, Linux audio, SIMD |
| `CLI/` | 2 | [modules/cli.md](modules/cli.md) — CLI commands and `DeviceFinder` |
| `Avalonia/` | 4 | [modules/avalonia/viewmodels.md](modules/avalonia/viewmodels.md) — ViewModels and `LocalizationService` |
| `Engines/` | 4 | [modules/engines/kitten.md](modules/engines/kitten.md), [modules/engines/kokoro.md](modules/engines/kokoro.md), [modules/engines/mbrola.md](modules/engines/mbrola.md) — compile-linked pure C# helpers |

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
- **Compile-Linked Engine Sources:** [`MoonTTS.Tests.csproj`](../MoonTTS.Tests/MoonTTS.Tests.csproj) links 8 pure C# files directly under `EngineSources\` (without referencing native ONNX/`libespeak-ng` projects):
  - Kitten: `NpzVoiceLoader.cs`, `KittenModelConfig.cs`, `KittenVoices.cs`, `EspeakPhonemizer.cs`
  - Kokoro: `KokoroVoices.cs`
  - Mbrola: `MbrolaVoices.cs`, `EspeakMbrolaNative.cs`, `MbrolaWorker.cs`
- **Unsafe Code:** `AllowUnsafeBlocks` is enabled in `MoonTTS.Tests.csproj` to support linked native interop/buffer helpers.
- **`InternalsVisibleTo`:** Production assemblies expose internal helpers to `MoonTTS.Tests` where direct unit testing is required without widening public APIs.

### Commands

```bash
# Build solution
dotnet build MoonTTS.slnx

# Run full test suite
dotnet test MoonTTS.Tests/MoonTTS.Tests.csproj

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
- **Resolved Defect History:** All **1,192** tests pass with zero warnings and zero errors, covering the 63 previously tracked `KnownBug` defects (71 failing cases), 6 mutation-hardening fixes, and behavioral hardening fixes across `SpeechPipeline`, `EngineWorkerBase`, `DaemonServer`, `HttpModelDownloader`, `WindowsAudioPlayer`, `MacAudioPlayer`, `WaylandShortcutHook`, `MacDynamicKeyMap`, `HotkeysSettingsViewModel`, `SettingsViewModel`, `MainViewModel`, `LocalizationService`, `WindowService`, and CLI output commands.

---

## 5. Concurrency, Timing & Isolation Notes

- **Filesystem Isolation:** Tests use `TestPathProvider`, which allocates a unique `moontts-tests-<guid>` temp root and performs best-effort recursive cleanup in `Dispose()`.
- **Parallel Safety:** Fakes (`FakeAudioPlayer`, `FakeSpeechPipeline`, `FakeTtsEngine`, `FakeTtsEngineFactory`, `FakeTtsEngineProvider`) use `ConcurrentQueue<T>` and `Interlocked`/`Volatile` counters for safe concurrent access.
- **Avoiding Global State Races:** Avoid mutating shared process environment variables in parallel tests; prefer injected `IPathProvider` and in-memory fakes.
- **Deterministic Progress:** Progress reporting and streaming tests use deterministic payloads (such as `FakeTtsEngine`'s 4-byte PCM chunk) rather than wall-clock sleeps.

---

## 6. Known Coverage Gaps & Boundaries

- **Avalonia GUI Bootstrap:** `App.axaml.cs` windowing/startup lifecycle is excluded from automated unit/mutation runs.
- **Non-Linux OS Adapters:** Windows (WASAPI, Win32 `RegisterHotKey`) and macOS (CoreAudio, Carbon) adapters cannot execute natively on Linux CI/dev hosts.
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
- **Suite Inventory:** 48 files total (`MoonTTS.Tests.csproj`, 9 AOT-safe fakes in `MoonTTS.Tests/Fakes/`, and 38 test files spanning `Domain`, `EngineProtocol`, `Core`, `Infrastructure`, `CLI`, `Avalonia`, and compile-linked pure C# files from `Engines/{Kitten,Kokoro,Mbrola}`).
- **Compile-Linked Engine Coverage:** Pure C# logic from [`Engines/Kitten`](modules/engines/kitten.md), [`Engines/Kokoro`](modules/engines/kokoro.md), and [`Engines/Mbrola`](modules/engines/mbrola.md) is compile-linked directly into `MoonTTS.Tests` so unit and mutation tests run without requiring native `libespeak-ng` or ONNX Runtime binaries.
