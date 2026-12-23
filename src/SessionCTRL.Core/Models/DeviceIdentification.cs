namespace SessionCTRL.Core.Models;

/// <summary>Device type shown next to a session in the library. Auto follows the detected SSH server banner.</summary>
public enum SessionDeviceKind
{
    Auto = 0,
    None = 1,
    CiscoRouter = 2,
    CiscoSwitch = 3,
}

/// <summary>Device vendor cached from a live connection (currently only Cisco network devices).</summary>
public enum DetectedDeviceKind
{
    None = 0,
    Cisco = 1,
}

/// <summary>
/// Recognizes network devices from what they tell us while connecting. Cisco IOS / IOS-XE routers,
/// switches and adaptive security appliances advertise themselves in the SSH server banner, for example
/// <c>SSH-2.0-Cisco-1.25</c>. The manual choice in the session editor overrides (or hides) the detection.
/// </summary>
public static class DeviceIdentification
{
    public static DetectedDeviceKind FromSshBanner(string? serverVersion)
    {
        var banner = serverVersion?.Trim();
        if (string.IsNullOrEmpty(banner) || !banner.StartsWith("SSH-", StringComparison.OrdinalIgnoreCase))
            return DetectedDeviceKind.None;
        // Match the software token in "SSH-2.0-Cisco-1.25" (and Cisco IOS-XE / ASA banners), not a random comment.
        var rest = banner.Length > 8 ? banner[8..] : "";
        foreach (var token in rest.Split(new[] { '-', '_', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            if (token.Equals("cisco", StringComparison.OrdinalIgnoreCase)) return DetectedDeviceKind.Cisco;
        return DetectedDeviceKind.None;
    }

    public static bool IsCisco(SessionDeviceKind setting, DetectedDeviceKind detected) => setting switch
    {
        SessionDeviceKind.CiscoRouter or SessionDeviceKind.CiscoSwitch => true,
        SessionDeviceKind.Auto => detected == DetectedDeviceKind.Cisco,
        _ => false,
    };

    public static string Label(SessionDeviceKind setting, DetectedDeviceKind detected) => setting switch
    {
        SessionDeviceKind.CiscoRouter => "Cisco router (set in the session editor)",
        SessionDeviceKind.CiscoSwitch => "Cisco switch (set in the session editor)",
        SessionDeviceKind.Auto when detected == DetectedDeviceKind.Cisco => "Cisco router / switch (detected from SSH banner)",
        _ => "",
    };

    /// <summary>Label for a detected vendor, shown in the editor under the device selector.</summary>
    public static string DetectedText(DetectedDeviceKind detected) => detected switch
    {
        DetectedDeviceKind.Cisco => "Detected Cisco network device from its SSH banner. Cisco router / switch icons are shown in the Sessions panel.",
        _ => "",
    };
}
