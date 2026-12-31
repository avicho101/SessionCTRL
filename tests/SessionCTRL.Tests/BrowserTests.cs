using SessionCTRL.Core.Browser;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class BrowserTests
{
    private static CredentialProfile Cred(string name, string? url, CredentialKind kind = CredentialKind.Password, string? user = "alice", bool withSecret = true, bool favorite = false, DateTimeOffset? lastUsed = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Kind = kind,
        Username = user,
        PasswordSecretId = withSecret ? Guid.NewGuid() : null,
        Url = url,
        IsFavorite = favorite,
        LastUsedUtc = lastUsed,
    };

    // ---------------------------------------------------------------- address bar

    [Theory]
    [InlineData("https://example.com/login", "https://example.com/login")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("example.com/path?q=1", "https://example.com/path?q=1")]
    [InlineData("localhost:3000/login", "http://localhost:3000/login")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080/")]
    public void AddressBarNavigatesUrlsAndHosts(string input, string expected)
    {
        Assert.True(BrowserRules.TryResolveAddress(input, out var target, out var error));
        Assert.Null(error);
        Assert.Equal(expected, target!.AbsoluteUri);
    }

    [Theory]
    [InlineData("how to reset password", "how%20to%20reset%20password")]
    [InlineData("intranet", "intranet")]
    [InlineData("user@example.com", "user%40example.com")]
    public void AddressBarFallsBackToSearchForNonUrls(string input, string escapedQuery)
    {
        Assert.True(BrowserRules.TryResolveAddress(input, out var target, out var error));
        Assert.Null(error);
        Assert.StartsWith(BrowserRules.SearchUrlPrefix, target!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(BrowserRules.SearchUrlPrefix + escapedQuery, target.AbsoluteUri);
    }

    [Theory]
    [InlineData("mailto:someone@example.com")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<h1>hi</h1>")]
    [InlineData("ms-msdt:/id")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    [InlineData("ftp://example.com/file")]
    public void AddressBarRefusesNonWebSchemes(string input)
    {
        Assert.False(BrowserRules.TryResolveAddress(input, out var target, out var error));
        Assert.Null(target);
        Assert.NotNull(error);
        Assert.Contains("http://", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/a b")]
    [InlineData("https://")]
    public void AddressBarRejectsEmptyOrMalformedWebUrls(string input)
    {
        Assert.False(BrowserRules.TryResolveAddress(input, out var target, out var error));
        Assert.Null(target);
        Assert.NotNull(error);
    }

    // ---------------------------------------------------------------- navigation allow-list

    [Theory]
    [InlineData("https://example.com/", true)]
    [InlineData("http://localhost:8080/login", true)]
    [InlineData("about:blank", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hello", false)]
    [InlineData("file:///C:/secret.txt", false)]
    [InlineData("mailto:someone@example.com", false)]
    [InlineData("tel:+123456", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("about:config", false)]
    [InlineData("chrome://settings", false)]
    [InlineData("", false)]
    public void NavigationAllowListOnlyPermitsHttpAndBlank(string url, bool allowed)
    {
        Assert.Equal(allowed, BrowserRules.IsAllowedNavigation(url, out _));
    }

    // ---------------------------------------------------------------- origins

    [Theory]
    [InlineData("HTTPS://Example.COM:443/login?x=1", "https://example.com")]
    [InlineData("http://example.com:80/", "http://example.com")]
    [InlineData("https://example.com:8443/x", "https://example.com:8443")]
    [InlineData("http://[::1]:8080/login", "http://[::1]:8080")]
    [InlineData("http://127.0.0.1:3000/", "http://127.0.0.1:3000")]
    public void OriginNormalizesSchemeHostAndPort(string url, string expected)
    {
        Assert.True(BrowserRules.TryGetOrigin(url, out var origin));
        Assert.Equal(expected, origin);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/x")]
    public void OriginRejectsNonHttpUrls(string url) => Assert.False(BrowserRules.TryGetOrigin(url, out _));

    [Fact]
    public void SavedBareHostCredentialUrlUsesHttps()
    {
        Assert.Equal("https://example.com", BrowserRules.OriginOf("example.com/login", inferHttpsForBareHost: true));
        Assert.True(BrowserRules.IsSameOrigin("https://example.com/login", "https://example.com/account"));
        Assert.False(BrowserRules.IsSameOrigin("http://example.com/", "https://example.com/"));
    }

    // ---------------------------------------------------------------- credential matching

    [Fact]
    public void CredentialMatchesOnlyTheExactSiteOrigin()
    {
        var profile = Cred("Example login", "https://example.com/login");
        Assert.True(BrowserRules.MatchesCredential(profile, "https://example.com/"));
        Assert.True(BrowserRules.MatchesCredential(profile, "https://EXAMPLE.com:443/sign-in?next=1"));
        Assert.False(BrowserRules.MatchesCredential(profile, "http://example.com/login"));
        Assert.False(BrowserRules.MatchesCredential(profile, "https://login.example.com/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "https://example.com.evil.test/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "https://example.com:8443/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "https://other.example/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "about:blank"));
        Assert.False(BrowserRules.MatchesCredential(profile, "not a url"));
    }

    [Fact]
    public void CredentialWithPortMatchesOnlyThatPort()
    {
        var profile = Cred("Admin", "http://localhost:8080/admin");
        Assert.True(BrowserRules.MatchesCredential(profile, "http://localhost:8080/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "http://localhost:9090/"));
        Assert.False(BrowserRules.MatchesCredential(profile, "https://localhost:8080/"));
    }

    [Fact]
    public void CredentialsWithoutUrlOrWithOtherKindsNeverMatch()
    {
        Assert.False(BrowserRules.MatchesCredential(Cred("No URL", null), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(Cred("Empty URL", "  "), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(Cred("Key", "https://example.com/", CredentialKind.PrivateKey, withSecret: false), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(Cred("Agent", "https://example.com/", CredentialKind.Agent, withSecret: false), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(Cred("Prompt", "https://example.com/", CredentialKind.PromptOnConnect, withSecret: false), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(Cred("Empty", "https://example.com/", user: null, withSecret: false), "https://example.com/"));
        Assert.False(BrowserRules.MatchesCredential(null, "https://example.com/"));
    }

    [Fact]
    public void UsernameOnlyPasswordCredentialIsStillOffered()
    {
        var profile = Cred("Username only", "https://example.com/", user: "alice", withSecret: false);
        Assert.True(BrowserRules.MatchesCredential(profile, "https://example.com/sign-in"));
    }

    [Fact]
    public void MatchingCredentialsAreOrderedFavoriteThenRecentlyUsedThenName()
    {
        var now = DateTimeOffset.UtcNow;
        var profiles = new[]
        {
            Cred("Zeta", "https://example.com/", lastUsed: now.AddDays(-1)),
            Cred("Beta", "https://example.com/"),
            Cred("Alpha", "https://example.com/"),
            Cred("Recent", "https://example.com/", lastUsed: now),
            Cred("Favorite", "https://example.com/", favorite: true, lastUsed: now.AddDays(-30)),
            Cred("Wrong site", "https://other.example/", favorite: true, lastUsed: now),
        };
        var matches = BrowserRules.FindMatchingCredentials(profiles, "https://example.com/login");
        Assert.Equal(new[] { "Favorite", "Recent", "Zeta", "Alpha", "Beta" }, matches.Select(m => m.Name).ToArray());
        Assert.Empty(BrowserRules.FindMatchingCredentials(profiles, "about:blank"));
    }

    // ---------------------------------------------------------------- downloads

    [Fact]
    public void DownloadPathsSanitizeNamesAndNeverOverwriteExistingFiles()
    {
        using var dir = new TempDir("scdownload");
        var first = BrowserDownloads.ChooseUniqueFilePath(Path.Combine(dir.Path, "report_final_.pdf"));
        Assert.Equal(Path.Combine(dir.Path, "report_final_.pdf"), first);
        File.WriteAllText(first, "one");
        var second = BrowserDownloads.ChooseUniqueFilePath(Path.Combine(dir.Path, "report_final_.pdf"));
        Assert.Equal(Path.Combine(dir.Path, "report_final_ (1).pdf"), second);
        File.WriteAllText(second, "two");
        var third = BrowserDownloads.ChooseUniqueFilePath(Path.Combine(dir.Path, "report_final_.pdf"));
        Assert.Equal(Path.Combine(dir.Path, "report_final_ (2).pdf"), third);

        Assert.Equal("report_final_.pdf", BrowserDownloads.SanitizeFileName("report:final?.pdf"));
        Assert.Equal("_CON.txt", BrowserDownloads.SanitizeFileName("CON.txt"));
        Assert.Equal("download", BrowserDownloads.SanitizeFileName("   "));
        Assert.Equal("simple.txt", BrowserDownloads.SanitizeFileName(@"..\..\simple.txt"));
    }

    [Fact]
    public void DownloadPathsWithABareNameUseTheDownloadsFolder()
    {
        var path = BrowserDownloads.ChooseUniqueFilePath("photo.jpg");
        Assert.True(Path.IsPathRooted(path));
        Assert.Equal(BrowserDownloads.DefaultDownloadsFolder(), Path.GetDirectoryName(path));
        Assert.Equal("photo.jpg", Path.GetFileName(path));
    }

    // ---------------------------------------------------------------- workspace persistence

    [Fact]
    public void WorkspacePersistsBrowserTabsAndTheirUrl()
    {
        using var env = new TestEnv();
        var workspace = new WorkspaceState
        {
            Tabs = new()
            {
                new WorkspaceTab { Kind = "browser", Url = "https://example.com/account" },
                new WorkspaceTab { Kind = "browser", Url = null },
            },
            SelectedIndex = 1,
        };
        env.Settings.SaveWorkspace(workspace);

        var fresh = new SettingsService(new DataStore(new Database(env.DbPath)));
        var reopened = fresh.LoadWorkspace();
        Assert.Equal(2, reopened.Tabs.Count);
        Assert.Equal("browser", reopened.Tabs[0].Kind);
        Assert.Equal("https://example.com/account", reopened.Tabs[0].Url);
        Assert.Equal(Guid.Empty, reopened.Tabs[0].SessionId);
        Assert.Equal("browser", reopened.Tabs[1].Kind);
        Assert.Null(reopened.Tabs[1].Url);
        Assert.Equal(1, reopened.SelectedIndex);
    }
}
