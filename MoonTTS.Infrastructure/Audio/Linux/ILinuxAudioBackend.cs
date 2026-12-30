using MoonTTS.Domain.Audio;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Entities;

namespace MoonTTS.Infrastructure.Audio.Linux;

/* File Structure:
        - ILinuxAudioBackend : IAudioBackend
*/

/* Port abstraction providing Linux audio device discovery and sink session creation */
public interface ILinuxAudioBackend : IAudioBackend
{
}
