# MoonTTS.Domain

> **Project / Scope:** `MoonTTS.Domain` (`net10.0`, `IsAotCompatible=true`) — foundational domain layer with zero external dependencies  
> **Target Doc:** `docs/modules/domain.md`  
> **Inbound Consumers:** `MoonTTS.Core` ([speech-and-engine.md](core/speech-and-engine.md), [managers-and-utilities.md](core/managers-and-utilities.md)), `MoonTTS.Infrastructure` ([audio.md](infrastructure/audio.md), [engine-host.md](infrastructure/engine-host.md), [daemon.md](infrastructure/daemon.md), [persistence.md](infrastructure/persistence.md), [os-integration.md](infrastructure/os-integration.md)), `MoonTTS.CLI` ([cli.md](cli.md)), `MoonTTS.Avalonia` ([shell-and-services.md](avalonia/shell-and-services.md), [viewmodels.md](avalonia/viewmodels.md))  
> **Outbound Dependencies:** None (pure .NET 10.0 BCL only)

## 1. Purpose & Boundaries

### Owns
- Pure domain entities, immutable value objects, and audio contracts (`AudioFormat`, `SpeechOptions`, `SpeechResult`).
- Functional outcome types (`Result`, `Result<T>`) for exception-free error propagation across layer boundaries.
- Solution-wide numeric limits in `AppConstants`.
- Domain exception types (`InvalidEngineException`, `InvalidVoiceException`).
- All 11 abstraction interfaces defining contracts for audio playback, persistence, global hotkeys, model downloads/registry, path resolution, speech pipeline orchestration, TTS engines, and OS window overlay behavior.
- Strongly-typed UI localization table (`UiStrings`) with English fallback defaults.

### Does NOT Own
- Concrete implementations of speech orchestration, text splitting, dictionary replacement, or managers — see [core/speech-and-engine.md](core/speech-and-engine.md) and [core/managers-and-utilities.md](core/managers-and-utilities.md).
- Audio hardware backends, WAV I/O, or OS audio device routing — see [infrastructure/audio.md](infrastructure/audio.md).
- Out-of-process engine workers, JSON-RPC/stdio framing, or engine discovery — see [infrastructure/engine-host.md](infrastructure/engine-host.md) and [engine-protocol.md](engine-protocol.md).
- Binary daemon IPC protocol and framing — see [infrastructure/daemon.md](infrastructure/daemon.md).
- Atomic JSON persistence, `AppJsonContext` AOT serialization, and `ModelIdJsonConverter` — see [infrastructure/persistence.md](infrastructure/persistence.md).
- Platform-specific window overlay, global shortcut hooks, and path providers — see [infrastructure/os-integration.md](infrastructure/os-integration.md).
- CLI entry points and GUI MVVM presentation — see [cli.md](cli.md), [avalonia/shell-and-services.md](avalonia/shell-and-services.md), and [avalonia/viewmodels.md](avalonia/viewmodels.md).

## 2. Key Types, Interfaces & Entry Points

