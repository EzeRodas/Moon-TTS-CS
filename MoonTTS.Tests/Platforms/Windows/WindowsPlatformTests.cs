using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.OS;
using MoonTTS.Infrastructure.OS.Windows;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Attributes;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Platforms.Windows;

/* File Structure:
        - WindowsPlatformTests (Class)
            - AudioPlayerManager_Create_OnWindows_ReturnsWindowsAudioPlayer()
            - WindowOverlayManager_Create_OnWindows_ReturnsWindowsWindowOverlayHelperAndDisposesCleanly()
            - WindowsAudioPlayer_GetAvailableDevices_DoesNotThrowAndReturnsValidResult()
            - WindowsShortcutHook_InitializeAndDispose_StartsAndStopsMessageLoopCleanly()
            - EngineCatalog_OnWindows_ResolvesExeFallbackWhenManifestOmitsExtension()
*/

/* Host-OS tests verifying Windows-specific factories, WASAPI enumeration, Win32 hook lifecycle, and .exe lookup */
public sealed class WindowsPlatformTests
{
    /* Verifies AudioPlayerManager instantiates WindowsAudioPlayer on Windows */
    [OsFact(TargetOs.Windows)]
    public void AudioPlayerManager_Create_OnWindows_ReturnsWindowsAudioPlayer()
    {
        // Act
        var player = AudioPlayerManager.Create();

        // Assert
        Assert.IsType<WindowsAudioPlayer>(player);
    }

    /* Verifies WindowOverlayManager instantiates WindowsWindowOverlayHelper and disposes cleanly */
    [OsFact(TargetOs.Windows)]
    public void WindowOverlayManager_Create_OnWindows_ReturnsWindowsWindowOverlayHelperAndDisposesCleanly()
    {
        // Act
        var helper = WindowOverlayManager.Create();

        // Assert
        var winHelper = Assert.IsType<WindowsWindowOverlayHelper>(helper);
        winHelper.ConfigureOverlayWindow(0, alwaysOnTop: true);
        winHelper.Dispose();
    }

    /* Verifies WindowsAudioPlayer.GetAvailableDevices returns a clean Result and includes Default ("-1") when available */
    [OsFact(TargetOs.Windows)]
    public void WindowsAudioPlayer_GetAvailableDevices_DoesNotThrowAndReturnsValidResult()
    {
        // Arrange
        var player = new WindowsAudioPlayer();

        // Act
        var result = player.GetAvailableDevices();

        // Assert: headless CI runners may lack an active audio service; never throw unhandled COM exceptions
        if (result.IsSuccess)
        {
            Assert.Contains(result.Value, d => d.DeviceId == "-1");
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }
    }

    /* Verifies WindowsShortcutHook initializes its Win32 message-loop thread and shuts down cleanly on Dispose */
    [OsFact(TargetOs.Windows)]
    public async Task WindowsShortcutHook_InitializeAndDispose_StartsAndStopsMessageLoopCleanly()
    {
        // Arrange
        using var hook = new WindowsShortcutHook();

        // Act
        await hook.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5));
        hook.Dispose();

        // Assert: reaching this line without timeout or exception verifies clean thread teardown
        Assert.True(true);
    }

    /* Verifies EngineCatalog appends .exe on Windows when the manifest omits the executable extension */
    [OsFact(TargetOs.Windows)]
    public void EngineCatalog_OnWindows_ResolvesExeFallbackWhenManifestOmitsExtension()
    {
        // Arrange
        using var paths = new TestPathProvider();
        var enginesDirResult = paths.GetEnginesDirectory();
        Assert.True(enginesDirResult.IsSuccess);
        string engineDir = Path.Combine(enginesDirResult.Value!, "WinEngine");
        Directory.CreateDirectory(engineDir);
        string exePath = Path.Combine(engineDir, "my-worker.exe");
        File.WriteAllText(exePath, "stub");
        File.WriteAllText(
            Path.Combine(engineDir, "engine.json"),
            """
            {
              "id": "win-engine",
              "displayName": "Windows Engine",
              "executable": "my-worker",
              "models": [
                { "id": "m1", "displayName": "Model 1", "downloadFiles": {} }
              ]
            }
            """);

        var catalog = new EngineCatalog(paths);

        // Act
        var engines = catalog.GetEngines();

        // Assert
        var engine = Assert.Single(engines);
        Assert.Equal("win-engine", engine.Id);
        Assert.Equal(exePath, engine.ExecutablePath, StringComparer.OrdinalIgnoreCase);
    }
}
