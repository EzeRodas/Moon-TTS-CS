using MoonTTS.Infrastructure.Audio.Linux;

namespace MoonTTS.Infrastructure.Audio;

/* File Structure:
        - LinuxAudioPlayer(ILinuxAudioBackend? backend)
*/

/* Linux audio player delegating dual-sink orchestration to DualSinkAudioPlayer over a Linux audio backend */
public class LinuxAudioPlayer : DualSinkAudioPlayer
{
    /* Initializes the Linux audio player with the specified or default Linux audio backend */
    public LinuxAudioPlayer(ILinuxAudioBackend? backend = null)
        : base(backend ?? new LinuxAudioStreamer(), "Failed to initialize any Linux audio output stream targets.")
    {
    }
}
