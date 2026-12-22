using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Tests;

public class ConflictResolverTests
{
    private static readonly DateTimeOffset T0 = new(2025, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly FileFacts Small = new(100, T0);
    private static readonly FileFacts Big = new(1000, T0);
    private static bool Never(string _) => false;

    [Theory]
    [InlineData(ConflictPolicy.Overwrite, ConflictDecision.Overwrite)]
    [InlineData(ConflictPolicy.Skip, ConflictDecision.Skip)]
    public void FixedPolicies(ConflictPolicy policy, ConflictDecision expected)
    {
        var askCalled = false;
        var r = ConflictResolver.Resolve(policy, "a.txt", Small, Big, Never, () => { askCalled = true; return ConflictDecision.Rename; });
        Assert.Equal(expected, r.Decision);
        Assert.Equal("a.txt", r.TargetName);
        Assert.False(askCalled);
    }

    [Fact]
    public void RenamePicksNextFreeName()
    {
        var taken = new HashSet<string> { "report.txt", "report (1).txt", "report (2).txt" };
        var r = ConflictResolver.Resolve(ConflictPolicy.Rename, "report.txt", Small, Big, taken.Contains);
        Assert.Equal(ConflictDecision.Rename, r.Decision);
        Assert.Equal("report (3).txt", r.TargetName);
    }

    [Theory]
    [InlineData(10, ConflictDecision.Overwrite)]  // clearly newer
    [InlineData(2, ConflictDecision.Skip)]       // within 2 s slack
    [InlineData(0, ConflictDecision.Skip)]
    [InlineData(-60, ConflictDecision.Skip)]     // older
    public void OverwriteIfNewer(int sourceOffsetSeconds, ConflictDecision expected)
    {
        var source = new FileFacts(5, T0.AddSeconds(sourceOffsetSeconds));
        Assert.Equal(expected, ConflictResolver.Resolve(ConflictPolicy.OverwriteIfNewer, "x", source, Small, Never).Decision);
    }

    [Fact]
    public void OverwriteIfNewerWithUnknownTimesOverwrites()
    {
        Assert.Equal(ConflictDecision.Overwrite, ConflictResolver.Resolve(ConflictPolicy.OverwriteIfNewer, "x", new FileFacts(1, null), Small, Never).Decision);
        Assert.Equal(ConflictDecision.Overwrite, ConflictResolver.Resolve(ConflictPolicy.OverwriteIfNewer, "x", Small, new FileFacts(1, null), Never).Decision);
    }

    [Fact]
    public void AskUsesCallbackAndDefaultsToSkip()
    {
        Assert.Equal(ConflictDecision.Overwrite, ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Small, Big, Never, () => ConflictDecision.Overwrite).Decision);
        Assert.Equal("x (1)", ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Small, Big, Never, () => ConflictDecision.Rename).TargetName);
        Assert.Equal(ConflictDecision.Skip, ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Small, Big, Never, null).Decision);
    }

    [Fact]
    public void ResumeOnlyWhenExistingIsShorter()
    {
        Assert.Equal(ConflictDecision.Resume, ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Big, Small, Never, () => ConflictDecision.Resume).Decision);
        Assert.Equal(ConflictDecision.Skip, ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Small, Big, Never, () => ConflictDecision.Resume).Decision);
        Assert.Equal(ConflictDecision.Skip, ConflictResolver.Resolve(ConflictPolicy.Ask, "x", Small, Small, Never, () => ConflictDecision.Resume).Decision);
    }

    [Theory]
    [InlineData("report.txt", "report (1).txt")]
    [InlineData("archive.tar.gz", "archive (1).tar.gz")]
    [InlineData("backup.TAR.BZ2", "backup (1).TAR.BZ2")]
    [InlineData("logs.tar.xz", "logs (1).tar.xz")]
    [InlineData("noext", "noext (1)")]
    [InlineData(".bashrc", ".bashrc (1)")]
    [InlineData("a.b.c", "a.b (1).c")]
    public void NextAvailableNameKeepsExtensions(string name, string expected)
        => Assert.Equal(expected, ConflictResolver.NextAvailableName(name, Never));

    [Fact]
    public void NextAvailableNameFallsBackToGuidWhenEverythingIsTaken()
    {
        var name = ConflictResolver.NextAvailableName("f.txt", n => !n.Contains('-') && n.Length < 20);
        Assert.Matches(@"^f \([0-9a-f]{32}\)\.txt$", name);
    }
}

