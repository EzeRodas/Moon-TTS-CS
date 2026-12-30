# MoonTTS.Avalonia — Shell, Views & Desktop Services

> **Project / Scope:** `MoonTTS.Avalonia` — Desktop entrypoint, DI composition root, views, localization, single-instance coordination, and window/overlay lifecycle services (16 source/asset files).  
> **Target Doc:** `docs/modules/avalonia/shell-and-services.md`  
> **Inbound Consumers:** OS desktop launcher / secondary GUI launches (`Program.Main`), system tray and global shortcut callbacks (`App`), [`viewmodels.md`](viewmodels.md) (via `IWindowService` and `LocalizationService.Instance`).  
> **Outbound Dependencies:** [`viewmodels.md`](viewmodels.md), [`../domain.md`](../domain.md), [`../core/speech-and-engine.md`](../core/speech-and-engine.md), [`../core/managers-and-utilities.md`](../core/managers-and-utilities.md), [`../infrastructure/os-integration.md`](../infrastructure/os-integration.md), [`../infrastructure/persistence.md`](../infrastructure/persistence.md), [`../infrastructure/audio.md`](../infrastructure/audio.md), [`../infrastructure/engine-host.md`](../infrastructure/engine-host.md).

---

## 1. Purpose & Boundaries

### Owns
- **Process Bootstrap & Rendering Setup:** Single-instance guard before Avalonia initialization, X11 software rendering configuration, Inter font registration, and Windows application manifest.
- **Composition Root & OS Wiring:** Dependency injection registration in `App.ConfigureServices`, explicit shutdown lifetime, crash logging (`AppDomain` / `TaskScheduler`), optional Linux virtual microphone startup task, tray icon menu, and global shortcut hook wiring.
- **Desktop Views, Theme & Input Interception:** Borderless transparent HUD (`MainWindow`, `780 × 60`) and dual-mode Quick/Advanced settings popup (`SettingsWindow`), styled with `Styles/SettingsTheme.axaml` (WCAG 2.1 AA contrast tokens + Light/Dark `ThemeDictionaries` + `>= 24×24` hit targets), compiled XAML bindings, native `ToolTip.Tip` + `AutomationProperties` (`LabeledBy`, `Name`, `HelpText`, `LiveSetting`), keyboard-focusable `LanguageTagBorder`, contextual `Escape`, focus restoration, drag handling, Up/Down history tunneling, and hotkey capture tunneling.
- **Transient Status Banner Helper:** `TransientStatusBanner` centralizing timed error/status message lifecycles shared by `MainViewModel` and `SettingsViewModel`.
- **Window & Overlay Orchestration:** `WindowService` / `IWindowService` controlling show/hide/reveal/focus transitions, coordinate caching and debounced persistence, lazy `SettingsWindow` lifecycle, and `IWindowOverlayHelper` calls.
- **UI Localization:** `LocalizationService` managing built-in bundled JSON packs (`en.json`, `es.json`) and custom user-provided overrides in `<ConfigDir>/locales/`.
- **Single-Instance IPC:** `SingleInstanceService` coordinating duplicate GUI launches over a user-scoped local named pipe.

### Does NOT Own
- **ViewModel State, Commands & Debounced Settings Auto-Save:** Owned by [`viewmodels.md`](viewmodels.md) (`MainViewModel`, `SettingsViewModel`, and child ViewModels).
- **Domain Entities, Value Objects & Interfaces:** Owned by [`../domain.md`](../domain.md) (`UiStrings`, `LanguageOption`, `ShortcutCombo`, `IWindowOverlayHelper`, `IPathProvider`, etc.).
- **Speech Pipeline, Hotkey Registry & Core Managers:** Owned by [`../core/speech-and-engine.md`](../core/speech-and-engine.md) and [`../core/managers-and-utilities.md`](../core/managers-and-utilities.md) (`SpeechPipeline`, `TtsEngineProvider`, `SettingsManager`, `HotkeyManager`, `HistoryManager`, `DictionaryManager`, `ProfileManager`, `DownloadManager`, `AppLogger`).
- **Platform Overlay, Global Shortcut Hook & Virtual Mic Implementation:** Owned by [`../infrastructure/os-integration.md`](../infrastructure/os-integration.md) (`WindowOverlayManager`, `GlobalShortcutManager`, `LinuxVirtualMicService`).
- **Config File Persistence, Path Resolution & `AppJsonContext`:** Owned by [`../infrastructure/persistence.md`](../infrastructure/persistence.md) (`PlatformPathProvider`, `JsonConfigurationRepository`, `AppJsonContext`).
- **Audio Playback Backends:** Owned by [`../infrastructure/audio.md`](../infrastructure/audio.md) (`AudioPlayerManager`).
- **TTS Engine Workers & Model Downloads:** Owned by [`../infrastructure/engine-host.md`](../infrastructure/engine-host.md) (`EngineCatalog`, `EngineVoiceStore`, `HttpModelDownloader`, `TtsEngineFactory`).

