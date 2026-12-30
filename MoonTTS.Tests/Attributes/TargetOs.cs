namespace MoonTTS.Tests.Attributes;

/* File Structure:
        - TargetOs (Enum)
        - OsPlatformCheck
            - IsSupported(TargetOs target) : bool
*/

/* Declares the host operating system required for an OS-specific test */
public enum TargetOs
{
    Linux,
    Windows,
    MacOS,
    Unix
}

/* Evaluates whether the current host OS satisfies a TargetOs requirement */
public static class OsPlatformCheck
{
    /* Returns true when the current runtime OS matches the required TargetOs */
    public static bool IsSupported(TargetOs target) => target switch
    {
        TargetOs.Linux => OperatingSystem.IsLinux(),
        TargetOs.Windows => OperatingSystem.IsWindows(),
        TargetOs.MacOS => OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst(),
        TargetOs.Unix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst(),
        _ => false
    };
}
