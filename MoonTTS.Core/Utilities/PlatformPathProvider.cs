using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Core.Utilities;

/* File Structure:
        - Default : PlatformPathProvider
        - PlatformPathProvider()
        - PlatformPathProvider(Func<string?> configBaseResolver, Func<string?> dataBaseResolver)
        - GetConfigDirectory() : Result<string>
        - GetLogsDirectory() : Result<string>
        - GetModelsDirectory() : Result<string>
        - GetEnginesDirectory() : Result<string>
        - GetHistoryDirectory() : Result<string>
        - GetProfilesDirectory() : Result<string>
        - GetLocalesDirectory() : Result<string>
        - ResolveApplicationDirectory(Func<string?> baseResolver, string label, params string[] segments) : Result<string>
        - ResolveConfigSubdirectory(params string[] segments) : Result<string>
        - ResolvePlatformConfigBase() : string?
        - ResolvePlatformDataBase() : string?
        - GetXdgBaseDirectory(string envVarName, string fallbackRelativePath) : string?
*/

/* Resolves platform-specific Moon-TTS directories on demand as pure paths without filesystem side effects */
public sealed class PlatformPathProvider : IPathProvider
{
    private const string AppFolderName = "Moon-TTS";

    private readonly Func<string?> _configBaseResolver;
    private readonly Func<string?> _dataBaseResolver;

    /* Shared default instance resolving OS-standard directories */
    public static PlatformPathProvider Default { get; } = new();

    /* Initializes the provider using standard OS environment and special folder resolution */
    public PlatformPathProvider()
        : this(ResolvePlatformConfigBase, ResolvePlatformDataBase)
    {
    }

    /* Initializes the provider with custom base-directory resolvers for isolated unit testing */
    internal PlatformPathProvider(Func<string?> configBaseResolver, Func<string?> dataBaseResolver)
    {
        _configBaseResolver = configBaseResolver ?? throw new ArgumentNullException(nameof(configBaseResolver));
        _dataBaseResolver = dataBaseResolver ?? throw new ArgumentNullException(nameof(dataBaseResolver));
    }

    /* Resolves the root configuration directory for the current platform */
    public Result<string> GetConfigDirectory() =>
        ResolveApplicationDirectory(_configBaseResolver, "configuration");

    /* Resolves the directory used for rotating diagnostic logs */
    public Result<string> GetLogsDirectory() =>
        ResolveConfigSubdirectory("logs");

    /* Resolves the default directory where downloaded TTS model weights are stored */
    public Result<string> GetModelsDirectory() =>
        ResolveApplicationDirectory(_dataBaseResolver, "models", "models");

    /* Resolves the folder where out-of-process engines are installed */
    public Result<string> GetEnginesDirectory() =>
        ResolveApplicationDirectory(_dataBaseResolver, "engines", "engines");

    /* Resolves the directory where speech history metadata and WAV files are stored */
    public Result<string> GetHistoryDirectory() =>
        ResolveConfigSubdirectory("audio", "history");

    /* Resolves the directory where hotkey profiles and their audio files are stored */
    public Result<string> GetProfilesDirectory() =>
        ResolveConfigSubdirectory("audio", "profiles");

    /* Resolves the directory where user-provided custom localization JSON files are stored */
    public Result<string> GetLocalesDirectory() =>
        ResolveConfigSubdirectory("locales");

    /* Resolves an application directory under the given base folder while validating the result */
    private static Result<string> ResolveApplicationDirectory(
        Func<string?> baseResolver,
        string label,
        params string[] segments)
    {
        try
        {
            string? baseDir = baseResolver();
            if (string.IsNullOrWhiteSpace(baseDir))
                return Result<string>.Failure($"Unable to resolve the base directory for {label}.");

            if (!Path.IsPathRooted(baseDir))
                return Result<string>.Failure($"Resolved base directory '{baseDir}' for {label} is not a rooted path.");

            string combined = Path.Combine(baseDir, AppFolderName);
            foreach (string segment in segments)
                combined = Path.Combine(combined, segment);

            return Result<string>.Success(combined);
        }
        catch (Exception ex)
        {
            return Result<string>.Failure($"Failed to resolve {label} directory: {ex.Message}", ex);
        }
    }

    /* Resolves a subdirectory under the configuration root, propagating any root resolution failure */
    private Result<string> ResolveConfigSubdirectory(params string[] segments)
    {
        var configResult = GetConfigDirectory();
        if (configResult.IsFailure)
            return configResult;

        try
        {
            string combined = configResult.Value;
            foreach (string segment in segments)
                combined = Path.Combine(combined, segment);

            return Result<string>.Success(combined);
        }
        catch (Exception ex)
        {
            return Result<string>.Failure($"Failed to combine configuration subdirectory path: {ex.Message}", ex);
        }
    }

    /* Resolves the OS base directory for configuration files */
    private static string? ResolvePlatformConfigBase()
    {
        /* On Windows returns %APPDATA% */
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        /* On macOS saves to ~/Library/Application Support */
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrWhiteSpace(userProfile)
                ? null
                : Path.Combine(userProfile, "Library", "Application Support");
        }

        /* On Linux / POSIX follows XDG_CONFIG_HOME, falling back to ~/.config */
        return GetXdgBaseDirectory("XDG_CONFIG_HOME", ".config");
    }

    /* Resolves the OS base directory for application data (models and engines) */
    private static string? ResolvePlatformDataBase()
    {
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrWhiteSpace(userProfile)
                ? null
                : Path.Combine(userProfile, "Library", "Application Support");
        }

        /* On Linux / POSIX follows XDG_DATA_HOME, falling back to ~/.local/share */
        return GetXdgBaseDirectory("XDG_DATA_HOME", Path.Combine(".local", "share"));
    }

    /* Resolves an XDG environment variable if rooted, otherwise falls back under the user profile */
    private static string? GetXdgBaseDirectory(string envVarName, string fallbackRelativePath)
    {
        string? envValue = Environment.GetEnvironmentVariable(envVarName);
        if (!string.IsNullOrEmpty(envValue) && Path.IsPathRooted(envValue))
            return envValue;

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(userProfile)
            ? null
            : Path.Combine(userProfile, fallbackRelativePath);
    }
}
