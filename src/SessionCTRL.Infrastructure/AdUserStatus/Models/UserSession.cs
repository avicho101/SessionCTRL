namespace ADUserStatus.Core.Models;

public enum SessionKind
{
    /// <summary>Console or Remote Desktop session (Terminal Services).</summary>
    Interactive,
    /// <summary>SMB file-share connection (NetSessionEnum).</summary>
    FileShare,
}

public sealed class UserSession
{
    public string Computer { get; init; } = "";
    public SessionKind Kind { get; init; }
    /// <summary>WTS session id (Interactive only).</summary>
    public int SessionId { get; init; }
    public string UserName { get; init; } = "";
    public string? Domain { get; init; }
    /// <summary>Active, Disconnected, Idle ...</summary>
    public string State { get; init; } = "";
    /// <summary>WinStation name (Console, RDP-Tcp#3) or SMB client address.</summary>
    public string? StationName { get; init; }
    public string? ClientName { get; init; }
    public DateTime? LogonTime { get; init; }
    public TimeSpan? IdleTime { get; init; }

    public string KindDisplay => Kind == SessionKind.Interactive
        ? (StationName?.StartsWith("RDP", StringComparison.OrdinalIgnoreCase) == true ? "Remote Desktop" : "Interactive")
        : "File share (SMB)";

    /// <summary>
    /// Display order for scan results: interactive (console / RDP) sessions first, active before disconnected,
    /// then file-share connections; alphabetical by computer inside each group.
    /// </summary>
    public static IOrderedEnumerable<UserSession> DisplayOrder(IEnumerable<UserSession> sessions) =>
        sessions.OrderBy(s => s.Kind == SessionKind.Interactive ? 0 : 1)
                .ThenBy(s => s.State.Equals("Active", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => s.Computer, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.SessionId);
}

public sealed class ScanProgress
{
    public int Completed { get; init; }
    public int Total { get; init; }
    public string? CurrentComputer { get; init; }
    public int SessionsFound { get; init; }
}

public sealed class ScanResult
{
    public IReadOnlyList<UserSession> Sessions { get; init; } = Array.Empty<UserSession>();
    public IReadOnlyList<ScanError> Errors { get; init; } = Array.Empty<ScanError>();
    public int ComputersScanned { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed record ScanError(string Computer, string Message);

public enum ScanScope
{
    ServersInDomain,
    AllComputersInDomain,
    CustomList,
}
