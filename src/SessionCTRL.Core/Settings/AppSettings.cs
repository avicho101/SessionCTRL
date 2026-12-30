using System.Reflection;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Settings;

public enum ThemeMode { System, Light, Dark }

/// <summary>Color schemes. Standard follows <see cref="ThemeMode"/>; the others are fixed palettes, and the
/// "sidebar" ones mix a dark and a light palette (title bar, explorer and status bar vs. the workspace).</summary>
public enum AppColorScheme
{
    Standard,
    MidnightBlue,
    GraphiteEmber,
    Forest,
    Plum,
    Arctic,
    Sandstone,
    Mint,
    Pearl,
    Blossom,
    Lavender,
    Ocean,
    Sage,
    MidnightSidebarLightWorkspace,
    EmberSidebarSandWorkspace,
    DaySidebarDarkWorkspace,
    // Additional light schemes (appended so saved numeric values stay compatible).
    Sunrise,
    Rosewater,
    Glacier,
    Seafoam,
    Buttercream,
    Orchid,
    Cloud,
    Terracotta,
    Monochrome,
    Frost,
    PureWhite,
}
public enum UiDensity { Comfortable, Compact }
public enum UiFontSize { Smaller, Normal, Larger, Largest }
/// <summary>Which workspace shell is shown: the calm Simple UI or the full Advanced UI.</summary>
public enum InterfaceMode { Simple, Advanced }

public static class UiFontSizeExtensions
{
    /// <summary>Multiplier applied to every interface font size.</summary>
    public static double Scale(this UiFontSize size) => size switch
    {
        UiFontSize.Smaller => 0.90,
        UiFontSize.Larger => 1.15,
        UiFontSize.Largest => 1.30,
        _ => 1.0,
    };
}
public enum StartupBehavior { RestoreWorkspace, ShowWelcome }
public enum DoubleClickAction { Connect, Edit, OpenFiles }
public enum SessionSortMode { Manual, Name, Host, RecentlyUsed }
public enum ConflictPolicy { Ask, Overwrite, Skip, Rename, OverwriteIfNewer }
public enum HostKeyPolicy { AskOnFirstConnect, StrictKnownOnly }
public enum LogLevelSetting { Error, Warning, Information, Debug }

[AttributeUsage(AttributeTargets.Property)]
public sealed class AppSettingAttribute : Attribute
{
    public AppSettingAttribute(string category, string label, string description)
    {
        Category = category;
        Label = label;
        Description = description;
    }

    public string Category { get; }
    public string Label { get; }
    public string Description { get; }
    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    public bool RequiresRestart { get; init; }
}

