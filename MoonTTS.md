# Moon-TTS: System Architecture & Technical Entry Point

> **Repository:** **Moon-TTS-CS**  
> **Target Framework:** .NET 10.0 (100% Native AOT Compiled)  
> **UI Framework:** Avalonia UI 12.1 (Fluent · Cross-Platform Desktop · X11 Software Rendering · Single-Instance)  
> **Speech Engines:** Out-of-process workers over binary stdio IPC (any language; Kokoro ONNX, KittenTTS 2.0 ONNX, and eSpeak NG + MBROLA diphone workers ship in `Engines/`)  
> **Audio Architecture:** Dynamic PCM Streaming (`ReadOnlyMemory<byte>`), Dual-Sink Output, `paplay`/`pw-play` · WASAPI · CoreAudio, Linux Virtual Microphone, In-Place SIMD DSP  
> **Full Documentation:** Browse the complete module and architecture docs in **[`docs/README.md`](docs/README.md)**

---

## 1. Purpose & Scope

**Moon-TTS** is a low-latency, 100% offline local Text-to-Speech (TTS) desktop and CLI **accessibility** tool built in C# using Clean Architecture and Domain-Driven Design (DDD).

### Core Use Cases
1. **Live Voice Chat & Gaming:** Routes synthesized speech simultaneously to a monitor/virtual microphone output (native `Moon-TTS_Sink` / `Moon-TTS_Mic` on Linux; VB-Cable / BlackHole on Windows/macOS) and local headphones with independent live volume control.
2. **Instant Desktop HUD:** A frameless, transparent floating input bar (`776 × 56`) toggled globally via OS shortcuts (e.g. `Ctrl+Alt+M`) that overlays borderless fullscreen apps without graphics hooking or taskbar intrusion.
3. **Hotkey Soundboard Profiles:** Pre-renders phrase clips into isolated profiles (`audio/profiles/<profile>/`) for instant zero-inference playback via global shortcuts.
4. **Phonetic Replacement Dictionary:** Lock-free compiled single-pass regex word substitution (`dictionary.json`) for names, slang, and acronyms prior to synthesis.
5. **Headless CLI & Background Daemon (`mtts`):** Full terminal control (`play`, `pause`, `stop`, `model`, `voice`, `output`, `mic`, `daemon`) backed by a binary-framed named-pipe daemon with a 5-minute idle auto-shutdown timer to eliminate model cold-start latency.

### Non-Goals
- **Not a Cloud TTS Client:** 100% local offline inference; network access is used solely to download optional model weights.
- **Not a Screen Reader:** Does not hook OS accessibility trees or replace NVDA/JAWS/Orca.
- **Not a DAW:** Optimized strictly for low-latency voice streaming, boundary de-clicking, and dual-sink routing.

---

## 2. Architecture & Documentation Map

Dependencies strictly flow inward toward `MoonTTS.Domain`; out-of-process speech engines are never linked into the host binaries.

```mermaid
flowchart TD
    Avalonia["MoonTTS.Avalonia (Desktop GUI)"] --> Core["MoonTTS.Core (Application Services)"]
    Avalonia --> Infra["MoonTTS.Infrastructure (Adapters)"]
    CLI["MoonTTS.CLI (mtts & Daemon Host)"] --> Core
    CLI --> Infra
    Infra --> Core
    Infra --> Domain["MoonTTS.Domain (Contracts & Models)"]
    Infra --> Proto["MoonTTS.Engine.Protocol (Binary Framing & DSP)"]
    Core --> Domain
    Infra -. "Binary Stdio IPC" .-> Workers["Engines/{Kokoro, Kitten, Mbrola}"]
    Workers --> Proto
```

### Cross-Cutting Architecture Specifications
- **[System Overview & Build Pipeline](docs/architecture/system-overview.md)** — Layer topology, DI singleton invariants (`ITtsEngineProvider`), `MoonTTS.slnx`, `Directory.Build.targets`, Windows Inno Setup (`installer.iss`), and GitHub Actions CI.
- **[Speech & Audio Pipeline](docs/architecture/speech-and-audio-pipeline.md)** — End-to-end synthesis flow, unified playback state machine (`QueueSpeech`, WAV/history replay, cancellation), `FormatReader`/`WavWriter`, 8/16/24/32-bit `SimdAudioProcessor`, and dual-sink output.
- **[IPC Protocols](docs/architecture/ipc-protocols.md)** — All four IPC channels: Host ↔ Engine Worker (8-byte binary framing), CLI ↔ Daemon (5-byte binary framing), CLI Playback Control pipe, and Desktop Single-Instance pipe.
- **[Native AOT, Persistence & Model Lifecycle](docs/architecture/native-aot-and-persistence.md)** — Zero-reflection AOT rules, `AppJsonContext`, dynamic `IPathProvider` storage layout, atomic `.tmp` + `File.Move` persistence, live hot-reload, and model discovery/resumable download/hot-swap/safe deletion.
- **[Cross-Platform OS Integration](docs/architecture/os-integration.md)** — Linux (Wayland Portal / X11 / XWayland / Gamescope), Windows (Win32 `RegisterHotKey` / COM `ITaskbarList2`), macOS (Carbon `RegisterEventHotKey` / `NSWindow`), and low-memory X11 software rendering (<75 MB RSS).

