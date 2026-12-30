# Cross-Platform OS Integration

> **Scope:** Desktop single-instance coordination, global keyboard shortcuts, fullscreen/borderless window overlays, and low-memory software rendering  
> **Module References:** [OS Integration](../modules/infrastructure/os-integration.md) · [Avalonia Shell & Services](../modules/avalonia/shell-and-services.md) · [Avalonia ViewModels](../modules/avalonia/viewmodels.md)

---

## 1. Cross-Platform Compatibility Matrix

| Capability | Linux (Wayland) | Linux (X11 / XWayland) | Windows (Win32) | macOS (Cocoa / Carbon) |
| :--- | :--- | :--- | :--- | :--- |
| **Desktop UI Rendering** | Avalonia via XWayland (`X11RenderingMode.Software`) | Avalonia X11 (`X11RenderingMode.Software`) | Native Win32 | Native Cocoa |
| **Single-Instance IPC** | Named Pipe (`Moon-TTS_SingleInstance_Pipe_<user>`) | Named Pipe (`Moon-TTS_SingleInstance_Pipe_<user>`) | Named Pipe (`Moon-TTS_SingleInstance_Pipe_<user>`) | Named Pipe (`Moon-TTS_SingleInstance_Pipe_<user>`) |
| **Global Shortcuts** | XDG GlobalShortcuts Portal (`Tmds.DBus.Protocol` over Session Bus) | `libX11` `XGrabKey` + blocking `poll()` & wakeup pipe | Win32 `RegisterHotKey` + `AllowSetForegroundWindow` | Carbon `RegisterEventHotKey` + `MacDynamicKeyMap` (`TIS`) |
| **Fullscreen Overlay** | `X11WindowOverlayHelper` (via XWayland) + `GAMESCOPE_EXTERNAL_OVERLAY` | `X11WindowOverlayHelper` (`WM_TRANSIENT_FOR`, EWMH hints, `_NET_ACTIVE_WINDOW`) | `WindowsWindowOverlayHelper` (`WS_EX_TOOLWINDOW`, COM `ITaskbarList2::MarkFullscreenWindow`) | `MacWindowOverlayHelper` (Obj-C `NSWindow.collectionBehavior`) |
| **Audio Playback** | `paplay` → `pw-play` + PipeWire/PulseAudio virtual mic | `paplay` → `pw-play` + PipeWire/PulseAudio virtual mic | Native WASAPI COM (`IAudioClient` / `IAudioRenderClient`) | CoreAudio `AudioQueue` |
| **Daemon IPC** | Named Pipe (Unix domain socket) | Named Pipe (Unix domain socket) | Windows Named Pipe | Named Pipe (Unix domain socket) |
| **Native AOT** | Full (`linux-x64` / `linux-arm64`) | Full (`linux-x64` / `linux-arm64`) | Full (`win-x64` / `win-arm64`) | Full (`osx-arm64` / `osx-x64`) |

---

## 2. Single-Instance Toggle & Fullscreen Overlay Lifecycle

Moon-TTS overlays borderless fullscreen applications (such as games and video players) using strictly standard window-manager hints on its **own** windows — zero graphics API hooking or process injection, keeping it anti-cheat safe. Exclusive-fullscreen swapchains that bypass the OS compositor are not overlaid.

```mermaid
sequenceDiagram
    autonumber
    participant Proc2 as Second Launch / Hotkey
    participant SI as SingleInstanceService
    participant App as App / Dispatcher.UIThread
    participant WS as WindowService
    participant Helper as IWindowOverlayHelper (X11/Win/Mac)
    participant HUD as MainWindow / SettingsWindow

    alt Secondary process launch
        Proc2->>SI: Connect Moon-TTS_SingleInstance_Pipe_<user> (150 ms)
        Proc2->>SI: Write "toggle" & exit (<5 ms)
        SI->>App: Dispatcher.UIThread.Post(ShowMainWindow)
    else Global Shortcut Triggered
        Proc2->>App: OnShortcutTriggered("toggle_app") -> UIThread.Post
    end

    App->>WS: ShowMainWindow()
    WS->>Helper: PrepareBeforeShow(mainHandle, alwaysOnTop)
    Note over Helper: X11: record _NET_ACTIVE_WINDOW & set WM_TRANSIENT_FOR\nWin: record foreground HWND & MarkFullscreenWindow(true)
    WS->>HUD: Show() + restore saved position (or bottom-center)
    WS->>Helper: ConfigureOverlayWindow(mainHandle, alwaysOnTop)
    WS->>Helper: ActivateOverlayWindow(mainHandle)
    WS->>HUD: FocusInputBox()

    opt User opens Settings popup
        WS->>Helper: LinkChildOverlayWindow(settingsHandle, mainHandle, alwaysOnTop)
        WS->>HUD: SettingsWindow.Show() & Activate()
    end

    opt HUD deactivated (focus moved elsewhere)
        WS->>Helper: OnMainWindowDeactivated(mainHandle, alwaysOnTop)
        Note over Helper: If !alwaysOnTop, drops transient/fullscreen link
    end

    opt User presses Escape, closes HUD, or HideOnSynth triggers
        WS->>HUD: Hide() (after flushing pending saves)
        WS->>Helper: OnAfterHide(mainHandle)
        Note over Helper: Removes overlay link & restores focus to previous window
    end
```

