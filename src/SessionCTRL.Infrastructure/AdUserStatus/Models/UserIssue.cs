namespace ADUserStatus.Core.Models;

/// <summary>Kinds of account problems. The numeric order is the default severity order (most urgent first).</summary>
public enum IssueKind
{
    LockedOut = 0,
    ExpiredPassword = 1,
    IdleSession = 2,
    Disabled = 3,
}

/// <summary>One problem found for one user (a user with several problems appears several times).</summary>
public sealed class UserIssue
{
    public IssueKind Kind { get; init; }
    public string SamAccountName { get; init; } = "";
    public string? DisplayName { get; set; }
    public string? Department { get; set; }

    /// <summary>
    /// The moment the issue started: lockout time, password expiry date, last change of a disabled account
    /// (approximation of the disable time), or the last input of an idle session.
    /// </summary>
    public DateTime? Since { get; init; }

    public bool MustChangePassword { get; init; }
    public int BadPasswordCount { get; init; }
    public DateTime? LockoutEndsAt { get; init; }
    public DateTime? LastLogon { get; init; }

    /// <summary>For <see cref="IssueKind.IdleSession"/>: the session itself (allows sign-off).</summary>
    public UserSession? Session { get; init; }
}

public sealed class IssueQuery
{
    public bool IncludeLocked { get; set; } = true;
    public bool IncludeExpiredPasswords { get; set; } = true;
    public bool IncludeDisabled { get; set; } = true;
    /// <summary>Only disabled accounts changed within this many days (0 = all).</summary>
    public int DisabledWithinDays { get; set; }
    /// <summary>Skip built-in / system accounts that are disabled or non-expiring by design (krbtgt, Guest, Exchange system mailboxes…).</summary>
    public bool HideSystemAccounts { get; set; } = true;
    /// <summary>Safety cap per issue kind.</summary>
    public int MaxPerKind { get; set; } = 5000;
}

public sealed class IssueScanResult
{
    public IReadOnlyList<UserIssue> Issues { get; init; } = Array.Empty<UserIssue>();
    /// <summary>Non-fatal notes, e.g. a result list was truncated at <see cref="IssueQuery.MaxPerKind"/>.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public static class SystemAccounts
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "krbtgt", "Guest", "DefaultAccount", "WDAGUtilityAccount", "SUPPORT_388945a0",
    };

    private static readonly string[] Prefixes =
    {
        "SM_", "HealthMailbox", "SystemMailbox{", "FederatedEmail.", "Migration.", "DiscoverySearchMailbox", "krbtgt_",
    };

    /// <summary>True for well-known accounts whose "problems" are by design.</summary>
    public static bool IsSystem(string sam) =>
        Names.Contains(sam) || Prefixes.Any(p => sam.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}
