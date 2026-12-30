# MoonTTS.Core — Managers & Utilities

> **Project / Scope:** `MoonTTS.Core` (`Services/` managers & `Utilities/` path/logging helpers)  
> **Target Doc:** `docs/modules/core/managers-and-utilities.md`  
> **Inbound Consumers:** [`speech-and-engine.md`](speech-and-engine.md), [`../avalonia/viewmodels.md`](../avalonia/viewmodels.md), [`../cli.md`](../cli.md)  
> **Outbound Dependencies:** [`../domain.md`](../domain.md), [`../infrastructure/persistence.md`](../infrastructure/persistence.md), [`../infrastructure/engine-host.md`](../infrastructure/engine-host.md)

---

## 1. Purpose & Boundaries

This slice covers the six stateful application service managers and four core filesystem/logging utilities inside `MoonTTS.Core`. Together, they implement dictionary preprocessing, model catalog/download orchestration, recorded speech history metadata and WAV storage, hotkey phrase bindings and toggle shortcut validation, hotkey soundboard profile CRUD, settings facade routing, platform-aware path resolution, folder-name sanitization, and rotating file diagnostics.

### Owns

- **Phonetic dictionary rules and lock-free text replacement** (`DictionaryManager`): validation, duplicate detection, entry limit enforcement, regex snapshot compilation, and single-pass term replacement.
- **Model availability, download dispatch, and safe deletion** (`DownloadManager`): querying registered engines/models, verifying expected model files safely on disk, delegating downloads to `IModelDownloader`, and preventing deletion of files shared with other downloaded models of the same engine.
- **History metadata and master WAV persistence** (`HistoryManager`): atomic WAV file writing/cleanup, `MaxHistoryEntries` eviction, replay candidate lookup (`FindMatchingEntry`), and safe WAV path resolution (`GetEntryWavPath`).
- **Hotkey assignments and toggle shortcut validation** (`HotkeyManager`): `ShortcutCombo.TryParse` validation, pre-rendered phrase export through `ISpeechPipeline`, playback delegation, and profile-scoped WAV deletion.
- **Hotkey profile lifecycle** (`ProfileManager`): CRUD, active-profile tracking, sanitized unique folder naming, case-only two-step folder renames, and guaranteed `Default` profile fallback.
- **Configuration facade & model directory resolution** (`SettingsManager`): unified `SettingsChanged` forwarding, `AppConfig`/`EngineConfig` pass-throughs, and custom-or-default model directory lookup.
- **Cross-platform path resolution** (`PlatformPathProvider`, `PathResolver`) and **folder name sanitization** (`PathSanitizer`).
- **Rotating diagnostic logging** (`AppLogger`): zero-dependency, AOT-safe buffered background-channel file logging to `<ConfigDir>/logs/moontts.log`.
- **Shared atomic file writer** (`AtomicFileWriter`): PID/GUID-scoped `.tmp` write, `Flush(true)`, and atomic `File.Move(..., overwrite: true)`.

### Does NOT Own

- **Speech synthesis, chunking, PCM streaming, playback state, and WAV header parsing/writing:** owned by [`speech-and-engine.md`](speech-and-engine.md) (`SpeechPipeline`, `TtsEngineProvider`, `FormatReader`, `TextSplitter`, `WavWriter`).
- **Domain entities, value objects, constants, `Result`/`Result<T>`, and port interfaces (`IConfigurationRepository`, `IPathProvider`, `IModelRegistry`, `IModelDownloader`, `ISpeechPipeline`):** owned by [`../domain.md`](../domain.md).
- **Atomic JSON persistence, AOT `AppJsonContext` serialization, and in-memory repository caching:** owned by [`../infrastructure/persistence.md`](../infrastructure/persistence.md).
- **Engine discovery, `engine.json` parsing, HTTP chunked downloads, and out-of-process worker hosting:** owned by [`../infrastructure/engine-host.md`](../infrastructure/engine-host.md).
- **UI binding, window management, OS global shortcut hooks, and CLI/daemon wiring:** owned by [`../avalonia/viewmodels.md`](../avalonia/viewmodels.md) and [`../cli.md`](../cli.md).

---

## 2. Key Types, Interfaces & Entry Points

