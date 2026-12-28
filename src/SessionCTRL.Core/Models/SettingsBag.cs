using System.Reflection;

namespace SessionCTRL.Core.Models;

[AttributeUsage(AttributeTargets.Property)]
public sealed class SettingAttribute : Attribute
{
    public SettingAttribute(string category, string label, string description)
    {
        Category = category;
        Label = label;
        Description = description;
    }

    public string Category { get; }
    public string Label { get; }
    public string Description { get; }
    /// <summary>Which protocols the setting applies to (null = all).</summary>
    public ConnectionProtocol[]? Protocols { get; init; }
    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    /// <summary>Settings that are sensitive by nature (e.g. agent forwarding) get an explicit warning.</summary>
    public string? Warning { get; init; }
}

public enum SshAuthPreference { Auto, Password, PublicKey, Agent }
public enum ProxyKind { None, Http, Socks4, Socks5 }
public enum RdpDisplayMode { FitToTab, FullScreen, Fixed }
public enum RdpColorDepth { Bpp15 = 15, Bpp16 = 16, Bpp24 = 24, Bpp32 = 32 }
public enum RdpQuality { AutoDetect, Lan, Broadband, Modem }
public enum RdpAudioMode { PlayOnThisComputer, PlayOnRemote, DoNotPlay }
public enum RdpCertificatePolicy { WarnAndAsk, Block }
public enum RdpGatewayMode { Off, Always, Detect }
public enum TerminalCursorStyle { Block, Bar, Underline }
public enum Osc52Policy { Off, Ask, Allow }

/// <summary>
/// Inheritable connection settings. Every property is nullable: null means "inherit from the parent
/// folder, and ultimately from the global defaults". The global defaults instance has every value set.
/// </summary>
public sealed class SettingsBag
{
    // ---- Identity ----
    [Setting("Connection", "Username", "User name sent to the server. Overrides the credential profile's user name when set.")]
    public string? Username { get; set; }

    [Setting("Connection", "Credential profile", "Reusable credential used to authenticate. Change the profile once to update every session that uses it.")]
    public Guid? CredentialId { get; set; }

    [Setting("Connection", "Connect timeout (s)", "How long to wait for the server before failing.", Min = 2, Max = 300)]
    public int? ConnectTimeoutSeconds { get; set; }

    [Setting("Connection", "Reconnect automatically", "Retry with increasing delay when an established connection drops unexpectedly.")]
    public bool? AutoReconnect { get; set; }

