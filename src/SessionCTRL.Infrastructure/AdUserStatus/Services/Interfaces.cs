using ADUserStatus.Core.Models;

namespace ADUserStatus.Core.Services;

/// <summary>Read and administer user accounts in a directory.</summary>
public interface IDirectoryService
{
    /// <summary>Human readable description of where we are connected (domain / DC / mode).</summary>
    string ConnectionDescription { get; }

    Task<DomainInfo> GetDomainInfoAsync(CancellationToken ct = default);

    Task<IReadOnlyList<UserSearchResult>> SearchUsersAsync(string query, int max = 50, CancellationToken ct = default);

    /// <summary>Returns null when the user does not exist.</summary>
    Task<AccountStatus?> GetAccountStatusAsync(string samAccountName, CancellationToken ct = default);

    /// <summary>Queries every DC for non-replicated values (bad password count/time, last logon).</summary>
    Task<IReadOnlyList<DcAccountInfo>> GetPerDcInfoAsync(string samAccountName, CancellationToken ct = default);

    /// <summary>Reads Security log events (4740 lockout source, 4725 disabled-by) from the domain controllers.</summary>
    Task<AccountSecurityEvents> GetSecurityEventsAsync(AccountStatus status, TimeSpan lookBack, CancellationToken ct = default);

    Task UnlockAsync(string samAccountName, CancellationToken ct = default);

    Task EnableAsync(string samAccountName, CancellationToken ct = default);

    Task DisableAsync(string samAccountName, CancellationToken ct = default);

    Task ResetPasswordAsync(string samAccountName, string newPassword, bool mustChangeAtNextLogon, bool unlock, CancellationToken ct = default);

    /// <summary>Computer names (DNS host names) to scan for sessions.</summary>
    Task<IReadOnlyList<string>> GetComputersAsync(ScanScope scope, CancellationToken ct = default);

    /// <summary>Domain-wide search for locked-out users, expired passwords and disabled accounts.</summary>
    Task<IssueScanResult> FindAccountIssuesAsync(IssueQuery query, CancellationToken ct = default);

    /// <summary>Display name / department for a set of logon names (missing names are omitted).</summary>
    Task<IReadOnlyDictionary<string, UserSearchResult>> ResolveUsersAsync(IEnumerable<string> samAccountNames, CancellationToken ct = default);
}

/// <summary>Find and terminate user sessions on remote computers.</summary>
public interface ISessionService
{
    Task<ScanResult> FindSessionsAsync(string samAccountName, IEnumerable<string> computers,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default);

    /// <summary>All interactive (console / RDP) sessions of any user that have been idle at least <paramref name="minIdle"/>.</summary>
    Task<ScanResult> FindIdleSessionsAsync(IEnumerable<string> computers, TimeSpan minIdle,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Sign the session off (interactive) or close it (file share).</summary>
    Task LogoffAsync(UserSession session, CancellationToken ct = default);
}

public sealed class DirectoryOperationException : Exception
{
    public DirectoryOperationException(string message, Exception? inner = null) : base(message, inner) { }
}
