using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using MoonTTS.CLI.Utilities;
using MoonTTS.Core.Services;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.CLI.Commands;

/* File Structure:
        - SetModelCommand (Class)
            - Build(IServiceProvider services) : Command
*/

/* Sets the current active model directly in settings.json without spawning an ONNX worker process */
public static class SetModelCommand
{
    /* Constructs the 'model set' CLI command */
    public static Command Build(IServiceProvider services)
    {
        var command = new Command("set", "Sets the active TTS model.");
        var modelArg = new Argument<string>("model") { Description = "The name of the model to activate." };
        command.Add(modelArg);

        command.SetAction(parseResult =>
        {
            string modelInput = parseResult.GetValue(modelArg) ?? string.Empty;
            var modelRegistry = services.GetRequiredService<IModelRegistry>();
            var model = modelRegistry.FindModel(modelInput);
            if (model == null)
            {
                Terminal.Error($"Error: Unknown model '{modelInput}'.");
                var validModels = modelRegistry.GetAvailableModels().Select(m => m.Id.ToString());
                Terminal.Muted("Available models: " + string.Join(", ", validModels));
                return 1;
            }

            /* Every installed engine's models are listed, but only downloaded ones can be activated */
            var downloadManager = services.GetRequiredService<DownloadManager>();
            if (!downloadManager.IsModelDownloaded(model.Id))
            {
                Terminal.Error($"Error: Model '{model.Id}' is not installed.");
                Terminal.Muted($"Download it first with: mtts model download {model.Id}");
                return 1;
            }

            var settingsManager = services.GetRequiredService<SettingsManager>();
            var updatedConfig = settingsManager.CurrentAppConfig.Clone();
            updatedConfig.ActiveModel = model.Id;

            var saveResult = settingsManager.SaveAppConfig(updatedConfig);
            if (saveResult.IsFailure)
            {
                Terminal.Error($"Failed: {saveResult.ErrorMessage}");
                return 1;
            }

            Terminal.Success($"Successfully switched active model to: {model.Id}");
            return 0;
        });

        return command;
    }
}