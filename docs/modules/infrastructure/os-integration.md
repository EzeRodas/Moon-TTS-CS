# MoonTTS.Infrastructure — OS Integration (Global Shortcuts & Window Overlays)

> **Project / Scope:** `MoonTTS.Infrastructure/OS` — Cross-platform global hotkey registration and fullscreen/borderless window overlay helpers  
> **Target Doc:** `docs/modules/infrastructure/os-integration.md`  
> **Inbound Consumers:** `MoonTTS.Avalonia` (`App.axaml.cs`, `WindowService` — see [shell-and-services.md](../avalonia/shell-and-services.md))  
> **Outbound Dependencies:** [MoonTTS.Domain](../domain.md) (`IGlobalShortcutHook`, `IWindowOverlayHelper`, `ShortcutCombo`), [MoonTTS.Core](../core/managers-and-utilities.md) (`AppLogger`), `Tmds.DBus.Protocol` `0.95.0`, and OS native libraries

---

## 1. Purpose & Boundaries

### Owns
- Runtime OS and Linux display-session detection for global shortcut registration ([`GlobalShortcutManager.cs`](../../../MoonTTS.Infrastructure/OS/GlobalShortcutManager.cs)) and window overlay creation ([`WindowOverlayManager.cs`](../../../MoonTTS.Infrastructure/OS/WindowOverlayManager.cs)).
- Platform implementations of `IGlobalShortcutHook`:
  - **Linux Wayland:** XDG Desktop Portal `GlobalShortcuts` client over the D-Bus session bus using zero-reflection binary framing (`Tmds.DBus.Protocol`).
  - **Linux X11:** `libX11` root-window passive key grabs (`XGrabKey`) driven by a blocking `poll()` loop with a self-pipe wakeup channel.
  - **Windows:** Win32 `RegisterHotKey` on a dedicated background message-loop thread, forwarding foreground-activation permission via `AllowSetForegroundWindow`.
  - **macOS:** Carbon `RegisterEventHotKey` and `InstallApplicationEventHandler` paired with dynamic Carbon Text Input Sources (`TIS`) keyboard-layout translation.
- Platform implementations of `IWindowOverlayHelper`:
  - **Linux X11 / XWayland / Gamescope:** EWMH/ICCCM window hints, transient-parent linking (`XSetTransientForHint`), `GAMESCOPE_EXTERNAL_OVERLAY`, and `_NET_ACTIVE_WINDOW` focus restoration.
  - **Windows:** Extended window style configuration (`WS_EX_TOOLWINDOW`), owner linking (`GWLP_HWNDPARENT`), and raw COM vtable calls to `ITaskbarList2::MarkFullscreenWindow`.
  - **macOS:** Objective-C runtime calls setting `NSWindow.collectionBehavior` (`FullScreenAuxiliary`, optionally `CanJoinAllSpaces`).

### Does NOT Own
- Interface contracts (`IGlobalShortcutHook`, `IWindowOverlayHelper`) or the `ShortcutCombo` value object — owned by [MoonTTS.Domain](../domain.md).
- Shortcut configuration persistence, hotkey soundboard profiles, or phrase pre-rendering — owned by [MoonTTS.Core](../core/managers-and-utilities.md).
- UI thread marshalling, HUD visibility/toggling, `Topmost` state, `Show`/`Hide` sequencing, or window positioning — owned by `App.axaml.cs` and `WindowService` in [shell-and-services.md](../avalonia/shell-and-services.md).
- Logging sink implementation (`AppLogger`, used by `WindowsWindowOverlayHelper`) — owned by [MoonTTS.Core](../core/managers-and-utilities.md).

---

## 2. Key Types, Interfaces & Entry Points

