using MoonTTS.Domain.Common;

namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - IOsShellService (Interface)
            - OpenDirectory(string directoryPath) : Result
*/

/* Abstraction over OS shell actions so ViewModels remain testable without launching subprocesses */
public interface IOsShellService
{
    /* Opens the specified directory in the host operating system's default file manager */
    Result OpenDirectory(string directoryPath);
}