---

## 2. Key Types, Interfaces & Entry Points

| File | Key Types / Entry Points | Role |
| :--- | :--- | :--- |
| [`MoonTTS.Avalonia/MoonTTS.Avalonia.csproj`](../../../MoonTTS.Avalonia/MoonTTS.Avalonia.csproj) | MSBuild project (`net10.0`, `WinExe`) | Configures AOT compatibility (`IsAotCompatible`, `PublishAot` in non-Debug), `BuiltInComInteropSupport`, `InvariantGlobalization=false`, `StackTraceSupport`, `ServerGarbageCollection=false`, `Assets\**` resources, NuGet packages, and `InternalsVisibleTo("MoonTTS.Tests")`. |
| [`MoonTTS.Avalonia/Program.cs`](../../../MoonTTS.Avalonia/Program.cs) | `Program.Main(string[])`, `BuildAvaloniaApp()` | Checks `SingleInstanceService.TrySendToggleToExistingInstance()` first; otherwise builds Avalonia with `UsePlatformDetect()`, `X11RenderingMode.Software`, `WithInterFont()`, and `LogToTrace()`. |
| [`MoonTTS.Avalonia/App.axaml`](../../../MoonTTS.Avalonia/App.axaml) | `App` (`x:DataType="vm:MainViewModel"`) | Declares `RequestedThemeVariant="Default"`, `FluentTheme`, and localized `TrayIcon` (`NativeMenu`: Open, Settings, Exit). |
| [`MoonTTS.Avalonia/App.axaml.cs`](../../../MoonTTS.Avalonia/App.axaml.cs) | `App.Initialize()`, `OnFrameworkInitializationCompleted()`, `ConfigureServices(...)`, `InitializeGlobalShortcutsAsync(...)`, `RefreshGlobalShortcutsAsync(...)`, `PlayPhraseShortcutAsync(...)` | Builds DI `ServiceProvider` via `AddMoonTtsCoreServices()`, registers crash handlers, sets `ShutdownMode.OnExplicitShutdown`, applies saved UI language and theme (`IThemeService`), starts `SingleInstanceService`, optionally creates Linux virtual mic (`OperatingSystem.IsLinux()`), and hooks global shortcuts. |
| [`MoonTTS.Avalonia/Services/TransientStatusBanner.cs`](../../../MoonTTS.Avalonia/Services/TransientStatusBanner.cs) | `TransientStatusBanner` | Reusable timed status-message helper (`Show`, `Clear`, `Dispose`) shared by `MainViewModel` and `SettingsViewModel`. |
| [`MoonTTS.Avalonia/Services/IOsShellService.cs`](../../../MoonTTS.Avalonia/Services/IOsShellService.cs) | `IOsShellService` | Abstraction over OS shell actions (`Result OpenDirectory(string directoryPath)`) so ViewModels never invoke `Process.Start` directly. |
| [`MoonTTS.Avalonia/Services/OsShellService.cs`](../../../MoonTTS.Avalonia/Services/OsShellService.cs) | `OsShellService : IOsShellService` | Launches `explorer.exe`, `open`, or `xdg-open` via `ProcessStartInfo.ArgumentList` (no shell injection), disposes `Process`, and returns `Result`. |
| [`MoonTTS.Avalonia/Services/IThemeService.cs`](../../../MoonTTS.Avalonia/Services/IThemeService.cs) | `IThemeService` | Abstraction over Avalonia theme inspection (`IsDarkTheme`) and switching (`ApplyTheme(string?)`) for Light, Dark, and OS-default (`"System"`) modes. |
| [`MoonTTS.Avalonia/Services/ThemeService.cs`](../../../MoonTTS.Avalonia/Services/ThemeService.cs) | `ThemeService : IThemeService` | Reads `Application.Current.ActualThemeVariant` and updates `Application.Current.RequestedThemeVariant` (`ThemeVariant.Dark`, `Light`, or `Default`). |
| [`MoonTTS.Avalonia/Views/Controls/ModelSelectorControl.axaml`](../../../MoonTTS.Avalonia/Views/Controls/ModelSelectorControl.axaml) | `ModelSelectorControl` | Reusable model picker `ComboBox` (`x:DataType="settingsVm:EngineSettingsViewModel"`) with group separators, unavailable styling, tooltips, and pointer/keyboard activation (`OnModelRowPointerPressed` / `OnModelRowKeyDown`). |
| [`MoonTTS.Avalonia/Views/Controls/AudioChannelCard.axaml`](../../../MoonTTS.Avalonia/Views/Controls/AudioChannelCard.axaml) | `AudioChannelCard` | Reusable audio output card (`StyledProperty` two-way bindings for `Title`, `IsChannelEnabled`, `Devices`, `SelectedDevice`, `Volume`) shared across Quick Settings and Audio tab. |
| [`MoonTTS.Avalonia/Views/Tabs/*.axaml`](../../../MoonTTS.Avalonia/Views/Tabs/GeneralSettingsTab.axaml) | 7 tab `UserControl`s | Focused per-tab views (`GeneralSettingsTab`, `AudioSettingsTab`, `DictionarySettingsTab`, `EngineSettingsTab`, `EngineManagementTab`, `HotkeysSettingsTab`, `HistorySettingsTab`) with compiled `x:DataType` bindings targeting their respective child ViewModels. |
| [`MoonTTS.Avalonia/Styles/SettingsTheme.axaml`](../../../MoonTTS.Avalonia/Styles/SettingsTheme.axaml) | Shared Avalonia ResourceDictionary/Styles | WCAG 2.1 AA contrast tokens (`#4F46E5`, `#B91C1C`, `#047857`, `#6B7280`, `#4B5563`), `Default`/`Light`/`Dark` `ThemeDictionaries`, and `>= 24×24` control hit targets. |
| [`MoonTTS.Avalonia/app.manifest`](../../../MoonTTS.Avalonia/app.manifest) | Windows assembly manifest (`MoonTTS.Avalonia.Desktop`) | Declares Windows 10 compatibility (`{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}`) for transparency and embedded controls on Windows. |
| [`MoonTTS.Avalonia/Services/IWindowService.cs`](../../../MoonTTS.Avalonia/Services/IWindowService.cs) | `IWindowService` | Contract for `ShowMainWindow`, `RevealMainWindow`, `HideMainWindow`, `HideOnSynth`, `ExitApplication`, `ToggleSettingsWindow`, `HideSettingsWindow`, and `ApplyAlwaysOnTop(bool)`. |
| [`MoonTTS.Avalonia/Services/WindowService.cs`](../../../MoonTTS.Avalonia/Services/WindowService.cs) | `WindowService : IWindowService` | Manages main HUD visibility/focus, 300 ms debounced position persistence, lazy `SettingsWindow` reuse, pointer-press toggle suppression, and `IWindowOverlayHelper` lifecycle calls. |
| [`MoonTTS.Avalonia/Services/LocalizationService.cs`](../../../MoonTTS.Avalonia/Services/LocalizationService.cs) | `LocalizationService : ObservableObject` | Singleton (`Instance`) exposing `Strings`, `CurrentLanguage`, `LanguageChanged`, `GetAvailableLanguages()`, and `SetLanguage(string?)`. Injectable `internal` constructor accepts `IPathProvider` for tests. |
| [`MoonTTS.Avalonia/Services/SingleInstanceService.cs`](../../../MoonTTS.Avalonia/Services/SingleInstanceService.cs) | `SingleInstanceService` | User-scoped named pipe client (`TrySendToggleToExistingInstance`) and async background server (`StartServer`). |
| [`MoonTTS.Avalonia/Views/MainWindow.axaml`](../../../MoonTTS.Avalonia/Views/MainWindow.axaml) | `MainWindow` (`x:DataType="vm:MainViewModel"`) | Borderless transparent pill HUD (`Width="780" Height="60"`, `Padding="0"`) with About link + native tooltip, drag handle (`DragBtn`), settings button (`SettingsBtn`), `InputBox` (dynamic `104px` right padding when `.synthesizing`), Pause/Resume & Stop (`#B91C1C`) overlay controls, accessible dismissible `ErrorPopup` (`LiveSetting="Assertive"`), Speak button, Close/Hide button, and `Escape` key binding. |
| [`MoonTTS.Avalonia/Views/MainWindow.axaml.cs`](../../../MoonTTS.Avalonia/Views/MainWindow.axaml.cs) | `MainWindow` code-behind | Matches `780 × 60`; attaches tunnel handlers for `SettingsBtn` pointer-press and `InputBox` Up/Down history keys; implements `OnClosing` hide interception, DPI-aware clamped `PositionAtBottomCenter` (`targetScreen.Scaling`), `BeginMoveDrag`, and `FocusInputBox`. |
| [`MoonTTS.Avalonia/Views/SettingsWindow.axaml`](../../../MoonTTS.Avalonia/Views/SettingsWindow.axaml) | `SettingsWindow` (`x:DataType="vm:SettingsViewModel"`) | Borderless dual-mode window inheriting `Application.RequestedThemeVariant` and styled via `SettingsTheme.axaml`: Quick Settings card and 2-column Advanced Dashboard (3-layer card with background/shadow, `19px` inner sidebar corners + 1px divider, and a top-level non-hit-testable `20px` border overlay so inner backgrounds never wash out the curved corners), native `ToolTip.Tip`, `AutomationProperties`, and keyboard-focusable `LanguageTagBorder`. |
| [`MoonTTS.Avalonia/Views/SettingsWindow.axaml.cs`](../../../MoonTTS.Avalonia/Views/SettingsWindow.axaml.cs) | `SettingsWindow` code-behind | Defines `QuickWidth = 320`, `QuickHeight = 520`, `AdvancedWidth = 760`, `AdvancedHeight = 540`; unsubscribes `_subscribedVm` on `DataContext` swap & `Closed`; manages focus on Quick↔Advanced switch, contextual `Escape`, `OnModelRowKeyDown` (`Enter`/`Space`), DPI-aware `RepositionWindow` (`targetScreen.Scaling` + vertical clamping), `OnWindowDeactivated`, `OnModelRowPointerPressed`, `OnWindowPreviewKeyDown`, and `OnClosing`. |
| [`MoonTTS.Avalonia/Assets/Locales/en.json`](../../../MoonTTS.Avalonia/Assets/Locales/en.json) | Bundled Avalonia resource (121 lines) | Default English `UiStrings` dictionary covering tray, HUD, Quick Settings, all 7 Advanced tabs, accessibility names, tooltips, and error messages. |
| [`MoonTTS.Avalonia/Assets/Locales/es.json`](../../../MoonTTS.Avalonia/Assets/Locales/es.json) | Bundled Avalonia resource (121 lines) | Bundled Spanish `UiStrings` dictionary mirroring all keys in `en.json`. |

