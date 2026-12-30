using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Tts;

namespace MoonTTS.CLI.Commands;

/* File Structure:
        - SetVoiceCommand (Class)
            - Build(IServiceProvider services) : Command
*/

/* Sets the active voice using cached voices.json and EngineConfig without spawning a worker when possible */
public static class SetVoiceCommand
{
    /* Constructs the 'voice set' CLI command */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("set", "Sets the active voice.");
        var voiceArg = new Argument<string>("voice") { Description = "The ID of the voice to activate." };
        command.Add(voiceArg);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            string voice = parseResult.GetValue(voiceArg) ?? string.Empty;
            var settingsManager = services.GetRequiredService<SettingsManager>();
            var activeModel = settingsManager.CurrentAppConfig.ActiveModel;
            if (activeModel.IsUnselected)
            {
                Terminal.Error("Error: No TTS model is currently selected.");
                return 1;
            }

            IReadOnlyList<VoiceInfo>? availableVoices = null;
            var modelRegistry = services.GetRequiredService<IModelRegistry>();
            var voiceStore = services.GetRequiredService<EngineVoiceStore>();
            var engineDescriptor = modelRegistry.GetEngines()
                .FirstOrDefault(e => string.Equals(e.Id, activeModel.EngineId, StringComparison.OrdinalIgnoreCase));

            if (engineDescriptor != null)
                availableVoices = voiceStore.TryGetVoices(engineDescriptor, activeModel.ModelName);

            if (availableVoices == null)
            {
                var engineProvider = services.GetRequiredService<ITtsEngineProvider>();
                var engine = await engineProvider.GetEngineAsync(cancellationToken);
                if (!engine.IsAvailable)
                {
                    Terminal.Error("Error: No TTS model is currently loaded.");
                    return 1;
                }

                availableVoices = engine.ListVoices();
            }

            var targetVoice = availableVoices
                .FirstOrDefault(v => string.Equals(v.Id, voice, StringComparison.OrdinalIgnoreCase))?.Id;

            if (targetVoice == null)
            {
                Terminal.Error($"Error: Unknown voice '{voice}'.");
                Terminal.Muted("Run 'mtts voice list' to view available voices.");
                return 1;
            }

            var engineConfig = settingsManager.GetEngineConfig(activeModel);
            engineConfig.VoiceId = targetVoice;
            var saveResult = settingsManager.SaveEngineConfig(activeModel, engineConfig);
            if (saveResult.IsFailure)
            {
                Terminal.Error($"Failed to set voice: {saveResult.ErrorMessage}");
                return 1;
            }

            Terminal.Success($"Successfully switched active voice to: {targetVoice}");
            return 0;
        });

        return command;
    }
}