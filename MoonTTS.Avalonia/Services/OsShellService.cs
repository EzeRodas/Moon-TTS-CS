using System;
using System.Diagnostics;
using MoonTTS.Domain.Common;

namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - OsShellService (Class)
            - OpenDirectory(string directoryPath) : Result
*/

/* Default OS shell service using ProcessStartInfo.ArgumentList to avoid shell injection */
public sealed class OsShellService : IOsShellService
{
    /* Opens the specified directory in the platform file manager without invoking a command shell */
    public Result OpenDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return Result.Failure("Directory path cannot be empty.");

        try
        {
            string fileName = OperatingSystem.IsWindows()
                ? "explorer.exe"
                : OperatingSystem.IsMacOS()
                    ? "open"
                    : "xdg-open";

            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add(directoryPath);

            using var process = Process.Start(psi);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to open directory '{directoryPath}': {ex.Message}", ex);
        }
    }
}
