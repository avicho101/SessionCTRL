namespace SessionCTRL.Core.Models;

/// <summary>Device type shown next to a session in the library. Auto follows the detected SSH banner (RDP sessions are Windows).</summary>
public enum SessionDeviceKind
{
    Auto = 0,
    None = 1,
    CiscoRouter = 2,
    CiscoSwitch = 3,
    Windows = 4,
    Linux = 5,
}

/// <summary>Device / operating system cached from a live SSH connection.</summary>
public enum DetectedDeviceKind
{
    None = 0,
    Cisco = 1,
    Windows = 2,
    Linux = 3,
}

/// <summary>The resolved badge for a session row: a manual choice or what Auto-detect found.</summary>
public enum DeviceBadgeKind
{
    None = 0,
    Cisco = 1,
    CiscoRouter = 2,
    CiscoSwitch = 3,
    Windows = 4,
    Linux = 5,
}

/// <summary>
/// Recognizes the remote machine from what it tells us while connecting. Cisco IOS / IOS-XE / ASA
/// devices advertise themselves in the SSH server banner (for example <c>SSH-2.0-Cisco-1.25</c>),
/// Windows OpenSSH servers say <c>OpenSSH_for_Windows</c> / <c>Win32-OpenSSH</c>, and Linux servers
/// normally run OpenSSH with a distribution comment such as <c>Ubuntu-3ubuntu13.5</c> or
/// <c>Debian-5+deb11u3</c> (a plain OpenSSH banner with no Unix/BSD marker is treated as Linux).
/// Remote Desktop sessions are Windows machines. The manual choice in the session editor overrides
/// (or hides) the detection.
/// </summary>
public static class DeviceIdentification
{
    private static readonly HashSet<string> WindowsTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "win32", "win64", "microsoft", "msft",
    };

    private static readonly HashSet<string> LinuxTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "linux", "ubuntu", "debian", "fedora", "centos", "rhel", "redhat", "rocky", "almalinux", "alma",
        "suse", "opensuse", "sles", "arch", "archlinux", "alpine", "gentoo", "kali", "mint", "linuxmint",
        "raspbian", "raspberry", "oracle", "amzn", "amazon", "photon", "manjaro", "nixos", "slackware",
        "devuan", "voidlinux", "zorin", "elementary", "elementaryos", "gnu",
    };

    private static readonly HashSet<string> UnixNonLinuxTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "freebsd", "openbsd", "netbsd", "dragonfly", "bsd", "darwin", "macos", "osx", "apple",
        "solaris", "sunos", "illumos", "aix", "hpux", "android",
    };

    private static readonly char[] TokenSeparators =
    {
        '-', '_', '.', ' ', '\t', ',', ';', '/', '\\', '(', ')', '[', ']', ':', '+', '~', '@', '"', '\'',
    };

    public static DetectedDeviceKind FromSshBanner(string? serverVersion)
    {
        var banner = serverVersion?.Trim();
        if (string.IsNullOrEmpty(banner) || !banner.StartsWith("SSH-", StringComparison.OrdinalIgnoreCase))
            return DetectedDeviceKind.None;

        // An SSH identification line is "SSH-protocol-softwareversion [comments]". Only the software
        // token can name Cisco (so a comment such as "(Cisco-like comment)" is ignored).
        var firstSpace = banner.IndexOfAny(new[] { ' ', '\t' });
        var identification = firstSpace >= 0 ? banner[..firstSpace] : banner;
        var comment = firstSpace >= 0 ? banner[(firstSpace + 1)..] : "";
        var protocolDash = identification.IndexOf('-', 4);
        if (protocolDash < 0 || protocolDash + 1 >= identification.Length) return DetectedDeviceKind.None;

        var software = identification[(protocolDash + 1)..];
        var softwareTokens = SplitTokens(software);
        var allTokens = softwareTokens.Concat(SplitTokens(comment)).ToArray();

        if (softwareTokens.Any(t => t.Equals("cisco", StringComparison.OrdinalIgnoreCase)))
            return DetectedDeviceKind.Cisco;

        if (allTokens.Any(WindowsTokens.Contains))
            return DetectedDeviceKind.Windows;

        if (allTokens.Any(LinuxTokens.Contains))
            return DetectedDeviceKind.Linux;

        // Generic OpenSSH / Dropbear servers without any OS comment are overwhelmingly Linux.
        // BSD, macOS and Solaris markers keep those systems from being labelled Linux.
        var genericOpenSsh = softwareTokens.Any(t =>
            t.StartsWith("openssh", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("dropbear", StringComparison.OrdinalIgnoreCase));
        if (genericOpenSsh && !allTokens.Any(UnixNonLinuxTokens.Contains))
            return DetectedDeviceKind.Linux;

        return DetectedDeviceKind.None;
    }

    private static string[] SplitTokens(string text) => text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Resolves the badge shown on a session row. Manual choices override Auto; RDP Auto is Windows.</summary>
    public static DeviceBadgeKind Resolve(SessionDeviceKind setting, DetectedDeviceKind detected, ConnectionProtocol protocol) => setting switch
    {
        SessionDeviceKind.None => DeviceBadgeKind.None,
        SessionDeviceKind.CiscoRouter => DeviceBadgeKind.CiscoRouter,
        SessionDeviceKind.CiscoSwitch => DeviceBadgeKind.CiscoSwitch,
        SessionDeviceKind.Windows => DeviceBadgeKind.Windows,
        SessionDeviceKind.Linux => DeviceBadgeKind.Linux,
        SessionDeviceKind.Auto when protocol == ConnectionProtocol.Rdp => DeviceBadgeKind.Windows,
        SessionDeviceKind.Auto => detected switch
        {
            DetectedDeviceKind.Cisco => DeviceBadgeKind.Cisco,
            DetectedDeviceKind.Windows => DeviceBadgeKind.Windows,
            DetectedDeviceKind.Linux => DeviceBadgeKind.Linux,
            _ => DeviceBadgeKind.None,
        },
        _ => DeviceBadgeKind.None,
    };

    public static bool IsCisco(SessionDeviceKind setting, DetectedDeviceKind detected)
        => Resolve(setting, detected, ConnectionProtocol.Ssh) is DeviceBadgeKind.Cisco or DeviceBadgeKind.CiscoRouter or DeviceBadgeKind.CiscoSwitch;

    /// <summary>Resource key of the icon shown in the Sessions panel, or null when there is no badge.</summary>
    public static string? IconKey(SessionDeviceKind setting, DetectedDeviceKind detected, ConnectionProtocol protocol)
        => IconKey(Resolve(setting, detected, protocol));

    public static string? IconKey(DeviceBadgeKind badge) => badge switch
    {
        DeviceBadgeKind.Cisco or DeviceBadgeKind.CiscoRouter or DeviceBadgeKind.CiscoSwitch => "Icon.Cisco",
        DeviceBadgeKind.Windows => "Icon.Windows",
        DeviceBadgeKind.Linux => "Icon.Linux",
        _ => null,
    };

    /// <summary>Palette resource key for the badge: blue for Windows, amber for Linux, accent for Cisco.</summary>
    public static string BrushKey(SessionDeviceKind setting, DetectedDeviceKind detected, ConnectionProtocol protocol)
        => BrushKey(Resolve(setting, detected, protocol));

    public static string BrushKey(DeviceBadgeKind badge) => badge switch
    {
        DeviceBadgeKind.Windows => "Brush.Protocol.Rdp",
        DeviceBadgeKind.Linux => "Brush.Protocol.Sftp",
        _ => "Brush.Accent",
    };

    public static string Label(SessionDeviceKind setting, DetectedDeviceKind detected)
        => Label(setting, detected, ConnectionProtocol.Ssh);

    public static string Label(SessionDeviceKind setting, DetectedDeviceKind detected, ConnectionProtocol protocol)
        => Resolve(setting, detected, protocol) switch
        {
            DeviceBadgeKind.CiscoRouter => "Cisco router (set in the session editor)",
            DeviceBadgeKind.CiscoSwitch => "Cisco switch (set in the session editor)",
            DeviceBadgeKind.Cisco => "Cisco router / switch (detected from SSH banner)",
            DeviceBadgeKind.Windows when setting == SessionDeviceKind.Windows => "Windows machine (set in the session editor)",
            DeviceBadgeKind.Windows when detected == DetectedDeviceKind.Windows => "Windows machine (detected from SSH banner)",
            DeviceBadgeKind.Windows => "Windows machine (Remote Desktop session)",
            DeviceBadgeKind.Linux when setting == SessionDeviceKind.Linux => "Linux machine (set in the session editor)",
            DeviceBadgeKind.Linux => "Linux machine (detected from SSH banner)",
            _ => "",
        };

    /// <summary>Short device name used in the expanded session details row.</summary>
    public static string Summary(SessionDeviceKind setting, DetectedDeviceKind detected, ConnectionProtocol protocol)
        => Resolve(setting, detected, protocol) switch
        {
            DeviceBadgeKind.CiscoRouter => "Cisco router",
            DeviceBadgeKind.CiscoSwitch => "Cisco switch",
            DeviceBadgeKind.Cisco => "Cisco router / switch",
            DeviceBadgeKind.Windows => "Windows machine",
            DeviceBadgeKind.Linux => "Linux machine",
            _ => "",
        };

    /// <summary>Label for a detected device, shown in the editor under the device selector.</summary>
    public static string DetectedText(DetectedDeviceKind detected) => detected switch
    {
        DetectedDeviceKind.Cisco => "Detected Cisco network device from its SSH banner. Cisco router / switch icons are shown in the Sessions panel.",
        DetectedDeviceKind.Windows => "Detected a Windows SSH server from its banner. The Windows icon is shown in the Sessions panel.",
        DetectedDeviceKind.Linux => "Detected a Linux SSH server from its banner. The Linux icon is shown in the Sessions panel.",
        _ => "",
    };
}
