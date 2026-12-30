using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Infrastructure.OS.MacOS;

/* File Structure:
		- InitializeAsync() : Task
		- RegisterShortcutAsync(ShortcutCombo? toggleShortcut, Dictionary<string, ShortcutCombo> phraseShortcuts) : Task
		- RegisterSingleShortcut(string id, ShortcutCombo combo) : void
		- HandleHotKeyCallback(nint nextHandler, nint theEvent, nint userData) : int
		- HandleHotKey(nint theEvent) : void
		- Dispose() : void
		- LibMac
*/

public partial class MacShortcutHook : IGlobalShortcutHook
{
    private GCHandle _selfHandle;
    private IntPtr _eventHandlerRef = IntPtr.Zero;

    /* Maps the custom ID */
    private readonly Dictionary<uint, (string ShortcutId, IntPtr HotKeyRef)> _registeredCombos = new();
    private uint _nextId = 1;

    public event Action<string>? OnShortcutTriggered;

    /* Starts the process and registers it with macOS Carbon using InstallEventHandler */
    public unsafe Task InitializeAsync()
    {
        if (!_selfHandle.IsAllocated)
            _selfHandle = GCHandle.Alloc(this);

        /* Tells the OS that we only care about global hotkey press events */
        var eventType = new LibMac.EventTypeSpec
        {
            eventClass = LibMac.kEventClassKeyboard,
            eventKind = LibMac.kEventHotKeyPressed
        };

        /* Hooks the AOT-safe native callback into the application Carbon event target */
        LibMac.InstallEventHandler(
            LibMac.GetApplicationEventTarget(),
            &HandleHotKeyCallback,
            1,
            &eventType,
            GCHandle.ToIntPtr(_selfHandle),
            out _eventHandlerRef);

        return Task.CompletedTask;
    }

    /* Resets and reloads all the shortcuts every time the user changes the config */
    public Task RegisterShortcutAsync(ShortcutCombo? toggleShortcut, Dictionary<string, ShortcutCombo> phraseShortcuts)
    {
        /* Unregisters old shortcuts */
        foreach (var kvp in _registeredCombos)
        {
            LibMac.UnregisterEventHotKey(kvp.Value.HotKeyRef);
        }
        _registeredCombos.Clear();
        _nextId = 1;

        /* Registers main toggle shortcut */
        if (toggleShortcut != null) RegisterSingleShortcut("toggle_app", toggleShortcut);

        /* Registers custom phrase shortcuts */
        foreach (var kvp in phraseShortcuts)
        {
            RegisterSingleShortcut($"phrase_{kvp.Key}", kvp.Value);
        }
        return Task.CompletedTask;
    }

    /* Individual method for registering the shortcuts */
    private void RegisterSingleShortcut(string id, ShortcutCombo combo)
    {
        /* The OS expects flags for each special key in the combo */
        uint modifiers = 0;

        if (combo.HasCtrl) modifiers |= LibMac.controlKey;
        if (combo.HasAlt) modifiers |= LibMac.optionKey;
        if (combo.HasShift) modifiers |= LibMac.shiftKey;
        if (combo.HasWin) modifiers |= LibMac.cmdKey;

        /* Uses MacDynamicKeyMap to resolve the user's keyboard layout regardless of language */
        if (!MacDynamicKeyMap.TryGetKeyCode(combo.MainKey, out uint keyCode))
            return;

        uint hotkeyId = _nextId++;

        /* Adds our app's signature to each hotkey */
        var hotKeyIdStruct = new LibMac.EventHotKeyID
        {
            signature = LibMac.MoonTtsSignature,
            id = hotkeyId
        };

        /* Registers it with Carbon */
        int result = LibMac.RegisterEventHotKey(
            keyCode,
            modifiers,
            hotKeyIdStruct,
            LibMac.GetApplicationEventTarget(),
            0,
            out IntPtr hotKeyRef);

        if (result == 0 && hotKeyRef != IntPtr.Zero)
        {
            _registeredCombos[hotkeyId] = (id, hotKeyRef);
        }
    }

    /* Unmanaged Carbon event callback routing to the owning MacShortcutHook instance */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int HandleHotKeyCallback(IntPtr nextHandler, IntPtr theEvent, IntPtr userData)
    {
        if (userData == IntPtr.Zero)
            return 0;

        if (GCHandle.FromIntPtr(userData).Target is MacShortcutHook hook)
            hook.HandleHotKey(theEvent);

        return 0;
    }