| Type | File | Role & Key Entry Points |
| --- | --- | --- |
| `GlobalShortcutManager` | [`GlobalShortcutManager.cs`](../../../MoonTTS.Infrastructure/OS/GlobalShortcutManager.cs) | `IDisposable` coordinator. Detects OS/session, instantiates `IGlobalShortcutHook`, relays `OnShortcutTriggered`, exposes `InitializeAsync()`, `UpdateShortcutAsync(ShortcutCombo?, Dictionary<string, ShortcutCombo>)`, and `Dispose()`. |
| `WindowOverlayManager` | [`WindowOverlayManager.cs`](../../../MoonTTS.Infrastructure/OS/WindowOverlayManager.cs) | Static factory with `Create() : IWindowOverlayHelper`. Always selects `X11WindowOverlayHelper` on Linux (serves X11, XWayland, and Gamescope). |
| `XkbKeysymMapper` | [`XkbKeysymMapper.cs`](../../../MoonTTS.Infrastructure/OS/Linux/XkbKeysymMapper.cs) | Shared XKB keysym formatter used by both `WaylandShortcutHook` and `X11ShortcutHook`. |
| `X11ErrorHandler` | [`X11ErrorHandler.cs`](../../../MoonTTS.Infrastructure/OS/Linux/X11/X11ErrorHandler.cs) | Single process-wide `[UnmanagedCallersOnly]` X11 error handler shared by `X11ShortcutHook` and `X11WindowOverlayHelper`. |
| `WaylandShortcutHook` | [`WaylandShortcutHook.cs`](../../../MoonTTS.Infrastructure/OS/Linux/Wayland/WaylandShortcutHook.cs) | `IGlobalShortcutHook` via `org.freedesktop.portal.GlobalShortcuts` (`Tmds.DBus.Protocol`). Handles `Registry.Register`, `CreateSession` (`volatile _sessionHandle`, `_disposeCts`, `RunContinuationsAsynchronously`, strict `sender: "org.freedesktop.portal.Desktop"`), `BindShortcuts`, `Request.Response` correlation, `Activated` signal filtering, `XkbKeysymMapper`, and `CleanupSessionAsync`. |
| `X11ShortcutHook` | [`X11ShortcutHook.cs`](../../../MoonTTS.Infrastructure/OS/Linux/X11/X11ShortcutHook.cs) | `IGlobalShortcutHook` using `[LibraryImport]` `libX11.so.6` (`byte` keycode on `XKeysymToKeycode`) and `libc` (`pipe2(O_CLOEXEC)`, `poll`, `read`, `write`, `close`), sharing `X11ErrorHandler` and `XkbKeysymMapper`. Masks insignificant modifiers and debounces repeats (`350 ms`). |
| `X11WindowOverlayHelper` | [`X11WindowOverlayHelper.cs`](../../../MoonTTS.Infrastructure/OS/Linux/X11/X11WindowOverlayHelper.cs) | `sealed` `IWindowOverlayHelper, IDisposable`. Interns EWMH and Gamescope atoms once at construction; manages `XSetTransientForHint`, `_NET_WM_STATE_*`, `GAMESCOPE_EXTERNAL_OVERLAY`, and `_NET_ACTIVE_WINDOW` focus handoff under a static non-fatal X error handler. |
| `MacDynamicKeyMap` | [`MacDynamicKeyMap.cs`](../../../MoonTTS.Infrastructure/OS/MacOS/MacDynamicKeyMap.cs) | `internal static` layout-aware mapper (`TryGetKeyCode(string, out uint)`). Uses Carbon `TISCopyCurrentKeyboardInputSource` + `UCKeyTranslate` for keys `0..127`, merges static non-printables, and falls back to US QWERTY. |
| `MacShortcutHook` | [`MacShortcutHook.cs`](../../../MoonTTS.Infrastructure/OS/MacOS/MacShortcutHook.cs) | `IGlobalShortcutHook` using Carbon `InstallApplicationEventHandler` (`kEventClassKeyboard` / `kEventHotKeyPressed`) and `RegisterEventHotKey` with signature `0x4D545453` (`"MTTS"`). |
| `MacWindowOverlayHelper` | [`MacWindowOverlayHelper.cs`](../../../MoonTTS.Infrastructure/OS/MacOS/MacWindowOverlayHelper.cs) | `sealed` `IWindowOverlayHelper`. Invokes `setCollectionBehavior:` via `libobjc.A.dylib` (`sel_registerName` + `objc_msgSend`) for `FullScreenAuxiliary` and `CanJoinAllSpaces`. Other lifecycle methods are intentional no-ops. |
| `WindowsShortcutHook` | [`WindowsShortcutHook.cs`](../../../MoonTTS.Infrastructure/OS/Windows/WindowsShortcutHook.cs) | `IGlobalShortcutHook` running a Win32 message loop (`PeekMessage` / `GetMessage` / `PostThreadMessage`). Uses `MOD_NOREPEAT`, maps virtual keys in `TryGetVirtualKey`, and calls `AllowSetForegroundWindow` on `WM_HOTKEY`. |
| `WindowsWindowOverlayHelper` | [`WindowsWindowOverlayHelper.cs`](../../../MoonTTS.Infrastructure/OS/Windows/WindowsWindowOverlayHelper.cs) | `sealed` `IWindowOverlayHelper, IDisposable`. Applies `WS_EX_TOOLWINDOW`, sets `GWLP_HWNDPARENT` owner links, detects fullscreen monitor coverage, invokes `ITaskbarList2::MarkFullscreenWindow` via raw COM vtable pointers, and restores foreground focus on hide. |

---

## 3. Data & Control Flow