---

## 3. Data & Control Flow

### Startup, Single-Instance Pipe & DI Wiring
1. `Program.Main` calls `SingleInstanceService.TrySendToggleToExistingInstance()`. It opens a `NamedPipeClientStream` to `.` using pipe name `Moon-TTS_SingleInstance_Pipe_{Environment.UserName}`, connects with a `150 ms` timeout, writes `"toggle"`, flushes, and exits immediately if successful.
2. Otherwise `BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)` boots Avalonia with `UsePlatformDetect()`, `X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] }`, `WithInterFont()`, and `LogToTrace()`.
3. `App.OnFrameworkInitializationCompleted`:
   - Registers global exception handlers (`AppDomain.CurrentDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` with `e.SetObserved()`).
   - Builds a `Microsoft.Extensions.DependencyInjection` `ServiceCollection` via `ConfigureServices`. Notable singleton registrations:
     - `IClassicDesktopStyleApplicationLifetime` (passed instance)
     - `IPathProvider` -> `PlatformPathProvider`, `IConfigurationRepository` -> `JsonConfigurationRepository`
     - `SettingsManager`, `DictionaryManager`, `HistoryManager`, `ProfileManager`, `DownloadManager`, `EngineVoiceStore`, `GlobalShortcutManager`, `HotkeyManager`
     - `HttpClient` backed by `SocketsHttpHandler` (`ConnectTimeout = 15 s`, `PooledConnectionLifetime = 2 min`, `Timeout = Timeout.InfiniteTimeSpan`)
     - `IWindowOverlayHelper` -> `WindowOverlayManager.Create()`, `IAudioPlayer` -> `AudioPlayerManager.Create()`
     - `IModelRegistry` -> `EngineCatalog`, `IModelDownloader` -> `HttpModelDownloader`, `ITtsEngineFactory` -> `TtsEngineFactory`
     - `ITtsEngineProvider` -> `TtsEngineProvider`, **forwarded** as concrete singleton `TtsEngineProvider` via `sp => (TtsEngineProvider)sp.GetRequiredService<ITtsEngineProvider>()`
     - `ISpeechPipeline` -> `SpeechPipeline`
     - Presentation: `MainWindow` (singleton), `IWindowService` -> `WindowService` (singleton), `MainViewModel` (singleton), `SettingsViewModel` (transient), and `Func<SettingsViewModel>` (singleton factory resolving transient instances).
   - Sets `desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown`.
   - Applies saved language (`LocalizationService.Instance.SetLanguage`) and theme (`IThemeService.ApplyTheme`) from `settingsManager.CurrentAppConfig`.
   - Assigns `mainViewModel` as `DataContext` on both `mainWindow` and `App` (powering the `TrayIcon`).
   - Assigns `desktop.MainWindow = mainWindow` only when `!settingsManager.CurrentAppConfig.OpenOnStartup` (so `OpenOnStartup == true` starts hidden to tray).
   - Starts `SingleInstanceService.StartServer`, dispatching received `"toggle"` commands to `UIDispatcher.UIThread.Post(windowService.ShowMainWindow)`.
   - On Linux, if `CreateMicOnStartup` is enabled, runs `LinuxVirtualMicService.EnsureCreated()` on `Task.Run`.
   - Fire-and-forgets `InitializeGlobalShortcutsAsync`.

