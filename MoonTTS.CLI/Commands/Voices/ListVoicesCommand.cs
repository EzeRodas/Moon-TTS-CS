using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;
using MoonTTS.Infrastructure.Tts;

namespace MoonTTS.CLI.Commands;

/* File Structure:
        - ListVoicesCommand (Class)
            - Build(IServiceProvider services) : Command
*/

/* Lists available voices for the active model using cached voices.json before falling back to the engine worker */
public static class ListVoicesCommand
{
    /* Constructs the 'voice list' CLI command */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("list", "Lists available voices for the active model.");
        var filterArg = new Argument<string?>("filter")
        {
            Description = "Optional search filter by voice name.",
            Arity = ArgumentArity.ZeroOrOne
        };
        command.Add(filterArg);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var settingsManager = services.GetRequiredService<SettingsManager>();
            var activeModel = settingsManager.CurrentAppConfig.ActiveModel;
            if (activeModel.IsUnselected)
            {
                Terminal.Error("Error: No TTS model is currently selected.");
                Terminal.Muted(
                    "Select a model first with: mtts model set <MODEL>, or see the ones available with: mtts model list");
                return 1;
            }

            IReadOnlyList<VoiceInfo>? allVoices = null;
            var modelRegistry = services.GetRequiredService<IModelRegistry>();
            var voiceStore = services.GetRequiredService<EngineVoiceStore>();
            var engineDescriptor = modelRegistry.GetEngines()
                .FirstOrDefault(e => string.Equals(e.Id, activeModel.EngineId, StringComparison.OrdinalIgnoreCase));

            if (engineDescriptor != null)
                allVoices = voiceStore.TryGetVoices(engineDescriptor, activeModel.ModelName);

            string activeVoice = settingsManager.GetEngineConfig(activeModel).VoiceId;

            if (allVoices == null)
            {
                var engineProvider = services.GetRequiredService<ITtsEngineProvider>();
                var engine = await engineProvider.GetEngineAsync(cancellationToken);
                if (!engine.IsAvailable)
                {
                    Terminal.Error("Error: No TTS model is currently loaded.");
                    Terminal.Muted(
                        "Select a model first with: mtts model set <MODEL>, or see the ones available with: mtts model list");
                    return 1;
                }

                allVoices = engine.ListVoices();
                if (string.IsNullOrEmpty(activeVoice))
                    activeVoice = engine.ActiveVoice;
            }

            if (allVoices.Count == 0)
            {
                Terminal.Warning("No voices available for the active model.");
                return 0;
            }

            string? filter = parseResult.GetValue(filterArg);
            var displayVoices = string.IsNullOrWhiteSpace(filter)
                ? allVoices
                : allVoices.Where(v => v.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)
                                       || (v.Name?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)
                                       || (v.Language?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))
                    .ToList();

            if (displayVoices.Count == 0)
            {
                Terminal.Warning($"No voices matched filter '{filter}'.");
                return 0;
            }

            var headers = new[] { "Voice ID", "Name", "Language", "Status" };
            var rows = displayVoices.Select(v => new[]
            {
                v.Id,
                v.Name ?? "-",
                v.Language ?? "-",
                string.Equals(v.Id, activeVoice, StringComparison.OrdinalIgnoreCase) ? "ACTIVE" : "-"
            });

            Terminal.Table($"Available Voices for '{activeModel}'", headers, rows);
            Terminal.Muted($"Showing {displayVoices.Count} of {allVoices.Count} voices. Switch with: mtts voice set <VOICE>");
            return 0;
        });

        return command;
    }
}