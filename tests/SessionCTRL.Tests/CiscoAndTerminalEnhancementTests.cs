using System.Text;
using System.Text.RegularExpressions;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Shell;

namespace SessionCTRL.Tests;

public class CiscoQuickCommandTests
{
    private static readonly string[] RequiredSwitchCommands =
    {
        "show vlan brief", "show interfaces status", "show interfaces trunk", "show mac address-table", "show spanning-tree",
        "show etherchannel summary", "show power inline", "show interfaces counters errors", "show cdp neighbors",
        "show ip interface brief", "show ip route", "show running-config", "show version", "show logging", "show clock",
    };

    private static readonly string[] RequiredRouterCommands =
    {
        "show ip interface brief", "show ip route", "show ip protocols", "show ip ospf neighbor", "show ip eigrp neighbors",
        "show ip bgp summary", "show ip nat translations", "show standby", "show ip dhcp binding", "show cdp neighbors detail",
        "show interfaces", "show running-config", "show version", "show logging", "show clock", "show environment",
    };

    private static void AssertWellFormed(string profile, IReadOnlyList<SshQuickCommand> commands)
    {
        Assert.NotEmpty(commands);
        Assert.Equal(commands.Count, commands.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var c in commands)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name), $"{profile}: empty name");
            Assert.False(string.IsNullOrWhiteSpace(c.Command), $"{profile}/{c.Name}: empty command");
            Assert.False(string.IsNullOrWhiteSpace(c.Description), $"{profile}/{c.Name}: empty description");
            Assert.Contains(c.Category, CiscoCommandLibrary.Categories);
            Assert.StartsWith("show ", c.Command, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var category in CiscoCommandLibrary.Categories)
            Assert.Contains(commands, c => c.Category == category);
    }

    [Fact]
    public void LibraryIsWellFormedAndEveryCategoryIsNonEmpty()
    {
        Assert.NotEmpty(CiscoCommandLibrary.Categories);
        Assert.Equal(CiscoCommandLibrary.Categories.Count, CiscoCommandLibrary.Categories.Distinct().Count());
        Assert.All(CiscoCommandLibrary.Categories, c => Assert.False(string.IsNullOrWhiteSpace(c)));

        AssertWellFormed("library", CiscoCommandLibrary.QuickCommands);
        AssertWellFormed("switch", CiscoCommandLibrary.SwitchQuickCommands);
        AssertWellFormed("router", CiscoCommandLibrary.RouterQuickCommands);

        // Profiles reuse definitions from the library and only contain known commands.
        var known = CiscoCommandLibrary.QuickCommands.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(CiscoCommandLibrary.SwitchQuickCommands, c => Assert.Contains(c.Name, known));
        Assert.All(CiscoCommandLibrary.RouterQuickCommands, c => Assert.Contains(c.Name, known));
        foreach (var category in CiscoCommandLibrary.Categories)
            Assert.True(CiscoCommandLibrary.QuickCommands.Count(q => q.Category == category) >= 2, $"Category {category} should contain several commands");
    }

    [Fact]
    public void EveryCiscoCommandIsReadOnlyAndNeverDestructive()
    {
        var banned = new Regex(@"\b(reload|erase|format|delete|configure|shutdown|reboot|copy|write|clear|reset|debug|undebug|upgrade|install|rename|mkdir|rmdir|archive|boot|username|password|secret|enable|disable)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        foreach (var c in CiscoCommandLibrary.QuickCommands.Concat(CiscoCommandLibrary.SwitchQuickCommands).Concat(CiscoCommandLibrary.RouterQuickCommands))
        {
            var command = c.Command.Trim();
            Assert.StartsWith("show ", command, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(";", command);
            Assert.DoesNotContain("&&", command);
            Assert.DoesNotMatch(banned, command);
        }
    }

    [Fact]
    public void SwitchProfileEmphasizesSwitchCommands()
    {
        var commands = CiscoCommandLibrary.SwitchQuickCommands.Select(c => c.Command).ToList();
        foreach (var required in RequiredSwitchCommands) Assert.Contains(required, commands);
        // Switch essentials come before generic diagnostics in the interfaces category.
        var vlan = commands.IndexOf("show vlan brief");
        var generic = commands.IndexOf("show interfaces");
        Assert.InRange(vlan, 0, generic - 1);
        Assert.DoesNotContain("show ip bgp summary", commands);
        Assert.DoesNotContain("show ip eigrp neighbors", commands);
    }

    [Fact]
    public void RouterProfileEmphasizesRouterCommands()
    {
        var commands = CiscoCommandLibrary.RouterQuickCommands.Select(c => c.Command).ToList();
        foreach (var required in RequiredRouterCommands) Assert.Contains(required, commands);
        Assert.DoesNotContain("show vlan brief", commands);
        Assert.DoesNotContain("show mac address-table", commands);
        Assert.DoesNotContain("show power inline", commands);
        var ipRoute = commands.IndexOf("show ip route");
        var cdpDetail = commands.IndexOf("show cdp neighbors detail");
        Assert.True(ipRoute >= 0 && cdpDetail > ipRoute);
    }

    [Fact]
    public void ResolveChoosesCiscoProfilesForDetectedAndManualCiscoSessions()
    {
        // Auto + Cisco banner -> generic detected Cisco IOS set with switch and router commands.
        var detected = SshQuickCommandSelector.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco);
        Assert.Equal(QuickCommandProfileKind.CiscoDetected, detected.Kind);
        Assert.True(detected.IsCisco);
        Assert.Equal("Cisco IOS commands", detected.Title);
        Assert.Equal("Cisco device (detected)", detected.Badge);
        Assert.Contains("detected", detected.Note, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CiscoCommandLibrary.QuickCommands, detected.Commands);
        var detectedCommands = detected.Commands.Select(c => c.Command).ToList();
        Assert.Contains("show vlan brief", detectedCommands);
        Assert.Contains("show ip ospf neighbor", detectedCommands);
        Assert.Contains("show ip bgp summary", detectedCommands);
        Assert.Equal(CiscoCommandLibrary.Categories, detected.Categories);

        // Manual Cisco switch wins even before any detection (and over conflicting detections).
        foreach (var d in new[] { DetectedDeviceKind.None, DetectedDeviceKind.Cisco, DetectedDeviceKind.Linux, DetectedDeviceKind.Windows })
        {
            var sw = SshQuickCommandSelector.Resolve(SessionDeviceKind.CiscoSwitch, d);
            Assert.Equal(QuickCommandProfileKind.CiscoSwitch, sw.Kind);
            Assert.True(sw.IsCisco);
            Assert.Equal("Cisco IOS commands", sw.Title);
            Assert.Equal("Cisco switch", sw.Badge);
            Assert.Equal(CiscoCommandLibrary.SwitchQuickCommands, sw.Commands);
        }

        // Manual Cisco router.
        foreach (var d in new[] { DetectedDeviceKind.None, DetectedDeviceKind.Cisco })
        {
            var rtr = SshQuickCommandSelector.Resolve(SessionDeviceKind.CiscoRouter, d);
            Assert.Equal(QuickCommandProfileKind.CiscoRouter, rtr.Kind);
            Assert.True(rtr.IsCisco);
            Assert.Equal("Cisco IOS commands", rtr.Title);
            Assert.Equal("Cisco router", rtr.Badge);
            Assert.Equal(CiscoCommandLibrary.RouterQuickCommands, rtr.Commands);
        }
    }

    [Theory]
    [InlineData(SessionDeviceKind.Auto, DetectedDeviceKind.None)]
    [InlineData(SessionDeviceKind.Auto, DetectedDeviceKind.Linux)]
    [InlineData(SessionDeviceKind.Auto, DetectedDeviceKind.Windows)]
    [InlineData(SessionDeviceKind.Linux, DetectedDeviceKind.None)]
    [InlineData(SessionDeviceKind.Linux, DetectedDeviceKind.Cisco)]
    [InlineData(SessionDeviceKind.Windows, DetectedDeviceKind.None)]
    [InlineData(SessionDeviceKind.Windows, DetectedDeviceKind.Cisco)]
    [InlineData(SessionDeviceKind.None, DetectedDeviceKind.Cisco)]
    [InlineData(SessionDeviceKind.None, DetectedDeviceKind.Windows)]
    [InlineData(SessionDeviceKind.None, DetectedDeviceKind.None)]
    public void NonCiscoAndManualNoDeviceKeepTheGenericLinuxCommands(SessionDeviceKind setting, DetectedDeviceKind detected)
    {
        var set = SshQuickCommandSelector.Resolve(setting, detected);
        Assert.Equal(QuickCommandProfileKind.Linux, set.Kind);
        Assert.False(set.IsCisco);
        Assert.Null(set.Badge);
        Assert.Equal("Quick commands", set.Title);
        Assert.Equal(SshCommandLibrary.QuickCommands, set.Commands);
        Assert.Equal(SshCommandLibrary.Categories, set.Categories);
    }

    [Fact]
    public void SshQuickCommandSetDescriptionsAreNeverMissing()
    {
        foreach (var set in new[]
                 {
                     SshQuickCommandSelector.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco),
                     SshQuickCommandSelector.Resolve(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.None),
                     SshQuickCommandSelector.Resolve(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None),
                     SshQuickCommandSelector.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.None),
                 })
        {
            Assert.False(string.IsNullOrWhiteSpace(set.Title));
            Assert.False(string.IsNullOrWhiteSpace(set.Note));
            Assert.NotEmpty(set.Commands);
            Assert.All(set.Commands, c => Assert.Contains(c.Category, set.Categories));
        }
    }
}

