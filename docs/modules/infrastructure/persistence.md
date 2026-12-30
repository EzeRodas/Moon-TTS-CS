# MoonTTS.Infrastructure — Persistence & AOT Serialization

> **Project / Scope:** `MoonTTS.Infrastructure/Persistence/` (slice S4D)  
> **Target Doc:** `docs/modules/infrastructure/persistence.md`  
> **Inbound Consumers:** `MoonTTS.Core` managers (via `IConfigurationRepository`, see [managers-and-utilities.md](../core/managers-and-utilities.md)), `MoonTTS.Infrastructure` daemon IPC (`DaemonRequest`/`DaemonResponse`/`AudioFormat`, see [daemon.md](daemon.md)), and `MoonTTS.Avalonia` localization/shell services (`UiStrings`, see [shell-and-services.md](../avalonia/shell-and-services.md)).  
> **Outbound Dependencies:** `MoonTTS.Domain` entities, audio specs, value objects, and `IConfigurationRepository` / `IPathProvider` contracts (see [domain.md](../domain.md)); `MoonTTS.Core.Utilities` (`PathSanitizer`, `PlatformPathProvider`, `AppLogger`, see [managers-and-utilities.md](../core/managers-and-utilities.md)); `MoonTTS.Infrastructure.Daemon.DTOs` (`DaemonRequest`, `DaemonResponse`, `AudioFormat`, see [daemon.md](daemon.md)); `System.Text.Json`.

## 1. Purpose & Boundaries

### Owns
- Centralized in-memory state cache and JSON persistence for application settings, phonetic dictionary rules, soundboard profiles, per-profile hotkeys, speech history metadata, and per-model engine preferences via `JsonConfigurationRepository`.
- Native AOT, zero-reflection `System.Text.Json` source-generation metadata for persistence models, localization packs (`UiStrings`), and daemon IPC DTOs via `AppJsonContext`.
- Legacy-compatible, loss-tolerant serialization of `ModelId` value objects via `ModelIdJsonConverter`.
- Process-local locked reads/writes, cross-process-unique atomic `.tmp` + `File.Move` writes, and `.corrupt.<timestamp>.bak` quarantine backups on load failure.

### Does NOT Own
- Domain model definitions, `ModelId` parsing rules, or the `IConfigurationRepository` / `IPathProvider` interfaces (owned by `MoonTTS.Domain`; see [domain.md](../domain.md)).
- OS path resolution policy (`PlatformPathProvider`), filename sanitization (`PathSanitizer`), or diagnostic logging (`AppLogger`) (owned by `MoonTTS.Core`; see [managers-and-utilities.md](../core/managers-and-utilities.md)).
- Higher-level settings facades, hot-reload orchestration, or business validation of profile/dictionary/history mutations (owned by `MoonTTS.Core` managers; see [managers-and-utilities.md](../core/managers-and-utilities.md)).
- Binary IPC framing, named pipe transport, or daemon lifecycle (owned by `MoonTTS.Infrastructure/Daemon/`; see [daemon.md](daemon.md)).
- Locale pack loading, fallback selection, and UI binding exposure (owned by `MoonTTS.Avalonia`; see [shell-and-services.md](../avalonia/shell-and-services.md)).
- Raw WAV audio files on disk (`audio/history/*.wav`, `audio/profiles/<folder>/*.wav`) or engine/model downloads under `$XDG_DATA_HOME`.

## 2. Key Types, Interfaces & Entry Points

