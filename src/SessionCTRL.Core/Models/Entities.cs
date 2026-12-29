using System.Text.Json.Serialization;

namespace SessionCTRL.Core.Models;

public enum ConnectionProtocol
{
    Ssh = 0,
    Rdp = 1,
    Sftp = 2,
}

public enum FileTransferProtocol
{
    Sftp = 0,
    Scp = 1,
}

/// <summary>A folder in the session explorer. Folders can nest and carry default settings for their children.</summary>
public sealed class Folder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "New folder";
    public int SortOrder { get; set; }
    public bool IsExpanded { get; set; } = true;
    public SettingsBag Defaults { get; set; } = new();
    public string? Notes { get; set; }

    public Folder Clone() => new()
    {
        Id = Id, ParentId = ParentId, Name = Name, SortOrder = SortOrder, IsExpanded = IsExpanded,
        Defaults = Defaults.Clone(), Notes = Notes,
    };
}

public enum PortForwardKind
{
    Local = 0,
    Remote = 1,
    Dynamic = 2,
}

public sealed class PortForwardRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PortForwardKind Kind { get; set; }
    public string BindHost { get; set; } = "127.0.0.1";
    public int BindPort { get; set; }
    public string? TargetHost { get; set; }
    public int TargetPort { get; set; }
    public bool AutoStart { get; set; }
    public string? Description { get; set; }

    public PortForwardRule Clone() => (PortForwardRule)MemberwiseClone();

    [JsonIgnore] public string Summary => Describe();

    public string Describe() => Kind switch
    {
        PortForwardKind.Local => $"L {BindHost}:{BindPort} → {TargetHost}:{TargetPort}",
        PortForwardKind.Remote => $"R {BindHost}:{BindPort} → {TargetHost}:{TargetPort}",
        _ => $"D SOCKS {BindHost}:{BindPort}",
    };
}

/// <summary>A saved connection. Secrets are never stored here—only references to credential profiles.</summary>
public sealed class Session
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? FolderId { get; set; }
    public string Name { get; set; } = "";
    public ConnectionProtocol Protocol { get; set; } = ConnectionProtocol.Ssh;
    public string Host { get; set; } = "";
    public int? Port { get; set; }
    /// <summary>Optional network card MAC address used by Wake-on-LAN ("Wake PC").</summary>
    public string? MacAddress { get; set; }
    /// <summary>Device type shown in the Sessions panel; Auto uses the SSH banner detection (and marks RDP as Windows).</summary>
    public SessionDeviceKind DeviceKind { get; set; }
    /// <summary>Device / OS detected automatically from the last successful SSH connection.</summary>
    public DetectedDeviceKind DetectedDevice { get; set; }
    public List<string> Tags { get; set; } = new();
    public bool IsFavorite { get; set; }
    public bool IsTemplate { get; set; }
    public string? Notes { get; set; }
    public string? ColorTag { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedUtc { get; set; }
    public int ConnectCount { get; set; }
    public SettingsBag Settings { get; set; } = new();
    public List<PortForwardRule> PortForwards { get; set; } = new();

    public int EffectivePort => Port ?? DefaultPort(Protocol);

    public static int DefaultPort(ConnectionProtocol protocol) => protocol == ConnectionProtocol.Rdp ? 3389 : 22;

    public Session Clone() => new()
    {
        Id = Id, FolderId = FolderId, Name = Name, Protocol = Protocol, Host = Host, Port = Port, MacAddress = MacAddress,
        DeviceKind = DeviceKind, DetectedDevice = DetectedDevice,
        Tags = new List<string>(Tags), IsFavorite = IsFavorite, IsTemplate = IsTemplate, Notes = Notes,
        ColorTag = ColorTag, SortOrder = SortOrder, CreatedUtc = CreatedUtc, LastConnectedUtc = LastConnectedUtc,
        ConnectCount = ConnectCount, Settings = Settings.Clone(),
        PortForwards = PortForwards.Select(p => p.Clone()).ToList(),
    };

    /// <summary>Creates a copy with a new identity (used by Duplicate and templates).</summary>
    public Session Duplicate(string? newName = null)
    {
        var copy = Clone();
        copy.Id = Guid.NewGuid();
        copy.Name = newName ?? Name + " (copy)";
        copy.CreatedUtc = DateTimeOffset.UtcNow;
        copy.LastConnectedUtc = null;
        copy.ConnectCount = 0;
        copy.IsTemplate = false;
        foreach (var pf in copy.PortForwards) pf.Id = Guid.NewGuid();
        return copy;
    }
}

public enum CredentialKind
{
    /// <summary>Username + password stored in the vault.</summary>
    Password = 0,
    /// <summary>SSH private key from the key manager (optionally with an OpenSSH certificate).</summary>
    PrivateKey = 1,
    /// <summary>Use keys held by the running OpenSSH agent.</summary>
    Agent = 2,
    /// <summary>Username only; password is requested securely on every connect.</summary>
    PromptOnConnect = 3,
}

