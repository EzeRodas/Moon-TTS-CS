using MoonTTS.Domain.Common;

namespace MoonTTS.Domain.Interfaces;

/* File Structure:
        - GetConfigDirectory() : Result<string>
        - GetLogsDirectory() : Result<string>
        - GetModelsDirectory() : Result<string>
        - GetEnginesDirectory() : Result<string>
        - GetHistoryDirectory() : Result<string>
        - GetProfilesDirectory() : Result<string>
        - GetLocalesDirectory() : Result<string>
*/

/* Contract for resolving platform-specific application directories dynamically without caching paths */
public interface IPathProvider
{
    /* Resolves the root configuration directory for the current platform */
    Result<string> GetConfigDirectory();

    /* Resolves the directory used for diagnostic log files */
    Result<string> GetLogsDirectory();

    /* Resolves the default directory where downloaded TTS model weights are stored */
    Result<string> GetModelsDirectory();

    /* Resolves the directory where out-of-process TTS engine folders are installed */
    Result<string> GetEnginesDirectory();

    /* Resolves the directory where recorded speech history metadata and WAV files are stored */
    Result<string> GetHistoryDirectory();

    /* Resolves the directory where hotkey profiles and their audio files are stored */
    Result<string> GetProfilesDirectory();

    /* Resolves the directory where user-provided custom localization files are stored */
    Result<string> GetLocalesDirectory();
}
