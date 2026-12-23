using ADUserStatus.Core.Models;
using ADUserStatus.Core.Services;

namespace ADUserStatus.Core.Testing;

/// <summary>
/// TEST ONLY. An in-memory simulated domain ("CONTOSO.TEST") with users in every interesting state.
/// Used by the unit tests, by the in-app self-test and by the "--demo" mode of the application.
/// </summary>
public sealed class MockEnvironment
{
    public const string DomainName = "contoso.test";
    public static readonly string[] Dcs = { "DC01.contoso.test", "DC02.contoso.test", "DC03.contoso.test" };

    internal readonly object Sync = new();
    internal readonly Dictionary<string, MockUser> Users = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<UserSession> Sessions = new();
    internal readonly HashSet<string> UnreachableComputers = new(StringComparer.OrdinalIgnoreCase) { "SRV-LEGACY01.contoso.test" };

    public static readonly string[] Servers =
    {
        "SRV-APP01.contoso.test", "SRV-APP02.contoso.test", "SRV-FILE01.contoso.test", "SRV-RDS01.contoso.test",
        "SRV-RDS02.contoso.test", "SRV-SQL01.contoso.test", "SRV-LEGACY01.contoso.test",
    };
    public static readonly string[] Workstations = { "WS-0142.contoso.test", "WS-0187.contoso.test", "LT-0033.contoso.test" };

    public TimeSpan Latency { get; set; } = TimeSpan.Zero;
    public TimeSpan LockoutDuration { get; } = TimeSpan.FromMinutes(30);
    public TimeSpan MaxPasswordAge { get; } = TimeSpan.FromDays(90);

    public MockEnvironment() => Seed();

    internal sealed class MockUser
    {
        public string Sam = "";
        public string Display = "";
        public string? Title, Department;
        public bool Enabled = true;
        public DateTime? DisabledAt;
        public string? DisabledBy;
        public bool Locked;
        public DateTime? LockoutTime;
        public int BadPwd;
        public DateTime? BadPwdTime;
        public DateTime? PwdLastSet = DateTime.Now.AddDays(-20);
        public bool MustChange;
        public bool NeverExpires;
        public DateTime? AccountExpires;
        public string Password = "Initial#Pass1";
        public DateTime? LastLogon = DateTime.Now.AddHours(-3);
        public List<LockoutEvent> Lockouts = new();
    }

