using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ADUserStatus.Core;
using ADUserStatus.Core.Models;
using ADUserStatus.Core.Services;
using ADUserStatus.Core.Testing;
using ADUserStatus.Infrastructure;

namespace SessionCTRL.Tests;

/// <summary>AD-UserStatus feature: directory/session core, utilities and isolated audit/settings path.</summary>
public class AdUserStatusCoreTests
{
    private readonly MockEnvironment _env = new();
    private IDirectoryService Dir => _env.CreateDirectory();
    private ISessionService Sessions => _env.CreateSessions();

    [Theory]
    [InlineData("jdoe", true, false, false)]
    [InlineData("locked.user", true, true, false)]
    [InlineData("disabled.user", false, false, false)]
    [InlineData("expired.user", true, false, true)]
    public async Task StatusFlagsMatchSeededState(string sam, bool enabled, bool locked, bool pwdExpired)
    {
        var s = await Dir.GetAccountStatusAsync(sam);
        Assert.NotNull(s);
        Assert.Equal(enabled, s!.IsEnabled);
        Assert.Equal(locked, s.IsLockedOut);
        Assert.Equal(pwdExpired, s.IsPasswordExpired);
    }

    [Fact]
    public async Task LockoutExpiresAutomaticallyAfterDuration()
    {
        _env.Users["locked.user"].LockoutTime = DateTime.Now - _env.LockoutDuration - TimeSpan.FromMinutes(1);
        var s = await Dir.GetAccountStatusAsync("locked.user");
        Assert.False(s!.IsLockedOut);
    }

    [Fact]
    public async Task UpnInputResolvesUser()
    {
        var s = await Dir.GetAccountStatusAsync("jdoe@contoso.test");
        Assert.Equal("jdoe", s!.SamAccountName);
    }

    [Fact]
    public async Task ActionsOnUnknownUserThrowFriendlyError()
    {
        var ex = await Assert.ThrowsAsync<DirectoryOperationException>(() => Dir.UnlockAsync("ghost"));
        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public async Task UnlockEnableDisableResetAndIssueScanWorkAgainstSimulatedDomain()
    {
        _env.SimulateBadPassword("locked.user", "PC-77");
        await Dir.UnlockAsync("locked.user");
        Assert.False((await Dir.GetAccountStatusAsync("locked.user"))!.IsLockedOut);

        await Dir.EnableAsync("disabled.user");
        Assert.True((await Dir.GetAccountStatusAsync("disabled.user"))!.IsEnabled);
        await Dir.DisableAsync("disabled.user");
        Assert.False((await Dir.GetAccountStatusAsync("disabled.user"))!.IsEnabled);

        await Dir.ResetPasswordAsync("expired.user", AdUtil.GeneratePassword(), mustChangeAtNextLogon: false, unlock: false);
        var reset = await Dir.GetAccountStatusAsync("expired.user");
        Assert.False(reset!.IsPasswordExpired);
        Assert.True(reset.DaysUntilPasswordExpires >= 89);

        var issues = await Dir.FindAccountIssuesAsync(new IssueQuery { IncludeLocked = true, IncludeExpiredPasswords = true, IncludeDisabled = true });
        Assert.Contains(issues.Issues, i => i.Kind == IssueKind.LockedOut);
        Assert.Contains(issues.Issues, i => i.Kind == IssueKind.ExpiredPassword);
        Assert.Contains(issues.Issues, i => i.Kind == IssueKind.Disabled);
    }

    [Fact]
    public async Task LogoffAllSessionsLeavesNoneAndSecondLogoffThrows()
    {
        var found = await Sessions.FindSessionsAsync("multi.user", MockEnvironment.Servers);
        foreach (var s in found.Sessions) await Sessions.LogoffAsync(s);
        var after = await Sessions.FindSessionsAsync("multi.user", MockEnvironment.Servers);
        Assert.Empty(after.Sessions);

        var single = (await Sessions.FindSessionsAsync("jdoe", MockEnvironment.Servers)).Sessions.Single();
        await Sessions.LogoffAsync(single);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Sessions.LogoffAsync(single));
    }

