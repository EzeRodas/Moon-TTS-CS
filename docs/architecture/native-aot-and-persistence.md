# Native AOT, Persistence & Model Lifecycle

> **Scope:** Zero-reflection Native AOT compliance, dynamic path resolution, atomic JSON persistence, live hot-reload, and model discovery/download/switching/deletion  
> **Module References:** [Domain](../modules/domain.md) · [Core Managers](../modules/core/managers-and-utilities.md) · [Persistence](../modules/infrastructure/persistence.md) · [Engine Host](../modules/infrastructure/engine-host.md) · [Avalonia Shell](../modules/avalonia/shell-and-services.md) · [Avalonia ViewModels](../modules/avalonia/viewmodels.md)

---

## 1. Native AOT Compliance Invariants

All production executables (`MoonTTS.Avalonia`, `MoonTTS.CLI`, and `Engines/{Kokoro,Kitten,Mbrola}`) publish with `<PublishAot>true</PublishAot>` on `.NET 10.0`, and library projects declare `<IsAotCompatible>true</IsAotCompatible>`. Zero runtime reflection or JIT code generation is permitted:

| Concern | AOT-Safe Mechanism Used |
| :--- | :--- |
| **JSON Serialization** | Source-generated `JsonSerializerContext` subclasses: [`AppJsonContext`](../../MoonTTS.Infrastructure/Persistence/AppJsonContext.cs) (settings, entities, `UiStrings`, daemon DTOs + `ModelIdJsonConverter`), [`EngineProtocolJsonContext`](../../MoonTTS.Engine.Protocol/EngineProtocolJsonContext.cs) (engine IPC & `engine.json`/`voices.json`), and [`KittenJsonContext`](../../Engines/Kitten/KittenModelConfig.cs). |
| **Avalonia Views & Bindings** | Compiled XAML bindings (`AvaloniaUseCompiledBindingsByDefault=true`) and explicit typed windows (`MainWindow`, `SettingsWindow`; unused `ViewLocator.cs` removed). |
| **MVVM Commands & Properties** | Source-generated `[ObservableProperty]` and `[RelayCommand]` via `CommunityToolkit.Mvvm`. |
| **Regex Compilation** | Source-generated `[GeneratedRegex]` in `TextSplitter`, `LinuxDeviceEnumerator`, and `EspeakPhonemizer`. |
| **Native OS & COM Interop** | Direct unmanaged COM vtable function pointers (`delegate* unmanaged[Stdcall]`) for WASAPI and `ITaskbarList2`; `[LibraryImport]` / static P/Invoke; `Tmds.DBus.Protocol` binary D-Bus messaging (zero dynamic proxies); generic `Marshal.SizeOf<T>`. |
| **CLI Command Graph** | Explicit imperative `System.CommandLine` tree in `MoonTTS.CLI/Program.cs` (zero reflection-based command scanning). |
| **Test Fakes** | Hand-written in-memory fakes in `MoonTTS.Tests/Fakes/` (zero reflection proxy mocking frameworks). |

---

## 2. Dynamic Path Resolution & On-Disk Storage Layout

All services resolve directories on demand through `IPathProvider` (implemented by `PlatformPathProvider.Default`), returning `Result<string>` without caching paths or creating directories as side effects. (Only `AppLogger` delegates through legacy static `PathResolver`.)

| Purpose | Linux | Windows | macOS |
| :--- | :--- | :--- | :--- |
| **Config Root (`<ConfigDir>`)** | `$XDG_CONFIG_HOME/Moon-TTS` (fallback `~/.config/Moon-TTS`) | `%APPDATA%\Moon-TTS` | `~/Library/Application Support/Moon-TTS` |
| **Data Root (`<DataDir>`)** | `$XDG_DATA_HOME/Moon-TTS` (fallback `~/.local/share/Moon-TTS`) | `%APPDATA%\Moon-TTS` | `~/Library/Application Support/Moon-TTS` |

