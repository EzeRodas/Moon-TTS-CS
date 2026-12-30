# Moon-TTS Documentation Index

> **Repository Entry Point:** [`MoonTTS.md`](../MoonTTS.md)  
> **Stack:** .NET 10.0 · 100% Native AOT · Avalonia UI 12.1 · Clean Architecture / DDD

---

## 1. Cross-Cutting Architecture

Start here to understand how Moon-TTS works end-to-end across layers and operating systems:

| Document | Contents |
| :--- | :--- |
| [System Overview & Build Pipeline](architecture/system-overview.md) | Clean/DDD layer topology, dependency graph, DI singleton invariants, solution layout, Windows Inno Setup installer, and CI release workflow. |
| [Speech & Audio Pipeline](architecture/speech-and-audio-pipeline.md) | End-to-end speech synthesis flow, unified playback state machine, queueing/cancellation, dynamic audio geometry, SIMD scaling, and dual-sink / virtual mic routing. |
| [IPC Protocols](architecture/ipc-protocols.md) | All four IPC channels: Host ↔ Engine Worker binary framing, CLI ↔ Daemon binary streaming, CLI Playback Control pipe, and Desktop Single-Instance pipe. |
| [Native AOT, Persistence & Model Lifecycle](architecture/native-aot-and-persistence.md) | Zero-reflection Native AOT rules, `AppJsonContext`, `IPathProvider` storage layout, atomic JSON persistence, live hot-reload, and model discovery/download/hot-swap/deletion. |
| [Cross-Platform OS Integration](architecture/os-integration.md) | OS capability matrix, single-instance toggle, fullscreen window overlays (X11/XWayland/Gamescope, Win32, macOS), global shortcuts (Wayland Portal, X11, Win32, Carbon), and software rendering. |

---

## 2. Developer Guides & Wire Specifications

| Document | Contents |
| :--- | :--- |
| [Building Moon-TTS](guides/Building.md) | Step-by-step instructions to build the GUI, CLI, native `libespeak-ng` + MBROLA library, all three engine workers, and the Windows installer from a clean `git clone`. |
| [Implementing a Moon-TTS Engine](guides/Implementing-Engines.md) | Practical step-by-step guide to creating, installing, and testing a new out-of-process TTS engine worker in C# or any other language. |
| [Engine IPC Specification (`IPC-engine-model.md`)](IPC-engine-model.md) | Formal out-of-process engine wire protocol specification, manifest schemas (`engine.json`, `voices.json`), and standalone Python worker template. |

---

## 3. Module Reference Documentation

Deep-dive contracts, invariants, concurrency rules, and failure modes for every layer and worker:

### Core Contracts & Application Layer
- **Domain:** [`MoonTTS.Domain`](modules/domain.md) — Entities, value objects (`ModelId`, `ModelMetadata`, `ShortcutCombo`), `Result`/`Result<T>`, audio contracts, and port interfaces.
- **Engine Protocol:** [`MoonTTS.Engine.Protocol`](modules/engine-protocol.md) — Binary 8-byte framing, opcodes, source-generated manifest/message DTOs, `EngineWorkerBase`, `EngineWorkerRunner`, and shared `AudioDsp`.
- **Core — Speech & Engine:** [`MoonTTS.Core` (Speech & Engine)](modules/core/speech-and-engine.md) — `SpeechPipeline`, `TtsEngineProvider`, `EmptyTtsEngine`, `TextSplitter`, `FormatReader`, and `WavWriter`.
- **Core — Managers & Utilities:** [`MoonTTS.Core` (Managers & Utilities)](modules/core/managers-and-utilities.md) — `SettingsManager`, `HotkeyManager`, `DictionaryManager`, `HistoryManager`, `ProfileManager`, `DownloadManager`, `PlatformPathProvider`, `PathResolver`, `PathSanitizer`, and `AppLogger`.