    private void Seed()
    {
        var now = DateTime.Now;
        void Add(MockUser u) => Users[u.Sam] = u;

        Add(new MockUser { Sam = "jdoe", Display = "John Doe", Title = "Accountant", Department = "Finance" });
        Add(new MockUser
        {
            Sam = "locked.user", Display = "Lena Locked", Title = "Sales Rep", Department = "Sales",
            Locked = true, LockoutTime = now.AddMinutes(-12), BadPwd = 5, BadPwdTime = now.AddMinutes(-12),
            Lockouts =
            {
                new LockoutEvent { TimeCreated = now.AddMinutes(-12), CallerComputer = "WS-0142", DomainController = Dcs[0] },
                new LockoutEvent { TimeCreated = now.AddDays(-2), CallerComputer = "SRV-RDS01", DomainController = Dcs[0] },
            },
        });
        Add(new MockUser
        {
            Sam = "disabled.user", Display = "Dan Disabled", Title = "Contractor", Department = "IT",
            Enabled = false, DisabledAt = new DateTime(2026, 10, 3, 17, 42, 10), DisabledBy = "CONTOSO\\helpdesk.admin",
            LastLogon = new DateTime(2026, 10, 3, 9, 15, 0),
        });
        Add(new MockUser
        {
            Sam = "expired.user", Display = "Erin Expired", Title = "Analyst", Department = "Marketing",
            PwdLastSet = now.AddDays(-104),
        });
        Add(new MockUser { Sam = "mustchange.user", Display = "Mike Mustchange", Department = "HR", MustChange = true, PwdLastSet = null });
        Add(new MockUser { Sam = "svc.backup", Display = "Backup Service", Department = "IT", NeverExpires = true, PwdLastSet = now.AddDays(-400) });
        Add(new MockUser { Sam = "soon.user", Display = "Sofia Soon", Department = "Legal", PwdLastSet = now.AddDays(-86) });
        Add(new MockUser
        {
            Sam = "multi.user", Display = "Max Multisession", Title = "System Engineer", Department = "IT",
            Locked = true, LockoutTime = now.AddMinutes(-3), BadPwd = 5, BadPwdTime = now.AddMinutes(-3),
            Lockouts = { new LockoutEvent { TimeCreated = now.AddMinutes(-3), CallerComputer = "SRV-RDS02", DomainController = Dcs[0] } },
        });
        Add(new MockUser { Sam = "expiredacct.user", Display = "Alex Accountexpired", Department = "Temp", AccountExpires = now.AddDays(-5) });

        Sessions.AddRange(new[]
        {
            new UserSession { Computer = "SRV-RDS01.contoso.test", Kind = SessionKind.Interactive, SessionId = 3, UserName = "multi.user", Domain = "CONTOSO", State = "Active", StationName = "RDP-Tcp#12", ClientName = "WS-0187", LogonTime = now.AddHours(-5), IdleTime = TimeSpan.FromMinutes(2) },
            new UserSession { Computer = "SRV-RDS02.contoso.test", Kind = SessionKind.Interactive, SessionId = 5, UserName = "multi.user", Domain = "CONTOSO", State = "Disconnected", StationName = "", ClientName = "LT-0033", LogonTime = now.AddDays(-9), IdleTime = TimeSpan.FromDays(6) },
            new UserSession { Computer = "SRV-APP01.contoso.test", Kind = SessionKind.Interactive, SessionId = 2, UserName = "multi.user", Domain = "CONTOSO", State = "Active", StationName = "Console", LogonTime = now.AddHours(-1) },
            new UserSession { Computer = "SRV-FILE01.contoso.test", Kind = SessionKind.FileShare, UserName = "multi.user", State = "Connected", StationName = "10.10.4.87", ClientName = "10.10.4.87", LogonTime = now.AddHours(-2), IdleTime = TimeSpan.FromMinutes(14) },
            new UserSession { Computer = "SRV-RDS01.contoso.test", Kind = SessionKind.Interactive, SessionId = 4, UserName = "jdoe", Domain = "CONTOSO", State = "Active", StationName = "RDP-Tcp#13", ClientName = "WS-0142", LogonTime = now.AddHours(-2) },
            new UserSession { Computer = "SRV-RDS01.contoso.test", Kind = SessionKind.Interactive, SessionId = 7, UserName = "locked.user", Domain = "CONTOSO", State = "Disconnected", StationName = "", ClientName = "WS-0142", LogonTime = now.AddDays(-3), IdleTime = TimeSpan.FromDays(2) },
            // long-idle sessions of other users (for "Users with issues")
            new UserSession { Computer = "SRV-RDS02.contoso.test", Kind = SessionKind.Interactive, SessionId = 9, UserName = "soon.user", Domain = "CONTOSO", State = "Active", StationName = "RDP-Tcp#21", ClientName = "LT-0101", LogonTime = now.AddDays(-2), IdleTime = TimeSpan.FromHours(26) },
            new UserSession { Computer = "SRV-SQL01.contoso.test", Kind = SessionKind.Interactive, SessionId = 1, UserName = "svc.backup", Domain = "CONTOSO", State = "Active", StationName = "Console", LogonTime = now.AddDays(-12), IdleTime = TimeSpan.FromHours(3) },
        });
    }

    public IDirectoryService CreateDirectory() => new MockDirectoryService(this);
    public ISessionService CreateSessions() => new MockSessionService(this);

    internal Task Delay(CancellationToken ct) => Latency > TimeSpan.Zero ? Task.Delay(Latency, ct) : Task.CompletedTask;

    internal MockUser Require(string sam) =>
        Users.TryGetValue(AdUtil.NormalizeLogonName(sam).Split('@')[0], out var u)
            ? u : throw new DirectoryOperationException($"User '{sam}' was not found.");

