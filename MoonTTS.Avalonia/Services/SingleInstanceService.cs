using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonTTS.Core.Utilities;

namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - SingleInstanceService (Class)
            - PipeName : string
            - StartupMutexName : string
            - TryAcquireStartupMutex(out Mutex? mutex) : bool
            - TrySendToggleToExistingInstance() : bool
            - StartServer(Action onToggleReceived, CancellationToken cancellationToken) : void
            - SanitizeUserSegment(string? userName) : string
*/

/* Ensures only one GUI instance runs per user and forwards secondary launches to toggle HUD visibility */
public class SingleInstanceService
{
    private static string PipeName => $"Moon-TTS_SingleInstance_Pipe_{SanitizeUserSegment(Environment.UserName)}";
    private static string StartupMutexName => $"Moon-TTS_GuiMutex_{SanitizeUserSegment(Environment.UserName)}";

    /* Acquires a user-scoped startup mutex to prevent duplicate GUI launches racing before the pipe opens */
    public static bool TryAcquireStartupMutex(out Mutex? mutex)
    {
        mutex = null;
        try
        {
            var candidate = new Mutex(initiallyOwned: true, StartupMutexName, out bool createdNew);
            if (!createdNew)
            {
                candidate.Dispose();
                return false;
            }

            mutex = candidate;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warning("SingleInstanceService", $"Failed to acquire startup mutex: {ex.Message}");
            return true;
        }
    }

    /* Signals an existing instance to toggle its visibility */
    public static bool TrySendToggleToExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                PipeName,
                PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(150);
            using var writer = new StreamWriter(client);
            writer.WriteLine("toggle");
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /* Runs the user-scoped toggle pipe server with exponential backoff on unexpected accept errors */
    public static void StartServer(Action onToggleReceived, CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            int backoffMs = 50;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(cancellationToken);
                    backoffMs = 50;
                    using var reader = new StreamReader(server);
                    string? command = await reader.ReadLineAsync(cancellationToken);

                    if (command == "toggle")
                    {
                        onToggleReceived();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Warning("SingleInstanceService", $"Single-instance pipe error (retrying in {backoffMs}ms): {ex.Message}");
                    try
                    {
                        await Task.Delay(backoffMs, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    backoffMs = Math.Min(backoffMs * 2, 2000);
                }
            }
        }, cancellationToken);
    }

    /* Restricts username segments in IPC pipe and mutex names to safe ASCII characters */
    private static string SanitizeUserSegment(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
            return "user";

        var sb = new StringBuilder(userName.Length);
        foreach (char c in userName)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
                sb.Append(c);
        }

        string sanitized = sb.ToString().Trim('.');
        return string.IsNullOrEmpty(sanitized) ? "user" : sanitized;
    }
}