### 3.1 OS & Session Detection
- **`GlobalShortcutManager.InitializeAsync()`** checks `OperatingSystem.IsWindows()` -> `WindowsShortcutHook`, `OperatingSystem.IsMacOS()` -> `MacShortcutHook`, `OperatingSystem.IsLinux()` -> checks `!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))` (`WaylandShortcutHook` if non-empty, otherwise `X11ShortcutHook`). Any other OS throws `PlatformNotSupportedException`. It wires `_osHook.OnShortcutTriggered` to forward to its own `OnShortcutTriggered` event, then awaits `_osHook.InitializeAsync()`.
- **`WindowOverlayManager.Create()`** checks `Windows` -> `WindowsWindowOverlayHelper`, `OSX` -> `MacWindowOverlayHelper`, `Linux` -> `X11WindowOverlayHelper` (unconditionally, because Avalonia runs on X11/XWayland on Linux). Other OSes throw `PlatformNotSupportedException`.

### 3.2 Wayland Portal D-Bus Flow (`WaylandShortcutHook`)
1. `InitializeAsync()` reads `DBusAddress.Session`. If null or empty, it logs to stdout and returns early without creating `_connection`.
2. Connects via `new DBusConnection(address).ConnectAsync()` and attempts `org.freedesktop.host.portal.Registry.Register("com.moontts.app", a{sv}{})` (best-effort; failures log a warning).
3. Subscribes with `WatchSignalAsync` to `org.freedesktop.portal.Desktop` / `/org/freedesktop/portal/desktop` / `org.freedesktop.portal.GlobalShortcuts.Activated`, filtering notifications to match the active `_sessionHandle` (`StringComparison.Ordinal`).
4. `RegisterShortcutAsync` acquires `_sessionLock`, calls `CleanupSessionAsync()` (`org.freedesktop.portal.Session.Close` if a handle exists), and runs two portal request/response round trips via `SendRequestAsync`:
   - `CreateSession` (`10,000 ms` timeout) passing `session_handle_token` (`moontts_sess_<guid>`) and `handle_token` (`moontts_req_<guid>`), extracting `session_handle` from the `org.freedesktop.portal.Request.Response` dictionary.
   - `BindShortcuts` (`60,000 ms` timeout to allow interactive DE approval dialogs) passing the `session_handle`, array of `(id, {description, preferred_trigger})`, empty `parent_window`, and `handle_token`.
5. Portal shortcut IDs are trigger-scoped (`BuildPortalShortcutId` appends `__` + `trigger.Replace('+', '_')`) so portal backends honor changed triggers. On `Activated`, `ExtractLogicalShortcutId` strips everything from the first `__` onward before raising `OnShortcutTriggered` with `"toggle_app"` or `"phrase_<key>"`.
6. `FormatForWayland` emits `CTRL`/`ALT`/`SHIFT`/`LOGO` plus XKB keysym names (`Return`, `Escape`, `space`, `Page_Up`, `F1`–`F24`, lowercase single chars, or raw casing fallback) joined by `+`.

### 3.3 X11 Passive Key Grab Flow (`X11ShortcutHook`)
1. `InitializeAsync()` installs `HandleX11Error` via `XSetErrorHandler`, opens the display (`XOpenDisplay(null)`), fetches `_rootWindow` (`XDefaultRootWindow`) and `_x11Fd` (`XConnectionNumber`), creates a `pipe(fds)` wakeup channel, and starts background thread `"X11ShortcutLoop"`.
2. `RegisterShortcutAsync` locks `_displayLock`, calls `XUngrabKey(AnyKey, AnyModifier)`, clears `_registeredCombos`, registers `"toggle_app"` and `"phrase_<key>"` entries, and flushes with `XFlush`.
3. `RegisterSingleShortcut` maps modifiers (`ControlMask`, `Mod1Mask`, `ShiftMask`, `Mod4Mask`), translates `MainKey` via `FormatForX11Keysym` -> `XStringToKeysym` -> `XKeysymToKeycode`, and calls `XGrabKey` four times to tolerate CapsLock/NumLock combinations (`0`, `LockMask`, `Mod2Mask`, `LockMask | Mod2Mask`).
4. `EventLoop` drains `XPending` events under `_displayLock`, masks `xkey.state` with `SignificantModifiersMask` (`ShiftMask | ControlMask | Mod1Mask | Mod4Mask`) to ignore CapsLock/NumLock/mouse/XKB group bits, looks up `(state, keycode)` in `_registeredCombos`, debounces per shortcut ID using `Environment.TickCount64` (`> 350 ms`), invokes `OnShortcutTriggered` **outside** `_displayLock`, and blocks indefinitely in `poll([_x11Fd, _wakeReadFd], 2, -1)` (falling back to `Thread.Sleep(50)` if the pipe could not be created).