| Type / File | Kind | Role & Key Members |
| --- | --- | --- |
| [`AppJsonContext.cs`](../../../MoonTTS.Infrastructure/Persistence/AppJsonContext.cs) | `public partial class AppJsonContext : JsonSerializerContext` | Compile-time `System.Text.Json` source-generation context exposing `AppJsonContext.Default` metadata for 10 types across main configs, daemon IPC DTOs, and per-model preferences. Configured with `WriteIndented = true`, `ReadCommentHandling = JsonCommentHandling.Skip`, and `ModelIdJsonConverter`. |
| [`JsonConfigurationRepository.cs`](../../../MoonTTS.Infrastructure/Persistence/JsonConfigurationRepository.cs) | `public class JsonConfigurationRepository : IConfigurationRepository` | Unified state store and JSON repository. Properties: `AppConfig`, `DictionaryEntries`, `ProfileData`, `Hotkeys`, `HistoryEntries`. Events: `AppConfigChanged`, `EngineConfigChanged`, `DictionaryChanged`, `ProfilesChanged`, `HotkeysChanged`, `HistoryChanged`. Methods: `LoadAll()`, `SaveAppConfig(...)`, `SaveDictionary(...)`, `SaveProfileData(...)`, `SaveHotkeys(...)`, `SaveHistory(...)`, `GetEngineConfig(ModelId)`, `SaveEngineConfig(ModelId, EngineConfig)`, `SetActiveProfile(string)`. |
| [`ModelIdJsonConverter.cs`](../../../MoonTTS.Infrastructure/Persistence/ModelIdJsonConverter.cs) | `public sealed class ModelIdJsonConverter : JsonConverter<ModelId>` | Converts `ModelId` to/from its canonical `"<engineId>/<modelName>"` JSON string, writing JSON `null` for `ModelId.Unselected` and mapping legacy numeric tokens, `null`, unparsable strings, or unexpected tokens back to `ModelId.Unselected`. |

## 3. Data & Control Flow

### Initialization & `LoadAll()`
1. `JsonConfigurationRepository(IPathProvider? pathProvider = null)` stores `pathProvider ?? PlatformPathProvider.Default` and immediately calls `LoadAll()`.
2. `LoadAll()` clears `_engineConfigs`, then sequentially loads:
   - `settings.json` → `AppConfig` (defaults to `new AppConfig()`).
   - `dictionary.json` → `DictionaryEntries` (defaults to empty `List<DictionaryEntry>`).
   - `audio/profiles/profiles.json` → `ProfileData` (defaults to `new ProfileDataStore()`).
3. If `ProfileData.Profiles` is `null` or empty, `LoadAll()` seeds a single `"Default"` profile (`Name = "Default"`, `FolderName = "Default"`), sets `ProfileData.ActiveProfileName = "Default"`, and calls `SaveProfileData(ProfileData)`.
4. Resolves the active profile folder via `GetActiveProfileFolder()`, then loads `audio/profiles/<activeFolder>/hotkeys.json` → `Hotkeys` and `audio/history/history.json` → `HistoryEntries`.
5. Invokes all six change events in order: `AppConfigChanged`, `EngineConfigChanged`, `DictionaryChanged`, `ProfilesChanged`, `HotkeysChanged`, `HistoryChanged`.

### On-Disk JSON File Mapping (Relative to `IPathProvider.GetConfigDirectory()`)

| Data Domain | Relative Path Pattern | In-Memory Store | `AppJsonContext.Default` Metadata |
| --- | --- | --- | --- |
| Application settings | `settings.json` | `AppConfig` | `AppConfig` |
| Per-model engine preferences | `engine configurations/<engine>/<model>.json` (or `engine configurations/unselected/unselected.json` when `ModelId.IsUnselected`) | `_engineConfigs` (`ConcurrentDictionary<ModelId, EngineConfig>`) | `EngineConfig` |
| Phonetic dictionary | `dictionary.json` | `DictionaryEntries` | `ListDictionaryEntry` |
| Profiles registry | `audio/profiles/profiles.json` | `ProfileData` | `ProfileDataStore` |
| Active profile hotkeys | `audio/profiles/<sanitizedFolder>/hotkeys.json` | `Hotkeys` | `ListHotkeyEntry` |
| Speech history metadata | `audio/history/history.json` | `HistoryEntries` | `ListHistoryEntry` |

