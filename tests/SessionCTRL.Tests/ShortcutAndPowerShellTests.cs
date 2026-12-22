using SessionCTRL.Core.Models;
using SessionCTRL.Core.PowerShell;
using SessionCTRL.Core.Shortcuts;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class ShortcutAndPowerShellTests
{
    [Theory]
    [InlineData("https://example.com/path?q=1", "https://example.com/path?q=1")]
    [InlineData("  http://example.com  ", "http://example.com/")]
    [InlineData("example.com/docs", "https://example.com/docs")]
    [InlineData("www.example.org", "https://www.example.org/")]
    public void NormalizesValidUrls(string input, string expected)
    {
        Assert.True(ShortcutRules.TryNormalizeUrl(input, out var uri));
        Assert.Equal(expected, uri.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://example.com/file")]
    [InlineData(".hidden")]
    public void RejectsNonWebUrls(string? input)
    {
        Assert.False(ShortcutRules.TryNormalizeUrl(input, out _));
    }

    [Fact]
    public void DefaultUrlNameUsesPathOrHost()
    {
        Assert.Equal("example.com", ShortcutRules.DefaultNameForUrl(new Uri("https://www.example.com/")));
        Assert.Equal("release notes · github.com", ShortcutRules.DefaultNameForUrl(new Uri("https://github.com/org/release-notes/")));
    }

    [Fact]
    public void ParsesDroppedAddressBarUrlFromPlainText()
    {
        var c = ShortcutRules.ParseUrlDrop(text: "https://learn.microsoft.com/en-us/powershell/");
        Assert.NotNull(c);
        Assert.Equal(ShortcutKind.Url, c!.Kind);
        Assert.Equal("https://learn.microsoft.com/en-us/powershell/", c.Target);
        Assert.Null(c.Name);
    }

    [Fact]
    public void ParsesFirefoxMozUrlWithTitle()
    {
        var c = ShortcutRules.ParseUrlDrop(mozUrl: "https://example.org/page\nExample Page");
        Assert.NotNull(c);
        Assert.Equal("https://example.org/page", c!.Target);
        Assert.Equal("Example Page", c.Name);
    }

    [Fact]
    public void ParsesChromeHtmlFragmentWithTitle()
    {
        var html = "<meta charset='utf-8'><a href=\"https://docs.github.com/en/actions\">GitHub Actions &amp; Workflows</a>";
        var c = ShortcutRules.ParseUrlDrop(html: html, text: "https://docs.github.com/en/actions");
        Assert.NotNull(c);
        Assert.Equal("https://docs.github.com/en/actions", c!.Target);
        Assert.Equal("GitHub Actions & Workflows", c.Name);
    }

    [Fact]
    public void ParsesUriListAndTitleUrlPairs()
    {
        var c1 = ShortcutRules.ParseUrlDrop(uriList: "# comment\r\nhttps://example.net/a\r\nhttps://example.net/b");
        Assert.Equal("https://example.net/a", c1!.Target);
        var c2 = ShortcutRules.ParseUrlDrop(text: "My Dashboard\nhttps://dash.example.com/ui");
        Assert.Equal("https://dash.example.com/ui", c2!.Target);
        Assert.Equal("My Dashboard", c2.Name);
    }

    [Fact]
    public void ParsesUrlInsideSurroundingTextAndStripsTrailingPunctuation()
    {
        var c = ShortcutRules.ParseUrlDrop(text: "See (https://example.com/faq), then continue.");
        Assert.NotNull(c);
        Assert.Equal("https://example.com/faq", c!.Target);
    }

    [Fact]
    public void FromPathsClassifiesFilesAndFolders()
    {
        using var dir = new TempDir("sc");
        var folder = dir.Combine("Projects");
        Directory.CreateDirectory(folder);
        var file = dir.Combine("notes.txt");
        File.WriteAllText(file, "hello");
        var list = ShortcutRules.FromPaths(new[] { folder, file, "https://example.com/x" });
        Assert.Equal(3, list.Count);
        Assert.Equal(ShortcutKind.Folder, list[0].Kind);
        Assert.Equal("Projects", list[0].Name);
        Assert.Equal(ShortcutKind.File, list[1].Kind);
        Assert.Equal("notes", list[1].Name);
        Assert.Equal(ShortcutKind.Url, list[2].Kind);
    }

    [Fact]
    public void ValidatesShortcutFieldsByKind()
    {
        Assert.Null(ShortcutRules.Validate(ShortcutKind.Url, "Docs", "https://example.com"));
        Assert.NotNull(ShortcutRules.Validate(ShortcutKind.Url, "Docs", "not-a-url"));
        Assert.NotNull(ShortcutRules.Validate(ShortcutKind.Url, "", "https://example.com"));
        Assert.Null(ShortcutRules.Validate(ShortcutKind.Command, "Processes", "Get-Process"));
        Assert.NotNull(ShortcutRules.Validate(ShortcutKind.File, "File", "   "));
    }

    [Fact]
    public void PowerShellQuickCommandLibraryIsWellFormed()
    {
        Assert.NotEmpty(PowerShellLibrary.QuickCommands);
        Assert.Equal(PowerShellLibrary.QuickCommands.Select(q => q.Name).Distinct().Count(), PowerShellLibrary.QuickCommands.Count);
        Assert.All(PowerShellLibrary.QuickCommands, q =>
        {
            Assert.False(string.IsNullOrWhiteSpace(q.Name));
            Assert.False(string.IsNullOrWhiteSpace(q.Command));
            Assert.Contains(q.Category, PowerShellLibrary.Categories);
        });
        foreach (var category in PowerShellLibrary.Categories)
            Assert.Contains(PowerShellLibrary.QuickCommands, q => q.Category == category);
    }

    [Fact]
    public void SshQuickCommandLibraryIsWellFormed()
    {
        Assert.NotEmpty(Core.Shell.SshCommandLibrary.QuickCommands);
        Assert.Equal(Core.Shell.SshCommandLibrary.QuickCommands.Select(q => q.Name).Distinct().Count(), Core.Shell.SshCommandLibrary.QuickCommands.Count);
        Assert.All(Core.Shell.SshCommandLibrary.QuickCommands, q =>
        {
            Assert.False(string.IsNullOrWhiteSpace(q.Name));
            Assert.False(string.IsNullOrWhiteSpace(q.Command));
            Assert.Contains(q.Category, Core.Shell.SshCommandLibrary.Categories);
        });
        foreach (var category in Core.Shell.SshCommandLibrary.Categories)
            Assert.Contains(Core.Shell.SshCommandLibrary.QuickCommands, q => q.Category == category);
    }

    [Fact]
    public void ShortcutsAndPowerShellScriptsPersistAcrossReload()
    {
        using var env = new TestEnv();
        var thumb = new byte[] { 137, 80, 78, 71, 1, 2, 3 };
        var icon = new byte[] { 137, 80, 78, 71, 9, 8 };
        var shortcut = new Shortcut
        {
            Name = "Example", Target = "https://example.com/", Kind = ShortcutKind.Url, NameIsAuto = true,
            Description = "Demo link", IconPng = icon, ThumbnailPng = thumb, IsFavorite = true, SortOrder = 3,
        };
        env.Store.SaveShortcut(shortcut);
        var script = new PowerShellScript { Name = "Disk report", Description = "Free space", Body = "Get-PSDrive" };
        env.Store.SavePowerShellScript(script);
        env.Store.MarkShortcutOpened(shortcut.Id);

        var reloaded = new DataStore(env.Db);
        reloaded.Load();
        var s = Assert.Single(reloaded.Shortcuts);
        Assert.Equal("Example", s.Name);
        Assert.Equal(ShortcutKind.Url, s.Kind);
        Assert.True(s.NameIsAuto);
        Assert.True(s.IsFavorite);
        Assert.Equal(thumb, s.ThumbnailPng);
        Assert.Equal(icon, s.IconPng);
        Assert.Equal(1, s.OpenCount);
        Assert.NotNull(s.LastOpenedUtc);
        var p = Assert.Single(reloaded.PowerShellScripts);
        Assert.Equal("Disk report", p.Name);
        Assert.Equal("Get-PSDrive", p.Body);

        reloaded.DeleteShortcut(shortcut.Id);
        reloaded.DeletePowerShellScript(script.Id);
        Assert.Empty(reloaded.Shortcuts);
        Assert.Empty(reloaded.PowerShellScripts);
    }

    [Fact]
    public async Task LocalPowerShellProcessKeepsStateBetweenCommands()
    {
        using var ps = new LocalPowerShellProcess();
        var output = new List<string>();
        using var started = new ManualResetEventSlim();
        ps.OutputReceived += line => { lock (output) output.Add(line); started.Set(); };
        Assert.True(ps.IsRunning);

        var ok1 = await ps.RunAsync("$sessionctrl_test = 40; $sessionctrl_test + 2");
        Assert.True(ok1);
        var ok2 = await ps.RunAsync("Write-Output ('value=' + $sessionctrl_test)");
        Assert.True(ok2);
        string joined;
        lock (output) joined = string.Join("\n", output);
        Assert.Contains("42", joined);
        Assert.Contains("value=40", joined);
        Assert.True(ps.IsRunning);
    }
}
