using MoonTTS.Domain.Common;

namespace MoonTTS.Infrastructure.Audio.Linux;

/* File Structure:
        - RunCommand(string fileName, IReadOnlyList<string> arguments, int timeoutMs) : Result<string>
        - StartStreamingSession(string fileName, IReadOnlyList<string> arguments) : Result<IAudioSinkSession>
*/

/* Port abstraction for executing Linux CLI commands and spawning streaming audio subprocesses */
public interface ILinuxCommandRunner
{
    /* Executes a CLI command synchronously with a discrete argument list and timeout */
    Result<string> RunCommand(string fileName, IReadOnlyList<string> arguments, int timeoutMs = 1000);

    /* Spawns a streaming subprocess with a discrete argument list wrapped in a self-cleaning IAudioSinkSession */
    Result<IAudioSinkSession> StartStreamingSession(string fileName, IReadOnlyList<string> arguments);
}
