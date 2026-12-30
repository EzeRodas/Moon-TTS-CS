using MoonTTS.Domain.Audio;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.Audio.MacOS;
using MoonTTS.Infrastructure.OS.Linux.Wayland;
using MoonTTS.Infrastructure.OS.Linux.X11;
using MoonTTS.Infrastructure.OS.MacOS;
using MoonTTS.Infrastructure.OS.Windows;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - OsAdapterPureLogicTests (Class)
            - WindowsShortcutHook_TryGetVirtualKey_MapsAlphanumericFunctionAndSpecialKeys(...)
            - WindowsShortcutHook_TryGetVirtualKey_InvalidKey_ReturnsFalse(...)
            - WaylandShortcutHook_FormatForWayland_FormatsModifiersAndKeys(...)
            - WaylandShortcutHook_PortalShortcutId_RoundTripsLogicalIdContainingSeparator(...)
            - X11ShortcutHook_FormatForX11Keysym_FormatsKnownAndCustomKeys(...)
            - XkbKeysymMapper_WaylandAndX11_ProduceIdenticalKeysymNames(...)
            - WindowsAudioPlayer_WhenAllOutputsDisabled_PlayAndStreamSucceedWithoutNativeCalls()
            - MacAudioPlayer_WhenAllOutputsDisabledOrEmptyPcm_HandlesPurePathsWithoutNativeCalls()
            - OverlayHelpers_WithZeroHandle_NoOpSafelyAndDisposeIdempotently()
*/

/* Cross-platform unit tests covering pure logic inside OS-specific Infrastructure adapters (runs on all OSes) */
public sealed class OsAdapterPureLogicTests
{
    /* Verifies Win32 virtual-key translation for letters, digits, F1-F24, and navigation/editing aliases */
    [Theory]
    [InlineData("a", 0x41u)]
    [InlineData("Z", 0x5Au)]
    [InlineData("0", 0x30u)]
    [InlineData("9", 0x39u)]
    [InlineData("F1", 0x70u)]
    [InlineData("F12", 0x7Bu)]
    [InlineData("F24", 0x87u)]
    [InlineData("ENTER", 0x0Du)]
    [InlineData("Return", 0x0Du)]
    [InlineData("ESC", 0x1Bu)]
    [InlineData("SPACE", 0x20u)]
    [InlineData("PGUP", 0x21u)]
    [InlineData("PAGE_UP", 0x21u)]
    [InlineData("PGDN", 0x22u)]
    [InlineData("ARROWLEFT", 0x25u)]
    [InlineData("ARROWUP", 0x26u)]
    [InlineData("ARROWRIGHT", 0x27u)]
    [InlineData("ARROWDOWN", 0x28u)]
    [InlineData("INS", 0x2Du)]
    [InlineData("DEL", 0x2Eu)]
    [InlineData("PLUS", 0xBBu)]
    [InlineData("MINUS", 0xBDu)]
    public void WindowsShortcutHook_TryGetVirtualKey_MapsAlphanumericFunctionAndSpecialKeys(string key, uint expectedVk)
    {
        // Act
        bool mapped = WindowsShortcutHook.TryGetVirtualKey(key, out uint actualVk);

        // Assert
        Assert.True(mapped);
        Assert.Equal(expectedVk, actualVk);
    }