/// <summary>Application-wide settings. Connection defaults live in <see cref="ConnectionDefaults"/> and are inheritable.</summary>
public sealed class AppSettings
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;

    // General
    [AppSetting("General", "On startup", "Restore the tabs that were open last time, or start with the welcome page.")]
    public StartupBehavior Startup { get; set; } = StartupBehavior.ShowWelcome;

    [AppSetting("General", "Reconnect restored tabs", "Connect restored tabs automatically. When off, they open in a disconnected state.")]
    public bool ReconnectRestoredTabs { get; set; }

    [AppSetting("General", "Confirm closing active sessions", "Ask before closing a tab or the window while connections are active.")]
    public bool ConfirmCloseActive { get; set; } = true;

    [AppSetting("General", "Notification sounds", "Play a short sound when a background session drops or reconnects, or when a long transfer finishes. Toasts are always shown.")]
    public bool NotificationSounds { get; set; } = true;

    [AppSetting("General", "Minimize to tray", "Keep SessionCTRL running in the notification area when the window is minimized.")]
    public bool MinimizeToTray { get; set; }

    [AppSetting("General", "Close to tray", "Closing the window keeps SessionCTRL running in the notification area.")]
    public bool CloseToTray { get; set; }

    [AppSetting("General", "Show tray icon", "Keep the SessionCTRL icon in the notification area. Right-click it for the quick menu: active sessions, recent sessions, TFTP start/stop, Connect to… and Disconnect all.")]
    public bool ShowTrayIcon { get; set; } = true;

    [AppSetting("General", "Stay signed in while a session is connected", "Keep this PC from locking or signing out for inactivity while at least one SessionCTRL session is connected, even when a screensaver, idle lock or domain inactivity policy would sign you out. Off by default. Resets the idle timer every 25 seconds with a tiny reversible mouse nudge; never sends keys and never touches the remote session.")]
    public bool KeepSignedInDuringSessions { get; set; }

    // Reserved for future localization; not shown in Settings because only English is shipped.
    public string Language { get; set; } = "en-US";

    // Appearance
    [AppSetting("Appearance", "Theme", "Light, dark, or follow the Windows setting.")]
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    [AppSetting("Appearance", "Color scheme", "Palette for the whole app, including the tinted session library, title bar, Start page hero and workspace. Standard uses the Theme setting; the others are fixed light, dark or mixed variants - including light Sunrise, Rosewater, Glacier, Seafoam, Buttercream, Orchid, Cloud, Terracotta, Frost and Pure White, plus dark Monochrome. An accent color set below still wins.")]
    public AppColorScheme ColorScheme { get; set; } = AppColorScheme.Standard;

    [AppSetting("Appearance", "Accent color", "Accent used for selection, focus and primary actions (#RRGGBB). Empty uses the SessionCTRL brand blue.")]
    public string AccentColor { get; set; } = "";

    [AppSetting("Appearance", "Interface mode", "Simple UI keeps only the essentials: a calm home, saved connections, quick actions and links, with one colourful button to open the full Advanced UI. Advanced UI is the complete workspace with every tool and panel.")]
    public InterfaceMode UiMode { get; set; } = InterfaceMode.Simple;

    /// <summary>Brand design generation. Settings saved before the brand redesign (missing this value = 0) are
    /// migrated once to the new Standard brand palette, the Start page as startup view, and generation 3.
    /// Generation 4 adds UiMode: fresh installations start in Simple UI, existing installations keep Advanced UI.</summary>
    public int? DesignVersion { get; set; }

    [AppSetting("Appearance", "Density", "Comfortable spacing or a compact layout that fits more sessions.")]
    public UiDensity Density { get; set; } = UiDensity.Comfortable;

    [AppSetting("Appearance", "Interface font", "Font family for the interface.")]
    public string UiFontFamily { get; set; } = "Segoe UI Variable Text, Segoe UI";

    [AppSetting("Appearance", "Font size", "Enlarge or reduce the interface font size across the window, lists, menus and editors (90% to 130%). The terminal keeps its own font size.")]
    public UiFontSize FontSize { get; set; } = UiFontSize.Normal;

    [AppSetting("Appearance", "Reduce motion", "Turn off animations. Also respects the Windows animation setting.")]
    public bool ReduceMotion { get; set; }

    // Sessions
    [AppSetting("Sessions", "Default protocol", "Protocol for new sessions and for quick-connect when none is given.")]
    public ConnectionProtocol DefaultProtocol { get; set; } = ConnectionProtocol.Ssh;

    [AppSetting("Sessions", "Double-click opens", "What double-clicking a session does.")]
    public DoubleClickAction DoubleClick { get; set; } = DoubleClickAction.Connect;

    [AppSetting("Sessions", "Sort sessions by", "Order of sessions inside folders.")]
    public SessionSortMode SortMode { get; set; } = SessionSortMode.Name;

    [AppSetting("Sessions", "Recent connections shown", "How many recent connections appear in the Recent list.", Min = 0, Max = 50)]
    public int RecentCount { get; set; } = 10;

    // Transfers
    [AppSetting("Transfers", "Concurrent transfers", "Files transferred at the same time.", Min = 1, Max = 8)]
    public int TransferConcurrency { get; set; } = 3;

    [AppSetting("Transfers", "When a file exists", "Default conflict handling for uploads and downloads.")]
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.Ask;

    [AppSetting("Transfers", "Retry attempts", "Retries for a failed transfer before it is marked failed.", Min = 0, Max = 10)]
    public int TransferRetries { get; set; } = 2;

    [AppSetting("Transfers", "Resume partial transfers", "Continue interrupted transfers from where they stopped when the server allows it.")]
    public bool ResumeTransfers { get; set; } = true;

    [AppSetting("Transfers", "Bandwidth limit (KB/s)", "Limit per transfer. 0 means unlimited.", Min = 0, Max = 10_000_000)]
    public int BandwidthLimitKBps { get; set; }

    [AppSetting("Transfers", "Preserve timestamps", "Copy the modification time to the destination file.")]
    public bool PreserveTimestamps { get; set; } = true;

    [AppSetting("Transfers", "Verify transfers (SHA-256)", "After every upload or download, compare the SHA-256 checksum of the source and destination and flag mismatches as failed transfers. Also used by drag & drop uploads, the remote editor and folder sync.")]
    public bool VerifyTransferChecksum { get; set; } = true;

    [AppSetting("Transfers", "Transfer history kept (days)", "Completed transfers older than this are removed from history.", Min = 1, Max = 3650)]
    public int TransferHistoryDays { get; set; } = 30;

    // Terminal behaviour
    [AppSetting("Terminal", "Warn on multi-line paste", "Ask before pasting text that contains line breaks into a terminal.")]
    public bool WarnMultilinePaste { get; set; } = true;

    [AppSetting("Terminal", "Middle-click pastes", "Paste the clipboard when middle-clicking inside a terminal pane (X11-style). Off by default so a stray click never pastes.")]
    public bool MiddleClickPaste { get; set; }

    [AppSetting("Terminal", "Log retention (days)", "Session logs older than this are deleted.", Min = 1, Max = 3650)]
    public int SessionLogRetentionDays { get; set; } = 14;

    [AppSetting("Terminal", "Max log size (MB)", "Maximum total size of session logs. Oldest are deleted first.", Min = 1, Max = 10_000)]
    public int SessionLogMaxMb { get; set; } = 200;

    [AppSetting("Terminal", "Keep Cisco sessions alive (prevent idle timeout)", "While connected to a Cisco IOS / IOS-XE device (detected from the SSH banner or set as Cisco router/switch), send a harmless space + backspace every 30 seconds so the device's exec-timeout does not sign the session out. Turn off to let the device idle timer disconnect as configured.")]
    public bool KeepCiscoSessionsAlive { get; set; } = true;

    // Security
    [AppSetting("Security & Privacy", "Host key policy", "Ask to trust unknown SSH hosts, or only allow hosts already in Known hosts. Changed keys are always blocked.")]
    public HostKeyPolicy HostKeyPolicy { get; set; } = HostKeyPolicy.AskOnFirstConnect;

    [AppSetting("Security & Privacy", "Lock after idle (minutes)", "Lock SessionCTRL after this many idle minutes. 0 turns the idle lock off.", Min = 0, Max = 1440)]
    public int LockAfterIdleMinutes { get; set; }

    [AppSetting("Security & Privacy", "Lock when Windows resumes or unlocks", "Require verification after sleep, or after the Windows session is locked.")]
    public bool LockOnResume { get; set; }

    [AppSetting("Security & Privacy", "Activity history kept (days)", "Connection and transfer audit entries older than this are deleted.", Min = 1, Max = 3650)]
    public int AuditRetentionDays { get; set; } = 90;

    // Not user-configurable: logs are always redacted. Kept so older settings files still load.
    public bool RedactLogs { get; set; } = true;

    [AppSetting("Security & Privacy", "Remember passwords entered at connect", "Offer to save a password typed into a connect prompt into the vault.")]
    public bool OfferSavePromptedPasswords { get; set; } = true;

    // TFTP server
    [AppSetting("TFTP server", "Server folder", "Folder served to TFTP clients. Empty uses a “TFTP” folder in your user profile.")]
    public string TftpRootFolder { get; set; } = "";

    [AppSetting("TFTP server", "Listen address", "IPv4 address to listen on. 0.0.0.0 listens on every network adapter.")]
    public string TftpBindAddress { get; set; } = "0.0.0.0";

    [AppSetting("TFTP server", "UDP port", "Standard TFTP uses port 69.", Min = 1, Max = 65535)]
    public int TftpPort { get; set; } = 69;

    [AppSetting("TFTP server", "Allow uploads", "Let clients write files into the server folder. TFTP has no passwords, so only turn this on for trusted networks.")]
    public bool TftpAllowUploads { get; set; }

    [AppSetting("TFTP server", "Allow overwriting", "Uploads may replace existing files. When off, uploading a name that exists is refused.")]
    public bool TftpAllowOverwrite { get; set; }

    [AppSetting("TFTP server", "Start with SessionCTRL", "Start the TFTP server automatically when SessionCTRL starts.")]
    public bool TftpAutoStart { get; set; }

    // Archive manager
    [AppSetting("Archives", "Default archive format", "Format preselected when creating a new archive: 7z, zip, tar, tar.gz, tar.bz2 or gz.")]
    public string ArchiveDefaultFormat { get; set; } = "zip";

    [AppSetting("Archives", "Default compression level", "0 stores files without compression; 9 is the maximum compression. Used for 7z, ZIP, TAR.GZ and GZ archives.", Min = 0, Max = 9)]
    public int ArchiveCompressionLevel { get; set; } = 5;

    [AppSetting("Archives", "Default split volume size (MB)", "Pre-fills the Create archive dialog to split new archives into volumes of this size (0 keeps a single file). Each archive can still be changed individually.", Min = 0, Max = 1000000)]
    public int ArchiveVolumeSizeMb { get; set; }

    [AppSetting("Archives", "File Explorer right-click menu", "On by default. Adds “Add to archive with SessionCTRL…” for files and folders and Open / Extract verbs for archives to the File Explorer right-click menu (for this Windows user, no administrator rights). Turn it off to remove them again.")]
    public bool ArchiveExplorerIntegration { get; set; } = true;

    // Advanced
    [AppSetting("Advanced", "Log level", "Detail written to the application log.")]
    public LogLevelSetting LogLevel { get; set; } = LogLevelSetting.Information;

    /// <summary>Connection defaults inherited by every folder and session.</summary>
    public SettingsBag ConnectionDefaults { get; set; } = SettingsBag.CreateBuiltInDefaults();

    /// <summary>Custom shortcut overrides: command id → gesture text (e.g. "Ctrl+Shift+K").</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new();

    public static IReadOnlyList<PropertyInfo> Properties { get; } = typeof(AppSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetCustomAttribute<AppSettingAttribute>() != null)
        .ToList();

    /// <summary>Repairs out-of-range values and missing defaults (e.g. after loading a damaged or older file).</summary>
    public AppSettings Normalize()
    {
        var defaults = new AppSettings();
        foreach (var p in Properties)
        {
            var attr = p.GetCustomAttribute<AppSettingAttribute>()!;
            var value = p.GetValue(this);
            if (value == null) { p.SetValue(this, p.GetValue(defaults)); continue; }
            if (p.PropertyType.IsEnum && !Enum.IsDefined(p.PropertyType, value)) { p.SetValue(this, p.GetValue(defaults)); continue; }
            if (p.PropertyType == typeof(int) && (!double.IsNaN(attr.Min) || !double.IsNaN(attr.Max)))
            {
                var v = (int)value;
                if (!double.IsNaN(attr.Min) && v < attr.Min) p.SetValue(this, (int)attr.Min);
                if (!double.IsNaN(attr.Max) && v > attr.Max) p.SetValue(this, (int)attr.Max);
            }
        }
        ConnectionDefaults ??= SettingsBag.CreateBuiltInDefaults();
        var builtIn = SettingsBag.CreateBuiltInDefaults();
        foreach (var p in SettingsBag.Properties)
        {
            if (p.GetValue(ConnectionDefaults) == null && p.PropertyType != typeof(Guid?))
                p.SetValue(ConnectionDefaults, p.GetValue(builtIn));
        }
        Shortcuts ??= new();
        Language ??= "en-US";
        Version = CurrentVersion;
        return this;
    }
}