| Type / File | Kind | Primary Role | Key Public Members |
| :--- | :--- | :--- | :--- |
| [`DictionaryManager.cs`](../../../MoonTTS.Core/Services/DictionaryManager.cs) | Class | Lock-free phonetic substitution manager | `GetEntries()`, `AddEntry(original, spelling, caseSensitive)`, `UpdateEntry(id, original, spelling, caseSensitive)`, `DeleteEntry(id)`, `ReplaceText(input)` |
| [`DownloadManager.cs`](../../../MoonTTS.Core/Services/DownloadManager.cs) | Class | Model catalog, download orchestration & safe delete | `GetAvailableModels()`, `GetEngines()`, `RefreshEngines()`, `IsModelDownloaded(modelId)`, `DownloadModelAsync(modelId, progress, cancellationToken)`, `DeleteModel(modelId)` |
| [`HistoryManager.cs`](../../../MoonTTS.Core/Services/HistoryManager.cs) | Class | Recorded speech history metadata & WAV store | `OnHistoryChanged`, `GetHistory()`, `FindMatchingEntry(rawText, processedText, model, voice, speed)`, `GetEntryWavPath(id)`, `AddEntry(...)`, `DeleteEntry(id)`, `ClearHistory()` |
| [`HotkeyManager.cs`](../../../MoonTTS.Core/Services/HotkeyManager.cs) | Class | Phrase hotkey bindings & toggle shortcut manager | `OnHotkeysChanged`, `OnToggleHotkeyChanged`, `GetHotkeys()`, `GetToggleHotkey()`, `AssignToggleHotkey(hotkey)`, `LoadToggleHotkey()`, `AssignHotkeyAsync(hotkey, text)`, `PlayHotkeyAsync(entryId, cancellationToken)`, `PlayHotkeyByStringAsync(hotkeyString)`, `DeleteHotkey(entryId)` |
| [`ProfileManager.cs`](../../../MoonTTS.Core/Services/ProfileManager.cs) | Class | Soundboard profile CRUD & `Default` fallback | `DefaultProfileName = "Default"`, `ActiveProfileChanged`, `ProfilesListChanged`, `ProfileDeleted`, `GetProfiles()`, `GetActiveProfile()`, `CreateProfile(name)`, `SetActiveProfile(name)`, `RenameProfile(oldName, newName)`, `DeleteProfile(name)` |
| [`SettingsManager.cs`](../../../MoonTTS.Core/Services/SettingsManager.cs) | Class | Facade over `IConfigurationRepository` & model dirs | `CurrentAppConfig`, `SettingsChanged`, `GetEngineConfig(model)`, `SaveAppConfig(newConfig)`, `SaveEngineConfig(model, newConfig)`, `TryGetModelsDirectory()`, `GetModelsDirectory()`, `GetModelDirectory(model)`, `ReloadAppConfig()` |
| [`AppLogger.cs`](../../../MoonTTS.Core/Utilities/AppLogger.cs) | Static class | Zero-dependency buffered rotating file logger | `LogDirectory`, `Info(source, message)`, `Warning(source, message)`, `Error(source, message, ex)` |
| [`AtomicFileWriter.cs`](../../../MoonTTS.Core/Utilities/AtomicFileWriter.cs) | Static class | Shared atomic `.tmp` + `File.Move` helper | `WriteAtomic(...)`, `WriteAtomicAsync(...)` |
| [`PathResolver.cs`](../../../MoonTTS.Core/Utilities/PathResolver.cs) | Static class | Legacy directory-creating wrapper over `PlatformPathProvider.Default` | `GetConfigDirectory()`, `GetLogsDirectory()`, `GetModelsDirectory()`, `GetEnginesDirectory()` |
| [`PathSanitizer.cs`](../../../MoonTTS.Core/Utilities/PathSanitizer.cs) | Class (static method) | OS-safe folder name sanitizer | `DefaultFallbackName = "new_profile"`, `SanitizeFolderName(rawName)` |
| [`PlatformPathProvider.cs`](../../../MoonTTS.Core/Utilities/PlatformPathProvider.cs) | Sealed class (`IPathProvider`) | Pure on-demand OS directory resolver | `Default`, `GetConfigDirectory()`, `GetLogsDirectory()`, `GetModelsDirectory()`, `GetEnginesDirectory()`, `GetHistoryDirectory()`, `GetProfilesDirectory()`, `GetLocalesDirectory()` |

