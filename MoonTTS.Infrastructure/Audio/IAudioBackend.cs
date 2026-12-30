using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;
using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - GetAvailableDevices() : Result<List<AudioDeviceInfo>>
        - OpenSinkSession(string? targetSinkId, AudioFormat format) : Result<IAudioSinkSession>
        - Dispose() : void
*/

/* Cross-platform port abstraction providing audio device discovery and streaming sink session creation */
public interface IAudioBackend : IDisposable
{
    /* Enumerates available output devices for the current OS audio subsystem */
    Result<List<AudioDeviceInfo>> GetAvailableDevices();

    /* Opens a streaming audio sink session for the target device ID (null or "-1" for system default) */
    Result<IAudioSinkSession> OpenSinkSession(string? targetSinkId, AudioFormat format);

    /* Releases any backend-level native resources (no-op by default) */
    void IDisposable.Dispose()
    {
    }
}