### 3.4 Windows Hotkey Flow (`WindowsShortcutHook`)
1. `InitializeAsync()` starts a background thread that captures `GetCurrentThreadId()`, forces OS message queue creation via `PeekMessage`, and signals `_readyEvent`.
2. `RegisterShortcutAsync` enqueues an action onto `_dispatchQueue` (unregister all previous IDs, reset `_nextHotkeyId = 1`, register `"toggle_app"` and `"phrase_<key>"`) and posts `WM_WAKEUP` (`0x8001`) to `_threadId` via `PostThreadMessage`.
3. `RegisterSingleShortcut` sets `MOD_NOREPEAT` plus `MOD_CONTROL`/`MOD_ALT`/`MOD_SHIFT`/`MOD_WIN`, translates `MainKey` via `TryGetVirtualKey` (ASCII `A`–`Z`/`0`–`9`, `F1`–`F24`, navigation/editing, `PLUS`/`ADD` -> `0xBB`, `MINUS`/`SUBTRACT` -> `0xBD`), and calls `RegisterHotKey(IntPtr.Zero, hotkeyId, modifiers, vk)`.
4. `EventLoop` blocks on `GetMessage`. On `WM_HOTKEY` (`0x0312`), it calls `AllowSetForegroundWindow((uint)Environment.ProcessId)` so the Avalonia UI thread can claim foreground focus over borderless fullscreen apps, then invokes `OnShortcutTriggered`.

### 3.5 macOS Carbon Hotkey & Key Map Flow (`MacShortcutHook`, `MacDynamicKeyMap`)
1. `InitializeAsync()` keeps `_handlerDelegate` alive in an instance field and installs it on the main Carbon application event target via `InstallApplicationEventHandler` for `(kEventClassKeyboard = 0x6B657962, kEventHotKeyPressed = 5)`.
2. `RegisterShortcutAsync` unregisters all previous `HotKeyRef` handles, resets `_nextId = 1`, and registers `"toggle_app"` and `"phrase_<key>"` via `RegisterEventHotKey` using modifiers `controlKey`, `optionKey`, `shiftKey`, `cmdKey` and signature `0x4D545453` (`"MTTS"`).
3. Keycodes are resolved lazily on first use by `MacDynamicKeyMap.TryGetKeyCode`: `dlopen` loads Carbon, `dlsym` reads `kTISPropertyUnicodeKeyLayoutData`, `TISCopyCurrentKeyboardInputSource` + `TISGetInputSourceProperty` + `CFDataGetBytePtr` supply the raw layout table, and `UCKeyTranslate` probes physical keycodes `0..127` with no modifiers (`kUCKeyActionDown`, `kUCKeyTranslateNoDeadKeysBit = 0`). Fixed non-printables (`F1`–`F20`, arrows, editing, navigation) are added if missing; any layout lookup failure falls back to a hard-coded US QWERTY map plus non-printables.
4. On keypress, `HandleHotKey` extracts `EventHotKeyID` via `GetEventParameter` (`kEventParamDirectObject`, `typeEventHotKeyID`), checks `signature == MoonTtsSignature`, and raises `OnShortcutTriggered`.

### 3.6 `IWindowOverlayHelper` Lifecycle