### Developer Guides & Wire Specification
- **[Building Moon-TTS](docs/guides/Building.md)** — Clean-clone build instructions for Linux, Windows, and macOS (including native `libespeak-ng` + MBROLA).
- **[Implementing an Engine](docs/guides/Implementing-Engines.md)** — Practical guide to building, installing, and testing a new out-of-process TTS engine worker.
- **[Engine IPC Specification (`IPC-engine-model.md`)](docs/IPC-engine-model.md)** — Wire framing, opcodes, manifest schemas (`engine.json`, `voices.json`), and standalone Python worker template.

---

## 3. Solution & Module Reference

| Layer / Area | Project Path | Detailed Documentation |
| :--- | :--- | :--- |
| **Domain** | `MoonTTS.Domain/` | [domain.md](docs/modules/domain.md) — Entities (`AppConfig`, `UiStrings`, etc.), value objects (`ModelId`, `ModelMetadata`, `ShortcutCombo`), `Result`/`Result<T>`, `Exceptions`, `AppConstants` (`MaxHistoryEntries = 20`, `MaxHotkeyEntries = 20`, `MaxDictionaryEntries = 500`), and 11 port interfaces (`IPathProvider`, `ISpeechPipeline`, `IAudioPlayer`, etc.). |
| **Engine Protocol** | `MoonTTS.Engine.Protocol/` | [engine-protocol.md](docs/modules/engine-protocol.md) — 8-byte `'M' 'T'` binary framing (32 MiB guard), opcodes, `EngineProtocolJsonContext`, `EngineWorkerBase`, `EngineWorkerRunner`, and shared `AudioDsp` (3 ms/5 ms de-clicking, SIMD float-to-PCM16). |
| **Core — Speech & Engine** | `MoonTTS.Core/` | [speech-and-engine.md](docs/modules/core/speech-and-engine.md) — `SpeechPipeline`, `TtsEngineProvider`, `EmptyTtsEngine`, `TextSplitter`, `FormatReader`, and `WavWriter`. |
| **Core — Managers & Utilities** | `MoonTTS.Core/` | [managers-and-utilities.md](docs/modules/core/managers-and-utilities.md) — `SettingsManager`, `HotkeyManager`, `DictionaryManager`, `HistoryManager` (delegating replay via `ISpeechPipeline`), `ProfileManager`, `DownloadManager`, `PlatformPathProvider`, `PathResolver`, `PathSanitizer`, and `AppLogger`. |
| **Infrastructure — Audio** | `MoonTTS.Infrastructure/Audio/` | [audio.md](docs/modules/infrastructure/audio.md) — `AudioPlayerManager`, 8/16/24/32-bit `SimdAudioProcessor`, Linux (`paplay`/`pw-play`, `pactl`/`wpctl`, `Moon-TTS_Sink`/`Moon-TTS_Mic`), Windows WASAPI COM, and macOS CoreAudio `AudioQueue`. |
| **Infrastructure — Engine Host** | `MoonTTS.Infrastructure/Tts/` | [engine-host.md](docs/modules/infrastructure/engine-host.md) — `EngineCatalog` (symlink containment), `EngineProcess` (anti-desync drain, Win32 Job Object), `ExternalTtsEngine` (crash-loop guard), `EngineVoiceStore`, `TtsEngineFactory`, and resumable `HttpModelDownloader`. |
| **Infrastructure — Daemon** | `MoonTTS.Infrastructure/Daemon/` | [daemon.md](docs/modules/infrastructure/daemon.md) — `DaemonServer` (`_lastActivityTick` 5-min watchdog, hot-reload), `DaemonClient`, and 5-byte `DaemonIpcProtocol` DTOs. |
| **Infrastructure — Persistence** | `MoonTTS.Infrastructure/Persistence/` | [persistence.md](docs/modules/infrastructure/persistence.md) — `JsonConfigurationRepository` (atomic `.tmp` + `File.Move`, `IPathProvider`), `AppJsonContext`, and `ModelIdJsonConverter`. |
| **Infrastructure — OS Integration** | `MoonTTS.Infrastructure/OS/` | [os-integration.md](docs/modules/infrastructure/os-integration.md) — Wayland Portal (`DBusAddress.Session`), X11 (`XGrabKey` + `poll()`), Win32 (`RegisterHotKey`), macOS Carbon (`RegisterEventHotKey` + `MacDynamicKeyMap`), and X11/Windows/macOS overlay helpers. |
| **CLI (`mtts`)** | `MoonTTS.CLI/` | [cli.md](docs/modules/cli.md) — `System.CommandLine` tree (`play`, `pause`, `stop`, `model`, `voice`, `output`, `mic`, `daemon`), `DeviceFinder`, `PlaybackControlPipeName`, and responsive `Terminal` UI. |
| **Avalonia — Shell & Services** | `MoonTTS.Avalonia/` | [shell-and-services.md](docs/modules/avalonia/shell-and-services.md) — `Program` (software rendering), `App` (DI + tray + global shortcuts), reflection-free `ViewLocator`, `MainWindow`, `SettingsWindow` (Quick `320 × 520` / Advanced `760 × 540`), `WindowService`, `LocalizationService` (`en`/`es` + custom locales), and `SingleInstanceService`. |
| **Avalonia — ViewModels** | `MoonTTS.Avalonia/ViewModels/` | [viewmodels.md](docs/modules/avalonia/viewmodels.md) — `ViewModelBase`, `MainViewModel`, `SettingsViewModel` (250 ms debounced auto-save + live hot-reload), and child ViewModels (`Dictionary`, `History`, `Hotkeys`, `EngineManagement`). |
| **Engine Workers** | `Engines/{Kitten,Kokoro,Mbrola}/` | [kitten.md](docs/modules/engines/kitten.md) (KittenTTS 2.0 ONNX + `NpzVoiceLoader` + `EspeakPhonemizer`) · [kokoro.md](docs/modules/engines/kokoro.md) (Kokoro ONNX + `PruneUnusedKokoroVoices`) · [mbrola.md](docs/modules/engines/mbrola.md) (eSpeak NG + MBROLA diphone + 4-tap Catmull-Rom cubic resampling, 49 curated voices across 36 BCP-47 locales / 30 languages). |
| **Testing** | `MoonTTS.Tests/` | [testing.md](docs/testing.md) — 5-tier xUnit suite with OS-aware `[OsFact]`/`[OsTheory]` filtering (**1,249 passing tests on Linux, 0 Skipped**, plus compiled Windows & macOS suites verified by `.github/workflows/tests.yml`), hand-written AOT-safe fakes, compile-linked engine tests, and Stryker.NET 5.2.0 mutation testing. |