| Type / File | Kind | Role |
| :--- | :--- | :--- |
| [MoonTTS.Domain.csproj](../../MoonTTS.Domain/MoonTTS.Domain.csproj) | Project file | Declares `net10.0`, `ImplicitUsings`, `Nullable`, and `IsAotCompatible=true` with zero package references. |
| [AudioFormat](../../MoonTTS.Domain/Audio/AudioFormat.cs) | `readonly record struct` | Describes PCM geometry (`SampleRate`, `Channels`, `BitDepth`), derived byte metrics (`BytesPerSample`, `FrameSize`, `BytesPerSecond`), and `GetDuration(int)`. |
| [SpeechOptions](../../MoonTTS.Domain/Audio/SpeechOptions.cs) | `sealed class` | Mutable synthesis/playback configuration (`RecordHistory`, `ApplyDictionary`, `EnablePlayback`, `Speed`, `Voice`, `PrimaryVolume`, `MonitorVolume`, `ExportPath`). |
| [SpeechResult](../../MoonTTS.Domain/Audio/SpeechResult.cs) | `sealed class` | Synthesis outcome metrics (`AudioDuration`, `TimeToFirstSound`, `TotalPcmBytes`). |
| [Result](../../MoonTTS.Domain/Common/Result.cs) | `readonly struct` | Non-generic success/failure outcome (`IsSuccess`, `IsFailure`, `ErrorMessage`, `Exception`) with `Success()` and `Failure(...)` factories. |
| [Result\<T\>](../../MoonTTS.Domain/Common/ResultT.cs) | `readonly struct` | Generic outcome carrying `Value` (annotated with `[MemberNotNullWhen]`), `ErrorMessage`, `Exception`, and implicit conversion from `T`. |
| [AppConstants](../../MoonTTS.Domain/Constants/AppConstants.cs) | `static class` | Limits: `MaxHistoryEntries = 20`, `MaxHotkeyEntries = 20`, `MaxDictionaryEntries = 500`, `MinSplittingLenght = 80`. |
| [AppConfig](../../MoonTTS.Domain/Entities/AppConfig.cs) | `class` | Root user settings: active `ModelId`, HUD flags (`AlwaysOnTop`, `HideOnSynth`, `QueueSpeech`, `OpenOnStartup`, `RememberPosition`, `PosX`, `PosY`, `DefaultMonitor`), `ToggleAppHotkey`, `CreateMicOnStartup`, primary/monitor playback devices & volumes, `SaveHistory`, `CustomModelsDirectory`, and `Language`. |
| [AudioDeviceInfo](../../MoonTTS.Domain/Entities/AudioDeviceInfo.cs) | `class` | Discovered audio output sink wrapper (`DeviceId`, `DeviceName`). |
| [DictionaryEntry](../../MoonTTS.Domain/Entities/DictionaryEntry.cs) | `class` | Phonetic replacement rule (`Id`, `Original`, `Spelling`, `CaseSensitive`). |
| [EngineConfig](../../MoonTTS.Domain/Entities/EngineConfig.cs) | `class` | Per-model user preferences (`VoiceId`, `Speed`). |
| [HistoryEntry](../../MoonTTS.Domain/Entities/HistoryEntry.cs) | `class` | Recorded speech event (`Id`, `Text`, `CreatedAt`, `WavFileName`, plus `Model`, `Voice`, `ProcessedText`, `Speed` defaults for backward compatibility). |
| [HotkeyEntry](../../MoonTTS.Domain/Entities/HotkeyEntry.cs) | `class` | Maps a shortcut string (`Hotkey`) to a phrase (`Text`) with a `Guid Id`. |
| [HotkeyProfile](../../MoonTTS.Domain/Entities/HotkeyProfile.cs) | `class` | Soundboard profile (`Name`, `FolderName`, `Entries`). |
| [LanguageOption](../../MoonTTS.Domain/Entities/LanguageOption.cs) | `sealed record` | Selectable UI language (`Code`, `DisplayName`); `ToString()` returns `DisplayName`. |
| [ProfileDataStore](../../MoonTTS.Domain/Entities/ProfileDataStore.cs) | `class` | Container holding `ActiveProfileName` (default `"Default"`) and `List<HotkeyProfile> Profiles`. |
| [UiStrings](../../MoonTTS.Domain/Entities/UiStrings.cs) | `sealed class` | Strongly-typed localization table with English fallback defaults for tray, HUD, Quick/Advanced Settings, tags, and error/status messages. |
| [InvalidEngineException](../../MoonTTS.Domain/Exceptions/InvalidEngineException.cs) | `class` | Subclass of `InvalidOperationException` for invalid engine operations/identifiers. |
| [InvalidVoiceException](../../MoonTTS.Domain/Exceptions/InvalidVoiceException.cs) | `class` | Subclass of `InvalidOperationException` for invalid voice identifiers. |
| [IAudioPlayer](../../MoonTTS.Domain/Interfaces/IAudioPlayer.cs) | `interface` | Cross-platform audio output contract: device enumeration/selection (`KeepCurrent` sentinel), volume, `PlayPcmAsync`, `StreamPcmAsync`, `Pause`, `Resume`, `Stop`. |
| [IConfigurationRepository](../../MoonTTS.Domain/Interfaces/IConfigurationRepository.cs) | `interface` | Persistence contract for `AppConfig`, `EngineConfig`, dictionary, profiles, hotkeys, and history, with `LoadAll()` and granular `*Changed` events. |
| [IGlobalShortcutHook](../../MoonTTS.Domain/Interfaces/IGlobalShortcutHook.cs) | `interface` | `IDisposable` global keyboard hook contract (`OnShortcutTriggered`, `InitializeAsync`, `RegisterShortcutAsync`). |
| [IModelDownloader](../../MoonTTS.Domain/Interfaces/IModelDownloader.cs) | `interface` | Model asset download contract (`DownloadModelAsync` returning `Task<Result>` with `IProgress<double>?`). |
| [IModelRegistry](../../MoonTTS.Domain/Interfaces/IModelRegistry.cs) | `interface` | Engine/model catalog (`GetAvailableModels`, `GetEngines`, `GetModelMetadata`, `FindModel`, `GetEngine`, `Refresh`). |
| [IPathProvider](../../MoonTTS.Domain/Interfaces/IPathProvider.cs) | `interface` | Dynamic platform directory resolver (`GetConfigDirectory`, `GetLogsDirectory`, `GetModelsDirectory`, `GetEnginesDirectory`, `GetHistoryDirectory`, `GetProfilesDirectory`, `GetLocalesDirectory`). |
| [ISpeechPipeline](../../MoonTTS.Domain/Interfaces/ISpeechPipeline.cs) | `interface` | Unified speech orchestration contract (`PlaybackStateChanged`, `SpeakAsync` overloads, `PlayWavFileAsync`, `PlayWavFileWithInfoAsync`, `Pause`, `Resume`, `Stop`, `IsSpeaking`, `IsPaused`). |
| [ITtsEngine](../../MoonTTS.Domain/Interfaces/ITtsEngine.cs) | `interface` | `IDisposable` TTS backend contract (`OutputFormat`, `IsAvailable`, `Speed`, `ActiveVoice`, `SynthesizeStreamAsync`, `SynthesizeAsync`, `ListVoices`). |
| [ITtsEngineFactory](../../MoonTTS.Domain/Interfaces/ITtsEngineFactory.cs) | `interface` | Factory contract (`CreateAsync(ModelId, CancellationToken)` returning `Task<Result<ITtsEngine>>`). |
| [ITtsEngineProvider](../../MoonTTS.Domain/Interfaces/ITtsEngineProvider.cs) | `interface` | Active engine state holder (`CurrentEngine`, `CurrentModel`, `OnEngineChanged`, `GetEngineAsync`, `SetEngineAsync`, `SwitchModelAsync`, `ReloadFromSettingsAsync`). |
| [IWindowOverlayHelper](../../MoonTTS.Domain/Interfaces/IWindowOverlayHelper.cs) | `interface` | Best-effort native window handle (`nint`) overlay contract (`ConfigureOverlayWindow`, `PrepareBeforeShow`, `LinkChildOverlayWindow`, `ActivateOverlayWindow`, `OnMainWindowDeactivated`, `OnAfterHide`). |
| [EngineDescriptor](../../MoonTTS.Domain/ValueObjects/EngineDescriptor.cs) | `sealed record` | Installed engine metadata (`Id`, `DisplayName`, `RootDirectory`, `ExecutablePath`, `Models`). |
| [ModelId](../../MoonTTS.Domain/ValueObjects/ModelId.cs) | `readonly record struct` | Canonical `<engineId>/<modelName>` identifier (`Separator = '/'`); `default` is `Unselected`. Provides `TryParse` and `ToString`. |
| [ModelMetadata](../../MoonTTS.Domain/ValueObjects/ModelMetadata.cs) | `record` | Model catalog entry (`Id`, `DisplayName`, `DownloadFiles`, optional `Size`, `RamUsage`, `CpuUsage`, `Languages`, `IsSeparator`, `IsDownloaded`, `FileChecksums`). Provides `Unselected`, `CreateSeparator`, `IsUnselected`, `IsSelectable`, `IsUnavailable`. |
| [ShortcutCombo](../../MoonTTS.Domain/ValueObjects/ShortcutCombo.cs) | `sealed class` | Validated shortcut (`HasCtrl`, `HasAlt`, `HasShift`, `HasWin`, uppercase `MainKey`) implementing `IEquatable<ShortcutCombo>`. Supports `TryParse`, `IsFunctionKey` (`F1`–`F24`), and canonical `ToString`. |
| [VoiceInfo](../../MoonTTS.Domain/ValueObjects/VoiceInfo.cs) | `sealed record` | Voice descriptor (`Id`, optional `Name`, `Language`) with formatted `DisplayName` and `ToString()`. |

