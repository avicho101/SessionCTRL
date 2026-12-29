using System.Reflection;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Search;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;

namespace SessionCTRL.Tests;

public class CredentialPickerTests
{
    private static CredentialPickerItem Item(string name, string? username = null, string? url = null, string? folder = null,
        string? notes = null, string[]? tags = null, bool favorite = false, DateTimeOffset? lastUsed = null,
        string? host = null, string? preferredUser = null, Guid? id = null)
        => CredentialPicker.Create(id ?? Guid.NewGuid(), name, username, url, folder, notes, tags, favorite, lastUsed, host, preferredUser);

    [Fact]
    public void EmptyQueryRanksHostAndUsernameMatchesFavoritesAndRecentProfilesFirst()
    {
        var hostOnly = Item("unrelated", "someone", url: "https://other.example", lastUsed: DateTimeOffset.UtcNow,
            host: "switch.lab.example", preferredUser: "admin");
        var userMatch = Item("user match", "admin", url: "https://other.example", lastUsed: DateTimeOffset.UtcNow.AddDays(-1),
            host: "switch.lab.example", preferredUser: "admin");
        var hostMatch = Item("host match", "ops", url: "https://switch.lab.example:8443/login", favorite: false,
            host: "switch.lab.example", preferredUser: "admin");
        var both = Item("both", "ADMIN", url: "https://switch.lab.example",
            host: "switch.lab.example", preferredUser: "admin");
        var favorite = Item("favorite", "x", favorite: true);
        var recent = Item("recent", "x", lastUsed: DateTimeOffset.UtcNow);
        var all = new[] { hostOnly, userMatch, hostMatch, favorite, recent, both };

        var ordered = CredentialPicker.FilterAndSort(all, "  ");
        Assert.Equal(new[] { "both", "host match", "user match", "favorite", "recent", "unrelated" }, ordered.Select(x => x.Name));
        // Host URL 2 points + username 1 point; username-only sits above favorites/recent, URL-only below.
        Assert.Equal(3, ordered[0].HostRank);
        Assert.Equal(2, ordered[1].HostRank);
    }

    [Fact]
    public void HostMatchIsCaseInsensitiveAndIgnoresTrailingDot()
    {
        var match = Item("sw", url: "https://SWITCH.LAB.EXAMPLE/web", host: "Switch.Lab.Example.", preferredUser: "Admin");
        var other = Item("other", url: "https://switch.lab.example/web", host: "switch.lab.example", preferredUser: null);
        Assert.Equal(2, match.HostRank);
        Assert.Equal(2, other.HostRank);
        var user = Item("ops", username: "Admin", host: "SWITCH.LAB.EXAMPLE", preferredUser: "admin");
        Assert.Equal(1, user.HostRank);
    }

    [Fact]
    public void DetailAndSearchTextContainUsefulFieldsWithoutAnySecret()
    {
        var item = Item("Core switch", "netops", "10.0.0.1", "Lab", "primary", new[] { "cisco", "prod" }, id: Guid.NewGuid());
        Assert.Contains("10.0.0.1", item.Detail);
        Assert.Contains("Lab", item.Detail);
        Assert.Contains("cisco, prod", item.Detail);
        Assert.Contains("primary", item.SearchText);
        Assert.Contains("Core switch - netops", item.Title);
        var bare = Item("no user");
        Assert.Equal("Saved password", bare.Detail);
        Assert.Equal("no user", bare.Title);
    }

    [Fact]
    public void FuzzyQueryMatchesNameUserSiteFolderTagsAndOrdersBestMatchesFirst()
    {
        var all = new[]
        {
            Item("Prod-DB-01", "oracle"),
            Item("Staging Web", "deploy"),
            Item("Branch Office", "manager", url: "https://branch.example", folder: "EMEA", tags: new[] { "pdb" }),
            Item("Personal mail", "me", notes: "pdb notes"),
        };

        // Subsequence "pdb" finds the host name first, then folder/tag/notes, and never unrelated entries.
        var result = CredentialPicker.FilterAndSort(all, "pdb");
        Assert.Equal("Prod-DB-01", result[0].Name);
        Assert.DoesNotContain("Staging Web", result.Select(x => x.Name));
        Assert.Contains("Branch Office", result.Select(x => x.Name));

        // Substring/word-start search works on user name and site as well.
        Assert.Equal("Staging Web", Assert.Single(CredentialPicker.FilterAndSort(all, "dep")).Name);
        Assert.Equal("Branch Office", Assert.Single(CredentialPicker.FilterAndSort(all, "branch ex")).Name);
        Assert.Empty(CredentialPicker.FilterAndSort(all, "zzzz"));
    }

    [Fact]
    public void QueryTieBreaksByHostRankFavoriteAndName()
    {
        var a = Item("admin-lab", "ops", favorite: false);
        var b = Item("admin-lab", "ops", favorite: true);
        var c = Item("admin-lab", "admin", host: "admin-lab", preferredUser: "admin");
        var ordered = CredentialPicker.FilterAndSort(new[] { a, b, c }, "admin");
        Assert.Equal("admin", ordered[0].Username);
        Assert.True(ordered[1].IsFavorite);
        Assert.False(ordered[2].IsFavorite);
    }