### Infrastructure Subsystems (`MoonTTS.Infrastructure`)
- **Audio:** [Audio Subsystem](modules/infrastructure/audio.md) — `AudioPlayerManager`, `SimdAudioProcessor`, Linux (`paplay`/`pw-play`, virtual mic, device enumerator), Windows WASAPI, and macOS CoreAudio.
- **Engine Host & Downloader:** [Engine Host & Model Downloader](modules/infrastructure/engine-host.md) — `EngineCatalog`, `EngineProcess`, `ExternalTtsEngine`, `EngineVoiceStore`, `TtsEngineFactory`, and resumable `HttpModelDownloader`.
- **Background IPC Daemon:** [Background IPC Daemon](modules/infrastructure/daemon.md) — `DaemonServer`, `DaemonClient`, `DaemonIpcProtocol`, and binary frame DTOs.
- **Persistence & AOT JSON:** [Persistence & AOT Serialization](modules/infrastructure/persistence.md) — `JsonConfigurationRepository`, `AppJsonContext`, and `ModelIdJsonConverter`.
- **OS Integration:** [Global Shortcuts & Window Overlays](modules/infrastructure/os-integration.md) — `GlobalShortcutManager`, `WindowOverlayManager`, Wayland/X11/Windows/macOS hooks and overlay helpers.

### Frontends (`MoonTTS.CLI` & `MoonTTS.Avalonia`)
- **CLI:** [`MoonTTS.CLI` (`mtts`)](modules/cli.md) — `System.CommandLine` command tree (`play`, `pause`, `stop`, `model`, `voice`, `output`, `mic`, `daemon`) and responsive `Terminal` UI.
- **Avalonia — Shell & Services:** [Avalonia Shell, Views & Services](modules/avalonia/shell-and-services.md) — `Program`, `App`, `MainWindow` (`780 × 60`), `SettingsWindow` + reusable controls (`ModelSelectorControl`, `AudioChannelCard`) + 7 `Views/Tabs/*` views, `Styles/SettingsTheme.axaml`, `WindowService`, `IOsShellService`/`OsShellService`, `TransientStatusBanner`, `LocalizationService`, `SingleInstanceService`, and bundled locales.
- **Avalonia — ViewModels:** [Avalonia ViewModels](modules/avalonia/viewmodels.md) — `ViewModelBase`, `MainViewModel`, slim `SettingsViewModel` coordinator, and 7 per-tab child ViewModels (`General`, `Audio`, `Engine`, `Dictionary`, `History`, `Hotkeys`, `EngineManagement`).

### Out-of-Process Engine Workers (`Engines/`)
- **Kitten:** [KittenTTS 2.0 ONNX Worker](modules/engines/kitten.md) — Multilingual ONNX worker, `NpzVoiceLoader`, `EspeakPhonemizer`, commit-pinned SHA-256 manifest, and shared `Engines/Native/espeak-ng/EspeakNativeAssets.targets`.
- **Kokoro:** [Kokoro Direct ONNX Worker](modules/engines/kokoro.md) — Direct `Microsoft.ML.OnnxRuntime` + `MisakiSharp` worker (`KokoroTokenizer`, `KokoroVoiceLoader`, `KokoroPhonemizer`), `RunOptions.Terminate` cancellation, and SHA-256 verified voice archives.
- **MBROLA:** [eSpeak NG + MBROLA Diphone Worker](modules/engines/mbrola.md) — Native `libespeak-ng` + MBROLA `[LibraryImport]` worker, 8-tap Lanczos-4 windowed-sinc resampling, commit-pinned SHA-256 manifest, and shared native build scripts in `Engines/Native/espeak-ng/`.
- **Sano:** [sanoTTS Nano Streaming Worker](modules/engines/sano.md) — Pure-C# Native AOT 24 kHz harmonic-plus-noise streaming worker (`SanoNanoFront`, `SanoNanoDsp`, `SanoPhonemizer`), Heart Nano + 20-language Clean Studio Nano pack, commit-pinned SHA-256 manifest, and shared `Engines/Native/espeak-ng/EspeakNativeAssets.targets`.

---

## 4. Testing & Verification

- **Test Suite Overview:** [`docs/testing.md`](testing.md) — 5-tier xUnit architecture with OS-aware automatic filtering (`1,349` passing tests on Linux with `0 Skipped`, plus Windows and macOS host suites), hand-written AOT-safe fakes, compile-linked pure C# engine tests, manifest SHA-256 verification, multi-OS CI matrix, and Stryker.NET 5.2.0 mutation-testing workflow.