    /* Reads the triggered hotkey ID from the Carbon event and invokes listeners */
    private unsafe void HandleHotKey(IntPtr theEvent)
    {
        /* Uses GetEventParameter to figure out the custom ID of the shortcut */
        int result = LibMac.GetEventParameter(
            theEvent,
            LibMac.kEventParamDirectObject,
            LibMac.typeEventHotKeyID,
            IntPtr.Zero,
            (nuint)sizeof(LibMac.EventHotKeyID),
            IntPtr.Zero,
            out LibMac.EventHotKeyID hkId);

        /* If it identifies the ID, invokes the action */
        if (result == 0 && hkId.signature == LibMac.MoonTtsSignature)
        {
            if (_registeredCombos.TryGetValue(hkId.id, out var comboData))
            {
                OnShortcutTriggered?.Invoke(comboData.ShortcutId);
            }
        }
    }

    /* Unregisters the handler and hotkeys before releasing the GCHandle passed as userData */
    public void Dispose()
    {
        if (_eventHandlerRef != IntPtr.Zero)
        {
            LibMac.RemoveEventHandler(_eventHandlerRef);
            _eventHandlerRef = IntPtr.Zero;
        }

        foreach (var kvp in _registeredCombos)
        {
            LibMac.UnregisterEventHotKey(kvp.Value.HotKeyRef);
        }
        _registeredCombos.Clear();

        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
    }

    /* Native C code that Mac expects to talk to */
    /* Adapted from HotKey's approach: https://github.com/soffes/HotKey */
    private static partial class LibMac
    {
        private const string CarbonLib = "/System/Library/Frameworks/Carbon.framework/Versions/Current/Carbon";

        /* Apple uses ASCII 4-byte codes for almost everything; "keyb" is Keyboard Events */
        public const uint kEventClassKeyboard = 0x6B657962;
        public const uint kEventHotKeyPressed = 5;

        /* "MTTS" signature used to identify hotkeys registered by Moon-TTS */
        public const uint MoonTtsSignature = 0x4D545453;

        /* "----" direct object, "ehki" is Event Hot Key ID */
        public const uint kEventParamDirectObject = 0x2D2D2D2D;
        public const uint typeEventHotKeyID = 0x65686B69;

        /* Mac modifier flags */
        public const uint cmdKey = 0x0100;
        public const uint shiftKey = 0x0200;
        public const uint optionKey = 0x0800;
        public const uint controlKey = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        public struct EventTypeSpec
        {
            public uint eventClass;
            public uint eventKind;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct EventHotKeyID
        {
            public uint signature;
            public uint id;
        }

        /* Installs a Carbon event handler on the target (replaces the C-only InstallApplicationEventHandler macro) */
        [LibraryImport(CarbonLib)]
        public static unsafe partial int InstallEventHandler(
            IntPtr inTarget,
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int> inHandler,
            nuint inNumTypes,
            EventTypeSpec* inList,
            IntPtr inUserData,
            out IntPtr outRef);

        /* Removes a previously installed Carbon event handler */
        [LibraryImport(CarbonLib)]
        public static partial int RemoveEventHandler(IntPtr inHandlerRef);

        /* Returns the raw memory pointer of the application event target */
        [LibraryImport(CarbonLib)]
        public static partial IntPtr GetApplicationEventTarget();

        /* Receives the hardware keycode + modifiers + custom ID + target and registers it */
        [LibraryImport(CarbonLib)]
        public static partial int RegisterEventHotKey(
            uint inHotKeyCode,
            uint inHotKeyModifiers,
            EventHotKeyID inHotKeyID,
            IntPtr inTarget,
            uint inOptions,
            out IntPtr outRef);

        /* Releases a shortcut */
        [LibraryImport(CarbonLib)]
        public static partial int UnregisterEventHotKey(IntPtr inHotKeyRef);

        /* Reads a typed parameter payload from a Carbon event */
        [LibraryImport(CarbonLib)]
        public static partial int GetEventParameter(
            IntPtr inEvent,
            uint inName,
            uint inDesiredType,
            IntPtr outActualType,
            nuint inBufferSize,
            IntPtr outActualSize,
            out EventHotKeyID outData);
    }
}
