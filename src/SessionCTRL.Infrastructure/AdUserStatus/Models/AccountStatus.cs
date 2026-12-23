namespace ADUserStatus.Core.Models;

/// <summary>Full status snapshot of a domain user account.</summary>
public sealed class AccountStatus
{
    // Identity
    public string SamAccountName { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? Email { get; init; }
    public string? Title { get; init; }
    public string? Department { get; init; }
    public string DistinguishedName { get; init; } = "";
    public string? Domain { get; init; }
    public DateTime? WhenCreated { get; init; }
    public DateTime? WhenChanged { get; init; }

    // Enabled / disabled
    public bool IsEnabled { get; init; }
    /// <summary>When the account was disabled (last originating change of userAccountControl while disabled).</summary>
    public DateTime? DisabledAt { get; init; }
    /// <summary>Who disabled the account (from Security event 4725, best effort).</summary>
    public string? DisabledBy { get; init; }
    /// <summary>DC on which the disable was originated (from replication metadata).</summary>
    public string? DisabledOnDc { get; init; }

    // Account expiration
    public DateTime? AccountExpires { get; init; }
    public bool IsAccountExpired => AccountExpires is { } e && e <= DateTime.Now;

    // Lockout
    public bool IsLockedOut { get; init; }
    public DateTime? LockoutTime { get; init; }
    public DateTime? LockoutEndsAt { get; init; }
    public int BadPasswordCount { get; init; }
    public DateTime? LastBadPasswordAttempt { get; init; }
    public IReadOnlyList<LockoutEvent> LockoutEvents { get; set; } = Array.Empty<LockoutEvent>();

    // Password
    public DateTime? PasswordLastSet { get; init; }
    public DateTime? PasswordExpiresAt { get; init; }
    public bool PasswordNeverExpires { get; init; }
    public bool MustChangePasswordAtNextLogon { get; init; }
    public bool PasswordCannotChange { get; init; }
    public bool IsPasswordExpired { get; init; }

    // Logon
    public DateTime? LastLogon { get; init; }
    public DateTime? LastLogonTimestamp { get; init; }

    /// <summary>Per domain-controller values of non-replicated attributes.</summary>
    public IReadOnlyList<DcAccountInfo> DomainControllers { get; set; } = Array.Empty<DcAccountInfo>();

    public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();

    public int? DaysUntilPasswordExpires =>
        PasswordExpiresAt is { } e && !PasswordNeverExpires ? (int)Math.Truncate((e - DateTime.Now).TotalDays) : null;

    public bool IsHealthy => IsEnabled && !IsLockedOut && !IsPasswordExpired && !IsAccountExpired && !MustChangePasswordAtNextLogon;
}

/// <summary>Values that are kept per DC (not replicated): bad password count/time, last logon.</summary>
public sealed class DcAccountInfo
{
    public string DomainController { get; init; } = "";
    public string? Site { get; init; }
    public bool IsPdcEmulator { get; init; }
    public bool Reachable { get; init; } = true;
    public string? Error { get; init; }
    public int BadPasswordCount { get; init; }
    public DateTime? LastBadPasswordAttempt { get; init; }
    public DateTime? LastLogon { get; init; }
    public DateTime? LockoutTime { get; init; }
    public DateTime? PasswordLastSet { get; init; }
}

/// <summary>A Security 4740 "account was locked out" event.</summary>
public sealed class LockoutEvent
{
    public DateTime TimeCreated { get; init; }
    /// <summary>The machine that sent the bad credentials (Caller Computer Name).</summary>
    public string CallerComputer { get; init; } = "";
    public string DomainController { get; init; } = "";
}

public sealed class AccountSecurityEvents
{
    public IReadOnlyList<LockoutEvent> Lockouts { get; init; } = Array.Empty<LockoutEvent>();
    public string? DisabledBy { get; init; }
    public DateTime? DisabledEventTime { get; init; }
    /// <summary>Non-fatal problems, e.g. no permission to read a DC's Security log.</summary>
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

public sealed class UserSearchResult
{
    public string SamAccountName { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? Department { get; init; }
    public bool IsEnabled { get; init; }
    public override string ToString() => $"{DisplayName} ({SamAccountName})";
}

public sealed class DomainInfo
{
    public string Name { get; init; } = "";
    public string? PdcEmulator { get; init; }
    public IReadOnlyList<string> DomainControllers { get; init; } = Array.Empty<string>();
    public int LockoutThreshold { get; init; }
    public TimeSpan LockoutDuration { get; init; }
    public TimeSpan MaxPasswordAge { get; init; }
}
