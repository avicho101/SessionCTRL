using SessionCTRL.Core.Models;
using SessionCTRL.Core.Parsing;

namespace SessionCTRL.Tests;

public class QuickConnectParserTests
{
    private static QuickConnectTarget Ok(string input, ConnectionProtocol defaultProtocol = ConnectionProtocol.Ssh)
    {
        var r = QuickConnectParser.Parse(input, defaultProtocol);
        Assert.True(r.Success, $"Expected '{input}' to parse, got error: {r.Error}");
        Assert.Null(r.Error);
        return r.Target!;
    }

    private static string Fails(string? input)
    {
        var r = QuickConnectParser.Parse(input);
        Assert.False(r.Success, $"Expected '{input}' to fail but it parsed to {r.Target}");
        Assert.False(string.IsNullOrWhiteSpace(r.Error));
        return r.Error!;
    }

    [Fact]
    public void UserHostPort()
    {
        var t = Ok("deploy@web01.example.com:2222");
        Assert.Equal(ConnectionProtocol.Ssh, t.Protocol);
        Assert.Equal("web01.example.com", t.Host);
        Assert.Equal(2222, t.Port);
        Assert.Equal("deploy", t.Username);
        Assert.Null(t.Domain);
        Assert.Null(t.RemotePath);
        Assert.False(t.ProtocolWasExplicit);
        Assert.Equal(2222, t.EffectivePort);
    }

    [Fact]
    public void BareHostUsesDefaultProtocolAndPort()
    {
        var t = Ok("server");
        Assert.Equal(ConnectionProtocol.Ssh, t.Protocol);
        Assert.Null(t.Port);
        Assert.Equal(22, t.EffectivePort);
        Assert.Null(t.Username);

        Assert.Equal(ConnectionProtocol.Sftp, Ok("server", ConnectionProtocol.Sftp).Protocol);
    }

    [Fact]
    public void SshUri()
    {
        var t = Ok("ssh://admin@10.0.0.5");
        Assert.Equal(ConnectionProtocol.Ssh, t.Protocol);
        Assert.True(t.ProtocolWasExplicit);
        Assert.Equal("10.0.0.5", t.Host);
        Assert.Equal("admin", t.Username);
        Assert.Null(t.Port);
    }

    [Fact]
    public void SchemeIsCaseInsensitive()
    {
        Assert.Equal(ConnectionProtocol.Ssh, Ok("SSH://host").Protocol);
        Assert.Equal(ConnectionProtocol.Rdp, Ok("RDP host").Protocol);
    }

    [Fact]
    public void SftpUriWithPath()
    {
        var t = Ok("sftp://user@files.example.com/var/log/app");
        Assert.Equal(ConnectionProtocol.Sftp, t.Protocol);
        Assert.Equal("files.example.com", t.Host);
        Assert.Equal("user", t.Username);
        Assert.Equal("/var/log/app", t.RemotePath);
        Assert.True(t.ProtocolWasExplicit);
    }

    [Fact]
    public void SftpUriWithPortAndEscapedPath()
    {
        var t = Ok("sftp://user@host:2200/home/user/my%20files");
        Assert.Equal(2200, t.Port);
        Assert.Equal("/home/user/my files", t.RemotePath);
    }

    [Fact]
    public void UriRootPathIsDropped()
    {
        Assert.Null(Ok("sftp://host/").RemotePath);
    }

    [Fact]
    public void UriUserIsUnescapedAndFingerprintParameterRemoved()
    {
        Assert.Equal("us@er", Ok("ssh://us%40er@host").Username);
        Assert.Equal("user", Ok("ssh://user;fingerprint=ssh-ed25519-abc@host").Username);
    }

    [Fact]
    public void RdpCommandForm()
    {
        var t = Ok("rdp winbox01");
        Assert.Equal(ConnectionProtocol.Rdp, t.Protocol);
        Assert.Equal("winbox01", t.Host);
        Assert.True(t.ProtocolWasExplicit);
        Assert.Equal(3389, t.EffectivePort);
    }

    [Theory]
    [InlineData("ssh -p 2222 user@host")]
    [InlineData("ssh user@host -p 2222")]
    [InlineData("ssh --port 2222 user@host")]
    [InlineData("-p 2222 user@host")]
    public void SshCommandWithPortFlag(string input)
    {
        var t = Ok(input);
        Assert.Equal(ConnectionProtocol.Ssh, t.Protocol);
        Assert.Equal("host", t.Host);
        Assert.Equal("user", t.Username);
        Assert.Equal(2222, t.Port);
    }

    [Fact]
    public void SshCommandWithLoginFlag()
    {
        var t = Ok("ssh -l bob host.example.com");
        Assert.Equal("bob", t.Username);
        Assert.Equal("host.example.com", t.Host);
    }

