# System Overview, Architecture & Build Pipeline

> **Scope:** Cross-cutting architecture of `Moon-TTS-CS` (`.NET 10.0`, Native AOT)  
> **Related Docs:** [Documentation Index](../README.md) · [Speech & Audio Pipeline](speech-and-audio-pipeline.md) · [IPC Protocols](ipc-protocols.md) · [Native AOT & Persistence](native-aot-and-persistence.md) · [OS Integration](os-integration.md) · [Building Guide](../guides/Building.md)

---

## 1. Architectural Principles & Layer Topology

Moon-TTS follows **Clean Architecture** and **Domain-Driven Design (DDD)**. All compile-time dependencies point inward toward `MoonTTS.Domain`, while speech synthesis backends are completely decoupled into standalone out-of-process worker executables communicating over binary stdio IPC (`MoonTTS.Engine.Protocol`).

```mermaid
flowchart TD
    subgraph Entrypoints["Entrypoints & Presentation"]
        Avalonia["MoonTTS.Avalonia (Desktop HUD & Settings)"]
        CLI["MoonTTS.CLI (mtts Utility & Daemon Host)"]
    end

    subgraph Infra["MoonTTS.Infrastructure (Adapters)"]
        Audio["Audio (Linux / WASAPI / CoreAudio / SIMD)"]
        EngineHost["Engine Host (Catalog / Process / Downloader)"]
        Daemon["Daemon (Named Pipe Server & Client)"]
        Persist["Persistence (JsonConfigurationRepository & AppJsonContext)"]
        OS["OS Integration (Wayland / X11 / Win32 / macOS)"]
    end

    subgraph Core["MoonTTS.Core (Application Services)"]
        Speech["SpeechPipeline & TtsEngineProvider"]
        Managers["Settings / Hotkey / Dictionary / History / Profile / Download"]
        Utils["TextSplitter / FormatReader / WavWriter / PlatformPathProvider"]
    end

    subgraph Contracts["Pure Contracts (Zero Third-Party Dependencies)"]
        Domain["MoonTTS.Domain (Entities, Value Objects, Result<T>, Interfaces)"]
        Proto["MoonTTS.Engine.Protocol (Binary Framing, EngineWorkerBase, AudioDsp)"]
    end

    subgraph Workers["Out-of-Process Engine Workers (Not in MoonTTS.slnx)"]
        Kokoro["Engines/Kokoro (kokoro-worker)"]
        Kitten["Engines/Kitten (kitten-worker)"]
        Sano["Engines/Sano (sano-worker)"]
    end

    Avalonia --> Core
    Avalonia --> Infra
    Avalonia --> Domain
    CLI --> Core
    CLI --> Infra
    CLI --> Domain

    Infra --> Core
    Infra --> Domain
    Infra --> Proto
    Core --> Domain

    EngineHost -. "Binary Stdio IPC" .-> Kokoro
    EngineHost -. "Binary Stdio IPC" .-> Kitten
    EngineHost -. "Binary Stdio IPC" .-> Sano

    Kokoro --> Proto
    Kitten --> Proto
    Sano --> Proto
```

### Solution & Project Ownership

