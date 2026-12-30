using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.CLI.Commands.Output;

/* File Structure:
        - OutputChannelCommandBuilder (Class)
            - BuildMain(IServiceProvider services) : Command
            - BuildMonitor(IServiceProvider services) : Command
            - BuildChannelBranch(IServiceProvider services, OutputChannelSpec spec) : Command
            - BuildSetCommand(IServiceProvider services, OutputChannelSpec spec) : Command
            - BuildToggleCommand(IServiceProvider services, OutputChannelSpec spec, bool enable) : Command
            - BuildVolumeCommand(IServiceProvider services, OutputChannelSpec spec) : Command
            - OutputChannelSpec (Nested Record)
*/

/* Builds parameterized 'output main' and 'output monitor' CLI command trees from a single implementation */
public static class OutputChannelCommandBuilder
{
    private sealed record OutputChannelSpec(
        string CommandName,
        string BranchDescription,
        string ChannelNoun,
        string DisplayName,
        Action<AppConfig, bool> SetEnabled,
        Action<AppConfig, string?> SetDeviceId,
        Func<AppConfig, int> GetVolume,
        Action<AppConfig, int> SetVolume);

    private static readonly OutputChannelSpec MainSpec = new(
        CommandName: "main",
        BranchDescription: "Primary audio output configuration.",
        ChannelNoun: "primary",
        DisplayName: "Main",
        SetEnabled: static (c, v) => c.EnablePrimaryPlayback = v,
        SetDeviceId: static (c, id) => c.PrimaryAudioDeviceId = id,
        GetVolume: static c => c.PrimaryVolume,
        SetVolume: static (c, v) => c.PrimaryVolume = v);

    private static readonly OutputChannelSpec MonitorSpec = new(
        CommandName: "monitor",
        BranchDescription: "Monitor audio output configuration.",
        ChannelNoun: "monitor",
        DisplayName: "Monitor",
        SetEnabled: static (c, v) => c.EnableMonitorPlayback = v,
        SetDeviceId: static (c, id) => c.MonitorAudioDeviceId = id,
        GetVolume: static c => c.MonitorVolume,
        SetVolume: static (c, v) => c.MonitorVolume = v);

    /* Constructs the 'output main' subcommand branch */
    public static Command BuildMain(IServiceProvider services) =>
        BuildChannelBranch(services, MainSpec);

    /* Constructs the 'output monitor' subcommand branch */
    public static Command BuildMonitor(IServiceProvider services) =>
        BuildChannelBranch(services, MonitorSpec);

    /* Builds set, enable, disable, and vol subcommands for one audio output channel */
    private static Command BuildChannelBranch(IServiceProvider services, OutputChannelSpec spec)
    {
        var branch = new Command(spec.CommandName, spec.BranchDescription);
        branch.Add(BuildSetCommand(services, spec));
        branch.Add(BuildToggleCommand(services, spec, enable: true));
        branch.Add(BuildToggleCommand(services, spec, enable: false));
        branch.Add(BuildVolumeCommand(services, spec));
        return branch;
    }

    /* Builds the 'set <device>' subcommand for the target output channel */
    private static Command BuildSetCommand(IServiceProvider services, OutputChannelSpec spec)
    {
        var command = new Command("set", $"Sets the device output for {spec.ChannelNoun} playback.");
        var deviceArg = new Argument<string>("device") { Description = "Device ID or device name." };
        command.Add(deviceArg);

        command.SetAction(parseResult =>
        {
            string device = parseResult.GetValue(deviceArg) ?? string.Empty;
            var audioPlayer = services.GetRequiredService<IAudioPlayer>();
            var settingsManager = services.GetRequiredService<SettingsManager>();

            var devicesResult = audioPlayer.GetAvailableDevices();
            if (devicesResult.IsFailure || devicesResult.Value == null)
            {
                Terminal.Error($"Error retrieving audio devices: {devicesResult.ErrorMessage}");
                return 1;
            }

            var matched = DeviceFinder.FindDevice(devicesResult.Value, device);
            if (matched == null)
            {
                Terminal.Error($"Error: Unknown audio device '{device}'.");
                Terminal.Muted("Run 'mtts output list' to view available devices.");
                return 1;
            }

            var config = settingsManager.CurrentAppConfig.Clone();
            spec.SetDeviceId(config, matched.DeviceId);

            var saveResult = settingsManager.SaveAppConfig(config);
            if (saveResult.IsFailure)
            {
                Terminal.Error($"Failed to save settings: {saveResult.ErrorMessage}");
                return 1;
            }

            Terminal.Success($"{spec.DisplayName} audio output set to: {matched.DeviceName} ({matched.DeviceId})");
            return 0;
        });

        return command;
    }

    /* Builds the 'enable' or 'disable' subcommand for the target output channel */
    private static Command BuildToggleCommand(IServiceProvider services, OutputChannelSpec spec, bool enable)
    {
        string verb = enable ? "enable" : "disable";
        string actionLabel = enable ? "Enables" : "Disables";
        string pastLabel = enable ? "enabled" : "disabled";

        var command = new Command(verb, $"{actionLabel} the {spec.ChannelNoun} audio output.");
        command.SetAction(_ =>
        {
            var settingsManager = services.GetRequiredService<SettingsManager>();
            var config = settingsManager.CurrentAppConfig.Clone();
            spec.SetEnabled(config, enable);

            var saveResult = settingsManager.SaveAppConfig(config);
            if (saveResult.IsFailure)
            {
                Terminal.Error(saveResult.ErrorMessage ?? "Failed to save configuration.");
                return 1;
            }

            Terminal.Success($"{spec.DisplayName} audio output {pastLabel}.");
            return 0;
        });

        return command;
    }

    /* Builds the 'vol [level]' subcommand for inspecting or updating channel volume */
    private static Command BuildVolumeCommand(IServiceProvider services, OutputChannelSpec spec)
    {
        var command = new Command("vol", $"Sets the volume for {spec.ChannelNoun} output.");
        var levelArg = new Argument<int?>("level")
        {
            Description = "Volume level from 0 to 100. If omitted, shows current volume.",
            Arity = ArgumentArity.ZeroOrOne
        };
        command.Add(levelArg);

        command.SetAction(parseResult =>
        {
            var settingsManager = services.GetRequiredService<SettingsManager>();
            int? level = parseResult.GetValue(levelArg);

            if (level.HasValue)
            {
                int vol = Math.Clamp(level.Value, 0, 100);
                var config = settingsManager.CurrentAppConfig.Clone();
                spec.SetVolume(config, vol);

                var saveResult = settingsManager.SaveAppConfig(config);
                if (saveResult.IsFailure)
                {
                    Terminal.Error(saveResult.ErrorMessage ?? "Failed to save configuration.");
                    return 1;
                }

                Terminal.Success($"{spec.DisplayName} audio volume set to: {vol}%");
            }
            else
            {
                Terminal.Info($"{spec.DisplayName} audio volume is currently: {spec.GetVolume(settingsManager.CurrentAppConfig)}%");
            }

            return 0;
        });

        return command;
    }
}