/// <summary>Reusable credential profile referenced by sessions. Holds only vault references, never secret values.</summary>
public sealed class CredentialProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public CredentialKind Kind { get; set; }
    public string? Username { get; set; }
    public string? Domain { get; set; }
    /// <summary>Vault id of the password (Password kind). Null if not stored.</summary>
    public Guid? PasswordSecretId { get; set; }
    /// <summary>Key manager entry (PrivateKey kind).</summary>
    public Guid? KeyId { get; set; }
    public string? Notes { get; set; }
    /// <summary>Optional vault folder/category (for example "Work/Production").</summary>
    public string? Folder { get; set; }
    /// <summary>Free-form tags for searching and filtering (never secret).</summary>
    public List<string> Tags { get; set; } = new();
    /// <summary>Website or login URL associated with the entry.</summary>
    public string? Url { get; set; }
    public bool IsFavorite { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>When the stored password was last changed (null when the credential has no saved password).</summary>
    public DateTimeOffset? PasswordChangedUtc { get; set; }
    /// <summary>Last time the credential was copied/used, for the "Recently used" view.</summary>
    public DateTimeOffset? LastUsedUtc { get; set; }
    /// <summary>UUID of the linked entry in a KeePass (.kdbx) database, when synced or imported. Never a secret.</summary>
    public string? KeePassUuid { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public CredentialProfile Clone()
    {
        var copy = (CredentialProfile)MemberwiseClone();
        copy.Tags = new List<string>(Tags ?? new List<string>());
        return copy;
    }
}

/// <summary>An SSH key in the key manager. Private material lives only in the vault.</summary>
public sealed class SshKeyEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public int Bits { get; set; }
    public string FingerprintSha256 { get; set; } = "";
    /// <summary>OpenSSH public key line (safe to store).</summary>
    public string PublicKey { get; set; } = "";
    /// <summary>Optional OpenSSH certificate (public, safe to store).</summary>
    public string? Certificate { get; set; }
    public Guid PrivateKeySecretId { get; set; }
    public Guid? PassphraseSecretId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public SshKeyEntry Clone() => (SshKeyEntry)MemberwiseClone();
}

public sealed class KnownHost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Algorithm { get; set; } = "";
    public string FingerprintSha256 { get; set; } = "";
    public string KeyBase64 { get; set; } = "";
    public string? Comment { get; set; }
    public DateTimeOffset AddedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSeenUtc { get; set; }

    public string Endpoint => Port == 22 ? Host : $"[{Host}]:{Port}";

    public KnownHost Clone() => (KnownHost)MemberwiseClone();
}

public sealed class Snippet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>When true, a newline is sent after the snippet so it executes.</summary>
    public bool AppendNewline { get; set; } = true;
    /// <summary>When true, the snippet is shown as a one-click button in the SSH terminal's pinned snippet bar.</summary>
    public bool IsPinned { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public Snippet Clone() => (Snippet)MemberwiseClone();
}

/// <summary>A reusable local PowerShell script shown in the PowerShell section.</summary>
public sealed class PowerShellScript
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public PowerShellScript Clone() => (PowerShellScript)MemberwiseClone();
}

/// <summary>What a shortcut launches when opened.</summary>
public enum ShortcutKind
{
    Url = 0,
    File = 1,
    Folder = 2,
    Command = 3,
}

/// <summary>A saved link, file, folder or command card in the Shortcuts section.</summary>
public sealed class Shortcut
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public ShortcutKind Kind { get; set; } = ShortcutKind.Url;
    public string? Description { get; set; }
    /// <summary>Optional category/group shown on the card and used to filter the Links and Shortcuts deck.</summary>
    public string? Category { get; set; }
    /// <summary>True while the name is still generated from the title/host and may be refreshed by a preview.</summary>
    public bool NameIsAuto { get; set; }
    public byte[]? IconPng { get; set; }
    public byte[]? ThumbnailPng { get; set; }
    public bool IsFavorite { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastOpenedUtc { get; set; }
    public int OpenCount { get; set; }

    public Shortcut Clone() => new()
    {
        Id = Id, Name = Name, Target = Target, Kind = Kind, Description = Description, Category = Category, NameIsAuto = NameIsAuto,
        IconPng = IconPng?.ToArray(), ThumbnailPng = ThumbnailPng?.ToArray(), IsFavorite = IsFavorite, SortOrder = SortOrder,
        CreatedUtc = CreatedUtc, LastOpenedUtc = LastOpenedUtc, OpenCount = OpenCount,
    };
}

public enum AuditKind
{
    Connect,
    Disconnect,
    ConnectFailed,
    TransferCompleted,
    TransferFailed,
    HostKeyAccepted,
    HostKeyRejected,
    SessionChanged,
    Import,
    Export,
    Security,
    Broadcast,
    WakeOnLan,
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public AuditKind Kind { get; set; }
    public Guid? SessionId { get; set; }
    public string? SessionName { get; set; }
    public string? Host { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>An open tab persisted for workspace restoration.</summary>
public sealed class WorkspaceTab
{
    public Guid SessionId { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>Current page for a built-in browser tab (<see cref="Kind"/> = "browser"); null for a blank new tab.</summary>
    public string? Url { get; set; }
    /// <summary>Local file paths reopened by the Text editor tab (<see cref="Kind"/> = "editor").</summary>
    public List<string>? Files { get; set; }
    /// <summary>Pinned tabs stay at the left of the tab strip, show a pin marker and hide the close button.</summary>
    public bool Pinned { get; set; }
}

/// <summary>One detached window persisted for workspace restoration: its tab(s) and its position/size.</summary>
public sealed class DetachedWindowState
{
    public List<WorkspaceTab> Tabs { get; set; } = new();
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1000;
    public double Height { get; set; } = 660;
    public bool Maximized { get; set; }
}

public sealed class WorkspaceState
{
    public List<WorkspaceTab> Tabs { get; set; } = new();
    /// <summary>Tabs living in their own detached windows (position, size and tab kinds).</summary>
    public List<DetachedWindowState> DetachedWindows { get; set; } = new();
    public int SelectedIndex { get; set; }
    public double ExplorerWidth { get; set; } = 290;
    public double BottomPanelHeight { get; set; } = 220;
    public bool BottomPanelOpen { get; set; }
    public bool DetailsPanelOpen { get; set; }
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1320;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }
}
