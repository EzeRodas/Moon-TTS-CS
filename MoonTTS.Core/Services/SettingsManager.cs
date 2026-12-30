using MoonTTS.Core.Utilities;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Domain.Interfaces;
using MoonTTS.Domain.ValueObjects;

namespace MoonTTS.Core.Services;

/* File Structure:
        - SettingsManager(IConfigurationRepository repo, IPathProvider? pathProvider)
        - GetEngineConfig(ModelId model) : EngineConfig
        - SaveAppConfig(AppConfig newConfig) : Result
        - SaveEngineConfig(ModelId model, EngineConfig newConfig) : Result
        - TryGetModelsDirectory() : Result<string>
        - GetModelsDirectory() : string
        - GetModelDirectory(ModelId model) : string
        - ReloadAppConfig() : void
*/

public class SettingsManager
{
    private readonly IConfigurationRepository _repo;
    private readonly IPathProvider _pathProvider;
    private readonly Lock _mutationLock = new();
    
    /* Cache for current settings to avoid multiple reads on consecutive settings changes */
    public AppConfig CurrentAppConfig => _repo.AppConfig;
    
    /* Event for Avalonia to subscribe to refresh the UI */
    public event Action? SettingsChanged;

    /* Initializes settings manager and loads the current application configuration */
    public SettingsManager(IConfigurationRepository repo, IPathProvider? pathProvider = null)
    {
        _repo = repo;
        _pathProvider = pathProvider ?? PlatformPathProvider.Default;
        _repo.AppConfigChanged += () => SettingsChanged?.Invoke();
        _repo.EngineConfigChanged += () => SettingsChanged?.Invoke();
    }

    /* Rwetrieves engine configuration */
    public EngineConfig GetEngineConfig(ModelId model) => _repo.GetEngineConfig(model);
    
    /* Saves global app configs and propagates persistence results */
    public Result SaveAppConfig(AppConfig newConfig)
    {
        lock (_mutationLock)
            return _repo.SaveAppConfig(newConfig);
    }

    /* Saves engine specific configs and propagates persistence results */
    public Result SaveEngineConfig(ModelId model, EngineConfig newConfig)
    {
        lock (_mutationLock)
            return _repo.SaveEngineConfig(model, newConfig);
    }

    /* Resolves the directory where TTS model files are stored without side effects */
    public Result<string> TryGetModelsDirectory()
    {
        /* If the user defined a custom path it gets returned and not overwritten */
        if (!string.IsNullOrWhiteSpace(CurrentAppConfig.CustomModelsDirectory))
            return Result<string>.Success(CurrentAppConfig.CustomModelsDirectory);

        return _pathProvider.GetModelsDirectory();
    }

    /* Resolves and ensures the directory where TTS model files are stored */
    public string GetModelsDirectory()
    {
        var result = TryGetModelsDirectory();
        if (result.IsFailure)
        {
            AppLogger.Error("SettingsManager", result.ErrorMessage ?? "Failed to resolve models directory.", result.Exception);
            return string.Empty;
        }

        try
        {
            Directory.CreateDirectory(result.Value);
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsManager", $"Failed to create models directory '{result.Value}'.", ex);
        }

        return result.Value;
    }

    /* Resolves the folder holding the files of one engine's models, keeping engines from colliding on file names */
    public string GetModelDirectory(ModelId model)
    {
        string baseDir = GetModelsDirectory();
        if (string.IsNullOrEmpty(baseDir))
            return string.Empty;

        return Path.Combine(baseDir, PathSanitizer.SanitizeFolderName(model.EngineId));
    }

    public void ReloadAppConfig()
    {
        _repo.LoadAll();
        SettingsChanged?.Invoke();
    }
    
}