```text
<ConfigDir>/
├── settings.json                          # AppConfig (global preferences, audio devices, volumes, ActiveModel, Language)
├── dictionary.json                        # List<DictionaryEntry> (phonetic replacement rules)
├── logs/
│   └── moontts.log                        # Rotating logs (2 MB x 3 archived files via AppLogger)
├── locales/
│   └── <code >.json                       # Optional user override UiStrings locale packs
├── engine configurations/
│   └── <sanitizedEngineId>/
│       └── <sanitizedModelName>.json      # EngineConfig (selected VoiceId & Speed per ModelId)
└── audio/
    ├── history/
    │   ├── history.json                   # List<HistoryEntry> (capped at AppConstants.MaxHistoryEntries = 20)
    │   └── tts_output_<id>.wav            # Recorded master WAV clips
    └── profiles/
        ├── profiles.json                  # ProfileDataStore (ActiveProfileName + List<HotkeyProfile>)
        └── <sanitizedProfileFolder>/
            ├── hotkeys.json               # List<HotkeyEntry> for this profile (capped at MaxHotkeyEntries = 20)
            └── <hotkeyId>.wav             # Pre-rendered phrase audio clips

<DataDir>/
├── engines/
│   └── <AnyFolderName>/                   # Scanned by EngineCatalog
│       ├── engine.json                    # EngineManifest (id, displayName, executable, models)
│       ├── voices.json                    # VoiceCatalogFile (auto-generated from ListVoices if missing)
│       └── <worker-executable>            # Out-of-process worker binary + private assets
└── models/                                # Overridden by AppConfig.CustomModelsDirectory when set
    └── <sanitizedEngineId>/
        └── <model-files>                  # Downloaded weights / voice packs (atomic .part -> final)
```

---

## 3. Configuration, Localization & Live Hot-Reload Flow

```mermaid
flowchart LR
    UI["SettingsViewModel (250 ms debounce)"] -->|AutoSave / FlushPendingSave| SM["SettingsManager"]
    CLI["CLI Commands"] --> SM
    SM --> Repo["JsonConfigurationRepository"]
    Path["IPathProvider (PlatformPathProvider)"] --> Repo
    Repo -->|AppJsonContext| Tmp[".<pid>.<guid>.tmp -> Flush(true) -> File.Move"]
    Repo -->|AppConfigChanged / EngineConfigChanged| SM
    Repo -->|DictionaryChanged| Dict["DictionaryManager (atomic CompiledDictionary swap)"]
    Repo -->|HotkeysChanged / ProfilesChanged| HK["HotkeyManager / ProfileManager"]
    Repo -->|HistoryChanged| Hist["HistoryManager"]

    UI -->|SwitchModelAsync / ActiveVoice / Speed| Prov["ITtsEngineProvider (Singleton)"]
    UI -->|SetLanguage| Loc["LocalizationService.Instance"]
    Loc -->|AppJsonContext.Default.UiStrings| Locales["Built-in en/es + <ConfigDir>/locales/*.json"]
    Loc -->|LanguageChanged| Bindings["Compiled {Binding L.Strings.*} + SettingsViewModel"]
```