---

## 4. Quick Commands

```bash
# Build entire solution
dotnet build MoonTTS.slnx

# Run full unit test suite (automatically runs cross-platform + current OS tests, 0 Skipped)
dotnet test MoonTTS.Tests/MoonTTS.Tests.csproj

# Run GUI / CLI in development mode
dotnet run --project MoonTTS.Avalonia/ -f net10.0 --
dotnet run --project MoonTTS.CLI/ -f net10.0 -- --help

# Publish Native AOT CLI binary
dotnet publish MoonTTS.CLI/MoonTTS.CLI.csproj
```

For full multi-platform Native AOT build steps (including compiling `libespeak-ng` + MBROLA and publishing engine workers), see [`docs/guides/Building.md`](docs/guides/Building.md).

---

## 5. Technical Highlights

1. **Zero-Copy Dynamic Audio Pipeline:** Streams `ReadOnlyMemory<byte>` PCM chunks end-to-end with dynamic `AudioFormat`/`FormatReader` geometry, in-place 8/16/24/32-bit `SimdAudioProcessor` volume scaling, and conditional 44-byte RIFF header pre-allocation.
2. **100% Native AOT Across Host & Workers:** Zero runtime reflection (`AppJsonContext`, `EngineProtocolJsonContext`, `KittenJsonContext`, compiled XAML bindings, `[GeneratedRegex]`, manual COM vtables, and `Tmds.DBus.Protocol`).
3. **Out-of-Process Crash-Isolated Engines:** Language-agnostic binary stdio IPC keeps core host binaries lean (~20 MB) and isolates ONNX Runtime and pronunciation dictionaries from the host.
4. **Cross-Platform Fullscreen Accessibility HUD:** Standard window-manager hints (X11/XWayland/Gamescope, Win32 `ITaskbarList2`, macOS `NSWindow`) overlay borderless fullscreen apps without graphics hooking, running under ~75 MB idle RSS via X11 software rendering.
5. **Atomic Persistence & Dynamic Path Resolution:** `IPathProvider` resolves OS directories dynamically as `Result<string>`, while `JsonConfigurationRepository` and `EngineVoiceStore` persist state atomically via `.tmp` + `File.Move`.