    [Fact]
    public async Task SessionScanSupportsCancellation()
    {
        _env.Latency = TimeSpan.FromMilliseconds(50);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sessions.FindSessionsAsync("multi.user", MockEnvironment.Servers, ct: cts.Token));
    }

    [Fact]
    public async Task IdleSessionScanFindsLongIdleInteractiveSessions()
    {
        _env.Latency = TimeSpan.Zero;
        var all = await Sessions.FindIdleSessionsAsync(MockEnvironment.Servers, TimeSpan.Zero);
        Assert.NotEmpty(all.Sessions);
        Assert.All(all.Sessions, s => Assert.Equal(SessionKind.Interactive, s.Kind));
        var ordered = UserSession.DisplayOrder(new[]
        {
            new UserSession { Computer = "B", Kind = SessionKind.FileShare },
            new UserSession { Computer = "A", Kind = SessionKind.Interactive, State = "Disconnected" },
            new UserSession { Computer = "C", Kind = SessionKind.Interactive, State = "Active" },
        }).ToList();
        Assert.Equal("C", ordered[0].Computer);
        Assert.Equal("A", ordered[1].Computer);
        Assert.Equal("B", ordered[2].Computer);
    }

    [Fact]
    public void AppPathsConfigureUnderSessionCtrlDataFolderAndAuditWritesThere()
    {
        using var dir = new TempDir();
        try
        {
            AppPaths.Configure(dir.Path);
            Assert.Equal(Path.Combine(dir.Path, "ad-userstatus"), AppPaths.DataFolder);
            var log = new AuditLog();
            Assert.StartsWith(AppPaths.DataFolder, log.FilePath, StringComparison.OrdinalIgnoreCase);
            log.Write("Unlock", "jdoe", true, "test");
            var entry = Assert.Single(log.ReadAll());
            Assert.Equal("Unlock", entry.Action);
            Assert.Equal("jdoe", entry.Target);
            Assert.True(entry.Success);
            Assert.True(File.Exists(log.FilePath));
        }
        finally { AppPaths.Configure(null); }
    }
}

public class AdUserStatusUtilTests
{
    [Theory]
    [InlineData(@"CONTOSO\jdoe", "jdoe")]
    [InlineData("  jdoe ", "jdoe")]
    [InlineData("jdoe@contoso.test", "jdoe@contoso.test")]
    public void NormalizeLogonName(string input, string expected) => Assert.Equal(expected, AdUtil.NormalizeLogonName(input));

    [Fact]
    public void FileTimeZeroAndNeverAreNull()
    {
        Assert.Null(AdUtil.FromFileTime(0));
        Assert.Null(AdUtil.FromFileTime(AdUtil.NeverExpires));
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToLocalTime(),
            AdUtil.FromFileTime(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()));
    }

    [Fact]
    public void IntervalConversion()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), AdUtil.FromInterval(-TimeSpan.FromMinutes(30).Ticks));
        Assert.Equal(TimeSpan.MaxValue, AdUtil.FromInterval(long.MinValue));
    }

    [Theory]
    [InlineData("Password1", true)]
    [InlineData("password", false)]
    [InlineData("Sh0rt!", false)]
    [InlineData("alllower123!", true)]
    public void Complexity(string pw, bool ok) => Assert.Equal(ok, AdUtil.MeetsComplexity(pw));

    [Fact]
    public void PasswordGeneratorMeetsComplexityAndIsRandom()
    {
        var a = AdUtil.GeneratePassword();
        var b = AdUtil.GeneratePassword();
        Assert.Equal(16, a.Length);
        Assert.True(AdUtil.MeetsComplexity(a));
        Assert.NotEqual(a, b);
        Assert.Throws<ArgumentOutOfRangeException>(() => AdUtil.GeneratePassword(7));
    }

    [Fact]
    public void LdapEscapeAndReplMetadataAndDcNames()
    {
        Assert.Equal(@"a\5cb\2ac\28d\29e\00f", AdUtil.EscapeLdap("a\\b*c(d)e\0f"));
        Assert.Equal("DC07", AdUtil.DcNameFromNtdsDn("CN=NTDS Settings,CN=DC07,CN=Servers,CN=Site,CN=Sites,CN=Configuration,DC=x"));
        Assert.Null(AdUtil.DcNameFromNtdsDn("CN=Something,DC=x"));
        Assert.Equal("Remote Desktop", new UserSession { Kind = SessionKind.Interactive, StationName = "RDP-Tcp#1" }.KindDisplay);
        Assert.Equal("Interactive", new UserSession { Kind = SessionKind.Interactive, StationName = "Console" }.KindDisplay);
        Assert.Equal("File share (SMB)", new UserSession { Kind = SessionKind.FileShare }.KindDisplay);

        var xml = "<DS_REPL_ATTR_META_DATA><pszAttributeName>userAccountControl</pszAttributeName>" +
                  "<ftimeLastOriginatingChange>2026-01-02T03:04:05Z</ftimeLastOriginatingChange>" +
                  "<pszLastOriginatingDsaDN>CN=NTDS Settings,CN=DC01,CN=Servers,CN=Site,CN=Sites,CN=Configuration,DC=x</pszLastOriginatingDsaDN>" +
                  "<dwVersion>3</dwVersion></DS_REPL_ATTR_META_DATA>";
        var meta = Assert.Single(AdUtil.ParseReplMetadata(new[] { xml + "\0", "broken" }));
        Assert.Equal("userAccountControl", meta.AttributeName);
        Assert.Equal("DC01", meta.OriginatingDc);
        Assert.Equal(3, meta.Version);
    }
}