### Atomic Persistence & Safety Guarantees
- **Atomic File Writes:** Shared `AtomicFileWriter` (`WriteAtomic` / `WriteAtomicAsync`) is used by `JsonConfigurationRepository`, `EngineVoiceStore`, `HistoryManager.AddEntry`, and `SpeechPipeline` WAV export (alongside `PlayCommand`'s daemon export path), writing to a `.{pid}.{guid}.tmp` sibling, flushing (`Flush(true)`), and replacing via `File.Move(..., overwrite: true)` (`HttpModelDownloader` similarly uses `.part` → `File.Move`).
- **Corruption Recovery & Cloned State:** `JsonConfigurationRepository` retries transient `IOException` up to 3× (`15 ms`/`30 ms`), quarantines `.corrupt.<timestamp>.bak` **only** on `JsonException`, clones `AppConfig`/`EngineConfig` across boundaries, and returns `Result` from all mutators (updating in-memory state and firing events only on success). `ModelIdJsonConverter` maps invalid or legacy non-string `ActiveModel` JSON tokens to `ModelId.Unselected` while preserving the rest of `settings.json`.
- **Path Confinement:** Profile names and engine/model IDs are sanitized via `PathSanitizer.SanitizeFolderName`; `HistoryManager`, `DownloadManager`, `HttpModelDownloader`, and `EngineCatalog` verify normalized path prefixes (and resolved symlink targets in `EngineCatalog`) to block directory traversal.
- **Debounced Auto-Save:** `SettingsViewModel` updates live audio sinks/volumes immediately, debounces disk writes by `250 ms`, and flushes eagerly on `SettingsWindow` deactivation, hide, or app exit (`FlushPendingSave()`). `WindowService` similarly debounces HUD window coordinates by `300 ms` and flushes on exit.
- **Custom Locale Resilience:** `LocalizationService` validates locale codes (`IsSafeLanguageCode`), logs malformed custom JSON files via `AppLogger.Warning`, and falls back to bundled `en`/`es` assets or `new UiStrings()` defaults.

---

## 4. Model Discovery, Download, Hot-Swap & Safe Deletion Lifecycle

```mermaid
sequenceDiagram
    autonumber
    participant User as GUI (EngineManagementVM) / CLI
    participant DM as DownloadManager
    participant Cat as EngineCatalog (IModelRegistry)
    participant DL as HttpModelDownloader
    participant Prov as TtsEngineProvider
    participant Fact as TtsEngineFactory
    participant Eng as ExternalTtsEngine

    User->>Cat: Refresh() / GetAvailableModels()
    Cat->>Cat: Scan <DataDir>/engines/*/engine.json\nVerify executable + symlink target containment

    User->>DM: DownloadModelAsync(modelId, progress, ct)
    DM->>DL: DownloadModelAsync(downloadFiles, destDir, checksums, progress, ct)
    loop Each model file
        DL->>DL: HEAD probe (GET fallback) + skip if size/SHA-256 already match
        DL->>DL: GET with Range resume (.part) + 64 KB ArrayPool buffer\nHandle 416 reset / 200 rollback / 3x backoff retries / truncation & SHA-256
        DL->>DL: Atomic File.Move(.part -> final)
    end
    DL-->>User: Result.Success (50 ms throttled progress)

    User->>Prov: SwitchModelAsync(modelId)
    Prov->>Cat: Validate model metadata exists
    Prov->>DM: IsModelDownloaded(modelId)
    Prov->>Fact: CreateAsync(modelId)
    Fact->>Eng: ExternalTtsEngine.CreateAsync(...) -> GetMetadata + LoadModel + voices.json
    Prov->>Prov: Publish _currentEngine (volatile) + dispose old engine off-thread
    Prov-->>User: Result.Success + OnEngineChanged()

    opt Deleting a Model
        User->>Prov: SwitchModelAsync(ModelId.Unselected) (unload worker to prevent Win32 file locks)
        User->>DM: DeleteModel(modelId)
        DM->>DM: Skip files shared with other downloaded models of same engine
        DM-->>User: Result
    end
```

### Key Model Lifecycle Rules
- **Unload Before Delete:** In the GUI, `EngineManagementViewModel.DeleteModelAsync` calls `EnsureModelUnloadedBeforeDeleteAsync` (switching to `ModelId.Unselected` and stopping the worker) before deleting weights so Windows never hits file-lock errors. `DeleteModelCommand` in the CLI performs the same unload check before deleting the active model.
- **Shared-File Protection:** `DownloadManager.DeleteModel` checks all other downloaded models belonging to the same engine and skips any filename shared between models (such as shared voice tensors or configs).
- **Pre-Bundled / Zero-File Models:** Models with an empty `downloadFiles` map are treated as always downloaded (`IsModelDownloaded == true`), and the GUI hides Download/Delete buttons (`HasDownloadableFiles == false`).
- **Uninstalled Model Guard:** Selecting an uninstalled model in the GUI reverts to the active model without saving and opens the Engine Management tab; `mtts model set` rejects it and directs the user to `mtts model download`.