| Project | In `MoonTTS.slnx` | Role & Module Reference |
| :--- | :---: | :--- |
| [`MoonTTS.Domain`](../../MoonTTS.Domain/MoonTTS.Domain.csproj) | Yes | Pure domain entities, value objects, `Result`/`Result<T>`, and port interfaces ([domain.md](../modules/domain.md)). |
| [`MoonTTS.Engine.Protocol`](../../MoonTTS.Engine.Protocol/MoonTTS.Engine.Protocol.csproj) | Yes | Zero-dependency binary IPC contract, `EngineWorkerBase`, and shared worker `AudioDsp` ([engine-protocol.md](../modules/engine-protocol.md)). |
| [`MoonTTS.Core`](../../MoonTTS.Core/MoonTTS.Core.csproj) | Yes | Application services, speech orchestration, managers, path/text/WAV utilities ([speech-and-engine.md](../modules/core/speech-and-engine.md), [managers-and-utilities.md](../modules/core/managers-and-utilities.md)). |
| [`MoonTTS.Infrastructure`](../../MoonTTS.Infrastructure/MoonTTS.Infrastructure.csproj) | Yes | OS audio, engine host/downloader, background daemon, persistence, global shortcuts & overlays ([audio.md](../modules/infrastructure/audio.md), [engine-host.md](../modules/infrastructure/engine-host.md), [daemon.md](../modules/infrastructure/daemon.md), [persistence.md](../modules/infrastructure/persistence.md), [os-integration.md](../modules/infrastructure/os-integration.md)). |
| [`MoonTTS.CLI`](../../MoonTTS.CLI/MoonTTS.CLI.csproj) | Yes | `mtts` command-line tool (`System.CommandLine`) and daemon host ([cli.md](../modules/cli.md)). |
| [`MoonTTS.Avalonia`](../../MoonTTS.Avalonia/MoonTTS.Avalonia.csproj) | Yes | Native AOT desktop HUD, Settings window, ViewModels, single-instance & localization services ([shell-and-services.md](../modules/avalonia/shell-and-services.md), [viewmodels.md](../modules/avalonia/viewmodels.md)). |
| [`MoonTTS.Tests`](../../MoonTTS.Tests/MoonTTS.Tests.csproj) | Yes | 5-tier xUnit test suite with hand-written AOT-safe fakes and compile-linked engine logic ([testing.md](../testing.md)). |
| [`Engines/Kokoro`](../../Engines/Kokoro/MoonTTS.Engine.Kokoro.csproj) | No | Out-of-process Kokoro ONNX worker ([kokoro.md](../modules/engines/kokoro.md)). |
| [`Engines/Kitten`](../../Engines/Kitten/MoonTTS.Engine.Kitten.csproj) | No | Out-of-process KittenTTS 2.0 multilingual ONNX worker ([kitten.md](../modules/engines/kitten.md)). |
| [`Engines/Sano`](../../Engines/Sano/MoonTTS.Engine.Sano.csproj) | No | Out-of-process sanoTTS Nano streaming harmonic-plus-noise worker ([sano.md](../modules/engines/sano.md)). |

---

## 2. Dependency Injection & Composition Invariants

Both entrypoints (`MoonTTS.Avalonia/App.axaml.cs` and `MoonTTS.CLI/Program.cs`) compose their shared core services through `ServiceCollectionExtensions.AddMoonTtsCoreServices()` in `MoonTTS.Infrastructure` (`Microsoft.Extensions.DependencyInjection`, zero reflection-based scanning):

- **Single `TtsEngineProvider` Instance Invariant:** In `App.axaml.cs`, `ITtsEngineProvider` and `TtsEngineProvider` resolve to the **exact same singleton** (`AddSingleton<ITtsEngineProvider, TtsEngineProvider>()` + `AddSingleton<TtsEngineProvider>(sp => (TtsEngineProvider)sp.GetRequiredService<ITtsEngineProvider>())`). This ensures model swaps and live voice/speed edits in `SettingsViewModel` take effect immediately in `SpeechPipeline`.
- **Single Repository & Path Provider:** `IPathProvider` (`PlatformPathProvider.Default`) and `IConfigurationRepository` (`JsonConfigurationRepository`) are singletons shared by all managers (`SettingsManager`, `DictionaryManager`, `HistoryManager`, `HotkeyManager`, `ProfileManager`). `LoadAll()` runs once during composition so cached state is ready before UI or CLI commands execute.
- **Process-Wide Localization Singleton:** `LocalizationService.Instance` is exposed through `ViewModelBase.L` so compiled XAML `{Binding L.Strings.*}` bindings refresh live across all open windows on `LanguageChanged`.
- **Unified Playback State:** `ISpeechPipeline` (`SpeechPipeline`) is the sole runtime owner of playback state (`IsSpeaking`, `IsPaused`, `PlaybackStateChanged`) for HUD speech, hotkey soundboard WAVs (`HotkeyManager`), and history replays (`HistorySettingsViewModel`).

