using System.Text.Json;
using SessionCTRL.Core.Browser;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Search;

namespace SessionCTRL.Tests;

public class BrowserLoginCaptureTests
{
    [Fact]
    public void ScriptContainsTokenAndNeverAnySecret()
    {
        var script = BrowserLoginCapture.BuildScript("token_abc123");
        Assert.Contains("\"token_abc123\"", script);
        Assert.Contains(BrowserLoginCapture.LoginFormType, script);
        Assert.Contains(BrowserLoginCapture.LoginSubmittedType, script);
        Assert.Contains("window.top === window", script);
        Assert.Contains("window.top.location.origin !== window.location.origin", script);
        Assert.Throws<ArgumentException>(() => BrowserLoginCapture.BuildScript(""));
    }

    [Fact]
    public void ParsesLoginFormAndSubmittedCredentialsWithTheRightToken()
    {
        const string token = "abc123";
        Assert.True(BrowserLoginCapture.TryParseMessage(
            JsonSerializer.Serialize(new { type = BrowserLoginCapture.LoginFormType, token }), token, out var form));
        Assert.NotNull(form);
        Assert.Equal(BrowserLoginMessageKind.LoginForm, form!.Kind);
        Assert.Equal("", form.Username);
        Assert.Equal("", form.Password);

        var json = JsonSerializer.Serialize(new { type = BrowserLoginCapture.LoginSubmittedType, token, username = "  alice  ", password = "s3cret!" });
        Assert.True(BrowserLoginCapture.TryParseMessage(json, token, out var submitted));
        Assert.NotNull(submitted);
        Assert.Equal(BrowserLoginMessageKind.LoginSubmitted, submitted!.Kind);
        Assert.Equal("alice", submitted.Username);
        Assert.Equal("s3cret!", submitted.Password);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    public void RejectsMalformedMessages(string json)
        => Assert.False(BrowserLoginCapture.TryParseMessage(json, "tok", out _));

    [Fact]
    public void RejectsWrongTokenTypeEmptyOrOversizedFields()
    {
        const string token = "tok";
        string Json(object value) => JsonSerializer.Serialize(value);
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginFormType, token = "other" }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginFormType, token }), "", out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = "other", token }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginSubmittedType, token, username = "a", password = "" }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginSubmittedType, token, username = new string('u', BrowserLoginCapture.MaxUsernameLength + 1), password = "pw" }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginSubmittedType, token, username = "a", password = new string('p', BrowserLoginCapture.MaxPasswordLength + 1) }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage(Json(new { type = BrowserLoginCapture.LoginSubmittedType, token, username = "a", password = 123 }), token, out _));
        Assert.False(BrowserLoginCapture.TryParseMessage("{\"type\":\"" + BrowserLoginCapture.LoginFormType + "\",\"token\":\"" + token + "\",\"pad\":\"" + new string('x', BrowserLoginCapture.MaxMessageLength) + "\"}", token, out _));
    }

    [Theory]
    [InlineData("https://example.com/login", true)]
    [InlineData("https://EXAMPLE.com:443/b", true)]
    [InlineData("http://localhost:8080/a", true)]
    [InlineData("", false)]
    [InlineData("about:blank", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///C:/x", false)]
    [InlineData(null, false)]
    public void OnlyHttpSenderOriginsAreAccepted(string? sender, bool accepted)
        => Assert.Equal(accepted, BrowserLoginCapture.IsHttpOrigin(sender));

    [Fact]
    public void SuggestedNamesAreFriendlyAndUnique()
    {
        Assert.Equal("alice @ example.com", BrowserLoginCapture.SuggestName("alice", "https://example.com/login"));
        Assert.Equal("example.com", BrowserLoginCapture.SuggestName(null, "https://example.com/login"));
        Assert.Equal("example.com", BrowserLoginCapture.SuggestName("   ", "https://example.com/login"));
        Assert.Equal("alice @ example.com (2)", BrowserLoginCapture.SuggestName("alice", "https://example.com/login", new[] { "Alice @ Example.com" }));
        Assert.Equal("alice @ example.com (3)", BrowserLoginCapture.SuggestName("alice", "https://example.com/login", new[] { "alice @ example.com", "alice @ example.com (2)" }));
    }

    [Fact]
    public void WorkspacePersistsPinnedTabFlag()
    {
        using var env = new TestEnv();
        var workspace = new WorkspaceState
        {
            Tabs = new()
            {
                new WorkspaceTab { Kind = "browser", Url = "https://example.com/", Pinned = true },
                new WorkspaceTab { Kind = "browser", Url = null, Pinned = false },
            }
        };
        env.Settings.SaveWorkspace(workspace);
        var loaded = env.Settings.LoadWorkspace();
        Assert.True(loaded.Tabs[0].Pinned);
        Assert.False(loaded.Tabs[1].Pinned);
    }

    [Fact]
    public void SavedBrowserLoginMatchesFutureVisitsAndPasswordStaysOnlyInTheVault()
    {
        using var env = new TestEnv();
        var profile = new CredentialProfile
        {
            Name = BrowserLoginCapture.SuggestName("alice", "https://example.com/login"),
            Kind = CredentialKind.Password,
            Username = "alice",
            Url = BrowserRules.OriginOf("https://example.com/login"),
        };
        var saved = env.Credentials.Save(profile, "vault-secret-value");
        Assert.True(BrowserRules.MatchesCredential(saved, "https://example.com/sign-in"));
        Assert.False(BrowserRules.MatchesCredential(saved, "https://other.example/login"));
        Assert.Equal("vault-secret-value", env.Credentials.GetPassword(saved));
        Assert.DoesNotContain("vault-secret-value", JsonSerializer.Serialize(saved));
        Assert.Single(BrowserRules.FindMatchingCredentials(env.Store.Credentials, "https://example.com/login"));
    }
}

public class TopSearchMatcherTests
{
    private static Session S(string name, string host, ConnectionProtocol protocol = ConnectionProtocol.Ssh, string? tags = null, string? notes = null)
    {
        var s = new Session { Name = name, Host = host, Protocol = protocol, Notes = notes };
        if (tags != null) s.Tags = tags.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        return s;
    }

    [Fact]
    public void EmptyQueryMatchesEverythingAtTheDefaultScore()
    {
        Assert.Equal(TopSearchMatcher.EmptyQueryScore, TopSearchMatcher.ScoreSession("", S("web", "web.example.com"), "alice"));
        Assert.Equal(TopSearchMatcher.EmptyQueryScore, TopSearchMatcher.ScoreShortcut("  ", new Shortcut { Name = "Docs", Target = "https://docs.example.com" }));
    }

    [Fact]
    public void SessionSearchMatchesNameHostUserTagsProtocolAndNotes()
    {
        var rdp = S("Build server", "10.20.30.40", ConnectionProtocol.Rdp, tags: "lab finance", notes: "quarterly close");
        Assert.True(TopSearchMatcher.ScoreSession("build", rdp, null) > 0);
        Assert.True(TopSearchMatcher.ScoreSession("10.20", rdp, null) > 0);
        Assert.True(TopSearchMatcher.ScoreSession("rdp", rdp, null) > 0);
        Assert.True(TopSearchMatcher.ScoreSession("finance", rdp, null) > 0);
        Assert.True(TopSearchMatcher.ScoreSession("quarterly", rdp, null) > 0);
        Assert.True(TopSearchMatcher.ScoreSession("alice", S("plain", "host"), "alice") > 0);
        Assert.Equal(0, TopSearchMatcher.ScoreSession("zzzz", rdp, "bob"));
    }

    [Fact]
    public void ShortcutSearchCoversNameWebsiteDescriptionCategoryAndKind()
    {
        var link = new Shortcut { Name = "GitHub", Target = "https://github.com/org/repo", Kind = ShortcutKind.Url, Description = "Source code", Category = "Work" };
        Assert.True(TopSearchMatcher.ScoreShortcut("hub", link) > 0);
        Assert.True(TopSearchMatcher.ScoreShortcut("github.com", link) > 0);
        Assert.True(TopSearchMatcher.ScoreShortcut("source", link) > 0);
        Assert.True(TopSearchMatcher.ScoreShortcut("work", link) > 0);
        Assert.True(TopSearchMatcher.ScoreShortcut("website", link) > 0);
        Assert.Equal(0, TopSearchMatcher.ScoreShortcut("nothing-matches", link));

        var folder = new Shortcut { Name = "Reports", Target = @"C:\Reports", Kind = ShortcutKind.Folder };
        Assert.True(TopSearchMatcher.ScoreShortcut("folder", folder) > 0);
        var command = new Shortcut { Name = "Disk check", Target = "Get-Volume", Kind = ShortcutKind.Command };
        Assert.True(TopSearchMatcher.ScoreShortcut("powershell", command) > 0);
        var file = new Shortcut { Name = "Runbook", Target = @"C:\runbook.pdf", Kind = ShortcutKind.File };
        Assert.True(TopSearchMatcher.ScoreShortcut("file", file) > 0);
    }

    [Fact]
    public void Shortcut_NameMatchOutranksAWeakTargetMatch()
    {
        var byName = new Shortcut { Name = "GitLab", Target = "https://gitlab.example.com", Kind = ShortcutKind.Url };
        var byTarget = new Shortcut { Name = "Work stuff", Target = "https://gitlab.example.com/very/long/path/to/repository", Kind = ShortcutKind.Url };
        Assert.True(TopSearchMatcher.ScoreShortcut("gitlab", byName) > TopSearchMatcher.ScoreShortcut("gitlab", byTarget));
    }

    [Fact]
    public void ShortcutDetailShowsFriendlyKindAndTarget()
    {
        Assert.Equal("Link - example.com/docs", TopSearchMatcher.ShortcutDetail(new Shortcut { Name = "D", Target = "https://www.example.com/docs/", Kind = ShortcutKind.Url }));
        Assert.Equal("Link - example.com", TopSearchMatcher.ShortcutDetail(new Shortcut { Name = "D", Target = "https://example.com/", Kind = ShortcutKind.Url }));
        Assert.Equal("Folder - C:\\Reports", TopSearchMatcher.ShortcutDetail(new Shortcut { Name = "R", Target = @"C:\Reports", Kind = ShortcutKind.Folder }));
        Assert.Equal("File - C:\\runbook.pdf", TopSearchMatcher.ShortcutDetail(new Shortcut { Name = "R", Target = @"C:\runbook.pdf", Kind = ShortcutKind.File }));
        Assert.Equal("Command - Get-Volume", TopSearchMatcher.ShortcutDetail(new Shortcut { Name = "D", Target = "Get-Volume", Kind = ShortcutKind.Command }));
    }
}
