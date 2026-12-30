using MoonTTS.Infrastructure.Audio;
using MoonTTS.Infrastructure.Audio.Linux;
using MoonTTS.Infrastructure.OS;
using MoonTTS.Infrastructure.OS.Linux.X11;
using MoonTTS.Tests.Attributes;
using Xunit;

namespace MoonTTS.Tests.Platforms.Linux;

/* File Structure:
        - LinuxPlatformTests (Class)
            - AudioPlayerManager_Create_OnLinux_ReturnsLinuxAudioPlayer()
            - WindowOverlayManager_Create_OnLinux_ReturnsX11WindowOverlayHelperAndDisposesCleanly()
            - LinuxProcessRunner_RunCommand_CapturesStdoutOnSuccess()
            - LinuxProcessRunner_RunCommand_ReturnsFailureOnNonZeroExitCode()
            - LinuxProcessRunner_RunCommand_KillsProcessAndReturnsFailureOnTimeout()
            - LinuxProcessRunner_StartStreamingSession_DetectsImmediateNonZeroExit()
*/

/* Host-OS tests verifying Linux-specific factories, overlay lifecycle, and POSIX process runner behavior */
public sealed class LinuxPlatformTests
{
    /* Verifies AudioPlayerManager instantiates LinuxAudioPlayer on Linux */
    [OsFact(TargetOs.Linux)]
    public void AudioPlayerManager_Create_OnLinux_ReturnsLinuxAudioPlayer()
    {
        // Act
        var player = AudioPlayerManager.Create();

        // Assert
        Assert.IsType<LinuxAudioPlayer>(player);
    }

    /* Verifies WindowOverlayManager instantiates X11WindowOverlayHelper and handles handle-0 and disposal cleanly */
    [OsFact(TargetOs.Linux)]
    public void WindowOverlayManager_Create_OnLinux_ReturnsX11WindowOverlayHelperAndDisposesCleanly()
    {
        // Act
        var helper = WindowOverlayManager.Create();

        // Assert
        var x11Helper = Assert.IsType<X11WindowOverlayHelper>(helper);
        x11Helper.ConfigureOverlayWindow(0, alwaysOnTop: true);
        x11Helper.OnAfterHide(0);
        x11Helper.Dispose();
        x11Helper.Dispose();
    }

    /* Verifies LinuxProcessRunner captures stdout from a real POSIX subprocess */
    [OsFact(TargetOs.Linux)]
    public void LinuxProcessRunner_RunCommand_CapturesStdoutOnSuccess()
    {
        // Act
        var result = LinuxProcessRunner.RunCommand("/bin/sh", ["-c", "printf hello-moontts"], timeoutMs: 3000);

        // Assert
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("hello-moontts", result.Value);
    }

    /* Verifies LinuxProcessRunner returns a failure Result when a subprocess exits with a non-zero code */
    [OsFact(TargetOs.Linux)]
    public void LinuxProcessRunner_RunCommand_ReturnsFailureOnNonZeroExitCode()
    {
        // Act
        var result = LinuxProcessRunner.RunCommand("/bin/sh", ["-c", "echo boom >&2; exit 7"], timeoutMs: 3000);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("7", result.ErrorMessage ?? string.Empty);
    }

    /* Verifies LinuxProcessRunner terminates a hung subprocess and returns failure when timeoutMs expires */
    [OsFact(TargetOs.Linux)]
    public void LinuxProcessRunner_RunCommand_KillsProcessAndReturnsFailureOnTimeout()
    {
        // Act
        var result = LinuxProcessRunner.RunCommand("/bin/sh", ["-c", "sleep 10"], timeoutMs: 150);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("timed out", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    /* Verifies StartStreamingSession detects immediate non-zero exit so callers can fall back cleanly */
    [OsFact(TargetOs.Linux)]
    public void LinuxProcessRunner_StartStreamingSession_DetectsImmediateNonZeroExit()
    {
        // Act
        var result = LinuxProcessRunner.StartStreamingSession("/bin/sh", ["-c", "echo badsink >&2; exit 42"]);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("42", result.ErrorMessage ?? string.Empty);
    }
}