public class TerminalEnhancementTests
{
    [Fact]
    public void ZoomStepsClampAndReportPercentAgainstDefault()
    {
        Assert.Equal(13, TerminalZoom.DefaultFontSize);
        Assert.Equal(100, TerminalZoom.Percent(13));
        Assert.Equal("100%", TerminalZoom.FormatPercent(13));
        Assert.Equal(200, TerminalZoom.Percent(26));

        Assert.Equal(14, TerminalZoom.Adjust(13, 1));
        Assert.Equal(12, TerminalZoom.Adjust(13, -1));
        Assert.Equal(108, TerminalZoom.Percent(TerminalZoom.Adjust(13, 1)));
        Assert.Equal(15, TerminalZoom.Adjust(13, 2));

        Assert.Equal(48, TerminalZoom.Adjust(47, 5));
        Assert.Equal(6, TerminalZoom.Adjust(7, -5));
        Assert.Equal(6, TerminalZoom.Clamp(1));
        Assert.Equal(48, TerminalZoom.Clamp(99));
        Assert.Equal(13, TerminalZoom.Clamp(double.NaN));
        Assert.Equal(13, TerminalZoom.Adjust(double.NaN, 0));
        Assert.Equal(13, TerminalZoom.Reset());
        Assert.Equal("100%", TerminalZoom.FormatPercent(TerminalZoom.Reset()));
    }