### Overlay & Shutdown Invariants
- **Best-Effort Contract:** `IWindowOverlayHelper` ignores native handle `0` and never lets platform hint failures crash the UI.
- **`AlwaysOnTop` Behavior:** `PrepareBeforeShow` links/marks fullscreen overlays regardless of `AlwaysOnTop`; `AlwaysOnTop` controls `Topmost` / `_NET_WM_STATE_ABOVE` / `HWND_TOPMOST` / `CanJoinAllSpaces` and whether deactivation drops the overlay link.
- **Resource Disposal:** `WindowService.ExitApplication()` flushes debounced window coordinates and settings, closes windows, and disposes `(_overlayHelper as IDisposable)?.Dispose()` so native X11 `Display*` and Win32 COM `ITaskbarList2*` handles are released cleanly.

---

## 3. Global Shortcut Registration & Dispatch Flow

`GlobalShortcutManager` selects the runtime backend (`WaylandShortcutHook` when `WAYLAND_DISPLAY` is set on Linux, `X11ShortcutHook` otherwise on Linux, `WindowsShortcutHook` on Windows, `MacShortcutHook` on macOS) and exposes a unified `OnShortcutTriggered(string shortcutId)` event that `App.axaml.cs` always marshals onto `Dispatcher.UIThread.Post`.

```mermaid
sequenceDiagram
    autonumber
    participant App as App.axaml.cs
    participant GSM as GlobalShortcutManager
    participant Hook as Platform Hook (Wayland/X11/Win/Mac)
    participant OS as Compositor / X11 / Win32 / Carbon

    App->>GSM: InitializeAsync()
    GSM->>Hook: InitializeAsync()
    Note over Hook,OS: Wayland: Connect DBusAddress.Session, Register("com.moontts.app"), CreateSession\nX11: XOpenDisplay + poll() loop + wakeup pipe\nWin32: Dedicated GetMessage thread + WM_WAKEUP\nmacOS: InstallApplicationEventHandler + TIS layout map

    App->>GSM: UpdateShortcutAsync(toggleCombo, phraseMap)
    GSM->>Hook: RegisterShortcutAsync(toggle, phrases)
    Hook->>OS: Bind shortcuts (trigger-scoped IDs on Wayland)
    OS-->>Hook: Bindings active

    Note over OS,Hook: User presses Ctrl+Alt+M or phrase shortcut
    OS->>Hook: Activated signal / KeyPress / WM_HOTKEY / kEventHotKeyPressed
    Hook->>Hook: Debounce / strip trigger suffix (LastIndexOf("__") on Wayland)
    Hook-->>GSM: OnShortcutTriggered(logicalId)
    GSM-->>App: Dispatcher.UIThread.Post(...)
    alt logicalId == "toggle_app"
        App->>App: WindowService.ShowMainWindow()
    else Phrase hotkey ID
        App->>App: HotkeyManager.PlayHotkeyAsync(logicalId)
    end
```

### Platform-Specific Mechanics
- **Wayland (`WaylandShortcutHook`):** Uses zero-reflection `Tmds.DBus.Protocol` on the **Session Bus** (`DBusAddress.Session`), registers `"com.moontts.app"` with `org.freedesktop.host.portal.Registry`, creates a portal session (`volatile _sessionHandle`, `_disposeCts`, `RunContinuationsAsynchronously`, strict `sender: "org.freedesktop.portal.Desktop"` response filtering), encodes triggers into shortcut IDs (`<logicalId>__<sanitizedTrigger>`), shares `XkbKeysymMapper` with X11, and extracts logical IDs using `LastIndexOf("__")`.
- **X11 (`X11ShortcutHook` & `X11ErrorHandler`):** Grabs combinations across NumLock/CapsLock masks (`SignificantModifiersMask`), uses `byte` keycode return on `XKeysymToKeycode`, blocks on `poll()` over `XConnectionNumber` + `pipe2(O_CLOEXEC)` self-pipe wakeup, shares a single process-wide `[UnmanagedCallersOnly]` `X11ErrorHandler` with `X11WindowOverlayHelper`, and debounces key repeats per shortcut.
- **Windows (`WindowsShortcutHook`):** Uses `[LibraryImport]`, marshals `RegisterHotKey`/`UnregisterHotKey` onto its dedicated Win32 message-loop thread, calls `AllowSetForegroundWindow((uint)Environment.ProcessId)` on `WM_HOTKEY`, and posts `WM_QUIT` + joins the thread (`500 ms` bounded) on disposal.
- **macOS (`MacShortcutHook` + `MacDynamicKeyMap`):** Uses Carbon `InstallEventHandler` + `[UnmanagedCallersOnly]` callback (`GCHandle` freed after `RemoveEventHandler`, `nuint` buffer size) and `RegisterEventHotKey` with layout-aware `TIS` (`NativeLibrary` + `UCKeyTranslate` `ushort*`/`nuint`/mask `1u`) virtual keycodes (synchronized via `_mapLock`, with QWERTY and full navigation/editing alias fallbacks).

---

## 4. Low-Memory Desktop Rendering

`MoonTTS.Avalonia/Program.cs` configures `X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] }` on Linux to avoid initializing monolithic GPU drivers (such as NVIDIA `libnvidia-glcore` / `libnvidia-gpucomp`, which add 50+ MB RSS), keeping baseline desktop memory footprint under **~75 MB RSS** (~20 MB managed heap) while preserving full HUD transparency and responsiveness.
