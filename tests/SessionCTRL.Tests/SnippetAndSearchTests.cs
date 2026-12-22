using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Search;
using SessionCTRL.Core.Snippets;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Tests;

public class SnippetTests
{
    private static readonly Dictionary<string, string> Vars = SnippetExpander.BuildVariables("web01.example.com", 2222, "deploy", "Web 01");

    [Fact]
    public void BuiltInVariablesExpand()
    {
        Assert.Equal("ssh deploy@web01.example.com -p 2222 # Web 01",
            SnippetExpander.Expand("ssh {user}@{host} -p {port} # {session}", Vars));
        Assert.Equal("web01.example.com deploy", SnippetExpander.Expand("{hostname} {username}", Vars));
        Assert.Equal("WEB01.EXAMPLE.COM".ToLowerInvariant(), SnippetExpander.Expand("{HOST}", Vars)); // names are case-insensitive
    }

    [Fact]
    public void MissingUserBecomesEmpty()
    {
        var vars = SnippetExpander.BuildVariables("h", 22, null, "s");
        Assert.Equal("@h", SnippetExpander.Expand("{user}@{host}", vars));
    }

    [Fact]
    public void DateAndTimeExpand()
    {
        Assert.Matches(@"^backup-\d{4}-\d{2}-\d{2}\.tar$", SnippetExpander.Expand("backup-{date}.tar", Vars));
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", SnippetExpander.Expand("{time}", Vars));
    }

    [Fact]
    public void EscapedBracesAreLiteral()
    {
        Assert.Equal("{host}", SnippetExpander.Expand("{{host}}", Vars));
        Assert.Equal("awk '{print $1}'", SnippetExpander.Expand("awk '{{print $1}}'", Vars));
        Assert.Equal("{prompt:X}", SnippetExpander.Expand("{{prompt:X}}", Vars));
        Assert.Empty(SnippetExpander.GetPrompts("{{prompt:X}} {{secret:Y}}"));
    }

    [Fact]
    public void UnknownVariablesAndStrayBracesAreLeftIntact()
    {
        Assert.Equal("{unknown} {1} { host } {", SnippetExpander.Expand("{unknown} {1} { host } {", Vars));
        Assert.Equal("for i in $(seq 3); do echo $i; done", SnippetExpander.Expand("for i in $(seq 3); do echo $i; done", Vars));
    }

    [Fact]
    public void PromptsAndSecretsAreCollectedOnce()
    {
        var body = "mysql -u {prompt:User} -p{secret:DB password} -h {host} {prompt:User} {prompt}";
        var prompts = SnippetExpander.GetPrompts(body);
        Assert.Equal(3, prompts.Count);
        Assert.Equal(new SnippetPrompt("User", false, "{prompt:User}"), prompts[0]);
        Assert.Equal(new SnippetPrompt("DB password", true, "{secret:DB password}"), prompts[1]);
        Assert.Equal(new SnippetPrompt("Value", false, "{prompt}"), prompts[2]);

        var values = new Dictionary<string, string>
        {
            ["{prompt:User}"] = "root",
            ["{secret:DB password}"] = "pa$$",
            ["{prompt}"] = "x",
        };
        Assert.Equal("mysql -u root -ppa$$ -h web01.example.com root x", SnippetExpander.Expand(body, Vars, values));
    }

    [Fact]
    public void UnansweredPromptsExpandToEmpty()
    {
        Assert.Equal("echo ", SnippetExpander.Expand("echo {secret:Token}", Vars));
        Assert.Equal("echo ", SnippetExpander.Expand("echo {prompt:Name}", Vars, new Dictionary<string, string>()));
    }

    [Fact]
    public void PromptValuesAreNotReExpanded()
    {
        var values = new Dictionary<string, string> { ["{prompt:X}"] = "{host}" };
        Assert.Equal("{host}", SnippetExpander.Expand("{prompt:X}", Vars, values));
    }
}

public class FuzzyMatcherTests
{
    [Fact]
    public void ConsecutiveWordStartMatchesRankHigher()
    {
        Assert.True(FuzzyMatcher.Score("pdb", "prod-db-01") > FuzzyMatcher.Score("pdb", "upload-backup"));
        Assert.True(FuzzyMatcher.Score("web", "web-01") > FuzzyMatcher.Score("web", "my-webserver"));
        Assert.True(FuzzyMatcher.Score("api", "api") > FuzzyMatcher.Score("api", "api-gateway-production"));
    }