### Profile Switching (`SetActiveProfile(string profileName)`)
1. Mutates `ProfileData.ActiveProfileName = profileName`.
2. Persists `audio/profiles/profiles.json` via `SaveInternal` and invokes `ProfilesChanged`.
3. Resolves `activeFolder = GetActiveProfileFolder()`, reloads `audio/profiles/<activeFolder>/hotkeys.json` into `Hotkeys` (defaulting to an empty list), and invokes `HotkeysChanged`.

### Save Pipeline & Atomic Write Helper (`SaveInternal<T>`)
- `SaveAppConfig`, `SaveDictionary`, `SaveProfileData`, `SaveHotkeys`, `SaveHistory`, and `SaveEngineConfig` update the in-memory property (or `_engineConfigs[model]`) first, call `SaveInternal`, then raise the matching `*Changed` event.
- Collection saves (`SaveDictionary`, `SaveHotkeys`, `SaveHistory`) copy the incoming `IReadOnlyList<T>` via `.ToList()` before storing and serializing.
- `SaveInternal<T>` resolves `_pathProvider.GetConfigDirectory()` on every call, constructs a unique temporary path `${fullPath}.${Environment.ProcessId}.${Guid.NewGuid():N}.tmp`, calls `Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!)`, then inside `lock (_processLock)`:
  1. Creates the temp file with `FileMode.Create`, `FileAccess.Write`, `FileShare.None`.
  2. Serializes using the caller-supplied `JsonTypeInfo<T>`.
  3. Calls `fs.Flush(flushToDisk: true)` and closes the stream.
  4. Replaces the target atomically via `File.Move(tempPath, fullPath, overwrite: true)`.
  5. On failure, attempts best-effort deletion of `tempPath` and rethrows.

### `ModelIdJsonConverter`
- Registered globally in `AppJsonContext` via `[JsonSourceGenerationOptions(..., Converters = new[] { typeof(ModelIdJsonConverter) })]`.
- `Read`: accepts `JsonTokenType.String` via `ModelId.TryParse`; maps `JsonTokenType.Null`, `JsonTokenType.Number` (legacy pre-discovery numeric format), unparsable strings, and any other token (after `reader.Skip()`) to `ModelId.Unselected`.
- `Write`: emits JSON `null` when `value.IsUnselected`, otherwise writes `value.ToString()`.

### Registered `[JsonSerializable]` Types in `AppJsonContext`

| Group | Registered Type |
| --- | --- |
| Main configs | `AppConfig` |
| Main configs | `UiStrings` |
| Main configs | `List<DictionaryEntry>` |
| Main configs | `ProfileDataStore` |
| Main configs | `List<HotkeyEntry>` |
| Main configs | `List<HistoryEntry>` |
| Daemon IPC | `DaemonRequest` |
| Daemon IPC | `DaemonResponse` |
| Daemon IPC | `AudioFormat` |
| Per-model preferences | `EngineConfig` |

Source-generation options on `AppJsonContext`: `WriteIndented = true`, `ReadCommentHandling = JsonCommentHandling.Skip`, `Converters = new[] { typeof(ModelIdJsonConverter) }`.

## 4. Domain & Technical Invariants

- **AOT Zero-Reflection Serialization:** All JSON reads and writes in `JsonConfigurationRepository` pass explicit `JsonTypeInfo<T>` instances from `AppJsonContext.Default`. `AppJsonContext` is the single `JsonSerializerContext` registering persistence models, `UiStrings`, and daemon IPC DTOs.
- **Atomic File Persistence:** Every write flows through `SaveInternal<T>`, writing to a PID- and GUID-scoped `.tmp` file in the target directory, flushing OS buffers (`Flush(flushToDisk: true)`), and committing via `File.Move(..., overwrite: true)`.
- **Non-Caching `IPathProvider` Resolution:** `_pathProvider.GetConfigDirectory()` is queried on every `LoadInternal` and `SaveInternal` invocation rather than cached in a field, allowing dynamic directory resolution (e.g., isolated test directories or runtime path changes).
- **`PathSanitizer` Confinement:** Dynamic path segments derived from user or engine data are sanitized before composing relative paths:
  - `GetActiveProfileFolder()` passes the chosen `FolderName` through `PathSanitizer.SanitizeFolderName` so hotkey files remain confined under `audio/profiles/`.
  - `GetEngineConfigPath(ModelId)` passes both `model.EngineId` and `model.ModelName` through `PathSanitizer.SanitizeFolderName` (unless `model.IsUnselected`, which maps to `"unselected"` / `"unselected"`).
