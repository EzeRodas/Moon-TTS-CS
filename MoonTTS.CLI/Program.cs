using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Commands;
using MoonTTS.CLI.Commands.Daemon;
using MoonTTS.CLI.Commands.Output;
using MoonTTS.Infrastructure;
using MoonTTS.Infrastructure.Daemon;

namespace MoonTTS.CLI;

/* File Structure:
        - Main(string[] args) : Task<int>
        - ConfigureServices(IServiceCollection services) : void
        - BuildRootCommand(IServiceProvider sp) : RootCommand 
*/

/* CLI application entry point. Configures DI container and runs System.CommandLine parser */

class Program
{
    static async Task<int> Main(string[] args)
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        var rootCommand = BuildRootCommand(serviceProvider);
        var parseResult = rootCommand.Parse(args);
        return await parseResult.InvokeAsync();
    }
    
    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddMoonTtsCoreServices();
        services.AddSingleton<DaemonClient>();
        services.AddSingleton<DaemonServer>();
    }

    /* Constructs the complete hierarchical command tree for Moon-TTS */
    private static RootCommand BuildRootCommand(IServiceProvider sp)
    {
        var root = new RootCommand("Moon-TTS: High-performance local speech synthesis CLI.");

        /* Playback commands */
        root.Add(PlayCommand.Build(sp));
        root.Add(PauseCommand.Build(sp));
        root.Add(StopCommand.Build(sp));

        /* Model branch */
        var modelBranch = new Command("model", "TTS model management.");
        modelBranch.Add(ListModelsCommand.Build(sp));
        modelBranch.Add(SetModelCommand.Build(sp));
        modelBranch.Add(DownloadModelCommand.Build(sp));
        modelBranch.Add(DeleteModelCommand.Build(sp));
        root.Add(modelBranch);
        
        /* Voice branch */
        var voiceBranch = new Command("voice", "Voice selection");
        voiceBranch.Add(ListVoicesCommand.Build(sp));
        voiceBranch.Add(SetVoiceCommand.Build(sp));
        root.Add(voiceBranch);
        
        /* Output branch */
        var outputBranch = new Command("output", "Management of audio output devices.");
        outputBranch.Add(ListOutputsCommand.Build(sp));

        outputBranch.Add(OutputChannelCommandBuilder.BuildMain(sp));
        outputBranch.Add(OutputChannelCommandBuilder.BuildMonitor(sp));

        root.Add(outputBranch);
        
        /* Mic branch (ONLY LINUX) */
        if (OperatingSystem.IsLinux())
        {
            var micBranch = new Command("mic", "Create or check status of the virtual microphone. (ONLY LINUX)");
            micBranch.Add(VirtualMicCreateCommand.Build(sp));
            micBranch.Add(VirtualMicStatusCommand.Build(sp));

            root.Add(micBranch);
        }
        
        /* Daemon branch */
        var daemonBranch = new Command("daemon", "Manages the background TTS model daemon.");
        daemonBranch.Add(DaemonStartCommand.Build(sp));
        daemonBranch.Add(DaemonKillCommand.Build(sp));
        daemonBranch.Add(DaemonStatusCommand.Build(sp));
        daemonBranch.Add(DaemonRunCommand.Build(sp));
        root.Add(daemonBranch);

        return root;
    }
}