---

## 3. Data & Control Flow

### Dictionary Snapshot Rebuild & Text Replacement (`DictionaryManager`)

- On construction, `DictionaryManager` subscribes `RebuildRegex` to `IConfigurationRepository.DictionaryChanged` and compiles the initial snapshot.
- `AddEntry` / `UpdateEntry` reject null/whitespace inputs, enforce `AppConstants.MaxDictionaryEntries` (`500`) on additions, trim leading/trailing whitespace, truncate both `Original` and `Spelling` to `MaxLength = 100`, re-check non-empty after trimming, and reject conflicts via `HasConflictingEntry` (case-sensitive conflict only when both entries have `CaseSensitive == true`, otherwise `OrdinalIgnoreCase`).
- Mutations copy `_repo.DictionaryEntries.ToList()`, update the copy, and call `_repo.SaveDictionary(entries)`. The repository fires `DictionaryChanged`, triggering `RebuildRegex`.
- `RebuildRegex` sorts non-blank entries by descending `Original.Length`, escapes each with `Regex.Escape`, adds `\b` anchors only where the leading or trailing character satisfies `char.IsLetterOrDigit`, wraps case-sensitive entries as `(?:...)` and insensitive entries as `(?i:(?:...))`, compiles a single `RegexOptions.CultureInvariant` pattern with a 1-second match timeout, and atomically replaces the `volatile CompiledDictionary _compiled` reference.
- `ReplaceText` captures `_compiled` into a local variable once, returns `input` immediately if blank or `Pattern == null`, and runs `snapshot.Pattern.Replace(...)` resolving matches against `ExactReplacements` (`Ordinal`) first and `IgnoreCaseReplacements` (`OrdinalIgnoreCase`) second.

### Model Verification, Download & Safe Deletion (`DownloadManager`)

- `GetAvailableModels`, `GetEngines`, and `RefreshEngines` delegate directly to `IModelRegistry`.
- `IsModelDownloaded(modelId)` fetches `ModelMetadata`, returns `false` if missing or `DownloadFiles.Count == 0`, resolves `_settingsManager.GetModelDirectory(modelId)`, and checks that every key in `DownloadFiles` passes `TryResolveSafeFilePath` and exists on disk.
- `DownloadModelAsync` verifies metadata exists, creates the per-engine destination directory returned by `_settingsManager.GetModelDirectory(modelId)`, and delegates chunked downloading to `IModelDownloader.DownloadModelAsync`.
- `DownloadManager.DeleteModel` pre-computes a `HashSet<string>` of filenames shared with other downloaded models of the same `EngineId`, deletes only unshared files via `TryResolveSafeFilePath`, and returns failure if no files were deleted.

### History Capture, Eviction, Matching & Replay (`HistoryManager`)

- `AddEntry` resolves the history directory via `_pathProvider.GetHistoryDirectory()`, generates a `Guid` ID and filename `tts_output_{newId}.wav`, writes `wavData` asynchronously into a temp file (`{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp`) using a 64 KB buffered `FileStream` (`FileOptions.Asynchronous`), flushes, and atomically replaces the target via `File.Move(tempPath, filePath, overwrite: true)`.
- The new `HistoryEntry` (with `Text`, `ProcessedText` defaulting to `Text`, `Speed` normalized to `1.0f` when `<= 0`, `CreatedAt = DateTime.UtcNow`, `WavFileName`, `Model`, and `Voice`) is inserted at index `0` of a copied list. While `entries.Count > AppConstants.MaxHistoryEntries` (`20`), the oldest entry at `entries[^1]` is removed and its WAV deleted before calling `_repo.SaveHistory(entries)`.
- `FindMatchingEntry` rejects unselected models or empty voices, normalizes target/entry speed (`<= 0` → `1.0f`), requires speed delta `< 0.01f`, exact `Ordinal` match on both `Text` and effective `ProcessedText`, matching `Model` and `Voice`, and verifies the WAV exists on disk via `ResolveEntryWavPath` (which strips directory traversal via `Path.GetFileName`).
- `GetEntryWavPath(id)` returns `Result<string>` pointing to the existing WAV file so callers (such as `SpeechPipeline`) handle playback directly. `DeleteEntry` removes the entry, best-effort deletes its WAV, and persists; `ClearHistory` best-effort deletes all WAVs, clears the list, and persists.