    /* Verifies unknown, empty, or out-of-range keys return false with vk == 0 */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("F0")]
    [InlineData("F25")]
    [InlineData("UNKNOWN_KEY")]
    public void WindowsShortcutHook_TryGetVirtualKey_InvalidKey_ReturnsFalse(string key)
    {
        // Act
        bool mapped = WindowsShortcutHook.TryGetVirtualKey(key, out uint actualVk);

        // Assert
        Assert.False(mapped);
        Assert.Equal(0u, actualVk);
    }

    /* Verifies Wayland XDG portal shortcut string formatting for modifiers, function keys, and special keys */
    [Theory]
    [InlineData("Ctrl+Alt+M", "CTRL+ALT+m")]
    [InlineData("Ctrl+Shift+Win+Enter", "CTRL+SHIFT+LOGO+Return")]
    [InlineData("Alt+Space", "ALT+space")]
    [InlineData("F9", "F9")]
    [InlineData("Ctrl+PgUp", "CTRL+Page_Up")]
    [InlineData("Shift+ArrowLeft", "SHIFT+Left")]
    [InlineData("Ctrl+Plus", "CTRL+plus")]
    [InlineData("Ctrl+Minus", "CTRL+minus")]
    public void WaylandShortcutHook_FormatForWayland_FormatsModifiersAndKeys(string comboText, string expected)
    {
        // Arrange
        Assert.True(ShortcutCombo.TryParse(comboText, out ShortcutCombo? combo));

        // Act
        string formatted = WaylandShortcutHook.FormatForWayland(combo!);

        // Assert
        Assert.Equal(expected, formatted);
    }

    /* Verifies portal shortcut IDs preserve logical IDs containing double underscores via LastIndexOf */
    [Theory]
    [InlineData("toggle_app", "CTRL+ALT+m", "toggle_app__CTRL_ALT_m")]
    [InlineData("phrase__custom__id", "CTRL+SHIFT+F5", "phrase__custom__id__CTRL_SHIFT_F5")]
    public void WaylandShortcutHook_PortalShortcutId_RoundTripsLogicalIdContainingSeparator(
        string logicalId,
        string trigger,
        string expectedPortalId)
    {
        // Act
        string portalId = WaylandShortcutHook.BuildPortalShortcutId(logicalId, trigger);
        string extracted = WaylandShortcutHook.ExtractLogicalShortcutId(portalId);

        // Assert
        Assert.Equal(expectedPortalId, portalId);
        Assert.Equal(logicalId, extracted);
        Assert.Equal("plain_id", WaylandShortcutHook.ExtractLogicalShortcutId("plain_id"));
    }

    /* Verifies X11 keysym formatting rules for letters, function keys, aliases, and custom keysym preservation */
    [Theory]
    [InlineData("M", "m")]
    [InlineData("5", "5")]
    [InlineData("F12", "F12")]
    [InlineData("ENTER", "Return")]
    [InlineData("ESC", "Escape")]
    [InlineData("SPACE", "space")]
    [InlineData("PGDN", "Page_Down")]
    [InlineData("ARROWUP", "Up")]
    [InlineData("ADD", "plus")]
    [InlineData("SUBTRACT", "minus")]
    [InlineData("XF86AudioPlay", "XF86AudioPlay")]
    public void X11ShortcutHook_FormatForX11Keysym_FormatsKnownAndCustomKeys(string mainKey, string expected)
    {
        // Act
        string keysym = X11ShortcutHook.FormatForX11Keysym(mainKey);

        // Assert
        Assert.Equal(expected, keysym);
    }

    /* Verifies Wayland and X11 shortcut formatters share identical keysym output via XkbKeysymMapper */
    [Theory]
    [InlineData("Enter")]
    [InlineData("Esc")]
    [InlineData("Space")]
    [InlineData("PgUp")]
    [InlineData("ArrowRight")]
    [InlineData("F11")]
    [InlineData("M")]
    public void XkbKeysymMapper_WaylandAndX11_ProduceIdenticalKeysymNames(string key)
    {
        // Arrange
        Assert.True(ShortcutCombo.TryParse($"Ctrl+{key}", out ShortcutCombo? combo));

        // Act
        string wayland = WaylandShortcutHook.FormatForWayland(combo!);
        string x11 = X11ShortcutHook.FormatForX11Keysym(key);

        // Assert
        Assert.Equal($"CTRL+{x11}", wayland);
    }

    /* Verifies WindowsAudioPlayer pure state and disabled-output paths succeed without invoking WASAPI */
    [Fact]
    public async Task WindowsAudioPlayer_WhenAllOutputsDisabled_PlayAndStreamSucceedWithoutNativeCalls()
    {
        // Arrange
        var player = new WindowsAudioPlayer();
        var format = new AudioFormat(24000, 1, 16);
        Assert.True(player.SetOutputDevices(null, null).IsSuccess);
        player.SetVolume(150, -20);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks()
        {
            yield return new byte[] { 1, 2, 3, 4 };
            await Task.CompletedTask;
        }

        // Act
        var playResult = await player.PlayPcmAsync(new byte[] { 1, 2, 3, 4 }, format);
        var streamResult = await player.StreamPcmAsync(Chunks(), format);
        player.Pause();
        player.Resume();
        player.Stop();

        // Assert
        Assert.True(playResult.IsSuccess);
        Assert.True(streamResult.IsSuccess);
    }

    /* Verifies MacAudioPlayer pure disabled-output and empty-buffer guards work without invoking CoreAudio */
    [Fact]
    public async Task MacAudioPlayer_WhenAllOutputsDisabledOrEmptyPcm_HandlesPurePathsWithoutNativeCalls()
    {
        // Arrange
        var player = new MacAudioPlayer();
        var format = new AudioFormat(24000, 1, 16);
        player.SetVolume(120, -10);

        // Act: empty buffer with default primary enabled fails before CoreAudio P/Invoke
        var emptyResult = await player.PlayPcmAsync(ReadOnlyMemory<byte>.Empty, format);

        // Act: disabling both outputs succeeds without touching CoreAudio
        Assert.True(player.SetOutputDevices(null, null).IsSuccess);
        var disabledResult = await player.PlayPcmAsync(new byte[] { 1, 2, 3, 4 }, format);
        player.Pause();
        player.Resume();
        player.Stop();

        // Assert
        Assert.True(emptyResult.IsFailure);
        Assert.Equal("PCM buffer is empty.", emptyResult.ErrorMessage);
        Assert.True(disabledResult.IsSuccess);
    }

    /* Verifies Windows and macOS overlay helpers safely no-op on native handle 0 and dispose idempotently */
    [Fact]
    public void OverlayHelpers_WithZeroHandle_NoOpSafelyAndDisposeIdempotently()
    {
        // Arrange
        using var winOverlay = new WindowsWindowOverlayHelper();
        var macOverlay = new MacWindowOverlayHelper();

        // Act & Assert: handle 0 must never invoke platform APIs or throw
        winOverlay.ConfigureOverlayWindow(0, alwaysOnTop: true);
        winOverlay.PrepareBeforeShow(0, alwaysOnTop: true);
        winOverlay.LinkChildOverlayWindow(0, 0, alwaysOnTop: false);
        winOverlay.ActivateOverlayWindow(0);
        winOverlay.OnMainWindowDeactivated(0, alwaysOnTop: false);
        winOverlay.OnAfterHide(0);
        winOverlay.Dispose();
        winOverlay.Dispose();

        macOverlay.ConfigureOverlayWindow(0, alwaysOnTop: true);
        macOverlay.PrepareBeforeShow(0, alwaysOnTop: true);
        macOverlay.LinkChildOverlayWindow(0, 0, alwaysOnTop: false);
        macOverlay.ActivateOverlayWindow(0);
        macOverlay.OnMainWindowDeactivated(0, alwaysOnTop: false);
        macOverlay.OnAfterHide(0);
    }
}
