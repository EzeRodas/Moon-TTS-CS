using MoonTTS.Domain.Interfaces;
using MoonTTS.Infrastructure.OS.Linux.X11;
using MoonTTS.Infrastructure.OS.MacOS;
using MoonTTS.Infrastructure.OS.Windows;

namespace MoonTTS.Infrastructure.OS;

/* File Structure:
        - Create() : IWindowOverlayHelper
*/

/* Factory that instantiates the operating-system-specific IWindowOverlayHelper */
public static class WindowOverlayManager
{
    /* Detects the OS and returns the matching overlay helper (Linux always goes through X11 / XWayland,
       the backend Avalonia uses there) */
    public static IWindowOverlayHelper Create()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsWindowOverlayHelper();

        if (OperatingSystem.IsMacOS())
            return new MacWindowOverlayHelper();

        if (OperatingSystem.IsLinux())
            return new X11WindowOverlayHelper();

        throw new PlatformNotSupportedException("OS not supported for window overlays");
    }
}
