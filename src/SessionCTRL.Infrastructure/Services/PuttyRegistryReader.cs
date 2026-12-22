using Microsoft.Win32;
using SessionCTRL.Core.ImportExport;

namespace SessionCTRL.Infrastructure.Services;

/// <summary>Reads saved sessions from PuTTY's registry keys (HKCU\Software\SimonTatham\PuTTY\Sessions).</summary>
public static class PuttyRegistryReader
{
    private const string SessionsPath = @"Software\SimonTatham\PuTTY\Sessions";
    private static readonly string[] ValueNames = { "HostName", "PortNumber", "UserName", "Protocol", "PublicKeyFile" };

    public static IReadOnlyList<PuttyRegistryEntry> Read(out IReadOnlyList<string> warnings)
    {
        var list = new List<PuttyRegistryEntry>();
        var notes = new List<string>();
        warnings = notes;
        if (!OperatingSystem.IsWindows()) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
                using var sessions = baseKey.OpenSubKey(SessionsPath);
                if (sessions == null) continue;
                foreach (var rawName in sessions.GetSubKeyNames())
                {
                    if (!seen.Add(rawName)) continue;
                    try
                    {
                        using var key = sessions.OpenSubKey(rawName);
                        if (key == null) continue;
                        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var valueName in ValueNames)
                        {
                            var value = key.GetValue(valueName);
                            if (value == null) continue;
                            values[valueName] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        }
                        list.Add(new PuttyRegistryEntry(rawName, values));
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                    {
                        notes.Add($"Could not read PuTTY session “{rawName}”: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                notes.Add($"Could not read PuTTY sessions from the registry: {ex.Message}");
            }
        }
        return list;
    }
}