---

## 3. Build, Packaging & CI Pipeline

Root build and release configuration spans four files:

| File | Responsibility |
| :--- | :--- |
| [`Directory.Packages.props`](../../Directory.Packages.props) | Central Package Management (`ManagePackageVersionsCentrally=true`) pinning every NuGet dependency across the solution and engine workers (including `Microsoft.Extensions.DependencyInjection` `10.0.11` and `MisakiSharp` `2.1.1`). |
| [`MoonTTS.slnx`](../../MoonTTS.slnx) | XML solution linking the 6 host/library projects and `MoonTTS.Tests`. Engine workers are intentionally excluded so host binaries never link ONNX Runtime or pronunciation dictionaries; publishing [`MoonTTS.Avalonia`](../../MoonTTS.Avalonia/MoonTTS.Avalonia.csproj) runs an out-of-process `PublishEngineWorkers` MSBuild target that dynamically publishes all `Engines/*/MoonTTS.Engine.*.csproj` workers into `$(PublishDir)engines/<EngineName>/` (opt out with `-p:BundleEngineWorkers=false`). |
| [`installer.iss`](../../installer.iss) | Windows `win-x64` per-user (`PrivilegesRequired=lowest`) Inno Setup 6 script packaging `dist\app\*` (`MoonTTS.Avalonia.exe`, `mtts.exe`) into `{app}` and `dist\engines\{Kokoro,Kitten,Sano}\*` into `{userappdata}\Moon-TTS\engines\*` (excluding `*.pdb,*.dbg,*.xml`), closing running binaries (`CloseApplications=yes`), calling `mtts.exe daemon kill` in `PrepareToInstall`, clearing cached `voices.json` on update, prompting to download/run Microsoft's official `vc_redist.x64.exe` when Kokoro or Kitten is selected on machines lacking the VC++ 2015–2022 Redistributable, adding `{app}` to per-user `PATH`, offering an Update/Uninstall maintenance page, and optionally removing `%APPDATA%\Moon-TTS` on interactive uninstall. |
| [`.github/workflows/release-windows.yml`](../../.github/workflows/release-windows.yml) | GitHub Actions workflow (`windows-latest`, manual `workflow_dispatch` or version tag push `v*` / `[0-9]*`): sets up MSYS2 UCRT64, compiles `libespeak-ng.dll` + `espeak-ng-data/` via `Engines/Native/espeak-ng/build-native.sh` (version-pinned with SHA-256 verification), publishes Native AOT `win-x64` binaries for Avalonia, CLI, Kokoro, Kitten, and Sano, compiles `installer.iss` (passing `github.ref_type`, `github.ref_name`, and `VERSION` via `env:`), uploads `MoonTTS-Windows-Installer`, and attaches the `.exe` to GitHub Releases on tag push. |
| [`.github/workflows/tests.yml`](../../.github/workflows/tests.yml) | Cross-platform GitHub Actions CI matrix (`ubuntu-latest`, `windows-latest`, `macos-latest`) triggered on every `push`, `pull_request`, and `workflow_dispatch`: builds `MoonTTS.slnx`, builds `MoonTTS.Tests` with `-warnaserror`, and runs `dotnet test` (automatically executing cross-platform + host-OS tests with `0 Skipped`). |

### Shared Native Asset Location (`Engines/Native/espeak-ng/`)
Both `Engines/Kitten` and `Engines/Sano` depend on the self-contained `libespeak-ng` library and pruned `espeak-ng-data/`. Both `.csproj` files import [`Engines/Native/espeak-ng/EspeakNativeAssets.targets`](../../Engines/Native/espeak-ng/EspeakNativeAssets.targets), which copies the shared assets and invokes `build-native.{sh,ps1}` (version-pinned with SHA-256 tarball verification) on demand. Kokoro uses `MisakiSharp` instead and requires zero native `libespeak-ng` assets. See [Building Guide](../guides/Building.md) for OS-specific build steps.