### Tray & Global Shortcut Wiring
- **Tray (`App.axaml`):** Clicking the tray icon or "Open Moon-TTS" invokes `ShowMainWindowCommand`; "Settings" invokes `ToggleSettingsCommand`; "Exit" invokes `ExitAppCommand`.
- **Global Shortcuts (`App.axaml.cs`):**
  - Calls `shortcutManager.InitializeAsync()`.
  - Subscribes to `shortcutManager.OnShortcutTriggered`:
    - `"toggle_app"` -> posts `windowService.ShowMainWindow` to `UIDispatcher.UIThread`.
    - `"phrase_<guid>"` -> parses `Guid` and posts `PlayPhraseShortcutAsync(hotkeyManager, entryId)` to `UIDispatcher.UIThread`.
  - Subscribes to `hotkeyManager.OnToggleHotkeyChanged` and `hotkeyManager.OnHotkeysChanged`, both triggering `RefreshGlobalShortcutsAsync`.
  - `RefreshGlobalShortcutsAsync` parses `hotkeyManager.GetToggleHotkey()` and every entry in `hotkeyManager.GetHotkeys()` via `ShortcutCombo.TryParse`, then calls `shortcutManager.UpdateShortcutAsync(toggleShortcut, phraseShortcuts)`.

### `MainWindow` Positioning, Drag, Focus & History Keys
- **Initial Open (`WindowService.OnMainWindowOpened`):** Applies `Topmost` and `IWindowOverlayHelper.ConfigureOverlayWindow`. If `RememberPosition` is true and `(PosX != 0 || PosY != 0)` and `Screens.ScreenFromPoint(savedPos)` returns a screen, restores `savedPos`; otherwise calls `MainWindow.PositionAtBottomCenter(monitorIndex: config.DefaultMonitor)`.
- **`PositionAtBottomCenter(int bottomMargin = 12, int? monitorIndex = 0)`:** Uses `Screens.All[monitorIndex]` if in range, else `Screens.Primary ?? Screens.ScreenFromWindow(this) ?? Screens.All.FirstOrDefault()`. Computes pixel position from `WorkingArea`, `RenderScaling > 0 ? RenderScaling : targetScreen.Scaling`, `Width`, `Height`, and `bottomMargin` (`12` logical px).
- **Drag:** `DragBtn` calls `BeginMoveDrag(e)` on left pointer press and toggles the `"Pressed"` style class. Position updates flow to `WindowService.OnMainWindowPositionChanged`, which updates `_lastPos` and debounces `SaveAppConfig` when `RememberPosition` is true.
- **Show / Reveal / Focus:**
  - `ShowMainWindow()`: hidden -> `ShowAndPositionMainWindow()`; visible but unfocused -> `FocusMainWindowInput()`; visible and active -> `HideMainWindow()`.
  - `RevealMainWindow()`: never hides; shows if hidden or focuses if unfocused.
  - On Linux inside `FocusMainWindowInput()`: unmaps (`Hide()`) and remaps via `ShowAndPositionMainWindow()` so window managers (e.g. KWin) re-evaluate `WM_TRANSIENT_FOR` at map time.
  - Both focus paths call `FocusInputBox()` immediately and again via `Dispatcher.UIThread.Post(..., DispatcherPriority.Input)`.