public class SafeNamesTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../etc/passwd")]
    [InlineData("..\\..\\Windows\\system.ini")]
    [InlineData("dir/file")]
    [InlineData("a\\b")]
    [InlineData("...")]
    [InlineData(" . ")]
    public void UnusableOrTraversalNamesAreRejected(string name) => Assert.Null(SafeNames.ToLocalFileName(name));

    [Theory]
    [InlineData("normal.txt", "normal.txt")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("Nul.tar.gz", "_Nul.tar.gz")]
    [InlineData("LPT1.log", "_LPT1.log")]
    [InlineData("COM9", "_COM9")]
    [InlineData("CONSOLE.txt", "CONSOLE.txt")]
    [InlineData("a:b", "a_b")]
    [InlineData("what?.txt", "what_.txt")]
    [InlineData("star*name", "star_name")]
    [InlineData("pipe|<>\"", "pipe____")]
    [InlineData("ctl\u0001x", "ctl_x")]
    [InlineData("trailing. . ", "trailing")]
    [InlineData("ünïcødé ✓.md", "ünïcødé ✓.md")]
    public void NamesAreSanitisedForWindows(string remote, string expected) => Assert.Equal(expected, SafeNames.ToLocalFileName(remote));

    [Fact]
    public void LongNamesAreTruncated()
    {
        var name = SafeNames.ToLocalFileName(new string('x', 300) + ".txt")!;
        Assert.Equal(240, name.Length);
    }

    [Fact]
    public void IsInsideDetectsEscapes()
    {
        var root = Path.Combine(Path.GetTempPath(), "rh-root");
        Assert.True(SafeNames.IsInside(root, Path.Combine(root, "a.txt")));
        Assert.True(SafeNames.IsInside(root, Path.Combine(root, "sub", "..", "b.txt")));
        Assert.True(SafeNames.IsInside(root + Path.DirectorySeparatorChar, Path.Combine(root, "c")));
        Assert.False(SafeNames.IsInside(root, Path.Combine(root, "..", "evil.txt")));
        Assert.False(SafeNames.IsInside(root, root + "-sibling\\x.txt")); // prefix trick
        Assert.False(SafeNames.IsInside(root, root));
        Assert.False(SafeNames.IsInside(root, @"C:\Windows\x"));
    }

    [Theory]
    [InlineData("ok.txt", true)]
    [InlineData("with space", true)]
    [InlineData("back\\slash", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("bell\u0007", false)]
    public void ValidateRemoteName(string name, bool valid) => Assert.Equal(valid, SafeNames.ValidateRemoteName(name) == null);

    [Fact]
    public void ValidateRemoteNameLength()
    {
        Assert.Null(SafeNames.ValidateRemoteName(new string('a', 255)));
        Assert.NotNull(SafeNames.ValidateRemoteName(new string('a', 256)));
    }

    [Theory]
    [InlineData("/home/u", "f", "/home/u/f")]
    [InlineData("/home/u/", "f", "/home/u/f")]
    [InlineData("/", "f", "/f")]
    public void CombineRemote(string dir, string name, string expected) => Assert.Equal(expected, SafeNames.CombineRemote(dir, name));

    [Theory]
    [InlineData("/home/u/f.txt", "/home/u")]
    [InlineData("/home/u/dir/", "/home/u")]
    [InlineData("/f", "/")]
    [InlineData("/", "/")]
    [InlineData("", "/")]
    [InlineData("/C:/Users/me", "/C:/Users")]
    public void RemoteParent(string path, string expected) => Assert.Equal(expected, SafeNames.RemoteParent(path));

    [Theory]
    [InlineData("/home/u/f.txt", "f.txt")]
    [InlineData("/home/u/dir/", "dir")]
    [InlineData("plain", "plain")]
    public void RemoteFileName(string path, string expected) => Assert.Equal(expected, SafeNames.RemoteFileName(path));
}
