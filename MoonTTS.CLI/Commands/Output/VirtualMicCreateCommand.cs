using System.CommandLine;
using MoonTTS.CLI.Utilities;
using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.CLI.commands.Output;

/* Creates the PipeWire/PulseAudio virtual microphone sink if not already present */
public class VirtualMicCreateCommand
{
    /* Builds the 'mic create' CLI command */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("create", "Creates a virtual sink and microphone to route the output audio through.");
        command.SetAction((_) =>
        {
            if (LinuxVirtualMicService.Exists())
            {
                Terminal.Warning("Virtual microphone already exists.");
                return 1;
            }

            LinuxVirtualMicService.EnsureCreated();
            Terminal.Success("Virtual microphone created.");
            return 0;
        });
        
        return command;
    }
}