    [Fact]
    public void RanksAListSensibly()
    {
        var candidates = new[] { "upload-backup", "prod-db-01", "staging-web", "prod-database-replica", "pdb" };
        var ranked = candidates.Select(c => (c, s: FuzzyMatcher.Score("pdb", c))).Where(x => x.s >= 0).OrderByDescending(x => x.s).Select(x => x.c).ToList();
        Assert.Equal("pdb", ranked[0]);
        Assert.Equal("prod-db-01", ranked[1]);
        Assert.DoesNotContain("staging-web", ranked);
        Assert.Equal("upload-backup", ranked[^1]);
    }

    [Theory]
    [InlineData("xyz", "abc")]
    [InlineData("ba", "ab")]
    [InlineData("abcd", "abc")]
    [InlineData("a", "")]
    public void NoMatchReturnsMinusOne(string query, string candidate) => Assert.Equal(-1, FuzzyMatcher.Score(query, candidate));

    [Fact]
    public void EmptyQueryMatchesEverything()
    {
        Assert.Equal(0, FuzzyMatcher.Score("", "anything"));
        Assert.Equal(0, FuzzyMatcher.Score("", ""));
    }

    [Fact]
    public void MatchingIsCaseInsensitiveButExactCaseScoresHigher()
    {
        Assert.True(FuzzyMatcher.Score("DB", "db-server") >= 0);
        Assert.True(FuzzyMatcher.Score("db", "db-server") > FuzzyMatcher.Score("DB", "db-server"));
        Assert.True(FuzzyMatcher.Score("pd", "pxxDb") > FuzzyMatcher.Score("pd", "pxxdb")); // camelCase word start
    }

    [Fact]
    public void SpacesInQueryAreIgnored()
    {
        Assert.True(FuzzyMatcher.Score("prod db", "prod-db") >= 0);
        Assert.True(FuzzyMatcher.Score("prod db ", "prod-db") >= 0);
        Assert.Equal(-1, FuzzyMatcher.Score("prod x", "prod-db"));
    }

    [Fact]
    public void CollectsMatchedPositions()
    {
        var positions = new List<int>();
        Assert.True(FuzzyMatcher.Match("pdb", "prod-db-01", positions) > 0);
        Assert.Equal(new[] { 0, 3, 6 }, positions);
    }

    [Fact]
    public void BestScoreUsesWeightsAndIgnoresEmptyFields()
    {
        var nameOnly = FuzzyMatcher.BestScore("web", ("web-01", 3), (null, 1), ("", 1));
        Assert.Equal(FuzzyMatcher.Score("web", "web-01") * 3, nameOnly);
        var hostWins = FuzzyMatcher.BestScore("db", ("frontend", 3), ("db01.internal", 1));
        Assert.Equal(FuzzyMatcher.Score("db", "db01.internal"), hostWins);
        Assert.Equal(-1, FuzzyMatcher.BestScore("zzz", ("abc", 2), ("def", 1)));
    }
}

public class ReconnectPolicyTests
{
    [Fact]
    public void ExponentialBackoffWithoutJitter()
    {
        var p = new ReconnectPolicy { JitterFraction = 0 };
        var delays = Enumerable.Range(1, 8).Select(a => p.GetDelay(a)!.Value.TotalSeconds).ToArray();
        Assert.Equal(new double[] { 1, 2, 4, 8, 16, 30, 30, 30 }, delays);
        Assert.Null(p.GetDelay(9));
        Assert.Null(p.GetDelay(0));
        Assert.Null(p.GetDelay(-1));
    }

    [Fact]
    public void JitterStaysWithinBoundsAndNeverExceedsMax()
    {
        var p = new ReconnectPolicy { InitialDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromSeconds(10), MaxAttempts = 5, JitterFraction = 0.2 };
        var rnd = new Random(42);
        for (var i = 0; i < 500; i++)
        {
            var d1 = p.GetDelay(1, rnd)!.Value.TotalMilliseconds;
            Assert.InRange(d1, 1600, 2400);
            var d5 = p.GetDelay(5, rnd)!.Value.TotalMilliseconds; // base 32 s capped to 10 s
            Assert.InRange(d5, 8000, 10000);
        }
        Assert.Null(p.GetDelay(6, rnd));
    }

    [Fact]
    public void SeededRandomIsDeterministic()
    {
        var p = new ReconnectPolicy();
        Assert.Equal(p.GetDelay(3, new Random(7)), p.GetDelay(3, new Random(7)));
    }