| Method | X11 / XWayland / Gamescope | Windows | macOS |
| --- | --- | --- | --- |
| `ConfigureOverlayWindow(h, alwaysOnTop)` | Re-applies `XSetTransientForHint` if `h == _linkedMainWindow`; sets `GAMESCOPE_EXTERNAL_OVERLAY = 1` (`XA_CARDINAL`, format 32); sends `_NET_WM_STATE_SKIP_TASKBAR`, `SKIP_PAGER`, and adds/removes `ABOVE`. | Sets `WS_EX_TOOLWINDOW`, clears `WS_EX_APPWINDOW`, calls `SetWindowPos` with `HWND_TOPMOST`/`HWND_NOTOPMOST` (`SWP_NOMOVE \| SWP_NOSIZE \| SWP_NOACTIVATE \| SWP_FRAMECHANGED`), and marks fullscreen if `_overlayingFullscreen`. | Calls `objc_msgSend(h, sel_registerName("setCollectionBehavior:"), behavior)` with `FullScreenAuxiliary` (`1 << 8`), plus `CanJoinAllSpaces` (`1 << 0`) if `alwaysOnTop`. |
| `PrepareBeforeShow(mainH, alwaysOnTop)` | Reads `_NET_ACTIVE_WINDOW`. If `0`, clears `_previousActiveWindow` and deletes `WM_TRANSIENT_FOR`. Otherwise ignores self/child/desktop/dock windows, records `_previousActiveWindow`, and sets `XSetTransientForHint(mainH, prev)` regardless of `alwaysOnTop`. | Reads `GetForegroundWindow()`. Ignores self/child; checks `IsFullscreenApplication` (excludes shell, desktop, `Progman`, `WorkerW`; compares `GetWindowRect` to `MONITORINFO.rcMonitor`). Calls `ITaskbarList2::MarkFullscreenWindow(mainH, _overlayingFullscreen)` regardless of `alwaysOnTop`. | No-op. |
| `LinkChildOverlayWindow(childH, ownerH, alwaysOnTop)` | Records `_linkedChildWindow` and calls `XSetTransientForHint(childH, ownerH)`. | Records `_linkedChildWindow`, sets `GWLP_HWNDPARENT` to `ownerH`, and applies `MarkFullscreen(childH, _overlayingFullscreen)`. | Delegates to `ConfigureOverlayWindow(childH, alwaysOnTop)`. |
| `ActivateOverlayWindow(h)` | Calls `XRaiseWindow`, sends `_NET_ACTIVE_WINDOW` (`source = 2`, direct user action), and calls `XSetInputFocus(..., RevertToPointerRoot, CurrentTime)`. | Calls `BringWindowToTop(h)` and `SetForegroundWindow(h)`. | No-op (handled by Avalonia). |
| `OnMainWindowDeactivated(mainH, alwaysOnTop)` | Refreshes `_previousActiveWindow` if a valid external client is active. When `!alwaysOnTop`, deletes `WM_TRANSIENT_FOR` and raises the newly active window. | When `!alwaysOnTop`, calls `MarkFullscreen(mainH, false)`. Refreshes `_previousForegroundWindow` and `_overlayingFullscreen` if an external window is foreground. | No-op. |
| `OnAfterHide(mainH)` | Deletes `WM_TRANSIENT_FOR`, clears `_linkedMainWindow`/`_previousActiveWindow`, and restores focus with `_NET_ACTIVE_WINDOW` (`source = 2`) + `XSetInputFocus`. | Calls `MarkFullscreen(mainH, false)`, clears tracked state, and calls `SetForegroundWindow(previous)` if `IsWindow && IsWindowVisible`. | No-op. |

---

## 4. Domain & Technical Invariants

- **Native AOT / Zero-Reflection Compliance:**
  - `WaylandShortcutHook` communicates directly via `Tmds.DBus.Protocol` `MessageWriter`/`MessageBodyReader` with explicit D-Bus signatures (`"sa{sv}"`, `"a{sv}"`, `"oa(sa{sv})sa{sv}"`, `""`) — no dynamic proxies or reflection.
  - `WindowsWindowOverlayHelper` invokes `ITaskbarList2` (`CLSID_TaskbarList`, `IID_ITaskbarList2`) using raw unmanaged stdcall function pointers indexed into the COM vtable (`VtblRelease = 2`, `VtblHrInit = 3`, `VtblMarkFullscreenWindow = 8`).
  - `MacShortcutHook` uses generic `Marshal.SizeOf<LibMac.EventHotKeyID>()`; `WindowsWindowOverlayHelper` uses `Marshal.SizeOf<LibWin32.MONITORINFO>()`.
  - Native callback delegates are rooted against GC/AOT relocation: `static readonly` fields in `X11ShortcutHook` (`ErrorHandler`) and `X11WindowOverlayHelper` (`GuardedErrorHandler`), and an instance field in `MacShortcutHook` (`_handlerDelegate`).
- **64-bit Struct & Property Alignment:**
  - `X11ShortcutHook.XEvent` and `X11WindowOverlayHelper.ClientMessageEvent` are padded to `Size = 192` bytes to match the Xlib `XEvent` union.
  - `X11WindowOverlayHelper` reads/writes format-32 X11 properties using `nint` / `Marshal.ReadIntPtr` (`IntPtr.Size`) because Xlib represents format-32 items as C `long` (8 bytes on 64-bit Linux).
- **Non-Fatal Best-Effort Overlays:** Every `IWindowOverlayHelper` implementation guards against `windowHandle == 0` (and closed `_display` on X11) and treats OS hint failures as non-fatal so HUD usability is never blocked.
- **No Process Injection:** All overlay helpers operate strictly through standard window-manager/shell/AppKit APIs on Moon-TTS's own windows.
- **Normalized Shortcut Logical IDs:** Every hook emits `"toggle_app"` for the main toggle shortcut and `"phrase_<key>"` for phrase shortcuts; `WaylandShortcutHook` wraps and unwraps trigger suffixes (`__`) transparently so callers receive identical logical IDs across platforms.

---