    [Fact]
    public void CiscoKeepAliveIsAnAppSettingThatDefaultsOnAndCanBeToggled()
    {
        var prop = typeof(AppSettings).GetProperty(nameof(AppSettings.KeepCiscoSessionsAlive));
        Assert.NotNull(prop);
        Assert.Equal(typeof(bool), prop!.PropertyType);
        var meta = prop.GetCustomAttribute<AppSettingAttribute>();
        Assert.NotNull(meta);
        Assert.Equal("Terminal", meta!.Category);
        Assert.Contains("Cisco", meta.Label + meta.Description, StringComparison.OrdinalIgnoreCase);
        Assert.True(new AppSettings().KeepCiscoSessionsAlive);

        using var env = new TestEnv();
        env.Settings.Update(s => s.KeepCiscoSessionsAlive = false);
        Assert.False(env.Settings.Current.KeepCiscoSessionsAlive);
        env.Settings.Load();
        Assert.False(env.Settings.Current.KeepCiscoSessionsAlive);
        env.Settings.Update(s => s.KeepCiscoSessionsAlive = true);
        Assert.True(env.Settings.Current.KeepCiscoSessionsAlive);
    }

    [Fact]
    public async Task SshSignInPromptsOfferSavedCredentialProfilesForPromptOnConnectSessions()
    {
        using var env = new TestEnv();
        using var log = new AppLog(env.Dir.Combine("logs"));
        SecretPromptRequest? seen = null;
        var prompts = new FakePrompts { Secret = r => { seen = r; return null; } };
        var connector = new SshConnector(env.Store, env.Settings, env.Credentials, new HostKeyService(env.Store), prompts, log, env.Audit);
        var cred = env.Credentials.Save(new CredentialProfile { Name = "ask every time", Kind = CredentialKind.PromptOnConnect, Username = "alice" }, null);
        var session = new Session { Name = "lab-switch", Host = "127.0.0.1", Port = 22, Protocol = ConnectionProtocol.Ssh };
        session.Settings.CredentialId = cred.Id;
        env.Store.SaveSession(session);

        var ex = await Assert.ThrowsAsync<ConnectionFailedException>(() =>
            connector.ConnectSshAsync(session, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token));
        Assert.Equal(FailureKind.Cancelled, ex.Kind);
        Assert.NotNull(seen);
        Assert.True(seen!.OfferCredentials);
        Assert.Equal("127.0.0.1", seen.Host);
        Assert.Equal("alice", seen.CurrentUsername);
        Assert.False(seen.OfferSave); // PromptOnConnect never offers to overwrite its profile by default
        Assert.Equal(1, prompts.SecretCalls);
    }

    [Fact]
    public async Task SshSignInWithoutUserNameStillOffersCredentialProfiles()
    {
        using var env = new TestEnv();
        using var log = new AppLog(env.Dir.Combine("logs"));
        SecretPromptRequest? seen = null;
        var prompts = new FakePrompts { Secret = r => { seen = r; return null; } };
        var connector = new SshConnector(env.Store, env.Settings, env.Credentials, new HostKeyService(env.Store), prompts, log, env.Audit);
        var session = new Session { Name = "lab-switch", Host = "127.0.0.1", Port = 22, Protocol = ConnectionProtocol.Ssh };
        env.Store.SaveSession(session);

        await Assert.ThrowsAsync<ConnectionFailedException>(() =>
            connector.ConnectSshAsync(session, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token));
        Assert.NotNull(seen);
        Assert.True(seen!.OfferCredentials);
        Assert.Equal("", seen.Username); // asks for a user name if the picked profile has none
        Assert.Equal("127.0.0.1", seen.Host);
        Assert.True(seen.OfferSave);
    }

    [Fact]
    public void SshSelectedCredentialLinksToTheSessionWithoutStoringAnySecret()
    {
        using var env = new TestEnv();
        using var log = new AppLog(env.Dir.Combine("logs"));
        var connector = new SshConnector(env.Store, env.Settings, env.Credentials, new HostKeyService(env.Store), new FakePrompts(), log, env.Audit);
        var selected = env.Credentials.Save(new CredentialProfile { Name = "lab admin", Kind = CredentialKind.Password, Username = "alice" }, "pw-secret-value");
        var session = new Session { Name = "lab-switch", Host = "127.0.0.1", Port = 22, Protocol = ConnectionProtocol.Ssh };
        env.Store.SaveSession(session);

        connector.LinkPromptedCredential(session, selected.Id);
        var stored = env.Store.GetSession(session.Id)!;
        Assert.Equal(selected.Id, stored.Settings.CredentialId);
        var serialized = System.Text.Json.JsonSerializer.Serialize(stored);
        Assert.DoesNotContain("pw-secret-value", serialized);
    }
}
