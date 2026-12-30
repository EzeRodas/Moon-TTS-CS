using MoonTTS.Domain.Entities;

namespace MoonTTS.CLI.Commands.Output;

/* Helper to get device by ID, name, or sub name */

internal static class DeviceFinder
{
    /* Finds an audio device matching the query by ID, exact name, or name substring */
    public static AudioDeviceInfo? FindDevice(List<AudioDeviceInfo> devices, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        var byId = devices.FirstOrDefault(
            d => 
                string.Equals(
                    d.DeviceId, 
                    query, 
                    StringComparison.OrdinalIgnoreCase));
        if (byId != null) return byId;
        
        var byExactName = devices.FirstOrDefault(
            d => 
                string.Equals(
                    d.DeviceName, 
                    query, 
                    StringComparison.OrdinalIgnoreCase));  
        if  (byExactName != null) return byExactName;

        var bySubName = devices.FirstOrDefault(d =>
            d.DeviceName.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (bySubName != null) return bySubName;
        return null;
    }
}