## 5. Concurrency, Locking, Cancellation & Lifecycle

- **`WaylandShortcutHook`:**
  - Serializes session teardown/creation/binding with `SemaphoreSlim _sessionLock (1, 1)`.
  - Uses `emitOnCapturedContext: false` on both `WatchSignalAsync` subscriptions so D-Bus reader callbacks do not capture/block the UI `SynchronizationContext`.
  - `SendRequestAsync` bounds portal round trips with `CancellationTokenSource(timeoutMs)` (`10,000 ms` default, `60,000 ms` for `BindShortcuts`).
  - `Dispose()` disposes `_activationWatcher`, runs `Task.Run(CleanupSessionAsync).Wait(500)` to avoid deadlocking if called on the UI thread, then disposes `_connection` and `_sessionLock`.
- **`X11ShortcutHook`:**
  - Dedicated background thread `"X11ShortcutLoop"` (`IsBackground = true`) owns the `poll()` loop.
  - All Xlib calls on `_display` are serialized by `Lock _displayLock`; `OnShortcutTriggered` is invoked outside `_displayLock` to prevent re-entrancy deadlocks if a subscriber calls `RegisterShortcutAsync` or `Dispose`.
  - `Dispose()` sets `volatile _isRunning = false`, writes 1 byte to `_wakeWriteFd` to unblock `poll()` immediately, calls `_eventThread?.Join(500)`, then ungrabs keys, closes `_display`, and closes both pipe file descriptors under `_displayLock`.
- **`X11WindowOverlayHelper`:**
  - Owns its own `Display*` connection (separate from `X11ShortcutHook` and Avalonia) and serializes all X11 requests with `Lock _lock`.
  - `RunGuarded` calls `XSync(_display, false)` after each request batch so transient errors (e.g., `BadWindow`) are drained immediately under the installed error handler.
  - `Dispose()` closes `_display` under `_lock`.
- **`WindowsShortcutHook`:**
  - Dedicated background thread creates the Win32 message queue before unblocking `InitializeAsync()` via `ManualResetEvent _readyEvent`.
  - Cross-thread registration updates are marshalled through `ConcurrentQueue<Action> _dispatchQueue` + `PostThreadMessage(WM_WAKEUP)`, keeping all `RegisterHotKey`/`UnregisterHotKey`/`_registeredCombos` access strictly single-threaded.
  - `Dispose()` posts `WM_QUIT` (`0x0012`) to `_threadId` (when non-zero) and calls `_eventThread?.Join(500)` for bounded thread shutdown.
- **`WindowsWindowOverlayHelper`:**
  - Lazily initializes `_taskbarList` once; sets `_taskbarListFailed = true` permanently on failure to avoid retrying a broken COM object.
  - `Dispose()` atomically clears `_taskbarList` with `Interlocked.Exchange` and invokes vtable slot `2` (`IUnknown::Release`).
- **`MacShortcutHook` & `MacWindowOverlayHelper`:**
  - No background threads; Carbon invokes `HandleHotKey` on the main application event loop. `Dispose()` calls `RemoveEventHandler`, unregisters all `HotKeyRef`s, and clears `_registeredCombos`.

---

## 6. Error Handling & Failure Modes

