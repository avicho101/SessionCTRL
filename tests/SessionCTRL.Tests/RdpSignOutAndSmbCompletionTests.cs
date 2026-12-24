using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Smb;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Tests;

public class RdpSignOutTests
{
    private static RdpSignOutContext Ready(bool external = false, bool control = true, ConnectionState? state = ConnectionState.Connected,
        string? host = "10.0.0.5", string? user = "alice", string? domain = "CORP", bool password = true)
        => new(external, control, state, host, user, domain, password);

    [Fact]
    public void SignOutIsAllowedOnlyWhenConnectedEmbeddedWithCredentials()
    {
        Assert.True(RdpSignOutPolicy.Evaluate(Ready()).CanSignOut);
        Assert.True(RdpSignOutPolicy.Evaluate(Ready(domain: null)).CanSignOut);
    }

    [Fact]
    public void SignOutExplainsEveryUnavailableState()
    {
        var idle = RdpSignOutPolicy.Evaluate(Ready(state: ConnectionState.Idle));
        Assert.False(idle.CanSignOut);
        Assert.Contains("Connect first", idle.Reason);
        Assert.Contains("Disconnect only closes the window", idle.Reason);

        Assert.Contains("Wait until", RdpSignOutPolicy.Evaluate(Ready(state: ConnectionState.Connecting)).Reason);
        Assert.Contains("external", RdpSignOutPolicy.Evaluate(Ready(external: true)).Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("control is not available", RdpSignOutPolicy.Evaluate(Ready(control: false)).Reason);
        Assert.Contains("user name", RdpSignOutPolicy.Evaluate(Ready(user: "")).Reason);
        Assert.Contains("password", RdpSignOutPolicy.Evaluate(Ready(password: false)).Reason);
        Assert.Contains("host name", RdpSignOutPolicy.Evaluate(Ready(host: "")).Reason);
        Assert.All(new[]
        {
            RdpSignOutPolicy.Evaluate(Ready(state: ConnectionState.Failed)),
            RdpSignOutPolicy.Evaluate(Ready(external: true)),
            RdpSignOutPolicy.Evaluate(Ready(control: false)),
            RdpSignOutPolicy.Evaluate(Ready(user: null)),
            RdpSignOutPolicy.Evaluate(Ready(password: false)),
        }, a => Assert.False(string.IsNullOrWhiteSpace(a.Reason)));
    }

    [Fact]
    public void AccountNamesFormatSplitAndMatchRemoteSessions()
    {
        Assert.Equal(@"CORP\alice", RdpSessionAccount.Format("alice", "CORP"));
        Assert.Equal("alice@corp.example", RdpSessionAccount.Format("alice@corp.example", "CORP"));
        Assert.Equal("alice", RdpSessionAccount.Format("alice", "."));
        Assert.Equal(("alice", "CORP"), RdpSessionAccount.Split(@"CORP\alice"));
        Assert.Equal(("alice", "corp.example"), RdpSessionAccount.Split("alice@corp.example"));
        Assert.Equal(("alice", (string?)null), RdpSessionAccount.Split("alice"));

        Assert.True(RdpSessionAccount.Matches("alice", "ALICE", "PC01"));
        Assert.True(RdpSessionAccount.Matches(@"CORP\alice", "alice", "CORP"));
        Assert.False(RdpSessionAccount.Matches(@"OTHER\alice", "alice", "CORP"));
        Assert.False(RdpSessionAccount.Matches("bob", "alice", "CORP"));
        Assert.True(RdpSessionAccount.Matches("alice@corp.example", "alice", "corp.example"));
        // WTS reports the NetBIOS domain while the RDP account may carry the DNS domain or a UPN.
        Assert.True(RdpSessionAccount.Matches(@"corp.example\alice", "alice", "CORP"));
        Assert.True(RdpSessionAccount.Matches("alice@corp.example", "alice", "CORP"));
        Assert.True(RdpSessionAccount.Matches(@"CORP\alice", "alice", "corp.example"));
        Assert.True(RdpSessionAccount.Matches(@"corp.example\alice", "alice", ""));
        Assert.True(RdpSessionAccount.DomainsMatch("corp.example", "CORP"));
        Assert.False(RdpSessionAccount.DomainsMatch("other.example", "CORP"));
        Assert.False(RdpSessionAccount.Matches(@"other.example\alice", "alice", "CORP"));
        Assert.True(RdpSessionAccount.IsRemoteDesktopStation("RDP-Tcp#0"));
        Assert.False(RdpSessionAccount.IsRemoteDesktopStation("Console"));
        Assert.False(RdpSessionAccount.IsRemoteDesktopStation(""));
    }

    [Fact]
    public void SignOutScriptUsesWinRmWithDpapiCredentialsAndQuotesTheUser()
    {
        var script = RemoteWindowsScripts.BuildSignOutScript("pc'01", @"C:\temp\cred.bin", @"CORP\o'brien");
        Assert.Contains("New-PSSession -ComputerName 'pc''01' -Credential $__scCred -ErrorAction Stop", script);
        Assert.Contains("ProtectedData]::Unprotect", script);
        Assert.Contains(@"-ArgumentList 'CORP\o''brien'", script);
        Assert.Contains("WTSLogoffSession", script);
        Assert.Contains("DomainsMatch", script);
        Assert.Contains("StartsWith(\"RDP\"", script);
        Assert.Contains("Remove-PSSession", script);
        Assert.DoesNotContain("-ArgumentList 'CORP\\o'brien'", script);
        Assert.Throws<ArgumentException>(() => RemoteWindowsScripts.BuildSignOutScript("pc", null, " "));
    }

    [Fact]
    public void AgentAndProtocolCarryTheLogoffRequestWithTheTargetUser()
    {
        var request = RemoteSmbServiceProtocol.BuildRequest(7, "logoff", null, @"CORP\alice");
        Assert.Contains("\"op\":\"logoff\"", request);
        Assert.Contains("\"user\":\"CORP\\\\alice\"", request);
        Assert.DoesNotContain("\"name\"", request);

        var source = RemoteAgentCompiler.ReadSource();
        Assert.Contains("op == \"logoff\"", source);
        Assert.Contains("SignOutRdpUser", source);
        Assert.Contains("WTSLogoffSession", source);
        Assert.Contains("DomainsMatch", source);
        Assert.Contains("StartsWith(\"RDP\"", source);
        Assert.Contains("JsonText.GetString(request, \"user\")", source);
    }

    [Fact]
    public void RemoteSignOutDetectsLocalHosts()
    {
        Assert.True(RemoteSignOutService.IsLocalHost("localhost"));
        Assert.True(RemoteSignOutService.IsLocalHost("127.0.0.1"));
        Assert.True(RemoteSignOutService.IsLocalHost("::1"));
        Assert.True(RemoteSignOutService.IsLocalHost(Environment.MachineName));
        Assert.False(RemoteSignOutService.IsLocalHost("192.0.2.10"));
        Assert.False(RemoteSignOutService.IsLocalHost(""));
    }

    [Fact]
    public async Task LocalSignOutWithNoRdpSessionFailsWithClearMessageInsteadOfThrowing()
    {
        using var env = new TestEnv();
        var service = new RemoteSignOutService(new SessionCTRL.Infrastructure.Storage.AppPaths(env.Dir.Path));
        var result = await service.SignOutAsync("127.0.0.1", "no-such-user-" + Guid.NewGuid().ToString("N"), "irrelevant", null);
        Assert.False(result.Ok);
        Assert.Equal(ServiceTransportUsed.Local, result.Transport);
        Assert.Contains("No signed-in Remote Desktop session", result.Error);
    }
}

public class SmbDestinationCompletionTests
{
    [Theory]
    [InlineData("10.5.45.7/c$/", SmbCompletionLevel.Folder, "10.5.45.7", "c$", @"\\10.5.45.7\c$", "10.5.45.7/c$/", "", "/")]
    [InlineData("10.5.45.7/c$/Back", SmbCompletionLevel.Folder, "10.5.45.7", "c$", @"\\10.5.45.7\c$", "10.5.45.7/c$/", "Back", "/")]
    [InlineData("10.5.45.7/c$/Back/", SmbCompletionLevel.Folder, "10.5.45.7", "c$", @"\\10.5.45.7\c$\Back", "10.5.45.7/c$/Back/", "", "/")]
    [InlineData("10.5.45.7/", SmbCompletionLevel.ServerShares, "10.5.45.7", null, @"\\10.5.45.7", "10.5.45.7/", "", "/")]
    [InlineData("10.5.45.7/c", SmbCompletionLevel.ServerShares, "10.5.45.7", null, @"\\10.5.45.7", "10.5.45.7/", "c", "/")]
    [InlineData(@"\\server\share\", SmbCompletionLevel.Folder, "server", "share", @"\\server\share", @"\\server\share\", "", "\\")]
    [InlineData(@"\\server\share\Pro", SmbCompletionLevel.Folder, "server", "share", @"\\server\share", @"\\server\share\", "Pro", "\\")]
    [InlineData(@"\\server\", SmbCompletionLevel.ServerShares, "server", null, @"\\server", @"\\server\", "", "\\")]
    [InlineData("//server/", SmbCompletionLevel.ServerShares, "server", null, @"\\server", "//server/", "", "/")]
    [InlineData(@"\\server\sh", SmbCompletionLevel.ServerShares, "server", null, @"\\server", @"\\server\", "sh", "\\")]
    public void ParsesNetworkQueriesAtShareAndFolderLevels(string input, SmbCompletionLevel level, string server, string? share,
        string directory, string prefix, string partial, string separator)
    {
        Assert.True(SmbDestinationCompletion.TryParseQuery(input, out var query));
        Assert.False(query.IsLocal);
        Assert.Equal(level, query.Level);
        Assert.Equal(server, query.Server);
        Assert.Equal(share, query.Share);
        Assert.Equal(directory, query.DirectoryPath);
        Assert.Equal(prefix, query.TextPrefix);
        Assert.Equal(partial, query.Partial);
        Assert.Equal(separator, query.Separator);
    }

    [Theory]
    [InlineData(@"D:\Projects\Ba", @"D:\Projects", @"D:\Projects\", "Ba", @"D:\Projects\Backups\", "Backups")]
    [InlineData(@"D:\Pro", @"D:\", @"D:\", "Pro", @"D:\Projects\", "Projects")]
    [InlineData(@"D:/Pro", @"D:\", @"D:/", "Pro", @"D:/Projects/", "Projects")]
    [InlineData(@"D:\Projects\", @"D:\Projects", @"D:\Projects\", "", null, null)]
    public void ParsesLocalQueries(string input, string directory, string prefix, string partial, string? expectedPath, string? expectedName)
    {
        Assert.True(SmbDestinationCompletion.TryParseQuery(input, out var query));
        Assert.True(query.IsLocal);
        Assert.Equal(SmbCompletionLevel.Folder, query.Level);
        Assert.Equal(directory, query.DirectoryPath);
        Assert.Equal(prefix, query.TextPrefix);
        Assert.Equal(partial, query.Partial);
        if (expectedName != null)
        {
            var suggestion = Assert.Single(SmbDestinationCompletion.Filter(query, new[] { expectedName, "Other" }, SmbSuggestionKind.Folder));
            Assert.Equal(expectedPath, suggestion.Path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("D:")]
    [InlineData("10.5.45.7")]
    [InlineData("\\\\server")]
    [InlineData("\"10.5.45.7/c$/\"")]
    [InlineData(@"\\server\\folder")]
    public void RejectsInputsWithoutAFolderToComplete(string input)
    {
        Assert.False(SmbDestinationCompletion.TryParseQuery(input, out _));
    }

    [Fact]
    public void FiltersSharesAndFoldersByPrefixPreservingTypedStyle()
    {
        Assert.True(SmbDestinationCompletion.TryParseQuery("10.5.45.7/c$/", out var query));
        var names = new[] { "Users", "backups", "Backups Old", ".hidden", "..", "a\\b", "BACKUPS", "Projects" };
        var suggestions = SmbDestinationCompletion.Filter(query, names, SmbSuggestionKind.Folder);
        var suggestNames = suggestions.Select(s => s.Name).ToList();
        Assert.Equal(5, suggestNames.Count);
        Assert.Contains("backups", suggestNames);
        Assert.Contains("Backups Old", suggestNames);
        Assert.Contains("Projects", suggestNames);
        Assert.Contains("Users", suggestNames);
        Assert.Contains(".hidden", suggestNames);
        Assert.DoesNotContain(suggestNames, n => n is "." or ".." || n.Contains('\\'));
        Assert.Equal(suggestNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), suggestNames);
        Assert.All(suggestions, s => Assert.StartsWith("10.5.45.7/c$/", s.Path));
        Assert.All(suggestions, s => Assert.EndsWith("/", s.Path));

        Assert.True(SmbDestinationCompletion.TryParseQuery("10.5.45.7/c$/BA", out var filtered));
        Assert.Equal(2, SmbDestinationCompletion.Filter(filtered, names, SmbSuggestionKind.Folder).Count);

        Assert.True(SmbDestinationCompletion.TryParseQuery("10.5.45.7/c", out var shares));
        var shareSuggestions = SmbDestinationCompletion.Filter(shares, new[] { "C$", "IPC$", "d$", "Users" }, SmbSuggestionKind.Share);
        Assert.Equal(new[] { "C$" }, shareSuggestions.Select(s => s.Name));
        Assert.Equal("10.5.45.7/C$/", shareSuggestions[0].Path);
        Assert.Equal(SmbSuggestionKind.Share, shareSuggestions[0].Kind);
        Assert.Equal("Icon.Server", shareSuggestions[0].IconKey);
        Assert.Equal("Icon.Folder", suggestions[0].IconKey);
    }

    [Fact]
    public async Task LocalSuggesterListsRealFoldersAndUpdatesInsideSubfolders()
    {
        using var dir = new TempDir("smbsuggest");
        Directory.CreateDirectory(dir.Combine("Projects", "Alpha"));
        Directory.CreateDirectory(dir.Combine("Projects", "Archive"));
        Directory.CreateDirectory(dir.Combine("Projects", "Beta"));
        Directory.CreateDirectory(dir.Combine("Photos"));
        var suggester = new SmbPathSuggester();

        var root = await suggester.GetSuggestionsAsync(dir.Path + Path.DirectorySeparatorChar, null);
        Assert.False(root.Unavailable);
        Assert.Equal(new[] { "Photos", "Projects" }, root.Suggestions.Select(s => s.Name));

        var inside = await suggester.GetSuggestionsAsync(Path.Combine(dir.Path, "Projects") + Path.DirectorySeparatorChar, null);
        Assert.Equal(new[] { "Alpha", "Archive", "Beta" }, inside.Suggestions.Select(s => s.Name));
        Assert.All(inside.Suggestions, s => Assert.StartsWith(Path.Combine(dir.Path, "Projects") + Path.DirectorySeparatorChar, s.Path));

        var partial = await suggester.GetSuggestionsAsync(Path.Combine(dir.Path, "Projects", "Al"), null);
        Assert.Equal("Alpha", Assert.Single(partial.Suggestions).Name);

        var missing = await suggester.GetSuggestionsAsync(Path.Combine(dir.Path, "NoSuchFolder") + Path.DirectorySeparatorChar, null);
        Assert.Empty(missing.Suggestions);
        Assert.True(missing.Unavailable);

        var unreachable = await suggester.GetSuggestionsAsync(@"\\127.0.0.1\NoSuchShare-SessionCTRL\", null);
        Assert.Empty(unreachable.Suggestions);
        // Unreachable shares never throw from the suggester; they return a quiet unavailable result.
        Assert.True(unreachable.Unavailable);
    }

    [Fact]
    public async Task SuggesterHonorsCancellationAndNeverThrows()
    {
        using var dir = new TempDir("smbsuggest");
        Directory.CreateDirectory(dir.Combine("One"));
        var suggester = new SmbPathSuggester();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => suggester.GetSuggestionsAsync(dir.Path + "\\", null, cts.Token));
    }

    [Fact]
    public void ShorthandNetworkPathIsAcceptedByCopyPathParser()
    {
        Assert.True(SmbPath.TryParse("10.5.45.7/c$/Backups", out var path, out var error), error);
        Assert.Equal(SmbPathKind.Unc, path.Kind);
        Assert.Equal(@"\\10.5.45.7\c$\Backups", path.FullPath);
        Assert.Equal("10.5.45.7", path.Server);
        Assert.Equal("c$", path.Share);
        Assert.True(SmbPath.TryParse("localhost/share/Sub/", out var local, out error), error);
        Assert.Equal(@"\\localhost\share\Sub", local.FullPath);
        Assert.False(SmbPath.TryParse(@"relative\folder", out _, out _));
    }
}
