using MoonTTS.Domain.Common;
using MoonTTS.Domain.Interfaces;

namespace MoonTTS.Tests.Fakes;

/* File Structure:
        - TestPathProvider (Class)
            - RootDirectory
            - FailureMessage
            - TestPathProvider()
            - GetConfigDirectory() : Result<string>
            - GetLogsDirectory() : Result<string>
            - GetModelsDirectory() : Result<string>
            - GetEnginesDirectory() : Result<string>
            - GetHistoryDirectory() : Result<string>
            - GetProfilesDirectory() : Result<string>
            - GetLocalesDirectory() : Result<string>
            - Resolve(params string[] segments) : Result<string>
            - Dispose() : void
*/

/* IPathProvider fake rooted in a unique temp folder; setting FailureMessage makes every method fail */
public sealed class TestPathProvider : IPathProvider, IDisposable
{
    /* Unique temp folder that owns every path returned by this provider */
    public string RootDirectory { get; }

    /* When non-null every directory method returns a failure with this message */
    public string? FailureMessage { get; set; }

    /* Creates the unique root folder */
    public TestPathProvider()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), $"moontts-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootDirectory);
    }

    /* Resolves Root/config */
    public Result<string> GetConfigDirectory() => Resolve("config");

    /* Resolves Root/config/logs */
    public Result<string> GetLogsDirectory() => Resolve("config", "logs");

    /* Resolves Root/data/models */
    public Result<string> GetModelsDirectory() => Resolve("data", "models");

    /* Resolves Root/data/engines */
    public Result<string> GetEnginesDirectory() => Resolve("data", "engines");

    /* Resolves Root/config/audio/history */
    public Result<string> GetHistoryDirectory() => Resolve("config", "audio", "history");

    /* Resolves Root/config/audio/profiles */
    public Result<string> GetProfilesDirectory() => Resolve("config", "audio", "profiles");

    /* Resolves Root/config/locales */
    public Result<string> GetLocalesDirectory() => Resolve("config", "locales");

    /* Combines the root with the given segments or returns the configured failure */
    private Result<string> Resolve(params string[] segments)
    {
        if (FailureMessage != null)
            return Result<string>.Failure(FailureMessage);

        string path = RootDirectory;
        foreach (string segment in segments)
            path = Path.Combine(path, segment);

        return Result<string>.Success(path);
    }

    /* Best-effort deletes the temp root */
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootDirectory))
                Directory.Delete(RootDirectory, recursive: true);
        }
        catch
        {
            /* Temp cleanup failures never fail a test */
        }
    }
}