| Scenario | Detection / Trigger | Behavior / Recovery |
| --- | --- | --- |
| Unsupported OS | `OperatingSystem.Is*` matches none of Windows/macOS/Linux | `GlobalShortcutManager.InitializeAsync()` and `WindowOverlayManager.Create()` throw `PlatformNotSupportedException`. |
| `UpdateShortcutAsync` before init | `_osHook == null` (or `_connection == null` on Wayland) | Throws `InvalidOperationException`. |
| Missing `DBusAddress.Session` (Wayland) | `string.IsNullOrEmpty(DBusAddress.Session)` | Logs message to stdout and returns early without throwing; later `RegisterShortcutAsync` throws `InvalidOperationException("Wayland hook not initialized.")`. |
| Wayland `Registry.Register` failure | Exception during `org.freedesktop.host.portal.Registry.Register` | Caught and logged as a warning; initialization continues. |
| Wayland portal error / timeout / missing `session_handle` | `ResponseCode != 0`, `WaitAsync(cts.Token)` timeout, or missing dictionary key | Throws `InvalidOperationException` or `OperationCanceledException` to caller. |
| Wayland `Activated` watcher error | `notification.Exception != null` | Logged to `Console.Error`; watcher continues. |
| Missing `DISPLAY` / X server unavailable (`X11ShortcutHook`) | `XOpenDisplay(null) == IntPtr.Zero` | Throws `InvalidOperationException("Failed to open x11 Display")`. |
| Missing `DISPLAY` / X server unavailable (`X11WindowOverlayHelper`) | `XOpenDisplay(null) == IntPtr.Zero` | `IsUsable` returns `false`; all overlay methods silently no-op. |
| X11 key grab conflict (`BadAccess`) or stale `BadWindow` | Non-fatal X11 protocol error callback | `X11ShortcutHook.HandleX11Error` logs `error_code` and `request_code` to `Console.Error` and returns `0`; `X11WindowOverlayHelper.IgnoreX11Error` returns `0`. |
| X11 pipe creation failure | `pipe(fds) != 0` | Loop falls back to `Thread.Sleep(50)` instead of blocking `poll()`. |
| Windows `RegisterHotKey` conflict / unknown key | `TryGetVirtualKey` returns `false` or `RegisterHotKey` returns `false` | Silently skipped (not added to `_registeredCombos`). |
| Windows COM `ITaskbarList2` unavailable or `MarkFullscreenWindow` error | `hr < 0` or exception in `GetTaskbarList` / `MarkFullscreen` | `GetTaskbarList` logs to `Console.Error` and latches `_taskbarListFailed = true`; `MarkFullscreen` logs via `AppLogger.Warning` and continues. |
| macOS keyboard layout lookup failure | `dlopen`, `dlsym`, `TISCopyCurrentKeyboardInputSource`, or `TISGetInputSourceProperty` returns `IntPtr.Zero` | Releases acquired resources and calls `LoadQwertyFallback()`. |
| macOS `RegisterEventHotKey` conflict / unknown key | `MacDynamicKeyMap.TryGetKeyCode` returns `false` or `result != 0` | Silently skipped (not added to `_registeredCombos`). |
| `X11WindowOverlayHelper` native Wayland active window | `_NET_ACTIVE_WINDOW` returns `0` | Clears `_previousActiveWindow` and deletes `WM_TRANSIENT_FOR` so showing the HUD never raises an unrelated X11 client. |

---

## 7. External & OS Dependencies

| Category | Dependency | Used By |
| --- | --- | --- |
| NuGet | `Tmds.DBus.Protocol` `0.95.0` | `WaylandShortcutHook` |
| D-Bus Interfaces | `org.freedesktop.portal.Desktop` (`/org/freedesktop/portal/desktop`), `org.freedesktop.host.portal.Registry` (`Register`), `org.freedesktop.portal.GlobalShortcuts` (`CreateSession`, `BindShortcuts`, `Activated`), `org.freedesktop.portal.Request` (`Response`), `org.freedesktop.portal.Session` (`Close`) | `WaylandShortcutHook` |
| Linux Native | `libX11.so.6` (`XOpenDisplay`, `XCloseDisplay`, `XDefaultRootWindow`, `XConnectionNumber`, `XStringToKeysym`, `XKeysymToKeycode`, `XGrabKey`, `XUngrabKey`, `XPending`, `XNextEvent`, `XFlush`, `XSync`, `XSetErrorHandler`, `XInternAtom`, `XGetWindowProperty`, `XChangeProperty`, `XFree`, `XSetTransientForHint`, `XDeleteProperty`, `XRaiseWindow`, `XSetInputFocus`, `XSendEvent`) | `X11ShortcutHook`, `X11WindowOverlayHelper` |
| Linux Native | `libc` (`poll`, `pipe`, `read`, `write`, `close`) | `X11ShortcutHook` |
| Windows Native | `user32.dll` (`AllowSetForegroundWindow`, `RegisterHotKey`, `UnregisterHotKey`, `GetMessage`, `PeekMessage`, `PostThreadMessage`, `GetForegroundWindow`, `BringWindowToTop`, `SetForegroundWindow`, `IsWindow`, `IsWindowVisible`, `GetShellWindow`, `GetDesktopWindow`, `GetClassNameW`, `GetWindowRect`, `MonitorFromWindow`, `GetMonitorInfoW`, `GetWindowLongPtrW`, `SetWindowLongPtrW`, `SetWindowPos`) | `WindowsShortcutHook`, `WindowsWindowOverlayHelper` |
| Windows Native | `kernel32.dll` (`GetCurrentThreadId`), `ole32.dll` (`CoCreateInstance` for `ITaskbarList2`) | `WindowsShortcutHook`, `WindowsWindowOverlayHelper` |
| macOS Native | `/System/Library/Frameworks/Carbon.framework/Versions/Current/Carbon` (`InstallApplicationEventHandler`, `RemoveEventHandler`, `GetApplicationEventTarget`, `RegisterEventHotKey`, `UnregisterEventHotKey`, `GetEventParameter`, `TISCopyCurrentKeyboardInputSource`, `TISGetInputSourceProperty`, `LMGetKbdType`, `UCKeyTranslate`, `kTISPropertyUnicodeKeyLayoutData`) | `MacShortcutHook`, `MacDynamicKeyMap` |
| macOS Native | `/System/Library/Frameworks/CoreFoundation.framework/Versions/Current/CoreFoundation` (`CFDataGetBytePtr`, `CFRelease`), `libdl.dylib` (`dlopen`, `dlsym`, `dlclose`) | `MacDynamicKeyMap` |
| macOS Native | `/usr/lib/libobjc.A.dylib` (`sel_registerName`, `objc_msgSend`) | `MacWindowOverlayHelper` |
| Environment Vars | `WAYLAND_DISPLAY` (checked in `GlobalShortcutManager`), `DISPLAY` (implicitly read by `XOpenDisplay(null)`), `DBUS_SESSION_BUS_ADDRESS` (implicitly read via `DBusAddress.Session`) | `GlobalShortcutManager`, `X11ShortcutHook`, `X11WindowOverlayHelper`, `WaylandShortcutHook` |
| X11 Atoms | `_NET_ACTIVE_WINDOW`, `_NET_WM_STATE`, `_NET_WM_STATE_SKIP_TASKBAR`, `_NET_WM_STATE_SKIP_PAGER`, `_NET_WM_STATE_ABOVE`, `_NET_WM_WINDOW_TYPE`, `_NET_WM_WINDOW_TYPE_DESKTOP`, `_NET_WM_WINDOW_TYPE_DOCK`, `GAMESCOPE_EXTERNAL_OVERLAY`, `XA_ATOM` (`4`), `XA_CARDINAL` (`6`), `XA_WINDOW` (`33`), `XA_WM_TRANSIENT_FOR` (`68`) | `X11WindowOverlayHelper` |