    /// <summary>Simulates a failed logon (bad password) from a computer; locks at threshold 5.</summary>
    public void SimulateBadPassword(string sam, string fromComputer)
    {
        lock (Sync)
        {
            var u = Require(sam);
            u.BadPwd++;
            u.BadPwdTime = DateTime.Now;
            if (u.BadPwd >= 5 && !u.Locked)
            {
                u.Locked = true;
                u.LockoutTime = DateTime.Now;
                u.Lockouts.Insert(0, new LockoutEvent { TimeCreated = DateTime.Now, CallerComputer = fromComputer, DomainController = Dcs[0] });
            }
        }
    }

    public bool CheckPassword(string sam, string password)
    {
        lock (Sync) return Require(sam).Password == password;
    }
}

internal sealed class MockDirectoryService : IDirectoryService
{
    private readonly MockEnvironment _env;
    public MockDirectoryService(MockEnvironment env) => _env = env;

    public string ConnectionDescription => $"{MockEnvironment.DomainName} · SIMULATED (test mode)";

    public async Task<DomainInfo> GetDomainInfoAsync(CancellationToken ct = default)
    {
        await _env.Delay(ct);
        return new DomainInfo
        {
            Name = MockEnvironment.DomainName,
            PdcEmulator = MockEnvironment.Dcs[0],
            DomainControllers = MockEnvironment.Dcs,
            LockoutThreshold = 5,
            LockoutDuration = _env.LockoutDuration,
            MaxPasswordAge = _env.MaxPasswordAge,
        };
    }

    public async Task<IReadOnlyList<UserSearchResult>> SearchUsersAsync(string query, int max = 50, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        var q = AdUtil.NormalizeLogonName(query);
        lock (_env.Sync)
            return _env.Users.Values
                .Where(u => u.Sam.StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
                            u.Display.Split(' ').Any(p => p.StartsWith(q, StringComparison.OrdinalIgnoreCase)) ||
                            u.Display.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .OrderBy(u => u.Display).Take(max)
                .Select(u => new UserSearchResult { SamAccountName = u.Sam, DisplayName = u.Display, UserPrincipalName = $"{u.Sam}@{MockEnvironment.DomainName}", Department = u.Department, IsEnabled = u.Enabled })
                .ToList();
    }

    public async Task<AccountStatus?> GetAccountStatusAsync(string samAccountName, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
        {
            var key = AdUtil.NormalizeLogonName(samAccountName).Split('@')[0];
            if (!_env.Users.TryGetValue(key, out var u)) return null;

            // Auto-unlock after the lockout duration, like AD does.
            var locked = u.Locked && u.LockoutTime is { } lt && DateTime.Now - lt < _env.LockoutDuration;
            DateTime? expires = u.NeverExpires || u.PwdLastSet is null ? null : u.PwdLastSet + _env.MaxPasswordAge;
            return new AccountStatus
            {
                SamAccountName = u.Sam,
                DisplayName = u.Display,
                UserPrincipalName = $"{u.Sam}@{MockEnvironment.DomainName}",
                Email = $"{u.Sam}@contoso.test",
                Title = u.Title,
                Department = u.Department,
                DistinguishedName = $"CN={u.Display},OU=Users,OU=Corp,DC=contoso,DC=test",
                Domain = MockEnvironment.DomainName,
                WhenCreated = new DateTime(2023, 2, 14, 9, 30, 0),
                WhenChanged = DateTime.Now.AddDays(-1),
                IsEnabled = u.Enabled,
                DisabledAt = u.Enabled ? null : u.DisabledAt,
                DisabledOnDc = u.Enabled ? null : "DC02",
                AccountExpires = u.AccountExpires,
                IsLockedOut = locked,
                LockoutTime = locked ? u.LockoutTime : null,
                LockoutEndsAt = locked ? u.LockoutTime + _env.LockoutDuration : null,
                BadPasswordCount = u.BadPwd,
                LastBadPasswordAttempt = u.BadPwdTime,
                PasswordLastSet = u.PwdLastSet,
                MustChangePasswordAtNextLogon = u.MustChange,
                PasswordNeverExpires = u.NeverExpires,
                PasswordExpiresAt = expires,
                IsPasswordExpired = u.MustChange || (expires is { } e && e <= DateTime.Now),
                LastLogon = u.LastLogon,
                LastLogonTimestamp = u.LastLogon,
            };
        }
    }

    public async Task<IReadOnlyList<DcAccountInfo>> GetPerDcInfoAsync(string samAccountName, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
        {
            var u = _env.Require(samAccountName);
            return new[]
            {
                new DcAccountInfo { DomainController = MockEnvironment.Dcs[0], IsPdcEmulator = true, Site = "HQ", BadPasswordCount = u.BadPwd, LastBadPasswordAttempt = u.BadPwdTime, LastLogon = u.LastLogon, LockoutTime = u.LockoutTime, PasswordLastSet = u.PwdLastSet },
                new DcAccountInfo { DomainController = MockEnvironment.Dcs[1], Site = "HQ", BadPasswordCount = Math.Max(0, u.BadPwd - 2), LastBadPasswordAttempt = u.BadPwdTime?.AddSeconds(-40), LastLogon = u.LastLogon?.AddDays(-1), LockoutTime = u.LockoutTime, PasswordLastSet = u.PwdLastSet },
                new DcAccountInfo { DomainController = MockEnvironment.Dcs[2], Site = "Branch-East", Reachable = false, Error = "The server is not operational." },
            };
        }
    }

    public async Task<AccountSecurityEvents> GetSecurityEventsAsync(AccountStatus status, TimeSpan lookBack, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
        {
            var u = _env.Require(status.SamAccountName);
            return new AccountSecurityEvents
            {
                Lockouts = u.Lockouts.Where(l => l.TimeCreated >= DateTime.Now - lookBack).OrderByDescending(l => l.TimeCreated).ToList(),
                DisabledBy = u.Enabled ? null : u.DisabledBy,
                DisabledEventTime = u.Enabled ? null : u.DisabledAt,
            };
        }
    }

    public async Task UnlockAsync(string samAccountName, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync) { var u = _env.Require(samAccountName); u.Locked = false; u.LockoutTime = null; u.BadPwd = 0; }
    }