- **History Navigation:** `InputBox` attaches a `RoutingStrategies.Tunnel` `KeyDown` handler (`OnInputBoxKeyDown`). When `KeyModifiers.None` and `Key.Up`/`Key.Down`, it calls `vm.NavigateHistoryUp()` / `vm.NavigateHistoryDown()`, moves `InputBox.CaretIndex` to the end of text, and sets `e.Handled = true`.
- **Settings Button Toggle Race Prevention:** `SettingsBtn` attaches a tunnel `PointerPressed` handler (`handledEventsToo: true`) that invokes `WindowService.OnSettingsButtonPointerPressed`. If `SettingsWindow` is visible or deactivated within the last `250 ms`, it sets `_suppressNextSettingsToggle = true` and hides `SettingsWindow` so the subsequent button click release does not immediately reopen it.

### `SettingsWindow` Geometry Morphing, Auto-Dismiss & Hotkey Capture
- **Dual-View Morphing:** `SettingsWindow` tracks `SettingsViewModel.IsAdvancedView` via `PropertyChanged`.
  - **Quick View:** `320 × 520`, anchored at `MainWindow.Position.X + Round(120 * scaling)`.
  - **Advanced View:** `760 × 540`, horizontally centered on `_mainWindow.Position.X + Round((_mainWindow.Width / 2.0) * scaling)`.
  - **Vertical placement:** Sits `8` logical px above `MainWindow.Position.Y`; if `targetY < workingArea.Y`, flips to `8` logical px below `MainWindow`.
  - **Horizontal clamping:** Clamped within `screen.WorkingArea` with a `12` logical px margin from left/right edges.