/// <summary>Guards the English/Hebrew string table and ensures every key used by the integrated views exists.</summary>
public class AdUserStatusLocalizationTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[:,][^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex HebrewLetter = new(@"[\u0590-\u05FF]", RegexOptions.Compiled);

    private static string RepoRoot([CallerFilePath] string caller = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(caller)!);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SessionCTRL.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    private static IEnumerable<string> SourceFiles(string root, string pattern, string? sub = null)
    {
        var dir = sub == null ? root : Path.Combine(root, sub);
        return Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    [Fact]
    public void KeysAreUniqueAndBothLanguagesAreFilled()
    {
        Assert.Equal(Strings.All.Count, Strings.All.Select(x => x.Key).Distinct().Count());
        var missing = Strings.All.Where(s => string.IsNullOrWhiteSpace(s.En) || string.IsNullOrWhiteSpace(s.He)).Select(s => s.Key).ToList();
        Assert.True(missing.Count == 0, "Missing text: " + string.Join(", ", missing));
    }

    [Fact]
    public void HebrewTextsAreActuallyHebrew()
    {
        var allowed = new HashSet<string> { "Lang.English", "Common.OK" };
        var latin = Strings.All.Where(s => !allowed.Contains(s.Key) && !HebrewLetter.IsMatch(s.He)).Select(s => $"{s.Key}={s.He}").ToList();
        Assert.True(latin.Count == 0, "Untranslated: " + string.Join(" | ", latin));
    }

    [Fact]
    public void PlaceholdersMatchBetweenLanguages()
    {
        static string Sig(string s) => string.Join(",", Placeholder.Matches(s).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x));
        var bad = Strings.All.Where(s => Sig(s.En) != Sig(s.He)).Select(s => s.Key).ToList();
        Assert.True(bad.Count == 0, "Placeholder mismatch: " + string.Join(", ", bad));
    }

    [Fact]
    public void EveryKeyUsedByTheAdUserStatusViewsAndCodeExists()
    {
        var root = RepoRoot();
        var keys = Strings.All.Select(s => s.Key).ToHashSet();
        var xaml = SourceFiles(root, "*.xaml", Path.Combine("src", "SessionCTRL.App"))
            .Where(f => Path.GetFileName(f).StartsWith("Ad", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Equals("Templates.xaml", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var usedXaml = xaml.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{l:T\s+([A-Za-z0-9_.]+)\}").Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value))).ToList();
        Assert.NotEmpty(usedXaml);
        var missingXaml = usedXaml.Where(u => !keys.Contains(u.Key)).Select(u => $"{u.File}:{u.Key}").Distinct().ToList();
        Assert.True(missingXaml.Count == 0, "Unknown keys in XAML: " + string.Join(", ", missingXaml));

        var code = SourceFiles(root, "*.cs", Path.Combine("src", "SessionCTRL.App"))
                       .Where(f => Path.GetFileName(f).StartsWith("Ad", StringComparison.OrdinalIgnoreCase) || f.Contains("AdUserStatus"))
                       .Concat(SourceFiles(root, "*.cs", Path.Combine("src", "SessionCTRL.Infrastructure", "AdUserStatus")))
                       .Where(f => !f.EndsWith("Strings.cs", StringComparison.OrdinalIgnoreCase))
                       .ToList();
        var usedCode = code.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\b(?:Loc\.)?(?:T|F)\(""([A-Z][A-Za-z0-9]*\.[A-Za-z0-9_.]+)""").Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value))).ToList();
        Assert.True(usedCode.Count > 50, $"Only {usedCode.Count} key usages found - regex broken?");
        var missingCode = usedCode.Where(u => !keys.Contains(u.Key)).Select(u => $"{u.File}:{u.Key}").Distinct().ToList();
        Assert.True(missingCode.Count == 0, "Unknown keys in code: " + string.Join(", ", missingCode));
    }
}