    public async Task EnableAsync(string samAccountName, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync) { var u = _env.Require(samAccountName); u.Enabled = true; u.DisabledAt = null; u.DisabledBy = null; }
    }

    public async Task DisableAsync(string samAccountName, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
        {
            var u = _env.Require(samAccountName);
            u.Enabled = false; u.DisabledAt = DateTime.Now; u.DisabledBy = $"{Environment.UserDomainName}\\{Environment.UserName}";
        }
    }

    public async Task ResetPasswordAsync(string samAccountName, string newPassword, bool mustChangeAtNextLogon, bool unlock, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        if (!AdUtil.MeetsComplexity(newPassword, 8))
            throw new DirectoryOperationException("The password does not meet the domain password policy (length, complexity or history).");
        lock (_env.Sync)
        {
            var u = _env.Require(samAccountName);
            if (u.Password == newPassword)
                throw new DirectoryOperationException("The password does not meet the domain password policy (length, complexity or history).");
            u.Password = newPassword;
            u.MustChange = mustChangeAtNextLogon;
            u.PwdLastSet = mustChangeAtNextLogon ? null : DateTime.Now;
            if (unlock) { u.Locked = false; u.LockoutTime = null; u.BadPwd = 0; }
        }
    }

    public async Task<IssueScanResult> FindAccountIssuesAsync(IssueQuery query, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        var issues = new List<UserIssue>();
        foreach (var sam in _env.Users.Keys.ToList())
        {
            var s = await GetAccountStatusAsync(sam, ct);
            if (s is null || (query.HideSystemAccounts && SystemAccounts.IsSystem(sam))) continue;
            UserIssue Make(IssueKind k, DateTime? since) => new()
            {
                Kind = k, SamAccountName = s.SamAccountName, DisplayName = s.DisplayName, Department = s.Department, Since = since,
                MustChangePassword = s.MustChangePasswordAtNextLogon, BadPasswordCount = s.BadPasswordCount,
                LockoutEndsAt = s.LockoutEndsAt, LastLogon = s.LastLogon,
            };
            if (query.IncludeLocked && s.IsLockedOut) issues.Add(Make(IssueKind.LockedOut, s.LockoutTime));
            if (query.IncludeExpiredPasswords && s.IsEnabled && s.IsPasswordExpired)
                issues.Add(Make(IssueKind.ExpiredPassword, s.MustChangePasswordAtNextLogon ? null : s.PasswordExpiresAt));
            if (query.IncludeDisabled && !s.IsEnabled &&
                (query.DisabledWithinDays <= 0 || s.DisabledAt >= DateTime.Now.AddDays(-query.DisabledWithinDays)))
                issues.Add(Make(IssueKind.Disabled, s.DisabledAt));
        }
        return new IssueScanResult { Issues = issues };
    }

    public async Task<IReadOnlyDictionary<string, UserSearchResult>> ResolveUsersAsync(IEnumerable<string> samAccountNames, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
            return samAccountNames.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(_env.Users.ContainsKey)
                .Select(n => _env.Users[n])
                .ToDictionary(u => u.Sam, u => new UserSearchResult { SamAccountName = u.Sam, DisplayName = u.Display, Department = u.Department, IsEnabled = u.Enabled },
                    StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<string>> GetComputersAsync(ScanScope scope, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        return scope switch
        {
            ScanScope.ServersInDomain => MockEnvironment.Servers,
            ScanScope.AllComputersInDomain => MockEnvironment.Servers.Concat(MockEnvironment.Workstations).ToList(),
            _ => Array.Empty<string>(),
        };
    }
}

internal sealed class MockSessionService : ISessionService
{
    private readonly MockEnvironment _env;
    public MockSessionService(MockEnvironment env) => _env = env;

    public async Task<ScanResult> FindSessionsAsync(string samAccountName, IEnumerable<string> computers,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var sam = AdUtil.NormalizeLogonName(samAccountName);
        var targets = computers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var found = new List<UserSession>();
        var errors = new List<ScanError>();
        var i = 0;
        foreach (var c in targets)
        {
            ct.ThrowIfCancellationRequested();
            await _env.Delay(ct);
            lock (_env.Sync)
            {
                if (_env.UnreachableComputers.Contains(c)) errors.Add(new ScanError(c, "Not reachable (TCP 445)"));
                else found.AddRange(_env.Sessions.Where(s => s.Computer.Equals(c, StringComparison.OrdinalIgnoreCase) &&
                                                            s.UserName.Equals(sam, StringComparison.OrdinalIgnoreCase)));
            }
            progress?.Report(new ScanProgress { Completed = ++i, Total = targets.Count, CurrentComputer = c, SessionsFound = found.Count });
        }
        return new ScanResult { Sessions = UserSession.DisplayOrder(found).ToList(), Errors = errors, ComputersScanned = targets.Count, Duration = TimeSpan.FromMilliseconds(targets.Count * _env.Latency.TotalMilliseconds) };
    }

    public async Task<ScanResult> FindIdleSessionsAsync(IEnumerable<string> computers, TimeSpan minIdle,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var targets = computers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var found = new List<UserSession>();
        var errors = new List<ScanError>();
        var i = 0;
        foreach (var c in targets)
        {
            ct.ThrowIfCancellationRequested();
            await _env.Delay(ct);
            lock (_env.Sync)
            {
                if (_env.UnreachableComputers.Contains(c)) errors.Add(new ScanError(c, "Not reachable (TCP 445)"));
                else found.AddRange(_env.Sessions.Where(s => s.Computer.Equals(c, StringComparison.OrdinalIgnoreCase) &&
                                                            s.Kind == SessionKind.Interactive && s.IdleTime >= minIdle));
            }
            progress?.Report(new ScanProgress { Completed = ++i, Total = targets.Count, CurrentComputer = c, SessionsFound = found.Count });
        }
        return new ScanResult { Sessions = UserSession.DisplayOrder(found).ToList(), Errors = errors, ComputersScanned = targets.Count };
    }

    public async Task LogoffAsync(UserSession session, CancellationToken ct = default)
    {
        await _env.Delay(ct);
        lock (_env.Sync)
        {
            var removed = _env.Sessions.RemoveAll(s => s.Computer.Equals(session.Computer, StringComparison.OrdinalIgnoreCase)
                                                       && s.Kind == session.Kind && s.SessionId == session.SessionId
                                                       && s.UserName.Equals(session.UserName, StringComparison.OrdinalIgnoreCase)
                                                       && s.ClientName == session.ClientName);
            if (removed == 0) throw new InvalidOperationException($"Session {session.SessionId} on {session.Computer} no longer exists.");
        }
    }
}