    [Theory]
    [InlineData("file://lab-server/home/admin", "/home/admin")]
    [InlineData("file:///var/log", "/var/log")]
    [InlineData("file://host/home/my%20folder", "/home/my folder")]
    [InlineData("file:///C:/Users/Admin", "C:/Users/Admin")]
    [InlineData("  file://server/opt/app  ", "/opt/app")]
    public void Osc7ParsesWorkingDirectories(string data, string expected)
        => Assert.Equal(expected, Osc7.ParseDirectory(data));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://example.test/home")]
    [InlineData("file://server-only")]
    [InlineData("not a url")]
    public void Osc7IgnoresNonFileAndMalformedReports(string? data)
        => Assert.Null(Osc7.ParseDirectory(data));

    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Osc52ParsesClipboardWritesQueriesAndRejectsBadPayloads()
    {
        var set = Osc52Protocol.Parse("c;" + B64("hello"));
        Assert.Equal(ClipboardRequestKind.Set, set.Kind);
        Assert.Equal("c", set.Selection);
        Assert.Equal("hello", set.Text);

        var utf8 = Osc52Protocol.Parse(";" + B64("héllo ✓ שלום"));
        Assert.Equal(ClipboardRequestKind.Set, utf8.Kind);
        Assert.Equal("c", utf8.Selection);
        Assert.Equal("héllo ✓ שלום", utf8.Text);

        var primary = Osc52Protocol.Parse("p;" + B64("primary"));
        Assert.Equal(ClipboardRequestKind.Set, primary.Kind);
        Assert.Equal("p", primary.Selection);
        Assert.Equal("primary", primary.Text);

        var query = Osc52Protocol.Parse("c;?");
        Assert.Equal(ClipboardRequestKind.Query, query.Kind);
        Assert.Equal("c", query.Selection);

        var empty = Osc52Protocol.Parse("c;");
        Assert.Equal(ClipboardRequestKind.Set, empty.Kind);
        Assert.Equal("", empty.Text);

        Assert.Equal(ClipboardRequestKind.Invalid, Osc52Protocol.Parse("c").Kind);
        Assert.Equal(ClipboardRequestKind.Invalid, Osc52Protocol.Parse("c;!!!not-base64!!!").Kind);
        Assert.Equal(ClipboardRequestKind.Invalid, Osc52Protocol.Parse(null).Kind);

        // Larger than the 64 KB limit is refused before it can reach the clipboard.
        var justOver = Convert.ToBase64String(new byte[Osc52Protocol.MaxTextBytes + 1]);
        Assert.Equal(ClipboardRequestKind.TooLarge, Osc52Protocol.Parse("c;" + justOver).Kind);
        Assert.Equal(ClipboardRequestKind.TooLarge, Osc52Protocol.Parse("c;" + new string('A', 200_000)).Kind);

        var atLimit = Convert.ToBase64String(new byte[Osc52Protocol.MaxTextBytes]);
        Assert.Equal(ClipboardRequestKind.Set, Osc52Protocol.Parse("c;" + atLimit).Kind);
    }