- **Case-Insensitive Profile Lookup:** `GetActiveProfileFolder()` matches `ProfileData.ActiveProfileName` against `ProfileData.Profiles[i].Name` using `StringComparison.OrdinalIgnoreCase`. If no profile matches, it falls back to `ProfileData.Profiles[0].FolderName`; if the list is null or empty, it returns `"Default"`.
- **`Result` vs. Exception Behavior:** `IPathProvider.GetConfigDirectory()` returns a `Result<string>` which is checked via `dirResult.IsFailure` (logged via `AppLogger.Error`, never thrown). However, `JsonConfigurationRepository`'s own public methods return `void` (not `Result`): `LoadInternal` catches and quarantines all exceptions returning `default`, while `SaveInternal` rethrows I/O or serialization exceptions after cleaning up its `.tmp` file.

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **Locking Primitives:**
  - `private readonly Lock _processLock = new();` guards the `FileStream` read + `JsonSerializer.Deserialize` block in `LoadInternal` and the temp-file write + flush + `File.Move` + cleanup block in `SaveInternal`.
  - `private readonly ConcurrentDictionary<ModelId, EngineConfig> _engineConfigs = new();` stores lazily loaded per-model preferences.
- **Work Outside `_processLock`:**
  - `_pathProvider.GetConfigDirectory()`, `File.Exists(fullPath)`, and corrupt-file `File.Copy` backup run outside `_processLock` in `LoadInternal`.
  - `_pathProvider.GetConfigDirectory()`, `tempPath` creation, and `Directory.CreateDirectory(...)` run outside `_processLock` in `SaveInternal`.
  - In-memory property updates (`AppConfig`, `DictionaryEntries`, `ProfileData`, `Hotkeys`, `HistoryEntries`) and `ProfileData.ActiveProfileName` mutation in `SetActiveProfile` are not synchronized by `_processLock`.
- **Cache Consistency:**
  - `GetEngineConfig` uses `_engineConfigs.GetOrAdd`, so the first load for a `ModelId` populates the cache until `SaveEngineConfig` overwrites the entry or `LoadAll()` clears `_engineConfigs`.
  - If `LoadInternal` fails for an engine config, `GetOrAdd` caches the fallback `new EngineConfig()`.
  - Every `Save*` method updates in-memory state *before* `SaveInternal` runs; if `SaveInternal` returns early due to `dirResult.IsFailure` or throws during write/move, in-memory state diverges from disk.