## 3. Data & Control Flow

- **Value Object Parsing:**
  - `ModelId.TryParse(string?, out ModelId)` treats null/whitespace as `ModelId.Unselected` (returns `true`); otherwise splits on the first `'/'` and rejects missing/empty sides or a separator in `engineId`.
  - `ShortcutCombo.TryParse(string?, out ShortcutCombo?)` splits on `'+'`, maps modifier aliases (`Ctrl`/`Control`, `Alt`, `Shift`, `Win`/`Super`), rejects multiple main keys, and requires at least one modifier unless `IsFunctionKey` matches `F1`–`F24`. `MainKey` is normalized with `Trim().ToUpperInvariant()`.
- **Result Propagation:**
  - Operational methods across `IAudioPlayer`, `IModelDownloader`, `IPathProvider`, `ISpeechPipeline`, `ITtsEngine`, `ITtsEngineFactory`, and `ITtsEngineProvider` return `Result` or `Result<T>` rather than throwing business exceptions.
  - `Result<T>` defines an implicit conversion from `T` to `Result<T>.Success(value)` and uses `[MemberNotNullWhen]` on `IsSuccess`/`IsFailure` for compiler null-safety.
- **Model & Engine Selection Contracts:**
  - `ModelMetadata.Unselected` acts as the null-object item for UI selectors; `ModelMetadata.CreateSeparator(string)` creates non-selectable group headers (`IsSeparator = true`, `IsDownloaded = false`).
  - `IConfigurationRepository` persists `AppConfig` globally and `EngineConfig` keyed by `ModelId`, emitting granular events (`AppConfigChanged`, `EngineConfigChanged`, `DictionaryChanged`, `ProfilesChanged`, `HotkeysChanged`, `HistoryChanged`) so consumers react without tight coupling.