- **Auto-Dismiss (`OnWindowDeactivated`):** Flushes pending saves. If `IsAdvancedView`, `IsRecordingToggleHotkey`, or `IsRecordingPhraseHotkey` is true, it does **not** auto-hide. Otherwise cancels recording, records `LastDeactivatedTick = Environment.TickCount64`, and posts a deferred hide at `DispatcherPriority.Input` (aborted if the window reactivated before the callback ran). If `_mainWindow` is active or hovered, it re-activates `_mainWindow`.
- **Uninstalled Model Click Interception (`OnModelRowPointerPressed`):** For `ModelMetadata { IsUnavailable: true }`, sets `e.Handled = true`, closes the parent `ComboBox` dropdown, and executes `NavigateToEngineManagementCommand`.
- **Hotkey Capture (`OnWindowPreviewKeyDown`):** Tunneling `KeyDown` handler active only while `IsRecordingToggleHotkey` or `IsRecordingPhraseHotkey` is true:
  - `Escape` cancels recording.
  - Pure modifier / lock keys (`Left/Right Ctrl/Alt/Shift`, `LWin`/`RWin`, `System`, `None`, `CapsLock`, `NumLock`) are swallowed without ending recording.
  - Requires at least one modifier (`Control`, `Alt`, `Shift`, `Meta`) or a function key (`F1`–`F24`); otherwise cancels recording.
  - Normalizes keys (`A`–`Z`, `0`–`9`, `NumPad0`–`NumPad9` -> digits, `F1`–`F24`, `Space`, `Enter` -> `"Return"`, `Tab`, `Back` -> `"Backspace"`, `Delete`, `Insert`, `Home`, `End`, `PageUp`, `PageDown`, arrows) into `ShortcutCombo` and calls `vm.ApplyRecordedHotkey(combo.ToString())`.

### `LocalizationService` Resolution
1. `SetLanguage(code)` normalizes `code` (trimmed lowercase; defaults to `"en"` if blank or failing `IsSafeLanguageCode`).
2. `IsSafeLanguageCode` restricts codes to 1–32 ASCII letters, digits, `-`, or `_` (blocking path separators and traversal).
3. `LoadStringsForCode(code)` checks `<LocalesDir>/<code>.json` first (with `Path.GetFullPath` prefix containment check using OS-appropriate string comparison). If found and valid JSON, deserializes via `AppJsonContext.Default.UiStrings`.
4. Otherwise falls back to bundled `avares://MoonTTS.Avalonia/Assets/Locales/<code>.json` via `AssetLoader`, or finally `new UiStrings()`.
5. Updates `CurrentLanguage` and `Strings`, then invokes `LanguageChanged`.
6. `GetAvailableLanguages()` returns built-in `("en", "English")` and `("es", "Español")` plus sorted valid `*.json` custom packs discovered in `<ConfigDir>/locales/` (deduplicated case-insensitively), resolving display names via `CultureInfo.GetCultures(CultureTypes.AllCultures)` `NativeName` or uppercased code.

---

## 4. Domain & Technical Invariants