### Hotkey Assignment & Playback (`HotkeyManager`)

- `AssignToggleHotkey` parses the combo via `ShortcutCombo.TryParse`, writes the canonical string (`parsed.ToString()`) to `_repo.AppConfig.ToggleAppHotkey`, saves via `_repo.SaveAppConfig`, and raises `OnToggleHotkeyChanged`. `LoadToggleHotkey` reads and broadcasts the current toggle hotkey.
- `AssignHotkeyAsync` validates non-empty hotkey/text and parses `ShortcutCombo`. If a binding with the same canonical hotkey exists (`OrdinalIgnoreCase`), its `Id` is reused; otherwise `AppConstants.MaxHotkeyEntries` (`20`) is enforced. It ensures the active profile folder exists, calls `_speechPipeline.SpeakAsync(text, new SpeechOptions { EnablePlayback = false, RecordHistory = false, ExportPath = wavPath })` (which intentionally interrupts active speech), and persists the `HotkeyEntry` list only if synthesis succeeds.
- `PlayHotkeyAsync` / `PlayHotkeyByStringAsync` verify the entry and `{id}.wav` exist and delegate playback to `_speechPipeline.PlayWavFileAsync(wavPath, cancellationToken)`.
- `DeleteHotkey` best-effort deletes `{id}.wav`, removes the entry from a copied list, and calls `_repo.SaveHotkeys`.

### Profile CRUD & `Default` Fallback (`ProfileManager`)

- `GetActiveProfile` guarantees a non-empty store: if `Profiles.Count == 0`, it creates and persists a `Default` profile (`Name = "Default"`, `FolderName = "Default"`). If `ActiveProfileName` does not match any profile (`OrdinalIgnoreCase`), it falls back to `Profiles[0]` and calls `_repo.SetActiveProfile`.
- `CreateProfile` rejects empty/duplicate names (`OrdinalIgnoreCase`), sanitizes the folder name via `PathSanitizer.SanitizeFolderName`, resolves folder collisions across both `Store.Profiles` and existing disk folders by appending `(1)`, `(2)`, etc., creates the directory, and saves the new `ProfileDataStore`.
- `RenameProfile` trims old/new names, short-circuits if `Ordinal`-identical, checks duplicate names excluding the target, computes a collision-free sanitized folder name, and moves the directory. For case-only folder renames (`OrdinalIgnoreCase` equal but `Ordinal` different), it performs a two-step move via `.rename_{Guid.NewGuid():N}` for Windows/macOS filesystems. If the renamed profile was active, `ActiveProfileName` is updated and `ActiveProfileChanged` fires.
- `DeleteProfile`: when `Profiles.Count <= 1`, removes the target, deletes its folder recursively (ignoring lock exceptions), invokes `ProfileDeleted`, immediately recreates a `Default` profile, persists, sets it active, and invokes `ActiveProfileChanged`. Otherwise removes the target, deletes its folder, and if it was active falls back to `"Default"` (if present) or `Profiles[0]`.

### Settings Facade (`SettingsManager`)

- Exposes `CurrentAppConfig => _repo.AppConfig`, `GetEngineConfig(model)`, `SaveAppConfig`, `SaveEngineConfig`, and `ReloadAppConfig` (which calls `_repo.LoadAll()` then invokes `SettingsChanged`). Both `_repo.AppConfigChanged` and `_repo.EngineConfigChanged` forward to `SettingsChanged`.
- `TryGetModelsDirectory` returns `CurrentAppConfig.CustomModelsDirectory` when non-whitespace, otherwise delegates to `_pathProvider.GetModelsDirectory()` with zero filesystem side effects.
- `GetModelsDirectory` logs failures via `AppLogger.Error`, creates the directory (logging any I/O failure), and returns `string.Empty` if path resolution failed.
- `GetModelDirectory(model)` returns `Path.Combine(baseDir, PathSanitizer.SanitizeFolderName(model.EngineId))` or `string.Empty` if `baseDir` is empty.