    [Theory]
    [InlineData(FailureKind.Network, true)]
    [InlineData(FailureKind.Timeout, true)]
    [InlineData(FailureKind.Protocol, true)]
    [InlineData(FailureKind.Unknown, true)]
    [InlineData(FailureKind.Authentication, false)]
    [InlineData(FailureKind.HostKeyChanged, false)]
    [InlineData(FailureKind.HostKeyRejected, false)]
    [InlineData(FailureKind.Cancelled, false)]
    [InlineData(FailureKind.Configuration, false)]
    public void OnlyTransientFailuresAreRetryable(FailureKind kind, bool retryable) => Assert.Equal(retryable, ReconnectPolicy.IsRetryable(kind));

    [Fact]
    public void ConnectionStatusHelpers()
    {
        Assert.True(new ConnectionStatus(ConnectionState.Reconnecting).IsActive);
        Assert.False(new ConnectionStatus(ConnectionState.Failed).IsActive);
        Assert.Equal("Not connected", ConnectionStatus.Idle.Label);
        Assert.NotNull(new ConnectionStatus(ConnectionState.Failed, Failure: FailureKind.HostKeyChanged).Suggestion);
        Assert.Null(new ConnectionStatus(ConnectionState.Connected).Suggestion);
    }
}

public class ScpParseLsTests
{
    [Fact]
    public void ParsesGnuEpochFormatIncludingSymlinksAndSpaces()
    {
        const string output =
            "total 24\n" +
            "drwxr-xr-x  5 alice staff 4096 1700000000 .\n" +
            "drwxr-xr-x 12 root  root  4096 1700000001 ..\n" +
            "-rw-r--r--  1 alice staff 1234 1700000100 file name with  spaces.txt\r\n" +
            "lrwxrwxrwx  1 alice staff    7 1700000200 latest -> releases/v2\n" +
            "drwx------  3 alice staff 4096 1700000300 subdir\n" +
            "-rwsr-xr-t  1 root  root     0 1700000400 setuid\n" +
            "\n";
        var entries = ScpFileSystem.ParseLs(output, "/home/alice", epochTimes: true);
        Assert.Equal(new[] { "file name with  spaces.txt", "latest", "subdir", "setuid" }, entries.Select(e => e.Name));

        var file = entries[0];
        Assert.Equal("/home/alice/file name with  spaces.txt", file.FullPath);
        Assert.False(file.IsDirectory);
        Assert.False(file.IsSymlink);
        Assert.Equal(1234, file.Size);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000100), file.ModifiedUtc);
        Assert.Equal(Convert.ToInt32("644", 8), file.Permissions);
        Assert.Equal("alice", file.Owner);
        Assert.Equal("-rw-r--r--", file.PermissionsText);

        var link = entries[1];
        Assert.True(link.IsSymlink);
        Assert.Equal("latest", link.Name);
        Assert.Equal("/home/alice/latest", link.FullPath);
        Assert.Equal(7, link.Size);

        var dir = entries[2];
        Assert.True(dir.IsDirectory);
        Assert.Equal(Convert.ToInt32("700", 8), dir.Permissions);
        Assert.Equal("drwx------", dir.PermissionsText);

        Assert.Equal(Convert.ToInt32("755", 8), entries[3].Permissions); // s and t count as executable
    }

    [Fact]
    public void ParsesTraditionalFormatWithoutTimes()
    {
        const string output =
            "total 8\n" +
            "-rw-r--r-- 1 bob users 42 Jan  1 12:00 notes.txt\n" +
            "drwxr-xr-x 2 bob users 4096 Dec 31  2023 old stuff\n";
        var entries = ScpFileSystem.ParseLs(output, "/srv/", epochTimes: false);
        Assert.Equal(2, entries.Count);
        Assert.Equal("notes.txt", entries[0].Name);
        Assert.Equal("/srv/notes.txt", entries[0].FullPath);
        Assert.Equal(42, entries[0].Size);
        Assert.Null(entries[0].ModifiedUtc);
        Assert.Equal("old stuff", entries[1].Name);
        Assert.True(entries[1].IsDirectory);
    }

    [Fact]
    public void IgnoresGarbageAndUnsafeNames()
    {
        const string output =
            "short\n" +
            "-rw-r--r-- 1 a b 1 1700000000 evil/../../name\n" +
            "-rw-r--r-- 1 a b\n";
        Assert.Empty(ScpFileSystem.ParseLs(output, "/", epochTimes: true));
    }

    [Theory]
    [InlineData(0b111_101_101, false, "-rwxr-xr-x")]
    [InlineData(0b110_100_000, true, "drw-r-----")]
    [InlineData(0, false, "----------")]
    public void FormatPermissions(int mode, bool isDir, string expected) => Assert.Equal(expected, RemoteEntry.FormatPermissions(mode, isDir));
}