    [Theory]
    [InlineData(Osc52Policy.Off, ClipboardRequestKind.Set, Osc52Decision.Ignore)]
    [InlineData(Osc52Policy.Ask, ClipboardRequestKind.Set, Osc52Decision.Confirm)]
    [InlineData(Osc52Policy.Allow, ClipboardRequestKind.Set, Osc52Decision.Allow)]
    [InlineData(Osc52Policy.Allow, ClipboardRequestKind.Query, Osc52Decision.Ignore)]
    [InlineData(Osc52Policy.Ask, ClipboardRequestKind.Query, Osc52Decision.Ignore)]
    [InlineData(Osc52Policy.Off, ClipboardRequestKind.Query, Osc52Decision.Ignore)]
    [InlineData(Osc52Policy.Allow, ClipboardRequestKind.TooLarge, Osc52Decision.Ignore)]
    [InlineData(Osc52Policy.Allow, ClipboardRequestKind.Invalid, Osc52Decision.Ignore)]
    public void Osc52PolicyNeverAllowsReadsAndAlwaysConfirmsWhenConfigured(Osc52Policy policy, ClipboardRequestKind kind, Osc52Decision expected)
    {
        var request = new Osc52ClipboardRequest(kind, "c", kind == ClipboardRequestKind.Set ? "text" : "");
        Assert.Equal(expected, Osc52PolicyRules.Decide(policy, request));
    }

    [Fact]
    public void TerminalPrivacyDefaultsAreSafeAndInheritable()
    {
        var defaults = SettingsBag.CreateBuiltInDefaults();
        Assert.Equal(Osc52Policy.Ask, defaults.Osc52Clipboard);
        Assert.Null(new SettingsBag().Osc52Clipboard);
        Assert.Contains(SettingsBag.Properties, p => p.Name == nameof(SettingsBag.Osc52Clipboard));

        var resolver = new SettingsResolver(() => SettingsBag.CreateBuiltInDefaults(), _ => null);
        Assert.Equal(Osc52Policy.Ask, resolver.Resolve(new Session { Host = "host" }).Osc52Clipboard);
        Assert.Equal(Osc52Policy.Off, resolver.Resolve(new Session { Host = "host", Settings = new SettingsBag { Osc52Clipboard = Osc52Policy.Off } }).Osc52Clipboard);

        Assert.False(new AppSettings().MiddleClickPaste);
        Assert.False(new AppSettings().Normalize().MiddleClickPaste);
        Assert.True(new AppSettings { MiddleClickPaste = true }.Normalize().MiddleClickPaste);
    }
}