- **Native AOT & Compiled Bindings:** Project sets `<IsAotCompatible>true</IsAotCompatible>` and enables `<PublishAot>true</PublishAot>` for non-Debug configurations. `App.axaml`, `MainWindow.axaml`, and `SettingsWindow.axaml` declare `x:DataType` (and nested `DataTemplate`s declare `x:DataType` for `ModelMetadata`, `VoiceInfo`, `AudioDeviceInfo`, `LanguageOption`, `DictionaryEntry`, `ModelStatusItem`, `HotkeyProfile`, `HotkeyEntry`, `HistoryEntry`).
- **Typed Window Views:** `MainWindow` and `SettingsWindow` are resolved directly (unused `ViewLocator.cs` template artifact removed); no `Type.GetType` or `Activator.CreateInstance`.
- **AOT JSON Deserialization:** `LocalizationService` deserializes both custom files and bundled assets exclusively with `AppJsonContext.Default.UiStrings`.
- **Low-Memory Software Rendering:** `Program.BuildAvaloniaApp()` forces `X11RenderingMode.Software` to avoid loading large GPU driver libraries on Linux X11/XWayland.
- **MVVM Isolation:** Windows and `WindowService` never call TTS engines, audio players, or repositories directly; they interact strictly through ViewModels, `SettingsManager` (for window config), `IWindowOverlayHelper`, and `LocalizationService`.
- **Best-Effort Overlay Integration:** Native window handles come from `window.TryGetPlatformHandle()?.Handle ?? 0`. Overlay preparation occurs before `Show()` (and before initial launch map when `!OpenOnStartup`); `ConfigureOverlayWindow` runs after map and on activation; `LinkChildOverlayWindow` links `SettingsWindow` to `MainWindow` both before and after `SettingsWindow.Show()`.
- **Safe Custom Locale Directory:** `LocalizationService` obtains the locales path exclusively from `IPathProvider.GetLocalesDirectory()` and enforces normalized root-prefix containment before opening custom files.
- **Hide-on-Close Semantics:** Both `MainWindow.OnClosing` and `SettingsWindow.OnClosing` cancel closing and call `Hide()` unless `IsExiting` is set by `WindowService.ExitApplication()`.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **UI Thread Dispatch:** Background callbacks (`SingleInstanceService.StartServer`, `GlobalShortcutManager.OnShortcutTriggered`) always marshal UI and command invocations through `Avalonia.Threading.Dispatcher.UIThread.Post`. Focus restoration and deactivation checks use `DispatcherPriority.Input` or `DispatcherPriority.Background`.
- **Single-Instance Background Pipe Loop:** `SingleInstanceService.StartServer` runs a `Task.Run` loop guarded by `_singleInstanceCts.Token` (created in `App.OnFrameworkInitializationCompleted` and cancelled in `desktop.Exit`). Each iteration creates a `NamedPipeServerStream` with `MaxAllowedServerInstances` and `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`.
- **Debounced Position Save (`WindowService`):**
  - `_posSaveLock` (`System.Threading.Lock`) guards `_posSaveDebounceCts`.
  - Each `PositionChanged` event (while visible and `RememberPosition == true`) cancels the prior CTS and schedules a `Task.Run` that waits `300 ms` before calling `_settingsManager.SaveAppConfig(config)`.
  - Each task removes its own CTS reference under `_posSaveLock` in `finally` before calling `cts.Dispose()`.
  - `ExitApplication()` cancels and clears `_posSaveDebounceCts`, then synchronously persists the final position (`_mainWindow.Position` if visible, else `_lastPos`) if `RememberPosition` is enabled.
- **`SettingsWindow` Lazy Creation, Reuse & Deactivation Guard:**
  - Created once on first `ToggleSettingsWindow()`, owned/tracked via `SetOwnerWindow(_mainWindow)`.
  - Subsequent opens call `existingVm.LoadSettings()`, `ResetToQuickView()`, reapply `Topmost`, re-link overlay hints, `Show()`, and `Activate()`.
  - `LastDeactivatedTick` (`Environment.TickCount64`) with a `250 ms` suppression window prevents a click on the HUD settings button from both triggering auto-hide on deactivation and immediately reopening the popup on click release.
- **Shutdown Ordering:**
  1. `WindowService.ExitApplication()` cancels pending position debounce -> calls `settingsVm.FlushPendingSave()` and `settingsVm.Dispose()` -> persists final `MainWindow` position if `RememberPosition` -> sets `IsExiting = true` and closes `_settingsWindow` and `_mainWindow` -> disposes `(_overlayHelper as IDisposable)?.Dispose()` -> calls `_desktop.Shutdown()`.
  2. `App`'s `desktop.Exit` handler cancels and disposes `_singleInstanceCts`, then disposes the DI `ServiceProvider` (shutting down singleton managers, engine workers, audio players, and OS hooks).

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| :--- | :--- | :--- |
| **Missing or unreadable locales directory** | `IPathProvider.GetLocalesDirectory()` fails, directory does not exist, or `IOException` / `UnauthorizedAccessException` | `GetAvailableLanguages()` silently returns built-in languages (`en`, `es`) so the UI stays usable. |
| **Corrupt or unreadable custom locale JSON** | `TryDeserializeFile` catches `IOException`, `UnauthorizedAccessException`, or `JsonException` | Logs a warning via `AppLogger.Warning` and returns `null`; `LoadStringsForCode` falls back to the bundled asset for that code or `new UiStrings()` (English defaults). |
| **Invalid / traversal language code** | `IsSafeLanguageCode` returns `false` | `SetLanguage` resets code to `"en"`; `LoadStringsForCode` loads bundled `"en"` or `new UiStrings()`. |
| **Single-instance pipe connect/read failure** | Existing instance absent, `150 ms` connect timeout, or pipe error | Client catches all exceptions and returns `false` (proceeds to normal startup). Server exits loop on `OperationCanceledException` and ignores transient pipe errors. |
| **Overlay / global shortcut init or refresh failure** | Exception in `InitializeGlobalShortcutsAsync`, `RefreshGlobalShortcutsAsync`, or `PlayPhraseShortcutAsync` | Logged via `AppLogger.Error` / `AppLogger.Warning`; app continues running without crashing. |
| **Linux virtual mic startup failure** | `LinuxVirtualMicService.EnsureCreated()` returns failure `Result` | Logged via `AppLogger.Warning` on background thread; UI startup is unaffected. |
| **Invalid recorded `ShortcutCombo`** | `new ShortcutCombo(...)` throws in `OnWindowPreviewKeyDown` | Caught; calls `vm.CancelRecording()` and marks `e.Handled = true`. |
| **Saved coordinates on disconnected monitor / no screens** | `Screens.ScreenFromPoint(savedPos)` is `null`, or `targetScreen` is `null` | `OnMainWindowOpened` falls back to `PositionAtBottomCenter`. If no screens exist at all, `PositionAtBottomCenter` returns without moving the window; `SettingsWindow.RepositionWindow` skips clamping if `screen` is `null`. |
| **Unhandled app/task exception** | `AppDomain.UnhandledException` / `TaskScheduler.UnobservedTaskException` | Logged via `AppLogger.Error`; unobserved task exceptions are marked observed (`e.SetObserved()`). |

