using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.Infrastructure.Daemon;
using MoonTTS.Infrastructure.Daemon.DTOs;

namespace MoonTTS.CLI.Commands.Daemon;

/* File Structure:
        - DaemonRunCommand
            - Build(IServiceProvider services) : Command
*/

public static class DaemonRunCommand
{
    /* Internal background daemon loop executed by auto-spawn, guarded by a user-scoped single-instance mutex */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("run", "Internal daemon execution loop.") { Hidden = true };
        command.SetAction(async (_, cancellationToken) =>
        {
            string mutexName = $"Moon-TTS_DaemonMutex_{DaemonIpcProtocol.SanitizePipeUserSegment(Environment.UserName)}";
            using var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
            if (!createdNew)
                return 0;

            try
            {
                var server = services.GetRequiredService<DaemonServer>();
                await server.RunAsync(cancellationToken);
                return 0;
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
            }
        });
        return command;
    }
}