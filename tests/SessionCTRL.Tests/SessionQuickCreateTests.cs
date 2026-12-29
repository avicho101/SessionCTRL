using SessionCTRL.Core;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Tests;

public class SessionQuickCreateTests
{
    [Fact]
    public void DefaultNameUsesHostForEveryProtocol()
    {
        Assert.Equal("server.example.com", SessionQuickCreate.DefaultName(" server.example.com ", null, ConnectionProtocol.Ssh));
        Assert.Equal("server.example.com", SessionQuickCreate.DefaultName("server.example.com", null, ConnectionProtocol.Rdp));
        Assert.Equal("server.example.com", SessionQuickCreate.DefaultName("server.example.com", null, ConnectionProtocol.Sftp));
    }

    [Fact]
    public void DefaultNameAppendsOnlyNonDefaultPorts()
    {
        Assert.Equal("server.example.com", SessionQuickCreate.DefaultName("server.example.com", 22, ConnectionProtocol.Ssh));
        Assert.Equal("server.example.com", SessionQuickCreate.DefaultName("server.example.com", 3389, ConnectionProtocol.Rdp));
        Assert.Equal("server.example.com:2222", SessionQuickCreate.DefaultName("server.example.com", 2222, ConnectionProtocol.Ssh));
        Assert.Equal("server.example.com:13389", SessionQuickCreate.DefaultName("server.example.com", 13389, ConnectionProtocol.Rdp));
        Assert.Equal("server.example.com:2222", SessionQuickCreate.DefaultName("server.example.com", 2222, ConnectionProtocol.Sftp));
    }

    [Fact]
    public void DefaultNameBracketsIpv6AndHandlesBlankOrLongHosts()
    {
        Assert.Equal("[2001:db8::1]", SessionQuickCreate.DefaultName("2001:db8::1", null, ConnectionProtocol.Ssh));
        Assert.Equal("[2001:db8::1]:2222", SessionQuickCreate.DefaultName("2001:db8::1", 2222, ConnectionProtocol.Ssh));
        Assert.Equal("[2001:db8::1]", SessionQuickCreate.DefaultName("[2001:db8::1]", 22, ConnectionProtocol.Ssh));
        Assert.Equal(SessionQuickCreate.DefaultSessionName, SessionQuickCreate.DefaultName("", null, ConnectionProtocol.Ssh));
        Assert.Equal(SessionQuickCreate.DefaultSessionName, SessionQuickCreate.DefaultName(null, null, ConnectionProtocol.Ssh));
        Assert.Equal(SessionQuickCreate.DefaultSessionName, SessionQuickCreate.DefaultName("   ", 2222, ConnectionProtocol.Ssh));
        var longName = SessionQuickCreate.DefaultName(new string('a', 250), null, ConnectionProtocol.Ssh);
        Assert.Equal(200, longName.Length);
    }

    [Fact]
    public void NormalizePortTreatsBlankDefaultAndInvalidValuesAsInherited()
    {
        Assert.Null(SessionQuickCreate.NormalizePort("", ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort("   ", ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort(null, ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort("22", ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort("3389", ConnectionProtocol.Rdp));
        Assert.Null(SessionQuickCreate.NormalizePort("abc", ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort("0", ConnectionProtocol.Ssh));
        Assert.Null(SessionQuickCreate.NormalizePort("70000", ConnectionProtocol.Ssh));
        Assert.Equal(2222, SessionQuickCreate.NormalizePort("2222", ConnectionProtocol.Ssh));
        Assert.Equal(2222, SessionQuickCreate.NormalizePort(" 2222 ", ConnectionProtocol.Ssh));
        Assert.Equal(13389, SessionQuickCreate.NormalizePort("13389", ConnectionProtocol.Rdp));
    }

    [Fact]
    public void CredentialNameUsesUserAtHostOrSessionNameAndStaysUnique()
    {
        Assert.Equal("alice@server.example.com", SessionQuickCreate.CredentialName(" alice ", "server.example.com", "New session"));
        Assert.Equal("alice@server.example.com (2)", SessionQuickCreate.CredentialName("alice", "server.example.com", "New session", new[] { "ALICE@server.example.com" }));
        Assert.Equal("alice@server.example.com (3)", SessionQuickCreate.CredentialName("alice", "server.example.com", "New session", new[] { "alice@server.example.com", "alice@server.example.com (2)" }));
        Assert.Equal("New session", SessionQuickCreate.CredentialName("", "server.example.com", "New session"));
        Assert.Equal("Session credential", SessionQuickCreate.CredentialName(null, null, null));
        Assert.Equal(190, SessionQuickCreate.CredentialName(new string('u', 100), new string('h', 100), "x").Length);
    }

    [Fact]
    public void QuickCreatedSessionWithDerivedNamePassesValidation()
    {
        foreach (var protocol in new[] { ConnectionProtocol.Ssh, ConnectionProtocol.Rdp, ConnectionProtocol.Sftp })
        {
            var session = new Session
            {
                Protocol = protocol,
                Host = "server.example.com",
                Name = SessionQuickCreate.DefaultName("server.example.com", null, protocol),
            };
            Assert.Empty(SessionValidator.Validate(session));
        }

        var customPort = new Session
        {
            Protocol = ConnectionProtocol.Ssh,
            Host = "server.example.com",
            Name = SessionQuickCreate.DefaultName("server.example.com", 2222, ConnectionProtocol.Ssh),
            Port = SessionQuickCreate.NormalizePort("2222", ConnectionProtocol.Ssh),
        };
        Assert.Equal("server.example.com:2222", customPort.Name);
        Assert.Equal(2222, customPort.Port);
        Assert.Empty(SessionValidator.Validate(customPort));
        Assert.Equal(2222, customPort.EffectivePort);
    }
}
