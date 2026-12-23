using System.Collections.Concurrent;
using System.DirectoryServices;
using System.Diagnostics.Eventing.Reader;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Xml.Linq;
using ADUserStatus.Core.Models;
using AD = System.DirectoryServices.ActiveDirectory;

namespace ADUserStatus.Core.Services;

/// <summary>Connection settings. All values are optional: by default the current user's domain and identity are used.</summary>
public sealed class AdConnectionOptions
{
    /// <summary>Domain DNS name or a specific domain controller. Null = the computer's domain.</summary>
    public string? Server { get; set; }
    /// <summary>Alternate credentials (DOMAIN\user or UPN). Null = current Windows identity.</summary>
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public TimeSpan PerDcTimeout { get; set; } = TimeSpan.FromSeconds(8);
    /// <summary>Only computers that logged on within this window are scanned for sessions.</summary>
    public TimeSpan StaleComputerAge { get; set; } = TimeSpan.FromDays(45);
}

[SupportedOSPlatform("windows")]
public sealed class ActiveDirectoryService : IDirectoryService
{
    private const AuthenticationTypes Auth = AuthenticationTypes.Secure | AuthenticationTypes.Signing | AuthenticationTypes.Sealing;

    private static readonly string[] UserProps =
    {
        "sAMAccountName", "displayName", "userPrincipalName", "mail", "title", "department", "distinguishedName",
        "whenCreated", "whenChanged", "userAccountControl", "accountExpires", "lockoutTime", "badPwdCount",
        "badPasswordTime", "pwdLastSet", "lastLogon", "lastLogonTimestamp",
    };

    private readonly AdConnectionOptions _opt;
    private DomainInfo? _domain;
    private string? _defaultNc;

    public ActiveDirectoryService(AdConnectionOptions? options = null) => _opt = options ?? new AdConnectionOptions();

    public string ConnectionDescription =>
        $"{_domain?.Name ?? _opt.Server ?? Environment.UserDomainName} · " +
        $"{(string.IsNullOrEmpty(_opt.UserName) ? $"{Environment.UserDomainName}\\{Environment.UserName}" : _opt.UserName)}";

    // ------------------------------------------------------------------ helpers

    private DirectoryEntry Entry(string path) =>
        string.IsNullOrEmpty(_opt.UserName)
            ? new DirectoryEntry(path, null, null, Auth)
            : new DirectoryEntry(path, _opt.UserName, _opt.Password, Auth);

    private string ServerPrefix(string? server = null)
    {
        var s = server ?? _opt.Server;
        return string.IsNullOrWhiteSpace(s) ? "LDAP://" : $"LDAP://{s.Trim()}/";
    }

    private string DefaultNamingContext()
    {
        if (_defaultNc != null) return _defaultNc;
        using var root = Entry(ServerPrefix() + "RootDSE");
        _defaultNc = root.Properties["defaultNamingContext"].Value as string
                     ?? throw new DirectoryOperationException("Could not read defaultNamingContext from RootDSE.");
        return _defaultNc;
    }

    private AD.DirectoryContext DomainContext()
    {
        var domainName = DomainNameFromNc(DefaultNamingContext());
        return string.IsNullOrEmpty(_opt.UserName)
            ? new AD.DirectoryContext(AD.DirectoryContextType.Domain, domainName)
            : new AD.DirectoryContext(AD.DirectoryContextType.Domain, domainName, _opt.UserName, _opt.Password);
    }