## 4. Domain & Technical Invariants

- **Result Pattern:** Business/operational outcomes on domain interfaces use `Result` / `Result<T>` instead of exceptions. Only value-object constructors (`ModelId`, `ShortcutCombo`) throw `ArgumentException`/`ArgumentNullException` on invalid construction.
- **Native AOT & Zero Reflection:** `MoonTTS.Domain.csproj` enables `<IsAotCompatible>true</IsAotCompatible>` and has zero third-party packages. Types contain no reflection attributes or dynamic code generation.
- **Dynamic Audio Geometry:** No sample rate, channel count, or bit depth is hardcoded in domain types. All PCM playback (`IAudioPlayer.PlayPcmAsync`, `StreamPcmAsync`) accepts `ReadOnlyMemory<byte>` paired with an explicit `AudioFormat`.
- **Persistence / Path Contracts:** `IPathProvider` resolves every directory dynamically as `Result<string>` without caching paths. `HistoryEntry` defaults `Model`, `Voice`, `ProcessedText`, and `Speed` so legacy `history.json` files remain deserializable.
- **Binary IPC Framing:** N/A in `MoonTTS.Domain` (protocol definitions live in `MoonTTS.Infrastructure`; see [infrastructure/daemon.md](infrastructure/daemon.md)).
- **Layer / MVVM Isolation:** `MoonTTS.Domain` has zero dependencies on UI frameworks, OS APIs, or infrastructure libraries. `IWindowOverlayHelper` uses raw `nint` handles so UI/OS types never leak into the domain.

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Immutability & Thread Safety:**
  - `AudioFormat`, `Result`, `Result<T>`, `ModelId` are `readonly` structs; `EngineDescriptor`, `VoiceInfo`, `LanguageOption` are `sealed record` types; `ShortcutCombo` is immutable after construction. These are inherently thread-safe.
  - `ModelMetadata` is a record, but its `DownloadFiles` property is typed as mutable `Dictionary<string, string>` (callers should treat it as read-only after creation).
  - Mutable entities (`AppConfig`, `EngineConfig`, `DictionaryEntry`, `HotkeyEntry`, `HotkeyProfile`, `ProfileDataStore`, `SpeechOptions`, `UiStrings`) carry no internal locking; synchronization is owned by repository/service implementations.