    [Fact]
    public void DomainUserImpliesRdp()
    {
        var t = Ok(@"CORP\alice@desktop01");
        Assert.Equal(ConnectionProtocol.Rdp, t.Protocol);
        Assert.False(t.ProtocolWasExplicit);
        Assert.Equal("CORP", t.Domain);
        Assert.Equal("alice", t.Username);
        Assert.Equal("desktop01", t.Host);
        Assert.Equal(@"CORP\alice@desktop01", t.DisplayName);
    }

    [Fact]
    public void ExplicitProtocolWinsOverDomainInference()
    {
        var t = Ok(@"ssh CORP\alice@host");
        Assert.Equal(ConnectionProtocol.Ssh, t.Protocol);
        Assert.Equal("CORP", t.Domain);
    }

    [Fact]
    public void Port3389ImpliesRdp()
    {
        var t = Ok("winhost:3389");
        Assert.Equal(ConnectionProtocol.Rdp, t.Protocol);
        Assert.Equal(3389, t.Port);
        // ...but not when a protocol is given explicitly.
        Assert.Equal(ConnectionProtocol.Ssh, Ok("ssh winhost:3389").Protocol);
    }

    [Fact]
    public void UpnUserNameUsesLastAt()
    {
        var t = Ok("alice@corp.example.com@host");
        Assert.Equal("alice@corp.example.com", t.Username);
        Assert.Equal("host", t.Host);
    }

    [Fact]
    public void BracketedIpv6WithPort()
    {
        var t = Ok("root@[2001:db8::1]:2200");
        Assert.Equal("2001:db8::1", t.Host);
        Assert.Equal(2200, t.Port);
        Assert.Equal("root", t.Username);
        Assert.Equal("root@[2001:db8::1]:2200", t.DisplayName);
    }

    [Fact]
    public void BracketedIpv6WithoutPortAndBareIpv6()
    {
        Assert.Equal("2001:db8::1", Ok("[2001:db8::1]").Host);
        var bare = Ok("2001:db8::42");
        Assert.Equal("2001:db8::42", bare.Host);
        Assert.Null(bare.Port);
        Assert.Equal("::1", Ok("::1").Host);
    }

    [Theory]
    [InlineData("host:0")]
    [InlineData("host:65536")]
    [InlineData("host:99999")]
    [InlineData("host:abc")]
    [InlineData("host:-1")]
    [InlineData("host:")]
    [InlineData("host:+22")]
    [InlineData("ssh -p 0 host")]
    [InlineData("ssh -p 70000 host")]
    [InlineData("ssh -p")]
    [InlineData("ssh host -p abc")]
    [InlineData("[2001:db8::1]:0")]
    [InlineData("[2001:db8::1]x")]
    public void InvalidPortsFail(string input) => Fails(input);

    [Fact]
    public void ConflictingPortsFail()
    {
        Assert.Contains("twice", Fails("ssh -p 2222 user@host:22"));
        // The same port given twice is fine.
        Assert.Equal(22, Ok("ssh -p 22 user@host:22").Port);
    }

    [Theory]
    [InlineData("bad_host!")]
    [InlineData("-leadinghyphen.com")]
    [InlineData("trailinghyphen-.com")]
    [InlineData("a..b")]
    [InlineData("ho$t")]
    [InlineData("1:2:3")]
    [InlineData("[2001:db8::1")]
    [InlineData("host name")]
    [InlineData("@host")]
    [InlineData("user@")]
    [InlineData("ftp://host")]
    [InlineData("ssh one two three")]
    public void InvalidHostsOrSyntaxFail(string input) => Fails(input);

    [Fact]
    public void HostTooLongFails()
    {
        Fails(new string('a', 254));
        Fails(new string('a', 2000)); // over input limit
    }

    [Fact]
    public void ControlCharactersFail() => Fails("host\u0007name");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void EmptyInputFails(string? input) => Fails(input);

    [Fact]
    public void ToSessionOmitsDefaultPortAndCarriesSettings()
    {
        var s = Ok("sftp://alice@host:22/srv/data").ToSession();
        Assert.Equal(ConnectionProtocol.Sftp, s.Protocol);
        Assert.Equal("host", s.Host);
        Assert.Null(s.Port);
        Assert.Equal("alice", s.Settings.Username);
        Assert.Equal("/srv/data", s.Settings.InitialRemotePath);
        Assert.Equal("alice@host", s.Name);

        var rdp = Ok(@"CORP\bob@win:3389").ToSession();
        Assert.Equal(ConnectionProtocol.Rdp, rdp.Protocol);
        Assert.Null(rdp.Port);
        Assert.Equal("CORP", rdp.Settings.Domain);
        Assert.Equal("bob", rdp.Settings.Username);

        var custom = Ok("host:2022").ToSession();
        Assert.Equal(2022, custom.Port);
        Assert.Null(custom.Settings.Username);
    }
}