    // ---- SSH ----
    [Setting("SSH", "Authentication preference", "Which method is tried first when the credential allows several.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public SshAuthPreference? SshAuth { get; set; }

    [Setting("SSH", "Keepalive interval (s)", "Send keepalive messages so idle connections are not dropped. 0 disables.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp }, Min = 0, Max = 3600)]
    public int? KeepAliveSeconds { get; set; }

    [Setting("SSH", "Terminal type (TERM)", "Terminal type announced to the server.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public string? TerminalType { get; set; }

    [Setting("SSH", "Startup command", "Command sent to the shell right after login. Supports snippet variables such as {host} and {user}.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public string? StartupCommand { get; set; }

    [Setting("SSH", "Environment variables", "NAME=value pairs separated by semicolons. Exported in the remote shell after login (POSIX shells).", Protocols = new[] { ConnectionProtocol.Ssh })]
    public string? EnvironmentVariables { get; set; }

    [Setting("SSH", "Jump host", "Connect through another saved SSH session (ProxyJump).", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public Guid? JumpHostSessionId { get; set; }

    [Setting("SSH", "Proxy type", "Reach the server through an HTTP CONNECT or SOCKS proxy.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public ProxyKind? ProxyType { get; set; }

    [Setting("SSH", "Proxy host", "Proxy server host name.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public string? ProxyHost { get; set; }

    [Setting("SSH", "Proxy port", "Proxy server port.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp }, Min = 1, Max = 65535)]
    public int? ProxyPort { get; set; }

    [Setting("SSH", "Proxy credential", "Credential profile used to authenticate with the proxy.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public Guid? ProxyCredentialId { get; set; }

    [Setting("SSH", "Session logging", "Write terminal output to a log file. Passwords typed at prompts and common secret patterns are redacted.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public bool? SessionLogging { get; set; }

    [Setting("SSH", "File transfer protocol", "SFTP is recommended. SCP is a legacy fallback for servers without the SFTP subsystem.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public FileTransferProtocol? TransferProtocol { get; set; }

    [Setting("SSH", "Initial remote folder", "Remote folder opened in the file browser. Empty uses the home folder.", Protocols = new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Sftp })]
    public string? InitialRemotePath { get; set; }

    // ---- Terminal appearance ----
    [Setting("Terminal", "Font family", "Monospace font used in terminals.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public string? TerminalFontFamily { get; set; }

    [Setting("Terminal", "Font size", "Terminal font size in points.", Protocols = new[] { ConnectionProtocol.Ssh }, Min = 6, Max = 48)]
    public double? TerminalFontSize { get; set; }

    [Setting("Terminal", "Color scheme", "Terminal color scheme.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public string? TerminalScheme { get; set; }

    [Setting("Terminal", "Scrollback lines", "Number of lines kept in the scrollback buffer.", Protocols = new[] { ConnectionProtocol.Ssh }, Min = 100, Max = 200000)]
    public int? ScrollbackLines { get; set; }

    [Setting("Terminal", "Cursor style", "Shape of the terminal cursor.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public TerminalCursorStyle? CursorStyle { get; set; }

    [Setting("Terminal", "Copy on select", "Copy selected text to the clipboard automatically.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public bool? CopyOnSelect { get; set; }

    [Setting("Terminal", "Remote clipboard (OSC 52)", "Let remote programs put text on your clipboard with the OSC 52 escape sequence. Ask confirms every request; Allow copies immediately; Off ignores remote clipboard requests. Remote programs can never read your clipboard.", Protocols = new[] { ConnectionProtocol.Ssh })]
    public Osc52Policy? Osc52Clipboard { get; set; }

    // ---- RDP ----
    [Setting("RDP", "RDP credential profile", "Credential profile used for Remote Desktop (RDP) sign-in only. When set it replaces the general Credential profile for RDP sessions; leave it as None to use the general credential profile. SSH and SFTP sessions are not affected.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public Guid? RdpCredentialId { get; set; }

    [Setting("RDP", "Domain", "Windows domain for the user account.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public string? Domain { get; set; }

    [Setting("RDP", "Display mode", "Fit the remote desktop to the tab, start full screen, or use a fixed resolution.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpDisplayMode? RdpDisplay { get; set; }

    [Setting("RDP", "Fixed width", "Desktop width when the display mode is Fixed.", Protocols = new[] { ConnectionProtocol.Rdp }, Min = 640, Max = 8192)]
    public int? RdpWidth { get; set; }

    [Setting("RDP", "Fixed height", "Desktop height when the display mode is Fixed.", Protocols = new[] { ConnectionProtocol.Rdp }, Min = 480, Max = 8192)]
    public int? RdpHeight { get; set; }

    [Setting("RDP", "Smart sizing", "Scale the remote desktop to the tab instead of showing scroll bars.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RdpSmartSizing { get; set; }

    [Setting("RDP", "Resize session with tab", "Ask the server to change resolution when the tab is resized (Windows 8.1 / Server 2012 R2 and later).", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RdpDynamicResize { get; set; }

    [Setting("RDP", "Color depth", "Remote color depth in bits per pixel.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpColorDepth? RdpColorDepth { get; set; }

    [Setting("RDP", "Connection quality", "Visual quality profile. Auto-detect adapts to the network.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpQuality? RdpQuality { get; set; }

    [Setting("RDP", "Use all monitors", "Open in the external Remote Desktop client with true multi-monitor RDP (use multimon). To span SessionCTRL's own full screen across every display instead, use the two-screen button in the RDP tab toolbar.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RdpMultiMonitor { get; set; }

    [Setting("RDP", "Open on all displays (extended)", "Start this session in two-screen extended mode: every connected display becomes its own remote monitor. Needs two or more displays; with one display the Display mode setting is used. Using the two-screen button remembers the choice for this session.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RdpExtendedAllDisplays { get; set; }

    [Setting("RDP redirection", "Clipboard", "Share the clipboard with the remote computer.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RedirectClipboard { get; set; }

    [Setting("RDP redirection", "Audio playback", "Where remote audio is played.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpAudioMode? RedirectAudio { get; set; }

    [Setting("RDP redirection", "Microphone", "Let the remote computer record from your microphone.", Protocols = new[] { ConnectionProtocol.Rdp }, Warning = "The remote computer can record audio while connected.")]
    public bool? RedirectMicrophone { get; set; }

    [Setting("RDP redirection", "Local drives", "Make your local drives available to the remote computer.", Protocols = new[] { ConnectionProtocol.Rdp }, Warning = "The remote computer can read and write your local files.")]
    public bool? RedirectDrives { get; set; }

    [Setting("RDP redirection", "Printers", "Make your printers available to the remote computer.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RedirectPrinters { get; set; }

    [Setting("RDP redirection", "Smart cards", "Use local smart cards in the remote session.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public bool? RedirectSmartCards { get; set; }

    [Setting("RDP gateway", "Gateway usage", "Route the connection through a Remote Desktop Gateway.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpGatewayMode? GatewayMode { get; set; }

    [Setting("RDP gateway", "Gateway host", "RD Gateway server name.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public string? GatewayHost { get; set; }

    [Setting("RDP gateway", "Gateway credential", "Credential profile for the gateway. Leave empty to reuse the session credential.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public Guid? GatewayCredentialId { get; set; }

    [Setting("RDP", "Server certificate", "What to do when the server identity cannot be verified.", Protocols = new[] { ConnectionProtocol.Rdp })]
    public RdpCertificatePolicy? RdpCertificatePolicy { get; set; }

    public SettingsBag Clone() => (SettingsBag)MemberwiseClone();

    /// <summary>
    /// Effective credential profile for a connection of the given protocol, after inheritance has been resolved:
    /// RDP sessions prefer <see cref="RdpCredentialId"/> when a profile is selected there, and otherwise (and for
    /// every other protocol) use the general <see cref="CredentialId"/>.
    /// </summary>
    public Guid? EffectiveCredentialId(ConnectionProtocol protocol)
        => protocol == ConnectionProtocol.Rdp && RdpCredentialId is { } rdp && rdp != Guid.Empty ? rdp : CredentialId;

    public static IReadOnlyList<PropertyInfo> Properties { get; } = typeof(SettingsBag)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<SettingAttribute>() != null)
        .ToList();

    public bool IsEmpty => Properties.All(p => p.GetValue(this) == null);

    /// <summary>The built-in baseline. Every property is non-null.</summary>
    public static SettingsBag CreateBuiltInDefaults() => new()
    {
        Username = "",
        CredentialId = null,
        ConnectTimeoutSeconds = 15,
        AutoReconnect = true,
        SshAuth = SshAuthPreference.Auto,
        KeepAliveSeconds = 30,
        TerminalType = "xterm-256color",
        StartupCommand = "",
        EnvironmentVariables = "",
        JumpHostSessionId = null,
        ProxyType = ProxyKind.None,
        ProxyHost = "",
        ProxyPort = 1080,
        ProxyCredentialId = null,
        SessionLogging = false,
        TransferProtocol = FileTransferProtocol.Sftp,
        InitialRemotePath = "",
        TerminalFontFamily = "Cascadia Mono, Consolas, monospace",
        TerminalFontSize = 13,
        TerminalScheme = "SessionCTRL Night",
        ScrollbackLines = 10000,
        CursorStyle = TerminalCursorStyle.Block,
        CopyOnSelect = false,
        Osc52Clipboard = Osc52Policy.Ask,
        RdpCredentialId = null,
        Domain = "",
        RdpDisplay = RdpDisplayMode.FitToTab,
        RdpWidth = 1920,
        RdpHeight = 1080,
        RdpSmartSizing = false,
        RdpDynamicResize = true,
        RdpColorDepth = Models.RdpColorDepth.Bpp32,
        RdpQuality = Models.RdpQuality.AutoDetect,
        RdpMultiMonitor = false,
        RdpExtendedAllDisplays = false,
        RedirectClipboard = true,
        RedirectAudio = RdpAudioMode.PlayOnThisComputer,
        RedirectMicrophone = false,
        RedirectDrives = false,
        RedirectPrinters = false,
        RedirectSmartCards = false,
        GatewayMode = RdpGatewayMode.Off,
        GatewayHost = "",
        GatewayCredentialId = null,
        RdpCertificatePolicy = Models.RdpCertificatePolicy.WarnAndAsk,
    };
}