- **CancellationToken Contracts:**
  - Async operations accept `CancellationToken` on `IAudioPlayer.PlayPcmAsync`/`StreamPcmAsync`, `IModelDownloader.DownloadModelAsync`, `ISpeechPipeline.SpeakAsync`/`PlayWavFileAsync`/`PlayWavFileWithInfoAsync`, `ITtsEngine.SynthesizeStreamAsync`/`SynthesizeAsync`, `ITtsEngineFactory.CreateAsync`, and `ITtsEngineProvider` methods.
- **Lifetime & Disposal:**
  - `ITtsEngine` and `IGlobalShortcutHook` extend `IDisposable`. No domain interface extends `IAsyncDisposable`.

## 6. Error Handling & Failure Modes

| Failure Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| Invalid `ModelId` construction | Empty/whitespace `engineId` or `modelName`, or `'/'` in `engineId` | Throws `ArgumentException` in constructor; `TryParse` returns `false` (except null/whitespace which yields `Unselected` and returns `true`). |
| Invalid `ShortcutCombo` construction | Empty `mainKey`, or no modifier and not `F1`–`F24` | Throws `ArgumentNullException` / `ArgumentException` in constructor; `TryParse` returns `false` without throwing. |
| Invalid engine or voice | Domain/core validation mismatch | `InvalidEngineException` / `InvalidVoiceException` (`InvalidOperationException` subclasses) exist for exceptional cases. |
| Zero/negative PCM bytes or `BytesPerSecond` | `AudioFormat.GetDuration(int)` | Safely returns `TimeSpan.Zero` instead of dividing by zero. |
| OS window overlay failure or `nint` handle `0` | `IWindowOverlayHelper` methods | Contract specifies best-effort behavior: handle `0` is ignored and failures are never fatal. |
| Operational I/O, audio, or synthesis failure | Any `Result` / `Result<T>`-returning interface method | Returns `Result.Failure(message, ex)` or `Result<T>.Failure(...)` for caller handling. |

## 7. External & OS Dependencies

- **NuGet / Framework Packages:** None. Only the `Microsoft.NET.Sdk` `net10.0` base class library.
- **Native Libraries:** None.
- **Environment Variables / Paths:** None directly accessed. Path resolution is abstracted behind `IPathProvider`, and `UiStrings.CustomModelsDirectoryPlaceholder` only contains the display string `"Default (~/.local/share/Moon-TTS/models/)"`.

## 8. Cross-References & Notes

- **Architecture & Persistence:** See [System Overview](../architecture/system-overview.md) and [Native AOT, Persistence & Model Lifecycle](../architecture/native-aot-and-persistence.md) for how all persisted entities (`AppConfig`, `EngineConfig`, `DictionaryEntry`, `HotkeyEntry`, `HotkeyProfile`, `ProfileDataStore`, `HistoryEntry`, `UiStrings`) and `ModelId` are registered with `[JsonSerializable]` in [`AppJsonContext`](infrastructure/persistence.md).
- **Retained Exception Types:** [`InvalidEngineException.cs`](../../MoonTTS.Domain/Exceptions/InvalidEngineException.cs) and [`InvalidVoiceException.cs`](../../MoonTTS.Domain/Exceptions/InvalidVoiceException.cs) are retained as domain exception types, while active operational flows return `Result` / `Result<T>`.
- **Identifier Note:** `AppConstants.MinSplittingLenght` (`80`) retains its legacy spelling for compatibility; alongside it, `AppConstants` defines `MaxHistoryEntries = 20`, `MaxHotkeyEntries = 20`, and `MaxDictionaryEntries = 500`.
- **Immutability Convention:** `ModelMetadata.DownloadFiles` is treated as read-only after `EngineCatalog` construction.