---

## 8. Cross-References & Implementation Notes

- **End-to-End OS Flows:** See [Cross-Platform OS Integration Architecture](../../architecture/os-integration.md) for the single-instance toggle, Wayland/X11/Win32/macOS shortcut dispatch, and fullscreen overlay lifecycle.
- **Confirmed Cross-Boundary Wiring:**
  - `App.axaml.cs` marshals `GlobalShortcutManager.OnShortcutTriggered` onto Avalonia's `Dispatcher.UIThread.Post` across all platforms.
  - `WindowService` drives `PrepareBeforeShow` → `Show()` → `ConfigureOverlayWindow` → `ActivateOverlayWindow`, `LinkChildOverlayWindow` for `SettingsWindow`, `OnMainWindowDeactivated`, `OnAfterHide`, and disposes `(_overlayHelper as IDisposable)?.Dispose()` on `ExitApplication()`.
- **Resolved & Remaining Implementation Notes:**
  - `WaylandShortcutHook.ExtractLogicalShortcutId` uses `LastIndexOf("__")` so logical IDs containing `__` are preserved.
  - `MacDynamicKeyMap` synchronizes `_dynamicMap` initialization via `_mapLock` and maps `PGUP`/`PAGE_UP`/`PGDN`/`PAGE_DOWN`/`ARROWLEFT`/`ARROWRIGHT`/`ARROWDOWN`/`ARROWUP`/`PLUS`/`ADD`/`MINUS`/`SUBTRACT`. (Layout changes at runtime still require app restart to rebuild the map.)
  - **Wave 3 AOT & Interop Migration:** All remaining `[DllImport]` declarations across `MacWindowOverlayHelper`, `WindowsShortcutHook`, `WindowsWindowOverlayHelper`, `EngineProcess`, and audio backends were migrated to `[LibraryImport]`, and all `RuntimeInformation.IsOSPlatform` calls were replaced with `OperatingSystem.Is*` intrinsics. `X11ShortcutHook` and `X11WindowOverlayHelper` share a single process-wide `[UnmanagedCallersOnly]` `X11ErrorHandler`. `MacShortcutHook` uses `InstallEventHandler` + `[UnmanagedCallersOnly]` (freeing `GCHandle` only after `RemoveEventHandler`) and `MacDynamicKeyMap` uses `NativeLibrary` + `UCKeyTranslate` (`ushort*`, `nuint`, mask `1u`).
  - **Wayland session detection:** `GlobalShortcutManager` checks `WAYLAND_DISPLAY`; if `DBusAddress.Session` is empty, `WaylandShortcutHook.InitializeAsync()` returns early and later `RegisterShortcutAsync` throws `InvalidOperationException`.
  - **Silent hotkey conflicts on Windows/macOS:** `WindowsShortcutHook` and `MacShortcutHook` skip conflicting `RegisterHotKey`/`RegisterEventHotKey` bindings without raising a UI warning.
