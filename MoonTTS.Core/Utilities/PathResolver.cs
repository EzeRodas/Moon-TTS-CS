namespace MoonTTS.Core.Utilities;

/* File Structure:
        - GetConfigDirectory() : string
        - GetLogsDirectory() : string
        - GetModelsDirectory() : string
        - GetEnginesDirectory() : string
        - GetOrThrow(Result<string> result) : string
*/

/* Static convenience wrapper delegating platform directory resolution to PlatformPathProvider.Default */
public static class PathResolver
{
    /* Resolves the platform-specific configuration directory */
    public static string GetConfigDirectory() =>
        GetOrThrow(PlatformPathProvider.Default.GetConfigDirectory());

    /* Resolves and creates the directory used for rotating diagnostic logs */
    public static string GetLogsDirectory()
    {
        string logsPath = GetOrThrow(PlatformPathProvider.Default.GetLogsDirectory());
        Directory.CreateDirectory(logsPath);
        return logsPath;
    }

    /* Resolves and creates the default directory where downloaded TTS model weights are stored */
    public static string GetModelsDirectory()
    {
        string defaultPath = GetOrThrow(PlatformPathProvider.Default.GetModelsDirectory());
        Directory.CreateDirectory(defaultPath);
        return defaultPath;
    }

    /* Resolves and creates the folder engines are installed into (one sub folder per engine, each with an engine.json) */
    public static string GetEnginesDirectory()
    {
        string enginesPath = GetOrThrow(PlatformPathProvider.Default.GetEnginesDirectory());
        Directory.CreateDirectory(enginesPath);
        return enginesPath;
    }

    /* Unwraps a resolved directory path or throws InvalidOperationException when resolution failed */
    private static string GetOrThrow(MoonTTS.Domain.Common.Result<string> result)
    {
        if (result.IsSuccess)
            return result.Value;

        throw new InvalidOperationException(result.ErrorMessage ?? "Failed to resolve application directory.", result.Exception);
    }
}
