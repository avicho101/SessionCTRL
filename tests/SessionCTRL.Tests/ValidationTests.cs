using SessionCTRL.Core;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Tests;

public class HostValidatorTests
{
    [Theory]
    [InlineData("example.com")]
    [InlineData("a")]
    [InlineData("my_host")]
    [InlineData("host-1.example.org")]
    [InlineData("fqdn.example.com.")]
    [InlineData("192.168.1.10")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("2001:db8::1")]
    [InlineData("fe80::1ff:fe23:4567:890a")]
    [InlineData("xn--bcher-kva.example")]
    public void AcceptsValidHostsAndIps(string host) => Assert.Null(HostValidator.Validate(host));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("host name")]
    [InlineData("host\tname")]
    [InlineData("-bad.com")]
    [InlineData("bad-.com")]
    [InlineData("a..b")]
    [InlineData(".leadingdot")]
    [InlineData("ho$t")]
    [InlineData("host/path")]
    [InlineData("user@host")]
    [InlineData("abc:def")]
    [InlineData("1:2:3")]
    [InlineData("2001:db8::1::2")]
    [InlineData("192.168.1.10:22")]
    public void RejectsInvalidHosts(string? host) => Assert.NotNull(HostValidator.Validate(host));

    [Fact]
    public void RejectsTooLongNamesAndLabels()
    {
        Assert.NotNull(HostValidator.Validate(new string('a', 254)));
        Assert.NotNull(HostValidator.Validate(new string('a', 64) + ".com"));
        Assert.Null(HostValidator.Validate(new string('a', 63) + ".com"));
    }

    [Theory]
    [InlineData("999.1.1.1")]
    [InlineData("256.256.256.256")]
    public void RejectsOutOfRangeIpv4(string host) => Assert.NotNull(HostValidator.Validate(host));
}

public class SessionValidatorTests
{
    private static Session Valid() => new() { Name = "web", Host = "web.example.com", Port = 22 };

    private static IReadOnlyList<string> Fields(Session s) => SessionValidator.Validate(s).Select(i => i.Field).ToList();

    [Fact]
    public void ValidSessionHasNoIssues()
    {
        var s = Valid();
        s.Tags.Add("prod");
        s.Settings.EnvironmentVariables = "A=1;B=two";
        s.Settings.TerminalType = "xterm-256color";
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 8080, TargetHost = "localhost", TargetPort = 80 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Dynamic, BindPort = 1080 });
        Assert.Empty(SessionValidator.Validate(s));
    }

    [Fact]
    public void NameIsRequiredAndBounded()
    {
        var s = Valid(); s.Name = " ";
        Assert.Contains("Name", Fields(s));
        s.Name = new string('n', 201);
        Assert.Contains("Name", Fields(s));
        s.Name = new string('n', 200);
        Assert.DoesNotContain("Name", Fields(s));
    }

    [Fact]
    public void HostIsValidatedExceptForEmptyTemplates()
    {
        var s = Valid(); s.Host = "bad host";
        Assert.Contains("Host", Fields(s));
        s.Host = "";
        Assert.Contains("Host", Fields(s));
        s.IsTemplate = true;
        Assert.DoesNotContain("Host", Fields(s));
        s.Host = "bad host";
        Assert.Contains("Host", Fields(s));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void PortOutOfRange(int port)
    {
        var s = Valid(); s.Port = port;
        Assert.Contains("Port", Fields(s));
    }

    [Fact]
    public void NumericSettingRanges()
    {
        var s = Valid();
        s.Settings.ConnectTimeoutSeconds = 1;
        s.Settings.KeepAliveSeconds = -1;
        s.Settings.ProxyPort = 0;
        s.Settings.TerminalFontSize = 5.5;
        s.Settings.ScrollbackLines = 99;
        var f = Fields(s);
        Assert.Contains("ConnectTimeoutSeconds", f);
        Assert.Contains("KeepAliveSeconds", f);
        Assert.Contains("ProxyPort", f);
        Assert.Contains("TerminalFontSize", f);
        Assert.Contains("ScrollbackLines", f);

        s.Settings.ConnectTimeoutSeconds = 300;
        s.Settings.KeepAliveSeconds = 0;
        s.Settings.ProxyPort = 65535;
        s.Settings.TerminalFontSize = 48;
        s.Settings.ScrollbackLines = 200000;
        Assert.Empty(SessionValidator.Validate(s));
    }

    [Fact]
    public void ProxyAndGatewayHostsAreValidated()
    {
        var s = Valid();
        s.Settings.ProxyType = ProxyKind.Socks5;
        s.Settings.ProxyHost = "bad proxy";
        s.Settings.GatewayHost = "bad gw!";
        var f = Fields(s);
        Assert.Contains("ProxyHost", f);
        Assert.Contains("GatewayHost", f);

        // A bad proxy host is irrelevant while no proxy is used.
        s.Settings.ProxyType = ProxyKind.None;
        Assert.DoesNotContain("ProxyHost", Fields(s));
    }

    [Fact]
    public void SessionCannotBeItsOwnJumpHost()
    {
        var s = Valid();
        s.Settings.JumpHostSessionId = s.Id;
        Assert.Contains("JumpHostSessionId", Fields(s));
        s.Settings.JumpHostSessionId = Guid.NewGuid();
        Assert.DoesNotContain("JumpHostSessionId", Fields(s));
    }

    [Fact]
    public void EnvironmentVariablesAndTermAreValidated()
    {
        var s = Valid();
        s.Settings.EnvironmentVariables = "1BAD=x";
        s.Settings.TerminalType = "xterm 256color; rm -rf /";
        var f = Fields(s);
        Assert.Contains("EnvironmentVariables", f);
        Assert.Contains("TerminalType", f);
    }

    [Fact]
    public void TagsAreValidated()
    {
        var s = Valid();
        s.Tags.Add(new string('t', 41));
        s.Tags.Add("bad\u0001tag");
        Assert.Equal(2, Fields(s).Count(x => x == "Tags"));
    }

    [Fact]
    public void PortForwardRules()
    {
        var s = Valid();
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 8080, TargetHost = "db", TargetPort = 5432 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 8080, TargetHost = "db", TargetPort = 5433 }); // duplicate listen address
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Remote, BindPort = 9000, TargetHost = "bad host", TargetPort = 80 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 9001, TargetHost = "db", TargetPort = 0 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 70000, TargetHost = "db", TargetPort = 1 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Dynamic, BindHost = "not valid!", BindPort = 1080 });
        var messages = SessionValidator.Validate(s).Where(i => i.Field == "PortForwards").Select(i => i.Message).ToList();
        Assert.Contains(messages, m => m.Contains("used twice"));
        Assert.Contains(messages, m => m.Contains("bad host"));
        Assert.Contains(messages, m => m.Contains("destination port"));
        Assert.Contains(messages, m => m.Contains("listen port"));
        Assert.Contains(messages, m => m.Contains("listen address") && m.Contains("not valid!"));
    }

    [Fact]
    public void WildcardAndEphemeralBindsAreAllowed()
    {
        var s = Valid();
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindHost = "*", BindPort = 0, TargetHost = "db", TargetPort = 1 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindHost = "*", BindPort = 0, TargetHost = "db", TargetPort = 2 });
        s.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Dynamic, BindHost = "", BindPort = 1080 });
        Assert.Empty(SessionValidator.Validate(s));
    }
}