- **Event Firing Timing:** All `*Changed` events are invoked *after* `SaveInternal` returns and *outside* `_processLock`, preventing listener callbacks from deadlocking on repository file I/O. In `LoadAll()`, seeding the `"Default"` profile calls `SaveProfileData(ProfileData)`, which fires `ProfilesChanged` once before `LoadAll()` fires all six events at the end.
- **Cancellation & Lifecycle:** None of the repository methods accept a `CancellationToken` or implement `IDisposable`. All file operations are synchronous.

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| --- | --- | --- |
| Missing JSON file | `!File.Exists(fullPath)` in `LoadInternal` | Returns `default`; callers substitute empty collections or `new` defaults (`new AppConfig()`, `new ProfileDataStore()`, `new EngineConfig()`). `LoadAll()` seeds and saves a `"Default"` profile if `Profiles` is null or empty. |
| Corrupt JSON / read error | Any `Exception` inside `LoadInternal` `try` block | Logs error via `AppLogger.Error`, copies the offending file to `${fullPath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.bak` (`overwrite: true`; backup exceptions are silently ignored), and returns `default`. |
| Invalid or legacy `ModelId` | Non-string token (`Null`, `Number`, other) or `ModelId.TryParse` returning `false` in `ModelIdJsonConverter.Read` | Returns `ModelId.Unselected` (skipping unknown tokens with `reader.Skip()`), preserving the rest of `settings.json`. |
| Path traversal in profile or model name | Untrusted characters in `FolderName`, `EngineId`, or `ModelName` | Mitigated by `PathSanitizer.SanitizeFolderName` in `GetActiveProfileFolder()` and `GetEngineConfigPath(ModelId)`. |
| Failed write / move | Exception during temp file creation, serialization, `Flush(flushToDisk: true)`, or `File.Move` | Best-effort deletes `tempPath` inside `catch`, then rethrows to caller. Note: the in-memory property (or `_engineConfigs` entry) has already been updated and the `*Changed` event is not invoked. |
| Failed `IPathProvider.GetConfigDirectory()` | `dirResult.IsFailure` in `LoadInternal` or `SaveInternal` | Logs error with `dirResult.ErrorMessage` and `dirResult.Exception` via `AppLogger.Error`. `LoadInternal` returns `default`; `SaveInternal` returns silently without writing (callers still fire `*Changed` after updating in-memory state). |

## 7. External & OS Dependencies

- **`System.Text.Json` / `System.Text.Json.Serialization`:** Source-generated `JsonSerializerContext`, `JsonTypeInfo<T>`, `JsonConverter<T>`, `Utf8JsonReader`, `Utf8JsonWriter`, and `JsonCommentHandling.Skip`.
- **Filesystem (`System.IO`):** `FileStream` with explicit `FileShare.Read` (reads) and `FileShare.None` (temp writes), `Flush(flushToDisk: true)`, `File.Move(..., overwrite: true)`, `File.Copy`, `File.Delete`, `File.Exists`, `Directory.CreateDirectory`, and `Path.Combine`. Cross-process uniqueness of `.tmp` names relies on `Environment.ProcessId` and `Guid.NewGuid()`.
- **No direct OS P/Invoke or third-party packages** are used inside `MoonTTS.Infrastructure/Persistence/`.

## 8. Cross-References & Implementation Notes

- **Architecture & Storage Tree:** See [Native AOT, Persistence & Model Lifecycle](../../architecture/native-aot-and-persistence.md) for the complete on-disk layout (`engine configurations/<engineId>/<modelName>.json`) and AOT serialization matrix.
- **Verified Zero-Reflection Consumers:** [`LocalizationService`](../avalonia/shell-and-services.md) (`UiStrings`) and [`DaemonServer` / `DaemonClient`](daemon.md) (`DaemonRequest`, `DaemonResponse`, `AudioFormat`) all consume `AppJsonContext.Default` metadata directly with zero reflection fallback.
- **Known Behavioral Caveats:**
  - `IConfigurationRepository` save methods return `void` (not `Result`); when `GetConfigDirectory()` fails, `SaveInternal` logs via `AppLogger.Error` and returns after updating in-memory state, while disk I/O exceptions clean up `.tmp` and rethrow.
  - On first run with no `profiles.json`, `LoadAll()` seeds `"Default"` via `SaveProfileData` (firing `ProfilesChanged`) and fires `ProfilesChanged` again at the end of `LoadAll()`.
  - `GetEngineConfig` caches a default `EngineConfig()` in `_engineConfigs` on read miss/error until the next `LoadAll()` or `SaveEngineConfig()`.
  - `SetActiveProfile` falls back to `Profiles[0]` in `GetActiveProfileFolder()` if the requested name is not present in `ProfileData.Profiles`.