---

## 7. External & OS Dependencies

- **NuGet Packages (`MoonTTS.Avalonia.csproj`):**
  - `Avalonia` `12.1.1`
  - `Avalonia.Desktop` `12.1.1`
  - `Avalonia.Themes.Fluent` `12.1.1`
  - `Avalonia.Fonts.Inter` `12.1.1`
  - `AvaloniaUI.DiagnosticsSupport` `2.2.3` (excluded outside `Debug` via `IncludeAssets=None`, `PrivateAssets=All`)
  - `Microsoft.Extensions.DependencyInjection` `10.0.11` (via `Directory.Packages.props`)
  - `CommunityToolkit.Mvvm` `8.4.2`
- **Avalonia Rendering & Platform APIs:** `X11PlatformOptions` with `X11RenderingMode.Software`, `AssetLoader` (`avares://MoonTTS.Avalonia/Assets/Locales/...`), `TryGetPlatformHandle()`, `Screens`, `TrayIcon` / `NativeMenu`.
- **OS / BCL APIs:** `System.IO.Pipes` (`NamedPipeClientStream` / `NamedPipeServerStream` with `PipeOptions.CurrentUserOnly`), `System.Net.Http.SocketsHttpHandler`, `OperatingSystem.IsLinux()`, `Environment.TickCount64`, `Environment.UserName`, `CultureInfo.GetCultures`.
- **Windows Manifest:** `app.manifest` declares Windows 10 compatibility for transparency and embedded controls.
- **Binary Assets:** `Assets\**` is included as `AvaloniaResource`. `.csproj` embeds `Assets\icon.ico` as `ApplicationIcon`, `App.axaml` and windows reference `/Assets/icon.ico`, `MainWindow.axaml` displays `../Assets/icon.png`, and `Program.cs` loads the Inter font via `WithInterFont()`.

---

## 8. Cross-References & Implementation Notes

- **End-to-End Desktop Flows:** See [Cross-Platform OS Integration Architecture](../../architecture/os-integration.md) (single-instance toggle & fullscreen overlay lifecycle) and [Native AOT, Persistence & Model Lifecycle](../../architecture/native-aot-and-persistence.md) (live localization & debounced settings persistence).
- **Verified Cross-Boundary Wiring:**
  - `SettingsViewModel.LoadSettings()` internally invokes `LoadAudioDevices()`, so reopening `SettingsWindow` via `WindowService.ToggleSettingsWindow()` refreshes both settings and audio devices.
  - `AppJsonContext.Default.UiStrings` deserializes all bundled (`en.json`, `es.json`) and custom `<ConfigDir>/locales/*.json` packs with zero reflection.
  - `AppConfig.OpenOnStartup` controls the "Start minimized to system tray" behavior (`App.axaml.cs` shows `MainWindow` when `!config.OpenOnStartup`).
- **UI Layout Notes:** `MainWindow` uses `780 × 60` consistently in both XAML and code-behind (`Padding="0"`); `SettingsWindow` morphs between Quick (`320 × 520`) and Advanced (`760 × 540`) modes with `RequestedThemeVariant="Default"` and `Styles/SettingsTheme.axaml`. `WindowService.HideSettingsWindow()` restores focus to `MainWindow.FocusInputBox()` and clones `AppConfig` when saving window coordinates. `SingleInstanceService` applies exponential backoff (`50..2000 ms`) in its accept loop and uses a user-scoped startup `Mutex` in `Program.cs`.