public class EnvironmentVariableParserTests
{
    [Fact]
    public void ParsesValidPairsAndSkipsInvalidOnes()
    {
        var vars = EnvironmentVariableParser.Parse("A=1; B=two ;_C=x=y;1BAD=z;noeq;=empty\nLANG=en_US.UTF-8\n D= ");
        Assert.Equal(new[] { "A", "B", "_C", "LANG", "D" }, vars.Select(v => v.Key));
        Assert.Equal("1", vars[0].Value);
        Assert.Equal("two", vars[1].Value);
        Assert.Equal("x=y", vars[2].Value);
        Assert.Equal("en_US.UTF-8", vars[3].Value);
        Assert.Equal("", vars[4].Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void EmptyInputGivesNoVariables(string? text) => Assert.Empty(EnvironmentVariableParser.Parse(text));

    [Fact]
    public void Validate()
    {
        Assert.Null(EnvironmentVariableParser.Validate("A=1;B=2\nC=3;"));
        Assert.NotNull(EnvironmentVariableParser.Validate("noequals"));
        Assert.NotNull(EnvironmentVariableParser.Validate("=value"));
        Assert.NotNull(EnvironmentVariableParser.Validate("1A=2"));
        Assert.NotNull(EnvironmentVariableParser.Validate("MY-VAR=2"));
    }

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("", "''")]
    [InlineData("it's", @"'it'\''s'")]
    [InlineData("$(rm -rf /) `id` $HOME \"q\"", "'$(rm -rf /) `id` $HOME \"q\"'")]
    [InlineData("''", @"''\'''\'''")]
    public void ShellQuoteUsesSafeSingleQuoting(string value, string expected)
        => Assert.Equal(expected, EnvironmentVariableParser.ShellQuote(value));

    [Fact]
    public void ToExportCommand()
    {
        var cmd = EnvironmentVariableParser.ToExportCommand(new[]
        {
            new KeyValuePair<string, string>("A", "x y"),
            new KeyValuePair<string, string>("B", "a'b;reboot"),
        });
        Assert.Equal(@"export A='x y' B='a'\''b;reboot'", cmd);
        Assert.Equal("", EnvironmentVariableParser.ToExportCommand(Array.Empty<KeyValuePair<string, string>>()));
    }
}