### Path Resolution & Rotating Log Flow (`PlatformPathProvider`, `PathResolver`, `PathSanitizer`, `AppLogger`)

- `PlatformPathProvider` computes paths on demand without caching or creating directories, validating that the resolved base directory is non-whitespace and `Path.IsPathRooted`. It exposes an `internal` constructor accepting custom `configBaseResolver` and `dataBaseResolver` delegates for unit testing.
- `PathResolver` wraps `PlatformPathProvider.Default`, calls `Directory.CreateDirectory` on `GetLogsDirectory`, `GetModelsDirectory`, and `GetEnginesDirectory`, and throws `InvalidOperationException` on `Result<string>` failure.
- `PathSanitizer.SanitizeFolderName` replaces OS-invalid filename/path characters plus `/ \ : * ? " < > |` with `_`, collapses consecutive underscores via `Regex.Replace(..., @"_+", "_")`, trims `' '`, `'.'`, and `'_'`, falls back to `"new_profile"` if empty, and appends `"_profile"` if matching reserved Windows device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`).
- `AppLogger` formats `[yyyy-MM-dd HH:mm:ss.fff UTC] [LEVEL] [source] message` (plus exception text when provided), mirrors `WARN` and `ERROR` lines to `Console.Error`, enqueues lines into a bounded `Channel<string>` (`512`, `DropOldest`) drained by a background task, caches only successful `GetLogsDirectory()` resolutions (no poisoning `Lazy<string>`), rotates `moontts.log` when `Length >= 2 MiB` (`2 * 1024 * 1024` bytes) across `moontts.log.1`..`moontts.log.3`, and appends UTF-8 text.

---

## 4. Domain & Technical Invariants

- **Result pattern over exceptions:** All fallible public manager operations and `IPathProvider` methods return `Result` or `Result<T>` rather than throwing business exceptions. Only legacy `PathResolver` unwraps via `GetOrThrow` (`InvalidOperationException`).
- **AOT safety:** No reflection, dynamic proxies, or runtime code generation are used anywhere in these 10 files. `DictionaryManager` uses standard `Regex` (not `GeneratedRegex`, because patterns are built dynamically at runtime) with `RegexOptions.CultureInvariant` and a `TimeSpan.FromSeconds(1)` timeout. `PathSanitizer` uses `Regex.Replace` with a literal pattern `@"_+"`.
- **Non-caching pure `IPathProvider`:** `PlatformPathProvider` resolves base directories dynamically on every call and never touches the filesystem, ensuring environment changes in tests are observed immediately. `AppLogger` caches only a successful `GetLogsDirectory()` resolution so transient failures never permanently disable logging.
- **Path confinement & sanitization:**
  - `DownloadManager.TryResolveSafeFilePath` rejects backslashes, rooted paths, and any `Path.GetFullPath` result that does not start with the normalized base directory plus trailing separator (`OrdinalIgnoreCase` on Windows, `Ordinal` elsewhere).
  - `HistoryManager.ResolveEntryWavPath` strips directory segments with `Path.GetFileName` and falls back to `tts_output_{entry.Id}.wav`.
  - `ProfileManager` and `SettingsManager.GetModelDirectory` pass user/engine names through `PathSanitizer.SanitizeFolderName`.
- **Atomic file writes:** `HistoryManager.AddEntry` writes WAV bytes to a unique `.tmp` file (`ProcessId` + `Guid`) and commits with `File.Move(..., overwrite: true)`, cleaning up the temp file on failure. JSON persistence atomicity is delegated to `IConfigurationRepository` (see [`../infrastructure/persistence.md`](../infrastructure/persistence.md)).
- **No hardcoded audio geometry:** None of the managers or utilities in this slice assume sample rate, channel count, or bit depth. `HistoryManager` stores raw WAV bytes and delegates playback/header inspection to `ISpeechPipeline` (which uses `FormatReader`, documented in [`speech-and-engine.md`](speech-and-engine.md)).

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Lock-free dictionary reads:** `DictionaryManager._compiled` is a `volatile` reference to an immutable `CompiledDictionary` record. Readers in `ReplaceText` copy the reference to a local variable and execute against a consistent snapshot without locks. Writers rebuild a brand-new record and swap the reference atomically.
- **Process-local logger lock:** `AppLogger` serializes directory creation, file size check, rotation, and UTF-8 append under a .NET `System.Threading.Lock` (`WriteLock`). `Console.Error.Write` executes outside the lock.
- **Repository-mediated events:** `DictionaryManager`, `HistoryManager`, `HotkeyManager`, `ProfileManager`, and `SettingsManager` subscribe to `IConfigurationRepository` change events in their constructors using lambda/method references and **do not implement `IDisposable`**, assuming process/container-scoped singleton lifetime.
- **Manager RMW locks:** `SettingsManager`, `DictionaryManager`, `HistoryManager`, `HotkeyManager`, and `ProfileManager` guard read-modify-write sequences with `_mutationLock` and propagate `Result` from repository mutators. `HistoryManager.AddEntry` uses `AtomicFileWriter.WriteAtomicAsync`, and `HotkeyManager.AssignToggleHotkey` clones `AppConfig` before saving.
- **Event invocation order:**
  - `ProfileManager.DeleteProfile` fires `ProfileDeleted` before recreating `Default` when deleting the last profile, and after `SaveProfileData` / `ActiveProfileChanged` when multiple profiles remain.
  - `HotkeyManager.AssignToggleHotkey` invokes `OnToggleHotkeyChanged` after `_repo.SaveAppConfig`.
- **Cancellation propagation:** `DownloadManager.DownloadModelAsync` forwards `CancellationToken` to `IModelDownloader.DownloadModelAsync`. `HotkeyManager.PlayHotkeyAsync` forwards `CancellationToken` to `ISpeechPipeline.PlayWavFileAsync`; `PlayHotkeyByStringAsync` does not accept a `CancellationToken` overload. `HistoryManager.AddEntry` performs async file I/O without a `CancellationToken`.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| Path traversal / rooted model filename | `DownloadManager.TryResolveSafeFilePath` sees `\`, `Path.IsPathRooted`, or resolved path outside `baseDir` | Returns `false`; `IsModelDownloaded` returns `false`; `DeleteModel` skips the entry. |
| Path traversal in `HistoryEntry.WavFileName` | `HistoryManager.ResolveEntryWavPath` | Strips directory segments via `Path.GetFileName`; falls back to `tts_output_{Id}.wav` if blank. |
| Shared model file during delete | `DownloadManager.DeleteModel` finds another downloaded model of the same `EngineId` referencing the file key | Preserves the shared file; returns failure only if no unshared files were deleted. |
| Missing or empty model metadata | `DownloadManager.IsModelDownloaded` / `DownloadModelAsync` / `DeleteModel` | `IsModelDownloaded` returns `false`; async/delete operations return `Result.Failure`. |
| Empty or corrupted profile list | `ProfileManager.GetActiveProfile` (`Profiles.Count == 0` or missing `ActiveProfileName`) | Creates/persists `Default` profile when empty; resets active profile to `Profiles[0]` when dangling. |
| Deleting the last remaining profile | `ProfileManager.DeleteProfile` (`Profiles.Count <= 1`) | Deletes old folder, fires `ProfileDeleted`, creates and activates a fresh `Default` profile. |
| Case-only profile folder rename (Windows/macOS) | `ProfileManager.RenameProfile` detects `OrdinalIgnoreCase` equality with `Ordinal` inequality | Two-step move via `.rename_{Guid:N}` temporary directory. |
| Invalid or reserved OS folder name | `PathSanitizer.SanitizeFolderName` | Replaces invalid chars with `_`, trims `' '`, `'.'`, `'_'`, falls back to `"new_profile"`, appends `"_profile"` to Windows reserved names. |
| Dictionary entry limit / duplicate / blank | `DictionaryManager.AddEntry` / `UpdateEntry` | Returns `Result.Failure` without modifying repository state; entries over 100 chars are truncated. |
| Regex catastrophic backtracking | `DictionaryManager.RebuildRegex` | 1-second timeout configured on `Regex` constructor (`RegexMatchTimeoutException` is not caught in `ReplaceText`). |
| Missing env vars or non-rooted base path | `PlatformPathProvider.ResolveApplicationDirectory` | Returns `Result<string>.Failure(...)`; `PathResolver` converts to `InvalidOperationException`; `SettingsManager.GetModelsDirectory` logs via `AppLogger.Error` and returns `string.Empty`. |
| Locked WAV or profile folder on delete | `HistoryManager` (`AddEntry` eviction, `DeleteEntry`, `ClearHistory`), `HotkeyManager.DeleteHotkey`, `ProfileManager.DeleteProfileFolder` | `try { ... } catch { }` ignores file locks so metadata updates still proceed. |
| Log directory or file I/O failure | `AppLogger.WriteEntry` | Caught and swallowed so logging never crashes the host; `WARN`/`ERROR` are still attempted on `Console.Error`. |
| History WAV write failure | `HistoryManager.AddEntry` | Deletes temp file (best effort) and returns `Result.Failure` without modifying `history.json`. |
| Corrupted / missing WAV on replay | `HistoryManager.GetEntryWavPath` / `HotkeyManager.PlayHotkeyAsync` | Missing files return `Result.Failure`; corrupted WAV headers are handled downstream by `ISpeechPipeline` / `FormatReader`. |

---

## 7. External & OS Dependencies

- **Filesystem (`System.IO`):** Reads/writes/deletes WAV files, temp files, profile directories, model directories, and rotating log files (`moontts.log`, `.1`–`.3`).
- **Environment variables & special folders (`PlatformPathProvider`):**
  - **Windows (`OperatingSystem.IsWindows()`):** Uses `Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)` (`%APPDATA%\Moon-TTS`) for both config and data (models/engines).
  - **macOS / Mac Catalyst (`OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()`):** Uses `Environment.SpecialFolder.UserProfile` + `Library/Application Support/Moon-TTS` for both config and data.
  - **Linux / POSIX (fallback branch):**
    - Config base: `XDG_CONFIG_HOME` (if non-empty and rooted), falling back to `<UserProfile>/.config`.
    - Data base (`models`, `engines`): `XDG_DATA_HOME` (if non-empty and rooted), falling back to `<UserProfile>/.local/share`.
- **Subdirectory layout under config root (`<ConfigDir>`):**
  - `logs/` (`moontts.log` and up to 3 archives)
  - `audio/history/` (`tts_output_<id>.wav`)
  - `audio/profiles/<folderName>/` (`<hotkeyId>.wav`)
  - `locales/` (user localization JSON directory)
- **Subdirectory layout under data root (`<DataDir>`):**
  - `models/<sanitizedEngineId>/`
  - `engines/`
- **Process metadata:** `Environment.ProcessId` (used for unique temp filenames in `HistoryManager.AddEntry`).
- **Console stderr:** `Console.Error.Write` for `WARN` and `ERROR` entries in `AppLogger`.

---

## 8. Cross-References & Implementation Notes

- **Architecture & Persistence:** See [Native AOT, Persistence & Model Lifecycle](../../architecture/native-aot-and-persistence.md) for the full `IPathProvider` → `JsonConfigurationRepository` → `SettingsManager` flow and on-disk storage tree.
- **Verified Cross-Boundary Contracts:**
  - `HistoryManager` delegates all WAV playback to `ISpeechPipeline.PlayWavFileAsync` via `GetEntryWavPath` (no direct `IAudioPlayer` playback in `HistoryManager`).
  - `AppLogger` is the sole remaining caller of static `PathResolver`; all managers and `JsonConfigurationRepository` accept injectable `IPathProvider` (defaulting to `PlatformPathProvider.Default`).
  - `SettingsManager.CurrentAppConfig` passes through directly to `_repo.AppConfig` (caching lives in [`JsonConfigurationRepository`](../infrastructure/persistence.md)).
- **Implementation Caveats:**
  - `AppLogger` enqueues log writes to a bounded `Channel<string>` (512, `DropOldest`) drained on a background task and retries directory resolution after failures.
  - `DictionaryManager.ReplaceText` applies a 1-second regex timeout (`RegexMatchTimeoutException` propagates into `SpeechPipeline`'s catch block, returning a failed `Result<SpeechResult>`).
  - `HistoryManager.AddEntry` writes WAV files before `_repo.SaveHistory(entries)` (a failed metadata save could leave an unreferenced `.wav`), and `HotkeyManager.GetWavPath` trusts `activeProfile.FolderName` sanitized by `ProfileManager`.