    private static string DomainNameFromNc(string nc) =>
        string.Join('.', nc.Split(',').Where(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)).Select(p => p[3..]));

    private static T? Get<T>(SearchResult r, string name)
    {
        var col = r.Properties[name];
        if (col == null || col.Count == 0) return default;
        var v = col[0];
        if (v is T t) return t;
        try { return (T)Convert.ChangeType(v, typeof(T)); } catch { return default; }
    }

    private static long GetLong(SearchResult r, string name) => Get<long>(r, name);

    private static Task<T> Run<T>(Func<T> f, CancellationToken ct) => Task.Run(() =>
    {
        try { return f(); }
        catch (DirectoryServicesCOMException ex) { throw new DirectoryOperationException((ex.ExtendedErrorMessage ?? ex.Message).Trim(), ex); }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x8007054B) || ex.HResult == unchecked((int)0x8007203A))
        {
            throw new DirectoryOperationException(ex.Message.Trim() +
                " Check that this computer is connected to the corporate network / VPN, or set a domain controller in Settings.", ex);
        }
        catch (COMException ex) { throw new DirectoryOperationException(ex.Message.Trim(), ex); }
        catch (AD.ActiveDirectoryObjectNotFoundException ex) { throw new DirectoryOperationException(ex.Message.Trim(), ex); }
        catch (AD.ActiveDirectoryServerDownException ex) { throw new DirectoryOperationException("Domain controller is not reachable: " + ex.Message.Trim(), ex); }
    }, ct);

    private SearchResult? FindUser(string samOrUpn, params string[] props)
    {
        var name = AdUtil.EscapeLdap(AdUtil.NormalizeLogonName(samOrUpn));
        using var root = Entry(ServerPrefix() + DefaultNamingContext());
        using var s = new DirectorySearcher(root)
        {
            Filter = $"(&(objectCategory=person)(objectClass=user)(|(sAMAccountName={name})(userPrincipalName={name})))",
            SearchScope = SearchScope.Subtree,
            SizeLimit = 2,
        };
        s.PropertiesToLoad.AddRange(props.Length > 0 ? props : UserProps);
        return s.FindOne();
    }

    // ------------------------------------------------------------------ domain

    public Task<DomainInfo> GetDomainInfoAsync(CancellationToken ct = default) => Run(() =>
    {
        if (_domain != null) return _domain;
        var nc = DefaultNamingContext();
        using var root = Entry(ServerPrefix() + nc);
        using var s = new DirectorySearcher(root) { SearchScope = SearchScope.Base, Filter = "(objectClass=*)" };
        s.PropertiesToLoad.AddRange(new[] { "lockoutThreshold", "lockoutDuration", "maxPwdAge" });
        var r = s.FindOne();

        string? pdc = null;
        var dcs = new List<string>();
        try
        {
            using var domain = AD.Domain.GetDomain(DomainContext());
            pdc = domain.PdcRoleOwner.Name;
            foreach (AD.DomainController dc in domain.DomainControllers) { dcs.Add(dc.Name); dc.Dispose(); }
        }
        catch (Exception)
        {
            // Fall back to an LDAP query of DC computer objects.
            using var s2 = new DirectorySearcher(root)
            {
                Filter = "(&(objectCategory=computer)(userAccountControl:1.2.840.113556.1.4.803:=8192))",
                PageSize = 500,
            };
            s2.PropertiesToLoad.Add("dNSHostName");
            foreach (SearchResult dc in s2.FindAll())
                if (Get<string>(dc, "dNSHostName") is { } h) dcs.Add(h);
        }

        _domain = new DomainInfo
        {
            Name = DomainNameFromNc(nc),
            PdcEmulator = pdc,
            DomainControllers = dcs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            LockoutThreshold = r is null ? 0 : Get<int>(r, "lockoutThreshold"),
            LockoutDuration = r is null ? TimeSpan.Zero : AdUtil.FromInterval(GetLong(r, "lockoutDuration")),
            MaxPasswordAge = r is null ? TimeSpan.Zero : AdUtil.FromInterval(GetLong(r, "maxPwdAge")),
        };
        return _domain;
    }, ct);

    // ------------------------------------------------------------------ search

    public Task<IReadOnlyList<UserSearchResult>> SearchUsersAsync(string query, int max = 50, CancellationToken ct = default) => Run<IReadOnlyList<UserSearchResult>>(() =>
    {
        var q = AdUtil.EscapeLdap(AdUtil.NormalizeLogonName(query));
        if (q.Length == 0) return Array.Empty<UserSearchResult>();
        using var root = Entry(ServerPrefix() + DefaultNamingContext());
        using var s = new DirectorySearcher(root)
        {
            Filter = $"(&(objectCategory=person)(objectClass=user)(|(sAMAccountName={q}*)(userPrincipalName={q}*)(displayName={q}*)(sn={q}*)(givenName={q}*)(mail={q}*)))",
            SizeLimit = max,
            Sort = new SortOption("displayName", SortDirection.Ascending),
        };
        s.PropertiesToLoad.AddRange(new[] { "sAMAccountName", "displayName", "userPrincipalName", "department", "userAccountControl" });
        var list = new List<UserSearchResult>();
        using var results = s.FindAll();
        foreach (SearchResult r in results)
        {
            list.Add(new UserSearchResult
            {
                SamAccountName = Get<string>(r, "sAMAccountName") ?? "",
                DisplayName = Get<string>(r, "displayName"),
                UserPrincipalName = Get<string>(r, "userPrincipalName"),
                Department = Get<string>(r, "department"),
                IsEnabled = ((UacFlags)Get<int>(r, "userAccountControl") & UacFlags.AccountDisable) == 0,
            });
        }
        return list;
    }, ct);

    // ------------------------------------------------------------------ status

    public async Task<AccountStatus?> GetAccountStatusAsync(string samAccountName, CancellationToken ct = default)
    {
        var domain = await GetDomainInfoAsync(ct).ConfigureAwait(false);
        return await Run(() =>
        {
            var r = FindUser(samAccountName);
            if (r is null) return null;
            var dn = Get<string>(r, "distinguishedName")!;

            // Constructed attributes are only returned by a base-scope search on the object itself.
            using var obj = Entry(ServerPrefix() + EscapeDnForPath(dn));
            using var s = new DirectorySearcher(obj) { SearchScope = SearchScope.Base, Filter = "(objectClass=*)" };
            s.PropertiesToLoad.AddRange(new[] { "msDS-User-Account-Control-Computed", "msDS-UserPasswordExpiryTimeComputed", "msDS-ReplAttributeMetaData" });
            var c = s.FindOne();

            var uac = (UacFlags)Get<int>(r, "userAccountControl");
            var computed = c is null ? UacFlags.None : (UacFlags)Get<int>(c, "msDS-User-Account-Control-Computed");
            var expiryRaw = c is null ? 0 : GetLong(c, "msDS-UserPasswordExpiryTimeComputed");
            var meta = c is null
                ? Array.Empty<ReplAttributeMetadata>()
                : AdUtil.ParseReplMetadata(c.Properties["msDS-ReplAttributeMetaData"].Cast<object>().Select(o => o?.ToString() ?? ""));

            var enabled = (uac & UacFlags.AccountDisable) == 0;
            var uacMeta = meta.FirstOrDefault(m => m.AttributeName.Equals("userAccountControl", StringComparison.OrdinalIgnoreCase));
            var pwdLastSetRaw = GetLong(r, "pwdLastSet");
            var lockoutTime = AdUtil.FromFileTime(GetLong(r, "lockoutTime"));
            var locked = (computed & UacFlags.Lockout) != 0;
            var neverExpires = (uac & UacFlags.DontExpirePassword) != 0;

            var warnings = new List<string>();
            if (c is null) warnings.Add("Constructed attributes could not be read; lockout/expiry state is estimated.");
            if (!enabled && uacMeta is null) warnings.Add("Replication metadata not available; disable time unknown.");

            return new AccountStatus
            {
                SamAccountName = Get<string>(r, "sAMAccountName") ?? samAccountName,
                DisplayName = Get<string>(r, "displayName"),
                UserPrincipalName = Get<string>(r, "userPrincipalName"),
                Email = Get<string>(r, "mail"),
                Title = Get<string>(r, "title"),
                Department = Get<string>(r, "department"),
                DistinguishedName = dn,
                Domain = domain.Name,
                WhenCreated = Get<DateTime?>(r, "whenCreated")?.ToLocalTime(),
                WhenChanged = Get<DateTime?>(r, "whenChanged")?.ToLocalTime(),
                IsEnabled = enabled,
                DisabledAt = enabled ? null : uacMeta?.LastOriginatingChange,
                DisabledOnDc = enabled ? null : uacMeta?.OriginatingDc,
                AccountExpires = AdUtil.FromFileTime(GetLong(r, "accountExpires")),
                IsLockedOut = locked,
                LockoutTime = locked ? lockoutTime : null,
                LockoutEndsAt = locked && lockoutTime is { } lt && domain.LockoutDuration != TimeSpan.MaxValue && domain.LockoutDuration > TimeSpan.Zero
                    ? lt + domain.LockoutDuration : null,
                BadPasswordCount = Get<int>(r, "badPwdCount"),
                LastBadPasswordAttempt = AdUtil.FromFileTime(GetLong(r, "badPasswordTime")),
                PasswordLastSet = AdUtil.FromFileTime(pwdLastSetRaw),
                MustChangePasswordAtNextLogon = pwdLastSetRaw == 0,
                PasswordNeverExpires = neverExpires,
                PasswordCannotChange = (uac & UacFlags.PasswordCantChange) != 0,
                PasswordExpiresAt = neverExpires ? null : AdUtil.FromFileTime(expiryRaw),
                IsPasswordExpired = (computed & UacFlags.PasswordExpired) != 0,
                LastLogon = AdUtil.FromFileTime(GetLong(r, "lastLogon")),
                LastLogonTimestamp = AdUtil.FromFileTime(GetLong(r, "lastLogonTimestamp")),
                Warnings = warnings,
            };
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Escapes '/' which is a path separator in ADsPath.</summary>
    private static string EscapeDnForPath(string dn) => dn.Replace("/", "\\/");

    public async Task<IReadOnlyList<DcAccountInfo>> GetPerDcInfoAsync(string samAccountName, CancellationToken ct = default)
    {
        var domain = await GetDomainInfoAsync(ct).ConfigureAwait(false);
        var user = await Run(() => FindUser(samAccountName, "distinguishedName"), ct).ConfigureAwait(false)
                   ?? throw new DirectoryOperationException($"User '{samAccountName}' was not found.");
        var dn = Get<string>(user, "distinguishedName")!;

        var results = new ConcurrentBag<DcAccountInfo>();
        using var gate = new SemaphoreSlim(12);
        var tasks = domain.DomainControllers.Select(async dc =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var work = Task.Run(() => QueryDc(dc, dn, dc.Equals(domain.PdcEmulator, StringComparison.OrdinalIgnoreCase)), ct);
                var done = await Task.WhenAny(work, Task.Delay(_opt.PerDcTimeout, ct)).ConfigureAwait(false);
                results.Add(done == work
                    ? await work.ConfigureAwait(false)
                    : new DcAccountInfo { DomainController = dc, Reachable = false, Error = "Timed out" });
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.OrderByDescending(x => x.IsPdcEmulator).ThenBy(x => x.DomainController, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private DcAccountInfo QueryDc(string dc, string dn, bool isPdc)
    {
        try
        {
            using var e = Entry($"LDAP://{dc}/{EscapeDnForPath(dn)}");
            using var s = new DirectorySearcher(e) { SearchScope = SearchScope.Base, Filter = "(objectClass=*)", ClientTimeout = _opt.PerDcTimeout };
            s.PropertiesToLoad.AddRange(new[] { "badPwdCount", "badPasswordTime", "lastLogon", "lockoutTime", "pwdLastSet" });
            var r = s.FindOne();
            if (r is null) return new DcAccountInfo { DomainController = dc, IsPdcEmulator = isPdc, Reachable = false, Error = "Object not found" };
            return new DcAccountInfo
            {
                DomainController = dc,
                IsPdcEmulator = isPdc,
                BadPasswordCount = Get<int>(r, "badPwdCount"),
                LastBadPasswordAttempt = AdUtil.FromFileTime(GetLong(r, "badPasswordTime")),
                LastLogon = AdUtil.FromFileTime(GetLong(r, "lastLogon")),
                LockoutTime = AdUtil.FromFileTime(GetLong(r, "lockoutTime")),
                PasswordLastSet = AdUtil.FromFileTime(GetLong(r, "pwdLastSet")),
            };
        }
        catch (Exception ex)
        {
            return new DcAccountInfo { DomainController = dc, IsPdcEmulator = isPdc, Reachable = false, Error = ex.Message.Trim() };
        }
    }

    // ------------------------------------------------------------------ security events

    public async Task<AccountSecurityEvents> GetSecurityEventsAsync(AccountStatus status, TimeSpan lookBack, CancellationToken ct = default)
    {
        var domain = await GetDomainInfoAsync(ct).ConfigureAwait(false);
        var errors = new ConcurrentBag<string>();
        var lockouts = new ConcurrentBag<LockoutEvent>();
        string? disabledBy = null;
        DateTime? disabledTime = null;

        // Lockouts are always forwarded to the PDC emulator; that is the authoritative place for 4740.
        var lockoutDcs = new[] { domain.PdcEmulator }.Where(x => !string.IsNullOrEmpty(x)).Cast<string>().ToList();
        if (lockoutDcs.Count == 0) lockoutDcs.AddRange(domain.DomainControllers.Take(3));

        var sam = status.SamAccountName;
        var ms = (long)lookBack.TotalMilliseconds;
        var lockQuery = $"*[System[(EventID=4740) and TimeCreated[timediff(@SystemTime) <= {ms}]]] and *[EventData[Data[@Name='TargetUserName']='{XmlSafe(sam)}']]";

        var tasks = new List<Task>();
        foreach (var dc in lockoutDcs)
        {
            tasks.Add(Task.Run(() =>
            {
                try
                {
                    foreach (var ev in ReadEvents(dc, lockQuery, 200))
                    {
                        lockouts.Add(new LockoutEvent
                        {
                            TimeCreated = ev.Time,
                            CallerComputer = ev.Data.GetValueOrDefault("TargetDomainName") is { Length: > 0 } c ? c : "(unknown)",
                            DomainController = dc,
                        });
                    }
                }
                catch (Exception ex) { errors.Add($"{dc}: cannot read lockout events – {ex.Message.Trim()}"); }
            }, ct));
        }

        if (!status.IsEnabled)
        {
            var dc = status.DisabledOnDc is { } shortName
                ? domain.DomainControllers.FirstOrDefault(d => d.StartsWith(shortName + ".", StringComparison.OrdinalIgnoreCase) || d.Equals(shortName, StringComparison.OrdinalIgnoreCase)) ?? shortName
                : domain.PdcEmulator;
            if (dc != null)
            {
                var since = status.DisabledAt is { } d ? Math.Max(ms, (long)(DateTime.Now - d).TotalMilliseconds + 3_600_000) : ms;
                var q = $"*[System[(EventID=4725) and TimeCreated[timediff(@SystemTime) <= {since}]]] and *[EventData[Data[@Name='TargetUserName']='{XmlSafe(sam)}']]";
                tasks.Add(Task.Run(() =>
                {
                    try
                    {
                        var ev = ReadEvents(dc, q, 1).FirstOrDefault();
                        if (ev != null)
                        {
                            disabledBy = $"{ev.Data.GetValueOrDefault("SubjectDomainName")}\\{ev.Data.GetValueOrDefault("SubjectUserName")}";
                            disabledTime = ev.Time;
                        }
                    }
                    catch (Exception ex) { errors.Add($"{dc}: cannot read disable events – {ex.Message.Trim()}"); }
                }, ct));
            }
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new AccountSecurityEvents
        {
            Lockouts = lockouts
                .GroupBy(l => (l.TimeCreated, l.CallerComputer.ToUpperInvariant()))
                .Select(g => g.First())
                .OrderByDescending(l => l.TimeCreated).ToList(),
            DisabledBy = disabledBy,
            DisabledEventTime = disabledTime,
            Errors = errors.ToList(),
        };
    }

    private static string XmlSafe(string s) => s.Replace("&", "&amp;").Replace("'", "&apos;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private sealed record RawEvent(DateTime Time, Dictionary<string, string> Data);

    private IEnumerable<RawEvent> ReadEvents(string computer, string xpath, int max)
    {
        using var session = CreateEventSession(computer);
        var query = new EventLogQuery("Security", PathType.LogName, xpath) { ReverseDirection = true, Session = session };
        using var reader = new EventLogReader(query);
        var list = new List<RawEvent>();
        for (EventRecord? rec = reader.ReadEvent(); rec != null && list.Count < max; rec = reader.ReadEvent())
        {
            using (rec)
            {
                var x = XElement.Parse(rec.ToXml());
                XNamespace ns = x.Name.Namespace;
                var data = x.Descendants(ns + "Data")
                    .Where(d => d.Attribute("Name") != null)
                    .ToDictionary(d => (string)d.Attribute("Name")!, d => d.Value, StringComparer.OrdinalIgnoreCase);
                list.Add(new RawEvent(rec.TimeCreated ?? DateTime.MinValue, data));
            }
        }
        return list;
    }

    private EventLogSession CreateEventSession(string computer)
    {
        if (string.IsNullOrEmpty(_opt.UserName)) return new EventLogSession(computer);
        string? dom = null; var user = _opt.UserName;
        var i = user.IndexOf('\\');
        if (i > 0) { dom = user[..i]; user = user[(i + 1)..]; }
        var pw = new SecureString();
        foreach (var ch in _opt.Password ?? "") pw.AppendChar(ch);
        pw.MakeReadOnly();
        return new EventLogSession(computer, dom, user, pw, SessionAuthentication.Default);
    }

    // ------------------------------------------------------------------ actions

    /// <summary>Binds to the user object on the PDC emulator (falls back to the default server).</summary>
    private async Task<DirectoryEntry> BindUserForWriteAsync(string sam, CancellationToken ct)
    {
        var domain = await GetDomainInfoAsync(ct).ConfigureAwait(false);
        return await Run(() =>
        {
            var r = FindUser(sam, "distinguishedName") ?? throw new DirectoryOperationException($"User '{sam}' was not found.");
            var dn = EscapeDnForPath(Get<string>(r, "distinguishedName")!);
            var server = string.IsNullOrWhiteSpace(_opt.Server) ? domain.PdcEmulator : _opt.Server;
            var e = Entry($"{ServerPrefix(server)}{dn}");
            e.RefreshCache(new[] { "userAccountControl", "lockoutTime" });
            return e;
        }, ct).ConfigureAwait(false);
    }

    public async Task UnlockAsync(string samAccountName, CancellationToken ct = default)
    {
        using var e = await BindUserForWriteAsync(samAccountName, ct).ConfigureAwait(false);
        await Run(() => { e.Properties["lockoutTime"].Value = 0; e.CommitChanges(); return true; }, ct).ConfigureAwait(false);
    }

    public Task EnableAsync(string samAccountName, CancellationToken ct = default) => SetDisabledAsync(samAccountName, false, ct);

    public Task DisableAsync(string samAccountName, CancellationToken ct = default) => SetDisabledAsync(samAccountName, true, ct);

    private async Task SetDisabledAsync(string sam, bool disabled, CancellationToken ct)
    {
        using var e = await BindUserForWriteAsync(sam, ct).ConfigureAwait(false);
        await Run(() =>
        {
            var uac = (UacFlags)Convert.ToInt32(e.Properties["userAccountControl"].Value);
            uac = disabled ? uac | UacFlags.AccountDisable : uac & ~UacFlags.AccountDisable;
            e.Properties["userAccountControl"].Value = (int)uac;
            e.CommitChanges();
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task ResetPasswordAsync(string samAccountName, string newPassword, bool mustChangeAtNextLogon, bool unlock, CancellationToken ct = default)
    {
        using var e = await BindUserForWriteAsync(samAccountName, ct).ConfigureAwait(false);
        await Run(() =>
        {
            try { e.Invoke("SetPassword", newPassword); }
            catch (TargetInvocationException tie) when (tie.InnerException is COMException ce)
            {
                throw new DirectoryOperationException(
                    ce.HResult == unchecked((int)0x800708C5)
                        ? "The password does not meet the domain password policy (length, complexity or history)."
                        : ce.Message.Trim(), ce);
            }
            e.Properties["pwdLastSet"].Value = mustChangeAtNextLogon ? 0 : -1;
            if (unlock) e.Properties["lockoutTime"].Value = 0;
            e.CommitChanges();
            return true;
        }, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ computers

    public Task<IReadOnlyList<string>> GetComputersAsync(ScanScope scope, CancellationToken ct = default) => Run<IReadOnlyList<string>>(() =>
    {
        if (scope == ScanScope.CustomList) return Array.Empty<string>();
        var since = DateTime.UtcNow - _opt.StaleComputerAge;
        var filter = "(&(objectCategory=computer)(!(userAccountControl:1.2.840.113556.1.4.803:=2))" +
                     $"(lastLogonTimestamp>={since.ToFileTimeUtc()})" +
                     (scope == ScanScope.ServersInDomain ? "(operatingSystem=*Server*)" : "") + ")";
        using var root = Entry(ServerPrefix() + DefaultNamingContext());
        using var s = new DirectorySearcher(root) { Filter = filter, PageSize = 1000 };
        s.PropertiesToLoad.AddRange(new[] { "dNSHostName", "name" });
        var list = new List<string>();
        using var results = s.FindAll();
        foreach (SearchResult r in results)
        {
            ct.ThrowIfCancellationRequested();
            var host = Get<string>(r, "dNSHostName") ?? Get<string>(r, "name");
            if (!string.IsNullOrEmpty(host)) list.Add(host);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }, ct);

    // ------------------------------------------------------------------ users with issues

    private const string UserFilter = "(objectCategory=person)(objectClass=user)";
    private const string NotDisabled = "(!(userAccountControl:1.2.840.113556.1.4.803:=2))";
    private const string IsDisabled = "(userAccountControl:1.2.840.113556.1.4.803:=2)";
    private const string NotNeverExpires = "(!(userAccountControl:1.2.840.113556.1.4.803:=65536))";

    /// <summary>Paged subtree search; returns at most <paramref name="max"/> results and whether more existed.</summary>
    private (List<SearchResult> Results, bool Truncated) PagedSearch(string filter, string[] props, int max, CancellationToken ct)
    {
        using var root = Entry(ServerPrefix() + DefaultNamingContext());
        using var s = new DirectorySearcher(root) { Filter = filter, PageSize = 1000, SizeLimit = max + 1 };
        s.PropertiesToLoad.AddRange(props);
        var list = new List<SearchResult>();
        using var results = s.FindAll();
        foreach (SearchResult r in results)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count == max) return (list, true);
            list.Add(r);
        }
        return (list, false);
    }

    public async Task<IssueScanResult> FindAccountIssuesAsync(IssueQuery query, CancellationToken ct = default)
    {
        var domain = await GetDomainInfoAsync(ct).ConfigureAwait(false);
        return await Run(() =>
        {
            var issues = new List<UserIssue>();
            var warnings = new List<string>();
            var now = DateTime.Now;
            bool Skip(string sam) => query.HideSystemAccounts && SystemAccounts.IsSystem(sam);
            void Truncated(bool t, string what) { if (t) warnings.Add($"More than {query.MaxPerKind} {what} – only the first {query.MaxPerKind} are shown."); }

            if (query.IncludeLocked)
            {
                var (rs, t) = PagedSearch($"(&{UserFilter}(lockoutTime>=1))",
                    new[] { "sAMAccountName", "displayName", "department", "lockoutTime", "badPwdCount", "lastLogonTimestamp", "msDS-User-Account-Control-Computed" },
                    query.MaxPerKind, ct);
                Truncated(t, "accounts with a lockout time");
                foreach (var r in rs)
                {
                    var sam = Get<string>(r, "sAMAccountName") ?? "";
                    if (sam.Length == 0 || Skip(sam)) continue;
                    var lockedAt = AdUtil.FromFileTime(GetLong(r, "lockoutTime"));
                    if (lockedAt is null) continue;
                    // Prefer the constructed flag (honours fine-grained policies); fall back to the domain lockout duration.
                    var hasComputed = r.Properties["msDS-User-Account-Control-Computed"]?.Count > 0;
                    var endsAt = domain.LockoutDuration == TimeSpan.MaxValue || domain.LockoutDuration == TimeSpan.Zero
                        ? (DateTime?)null : lockedAt + domain.LockoutDuration;
                    var locked = hasComputed
                        ? ((UacFlags)Get<int>(r, "msDS-User-Account-Control-Computed") & UacFlags.Lockout) != 0
                        : endsAt is null || endsAt > now;
                    if (!locked) continue;
                    issues.Add(new UserIssue
                    {
                        Kind = IssueKind.LockedOut, SamAccountName = sam,
                        DisplayName = Get<string>(r, "displayName"), Department = Get<string>(r, "department"),
                        Since = lockedAt, LockoutEndsAt = endsAt, BadPasswordCount = Get<int>(r, "badPwdCount"),
                        LastLogon = AdUtil.FromFileTime(GetLong(r, "lastLogonTimestamp")),
                    });
                }
            }

            if (query.IncludeExpiredPasswords)
            {
                var (rs, t) = PagedSearch($"(&{UserFilter}{NotDisabled}{NotNeverExpires})",
                    new[] { "sAMAccountName", "displayName", "department", "pwdLastSet", "lastLogonTimestamp", "msDS-UserPasswordExpiryTimeComputed" },
                    // expired accounts are a subset of all enabled accounts – allow a much larger candidate set
                    Math.Max(query.MaxPerKind * 20, 100_000), ct);
                Truncated(t, "enabled accounts");
                var maxAge = domain.MaxPasswordAge;
                foreach (var r in rs)
                {
                    var sam = Get<string>(r, "sAMAccountName") ?? "";
                    if (sam.Length == 0 || Skip(sam)) continue;
                    var pwdLastSetRaw = GetLong(r, "pwdLastSet");
                    var mustChange = pwdLastSetRaw == 0;
                    DateTime? expires;
                    if (r.Properties["msDS-UserPasswordExpiryTimeComputed"]?.Count > 0)
                        expires = AdUtil.FromFileTime(GetLong(r, "msDS-UserPasswordExpiryTimeComputed"));
                    else
                        expires = AdUtil.FromFileTime(pwdLastSetRaw) is { } set && maxAge > TimeSpan.Zero && maxAge != TimeSpan.MaxValue ? set + maxAge : null;
                    if (!mustChange && (expires is null || expires > now)) continue;
                    issues.Add(new UserIssue
                    {
                        Kind = IssueKind.ExpiredPassword, SamAccountName = sam,
                        DisplayName = Get<string>(r, "displayName"), Department = Get<string>(r, "department"),
                        Since = mustChange ? null : expires, MustChangePassword = mustChange,
                        LastLogon = AdUtil.FromFileTime(GetLong(r, "lastLogonTimestamp")),
                    });
                    if (issues.Count(i => i.Kind == IssueKind.ExpiredPassword) >= query.MaxPerKind)
                    {
                        warnings.Add($"More than {query.MaxPerKind} expired passwords – only the first {query.MaxPerKind} are shown.");
                        break;
                    }
                }
            }

            if (query.IncludeDisabled)
            {
                var changed = query.DisabledWithinDays > 0
                    ? $"(whenChanged>={DateTime.UtcNow.AddDays(-query.DisabledWithinDays):yyyyMMddHHmmss}.0Z)" : "";
                var (rs, t) = PagedSearch($"(&{UserFilter}{IsDisabled}{changed})",
                    new[] { "sAMAccountName", "displayName", "department", "whenChanged", "lastLogonTimestamp" },
                    query.MaxPerKind, ct);
                Truncated(t, "disabled accounts");
                foreach (var r in rs)
                {
                    var sam = Get<string>(r, "sAMAccountName") ?? "";
                    if (sam.Length == 0 || Skip(sam)) continue;
                    issues.Add(new UserIssue
                    {
                        Kind = IssueKind.Disabled, SamAccountName = sam,
                        DisplayName = Get<string>(r, "displayName"), Department = Get<string>(r, "department"),
                        Since = Get<DateTime?>(r, "whenChanged")?.ToLocalTime(),
                        LastLogon = AdUtil.FromFileTime(GetLong(r, "lastLogonTimestamp")),
                    });
                }
            }

            return new IssueScanResult { Issues = issues, Warnings = warnings };
        }, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyDictionary<string, UserSearchResult>> ResolveUsersAsync(IEnumerable<string> samAccountNames, CancellationToken ct = default) =>
        Run<IReadOnlyDictionary<string, UserSearchResult>>(() =>
        {
            var map = new Dictionary<string, UserSearchResult>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in samAccountNames.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(50))
            {
                ct.ThrowIfCancellationRequested();
                var or = string.Concat(chunk.Select(s => $"(sAMAccountName={AdUtil.EscapeLdap(AdUtil.NormalizeLogonName(s))})"));
                var (rs, _) = PagedSearch($"(&{UserFilter}(|{or}))",
                    new[] { "sAMAccountName", "displayName", "department", "userPrincipalName", "userAccountControl" }, 100, ct);
                foreach (var r in rs)
                {
                    var sam = Get<string>(r, "sAMAccountName") ?? "";
                    map[sam] = new UserSearchResult
                    {
                        SamAccountName = sam, DisplayName = Get<string>(r, "displayName"), Department = Get<string>(r, "department"),
                        UserPrincipalName = Get<string>(r, "userPrincipalName"),
                        IsEnabled = ((UacFlags)Get<int>(r, "userAccountControl") & UacFlags.AccountDisable) == 0,
                    };
                }
            }
            return map;
        }, ct);
}
