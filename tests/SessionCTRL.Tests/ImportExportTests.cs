using System.Text;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;

namespace SessionCTRL.Tests;

public class RdpFileTests
{
    private const string Sample =
        "screen mode id:i:1\r\n" +
        "desktopwidth:i:1600\r\n" +
        "desktopheight:i:900\r\n" +
        "session bpp:i:24\r\n" +
        "full address:s:server.corp.local:3390\r\n" +
        "username:s:CORP\\alice\r\n" +
        "redirectclipboard:i:0\r\n" +
        "audiomode:i:2\r\n" +
        "audiocapturemode:i:1\r\n" +
        "drivestoredirect:s:*\r\n" +
        "redirectprinters:i:1\r\n" +
        "smart sizing:i:1\r\n" +
        "authentication level:i:1\r\n" +
        "connection type:i:6\r\n" +
        "gatewayhostname:s:gw.corp.local\r\n" +
        "gatewayusagemethod:i:1\r\n" +
        "password 51:b:01000000D08C9DDF0115D1118C7A00C04FC297EB01000000\r\n" +
        "garbage line without colons\r\n" +
        "weird:x:unknown type\r\n";

    [Fact]
    public void ParsesSettingsAndIgnoresEncryptedPasswordWithWarning()
    {
        var r = RdpFile.Parse(Sample, "Server");
        var s = r.Session;
        Assert.Equal(ConnectionProtocol.Rdp, s.Protocol);
        Assert.Equal("Server", s.Name);
        Assert.Equal("server.corp.local", s.Host);
        Assert.Equal(3390, s.Port);
        Assert.Equal("CORP", s.Settings.Domain);
        Assert.Equal("alice", s.Settings.Username);
        Assert.Equal(RdpDisplayMode.Fixed, s.Settings.RdpDisplay);
        Assert.Equal(1600, s.Settings.RdpWidth);
        Assert.Equal(900, s.Settings.RdpHeight);
        Assert.Equal(RdpColorDepth.Bpp24, s.Settings.RdpColorDepth);
        Assert.False(s.Settings.RedirectClipboard);
        Assert.Equal(RdpAudioMode.DoNotPlay, s.Settings.RedirectAudio);
        Assert.True(s.Settings.RedirectMicrophone);
        Assert.True(s.Settings.RedirectDrives);
        Assert.True(s.Settings.RedirectPrinters);
        Assert.True(s.Settings.RdpSmartSizing);
        Assert.Equal(RdpCertificatePolicy.Block, s.Settings.RdpCertificatePolicy);
        Assert.Equal(RdpQuality.Lan, s.Settings.RdpQuality);
        Assert.Equal("gw.corp.local", s.Settings.GatewayHost);
        Assert.Equal(RdpGatewayMode.Always, s.Settings.GatewayMode);

        Assert.Contains(r.Warnings, w => w.Contains("password", StringComparison.OrdinalIgnoreCase));
        // The password blob is not stored anywhere in the session.
        var json = System.Text.Json.JsonSerializer.Serialize(s, Json.Options);
        Assert.DoesNotContain("D08C9DDF", json);
    }

    [Fact]
    public void DefaultPortIsNormalisedAndServerPortIsHonoured()
    {
        Assert.Null(RdpFile.Parse("full address:s:host:3389\r\n", "").Session.Port);
        var s = RdpFile.Parse("full address:s:host\r\nserver port:i:4000\r\n", "").Session;
        Assert.Equal("host", s.Host);
        Assert.Equal("host", s.Name); // falls back to host name
        Assert.Equal(4000, s.Port);
    }

    [Fact]
    public void ParsesIpv6Address()
    {
        var s = RdpFile.Parse("full address:s:[2001:db8::5]:3390\r\n", "v6").Session;
        Assert.Equal("2001:db8::5", s.Host);
        Assert.Equal(3390, s.Port);
    }

    [Fact]
    public void MissingAddressProducesWarning()
    {
        var r = RdpFile.Parse("username:s:bob\r\n", "x");
        Assert.Contains(r.Warnings, w => w.Contains("computer name"));
        var bad = RdpFile.Parse("full address:s:bad host!\r\n", "x");
        Assert.NotEmpty(bad.Warnings);
    }

    [Fact]
    public void DecodesUtf16WithAndWithoutBomAndUtf8()
    {
        const string text = "full address:s:host-ü.example\r\nusername:s:jörg\r\n";
        var utf16Bom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        var utf16NoBom = Encoding.Unicode.GetBytes(text);
        var utf16Be = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray();
        var utf8Bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var utf8 = Encoding.UTF8.GetBytes(text);
        foreach (var bytes in new[] { utf16Bom, utf16NoBom, utf16Be, utf8Bom, utf8 })
        {
            var decoded = RdpFile.DecodeBytes(bytes);
            Assert.Equal(text, decoded);
            Assert.Equal("jörg", RdpFile.Parse(decoded, "x").Session.Settings.Username);
        }
    }

    [Fact]
    public void WriteNeverContainsPasswordAndRoundTrips()
    {
        var session = new Session { Name = "Win", Protocol = ConnectionProtocol.Rdp, Host = "win.corp.local", Port = 3390 };
        var resolved = SettingsBag.CreateBuiltInDefaults();
        resolved.Domain = "CORP";
        resolved.RdpDisplay = RdpDisplayMode.Fixed;
        resolved.RdpWidth = 1280;
        resolved.RdpHeight = 720;
        resolved.RdpColorDepth = RdpColorDepth.Bpp16;
        resolved.RedirectClipboard = false;
        resolved.RedirectDrives = true;
        resolved.RedirectAudio = RdpAudioMode.PlayOnRemote;
        resolved.RdpQuality = RdpQuality.Broadband;
        resolved.RdpCertificatePolicy = RdpCertificatePolicy.Block;
        resolved.GatewayMode = RdpGatewayMode.Detect;
        resolved.GatewayHost = "gw.corp.local";
        resolved.AutoReconnect = false;

        var text = RdpFile.Write(session, resolved, "alice");
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("prompt for credentials:i:0", text);
        Assert.All(text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), l => Assert.Matches("^[a-z0-9 ]+:[sib]:", l));

        var back = RdpFile.Parse(text, "Win");
        Assert.Empty(back.Warnings);
        var s = back.Session.Settings;
        Assert.Equal("win.corp.local", back.Session.Host);
        Assert.Equal(3390, back.Session.Port);
        Assert.Equal("CORP", s.Domain);
        Assert.Equal("alice", s.Username);
        Assert.Equal(RdpDisplayMode.Fixed, s.RdpDisplay);
        Assert.Equal(1280, s.RdpWidth);
        Assert.Equal(720, s.RdpHeight);
        Assert.Equal(RdpColorDepth.Bpp16, s.RdpColorDepth);
        Assert.False(s.RedirectClipboard);
        Assert.True(s.RedirectDrives);
        Assert.Equal(RdpAudioMode.PlayOnRemote, s.RedirectAudio);
        Assert.Equal(RdpQuality.Broadband, s.RdpQuality);
        Assert.Equal(RdpCertificatePolicy.Block, s.RdpCertificatePolicy);
        Assert.Equal(RdpGatewayMode.Detect, s.GatewayMode);
        Assert.Equal("gw.corp.local", s.GatewayHost);
        Assert.False(s.AutoReconnect);
    }

    [Fact]
    public void WriteBracketsIpv6AndOmitsDefaultPort()
    {
        var v6 = RdpFile.Write(new Session { Protocol = ConnectionProtocol.Rdp, Host = "2001:db8::7", Port = 3390 }, SettingsBag.CreateBuiltInDefaults(), null);
        Assert.Contains("full address:s:[2001:db8::7]:3390\r\n", v6);
        var plain = RdpFile.Write(new Session { Protocol = ConnectionProtocol.Rdp, Host = "h", Port = 3389 }, SettingsBag.CreateBuiltInDefaults(), null);
        Assert.Contains("full address:s:h\r\n", plain);
        Assert.DoesNotContain("username", plain); // no user configured
    }
}

public class OpenSshConfigTests
{
    private const string Config = """
        # global defaults
        Host *
            ServerAliveInterval 10
            User wildcard-user

        Host web web-alias
            HostName web.example.com
            Port 2222
            User deploy
            IdentityFile ~/.ssh/id_ed25519
            LocalForward 8080 localhost:80
            RemoteForward 0.0.0.0:9000 127.0.0.1:9000
            DynamicForward 1080
            ProxyJump bastion
            ForwardAgent yes
            ConnectTimeout 20
            Port 9999

        Host bastion
            HostName=bastion.example.com
            User "jump user"

        Host db?
            User x

        Host internal
            HostName %h.corp.local
            LocalForward bad-forward

        Match host foo
            User ignored

        Host !negated other   # trailing comment
            Port 2200
        """;

    [Fact]
    public void ParsesHostsSkipsWildcardsAndReadsOptions()
    {
        var r = OpenSshConfig.Parse(Config);
        Assert.Equal(new[] { "web", "web-alias", "bastion", "internal", "other" }, r.Hosts.Select(h => h.Alias));

        var web = r.Hosts[0];
        Assert.Equal("web.example.com", web.HostName);
        Assert.Equal(2222, web.Port);            // first value wins
        Assert.Equal("deploy", web.User);        // wildcard block does not leak in
        Assert.Equal("~/.ssh/id_ed25519", web.IdentityFile);
        Assert.Equal("bastion", web.ProxyJump);
        Assert.Equal(20, web.ConnectTimeout);
        Assert.Null(web.ServerAliveInterval);
        Assert.Equal(web.HostName, r.Hosts[1].HostName);

        Assert.Equal(3, web.Forwards.Count);
        var local = web.Forwards.Single(f => f.Kind == PortForwardKind.Local);
        Assert.Equal("127.0.0.1", local.BindHost);
        Assert.Equal(8080, local.BindPort);
        Assert.Equal("localhost", local.TargetHost);
        Assert.Equal(80, local.TargetPort);
        var remote = web.Forwards.Single(f => f.Kind == PortForwardKind.Remote);
        Assert.Equal("0.0.0.0", remote.BindHost);
        Assert.Equal(9000, remote.BindPort);
        Assert.Equal("127.0.0.1", remote.TargetHost);
        var dyn = web.Forwards.Single(f => f.Kind == PortForwardKind.Dynamic);
        Assert.Equal(1080, dyn.BindPort);
        Assert.All(web.Forwards, f => Assert.True(f.AutoStart));
        // Aliases sharing a block get independent copies of the forwards.
        Assert.NotSame(web.Forwards[0], r.Hosts[1].Forwards[0]);

        var bastion = r.Hosts[2];
        Assert.Equal("bastion.example.com", bastion.HostName);
        Assert.Equal("jump user", bastion.User);

        Assert.Equal("internal.corp.local", r.Hosts[3].HostName);
        Assert.Empty(r.Hosts[3].Forwards);

        Assert.Equal(2200, r.Hosts[4].Port);
        Assert.Equal("other", r.Hosts[4].HostName);

        Assert.Contains(r.Warnings, w => w.Contains("“*”"));
        Assert.Contains(r.Warnings, w => w.Contains("db?"));
        Assert.Contains(r.Warnings, w => w.Contains("Match"));
        Assert.Contains(r.Warnings, w => w.Contains("ForwardAgent"));
        Assert.Contains(r.Warnings, w => w.Contains("bad-forward"));
    }

    [Fact]
    public void InvalidHostNameIsSkippedWithWarning()
    {
        var r = OpenSshConfig.Parse("Host broken\n  HostName bad host!\n");
        Assert.Empty(r.Hosts);
        Assert.Contains(r.Warnings, w => w.Contains("broken"));
    }

    [Fact]
    public void WriteSkipsRdpDeduplicatesAliasesAndRoundTrips()
    {
        var resolved = SettingsBag.CreateBuiltInDefaults();
        resolved.KeepAliveSeconds = 25;
        resolved.ConnectTimeoutSeconds = 12;
        var a = new Session { Name = "Web Server", Host = "web.example.com", Port = 2222 };
        a.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 8080, TargetHost = "localhost", TargetPort = 80 });
        a.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Remote, BindHost = "0.0.0.0", BindPort = 9000, TargetHost = "127.0.0.1", TargetPort = 9001 });
        a.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Dynamic, BindPort = 1080 });
        var b = new Session { Name = "Web Server", Host = "web2.example.com" };
        var rdp = new Session { Name = "Desktop", Protocol = ConnectionProtocol.Rdp, Host = "win" };

        var text = OpenSshConfig.Write(new[]
        {
            (a, resolved, (string?)"bastion", (string?)"deploy"),
            (b, resolved, (string?)null, (string?)null),
            (rdp, resolved, (string?)null, (string?)"x"),
        });
        Assert.DoesNotContain("Desktop", text);
        Assert.Contains("Host Web-Server\n", text);
        Assert.Contains("Host Web-Server-2\n", text);

        var parsed = OpenSshConfig.Parse(text);
        Assert.Empty(parsed.Warnings);
        Assert.Equal(2, parsed.Hosts.Count);
        var h = parsed.Hosts[0];
        Assert.Equal("web.example.com", h.HostName);
        Assert.Equal(2222, h.Port);
        Assert.Equal("deploy", h.User);
        Assert.Equal("bastion", h.ProxyJump);
        Assert.Equal(25, h.ServerAliveInterval);
        Assert.Equal(12, h.ConnectTimeout);
        Assert.Equal(3, h.Forwards.Count);
        Assert.Contains(h.Forwards, f => f.Kind == PortForwardKind.Remote && f.BindHost == "0.0.0.0" && f.TargetPort == 9001);
        Assert.Null(parsed.Hosts[1].Port);
        Assert.Null(parsed.Hosts[1].User);
    }

    [Theory]
    [InlineData("My Server", "My-Server")]
    [InlineData("  --weird!!name--  ", "weird--name")]
    [InlineData("!!!", "host")]
    [InlineData("db_01.prod", "db_01.prod")]
    public void MakeAlias(string name, string expected) => Assert.Equal(expected, OpenSshConfig.MakeAlias(name));
}

public class NativeFormatTests
{
    private const string Passphrase = "correct horse battery staple";

    private static ExportDocument SampleDoc()
    {
        var folder = new Folder { Name = "Prod" };
        folder.Defaults.KeepAliveSeconds = 60;
        var session = new Session { Name = "db-01", Host = "db01.example.com", Port = 2222, FolderId = folder.Id, Tags = { "db", "prod" } };
        session.Settings.TerminalType = "vt100";
        session.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindPort = 5432, TargetHost = "localhost", TargetPort = 5432 });
        return new ExportDocument
        {
            Folders = { folder },
            Sessions = { session },
            Credentials = { new CredentialProfile { Name = "ops", Kind = CredentialKind.PromptOnConnect, Username = "ops" } },
            Snippets = { new Snippet { Name = "uptime", Body = "uptime" } },
        };
    }

    private static void AssertSameContent(ExportDocument expected, ExportDocument actual)
    {
        Assert.Equal(expected.Folders.Single().Id, actual.Folders.Single().Id);
        Assert.Equal(60, actual.Folders.Single().Defaults.KeepAliveSeconds);
        var s = actual.Sessions.Single();
        var e = expected.Sessions.Single();
        Assert.Equal(e.Id, s.Id);
        Assert.Equal(e.FolderId, s.FolderId);
        Assert.Equal("db01.example.com", s.Host);
        Assert.Equal(2222, s.Port);
        Assert.Equal(new[] { "db", "prod" }, s.Tags);
        Assert.Equal("vt100", s.Settings.TerminalType);
        Assert.Equal(5432, s.PortForwards.Single().TargetPort);
        Assert.Equal(CredentialKind.PromptOnConnect, actual.Credentials.Single().Kind);
        Assert.Equal("uptime", actual.Snippets.Single().Body);
    }

    [Fact]
    public void UnencryptedRoundTrip()
    {
        var doc = SampleDoc();
        var text = NativeFormat.Serialize(doc, null);
        Assert.False(NativeFormat.IsEncrypted(text));
        Assert.Contains("sessionctrl-export", text);
        Assert.Contains("\"Ssh\"", text); // enums as strings
        AssertSameContent(doc, NativeFormat.Deserialize(text, null));
    }

    [Fact]
    public void EncryptedRoundTripWithSecrets()
    {
        var doc = SampleDoc();
        var secretId = Guid.NewGuid();
        doc.Secrets = new Dictionary<Guid, string> { [secretId] = Convert.ToBase64String(Encoding.UTF8.GetBytes("TopSecret-Value-123")) };
        var text = NativeFormat.Serialize(doc, Passphrase);
        Assert.True(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain("db01.example.com", text);
        Assert.DoesNotContain(secretId.ToString(), text);
        Assert.DoesNotContain(doc.Secrets[secretId], text);

        var back = NativeFormat.Deserialize(text, Passphrase);
        AssertSameContent(doc, back);
        Assert.Equal("TopSecret-Value-123", Encoding.UTF8.GetString(Convert.FromBase64String(back.Secrets![secretId])));
    }

    [Fact]
    public void WrongOrMissingPassphraseFails()
    {
        var text = NativeFormat.Serialize(SampleDoc(), Passphrase);
        var wrong = Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize(text, "not the passphrase"));
        Assert.Contains("passphrase", wrong.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize(text, null));
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize(text, ""));
    }

    [Fact]
    public void TamperedCiphertextFails()
    {
        var env = NativeFormat.Encrypt(Encoding.UTF8.GetBytes("{\"format\":\"sessionctrl-export\"}"), Passphrase, iterations: 10_000);
        var ct = Convert.FromBase64String(env.Ciphertext);
        ct[0] ^= 1;
        env.Ciphertext = Convert.ToBase64String(ct);
        Assert.Throws<ExportFormatException>(() => NativeFormat.Decrypt(env, Passphrase));

        var weak = NativeFormat.Encrypt(Encoding.UTF8.GetBytes("x"), Passphrase, iterations: 10_000);
        weak.Iterations = 1;
        Assert.Throws<ExportFormatException>(() => NativeFormat.Decrypt(weak, Passphrase));
    }

    [Fact]
    public void SecretsAreRefusedWithoutPassphrase()
    {
        var doc = SampleDoc();
        doc.Secrets = new Dictionary<Guid, string> { [Guid.NewGuid()] = "c2VjcmV0" };
        Assert.Throws<InvalidOperationException>(() => NativeFormat.Serialize(doc, null));
        Assert.Throws<InvalidOperationException>(() => NativeFormat.Serialize(doc, ""));
        // An empty secrets dictionary is harmless.
        doc.Secrets = new Dictionary<Guid, string>();
        NativeFormat.Serialize(doc, null);
    }

    [Fact]
    public void RejectsForeignOrNewerFiles()
    {
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize("{\"format\":\"something-else\"}", null));
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize("{\"format\":\"sessionctrl-export\",\"version\":99}", null));
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize("not json at all", null));
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize("null", null));
    }
}

public class ImportExportServiceTests
{
    private const string Password = "S3cr3t-Pa55w0rd-Unique-4711";
    private const string Passphrase = "export passphrase long enough";

    private sealed record Fixture(Folder Parent, Folder Child, Session Jump, Session Db, CredentialProfile PasswordCred, CredentialProfile KeyCred, SshKeyEntry Key);

    private static Fixture Populate(TestEnv env)
    {
        var parent = new Folder { Name = "Prod" };
        env.Store.SaveFolder(parent);
        var key = env.Credentials.GenerateKey("deploy-key", KeyAlgorithmChoice.Ed25519);
        var keyCred = env.Credentials.Save(new CredentialProfile { Name = "deploy", Kind = CredentialKind.PrivateKey, Username = "deploy", KeyId = key.Id }, null);
        var pwCred = env.Credentials.Save(new CredentialProfile { Name = "admin", Kind = CredentialKind.Password, Username = "admin" }, Password);

        var child = new Folder { Name = "DBs", ParentId = parent.Id };
        child.Defaults.CredentialId = pwCred.Id;
        env.Store.SaveFolder(child);

        var jump = new Session { Name = "bastion", Host = "bastion.example.com", FolderId = parent.Id };
        jump.Settings.CredentialId = keyCred.Id;
        var db = new Session { Name = "db-01", Host = "db01.internal", FolderId = child.Id };
        db.Settings.JumpHostSessionId = jump.Id;
        db.Settings.GatewayCredentialId = pwCred.Id;
        env.Store.SaveSessions(new[] { jump, db });
        env.Store.SaveSnippet(new Snippet { Name = "disk", Body = "df -h" });
        return new Fixture(parent, child, jump, db, pwCred, keyCred, env.Store.GetKey(key.Id)!);
    }

    [Fact]
    public void ExportWithoutSecretsContainsNoSecretValuesOrIds()
    {
        using var env = new TestEnv();
        var fx = Populate(env);
        var (privateKey, _) = env.Credentials.GetPrivateKey(fx.Key);
        var privateKeyText = Encoding.ASCII.GetString(privateKey);
        var privateKeyBody = privateKeyText.Split('\n')[1]; // first base64 line of the key

        var text = env.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));

        Assert.False(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(Password)), text);
        Assert.DoesNotContain(fx.PasswordCred.PasswordSecretId!.Value.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fx.Key.PrivateKeySecretId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(privateKeyBody, text);
        Assert.DoesNotContain(Convert.ToBase64String(privateKey)[..40], text);
        Assert.DoesNotContain("PRIVATE KEY", text);

        var doc = NativeFormat.Deserialize(text, null);
        Assert.Null(doc.Secrets);
        Assert.All(doc.Credentials, c => Assert.Null(c.PasswordSecretId));
        Assert.All(doc.Keys, k => { Assert.Equal(Guid.Empty, k.PrivateKeySecretId); Assert.Null(k.PassphraseSecretId); });
        Assert.Equal(2, doc.Sessions.Count);
        Assert.Equal(2, doc.Folders.Count);
        Assert.Single(doc.Snippets);
        // The public key is not secret and may travel.
        Assert.Equal(fx.Key.PublicKey, doc.Keys.Single().PublicKey);
    }

    [Fact]
    public void ExportWithSecretsRequiresLongPassphrase()
    {
        using var env = new TestEnv();
        Populate(env);
        var svc = env.CreateImportExport();
        Assert.Throws<ArgumentException>(() => svc.Export(new ExportOptions(null, null, true, null)));
        Assert.Throws<ArgumentException>(() => svc.Export(new ExportOptions(null, null, true, "short")));
    }

    [Fact]
    public void ImportRemapsIdsAndReferences()
    {
        using var source = new TestEnv();
        var fx = Populate(source);
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));

        using var target = new TestEnv();
        var report = target.CreateImportExport().Import(NativeFormat.Deserialize(text, null), null);
        Assert.Equal(2, report.Sessions);
        Assert.Equal(2, report.Folders);
        Assert.Equal(2, report.Credentials);
        Assert.Equal(0, report.Keys);
        Assert.Contains(report.Warnings, w => w.Contains("deploy-key") && w.Contains("private key"));
        Assert.Contains(report.Warnings, w => w.Contains("admin") && w.Contains("no password"));

        var originalIds = new[] { fx.Parent.Id, fx.Child.Id, fx.Jump.Id, fx.Db.Id, fx.PasswordCred.Id, fx.KeyCred.Id };
        var parent = target.Store.Folders.Single(f => f.Name == "Prod");
        var child = target.Store.Folders.Single(f => f.Name == "DBs");
        var jump = target.Store.Sessions.Single(s => s.Name == "bastion");
        var db = target.Store.Sessions.Single(s => s.Name == "db-01");
        var pwCred = target.Store.Credentials.Single(c => c.Name == "admin");
        var keyCred = target.Store.Credentials.Single(c => c.Name == "deploy");
        foreach (var id in new[] { parent.Id, child.Id, jump.Id, db.Id, pwCred.Id, keyCred.Id })
            Assert.DoesNotContain(id, originalIds);

        Assert.Null(parent.ParentId);
        Assert.Equal(parent.Id, child.ParentId);
        Assert.Equal(pwCred.Id, child.Defaults.CredentialId);
        Assert.Equal(parent.Id, jump.FolderId);
        Assert.Equal(child.Id, db.FolderId);
        Assert.Equal(jump.Id, db.Settings.JumpHostSessionId);
        Assert.Equal(pwCred.Id, db.Settings.GatewayCredentialId);
        Assert.Equal(keyCred.Id, jump.Settings.CredentialId);
        Assert.Null(keyCred.KeyId); // key was not exportable without secrets
        Assert.Null(pwCred.PasswordSecretId);
        Assert.Equal(0, target.Vault.Count);
        Assert.Equal(pwCred.Id, target.Settings.Resolve(db).CredentialId); // inherited through the remapped folder
    }

    [Fact]
    public void ImportIntoSameStoreCreatesCopiesUnderTargetFolder()
    {
        using var env = new TestEnv();
        var fx = Populate(env);
        var text = env.CreateImportExport().Export(new ExportOptions(null, new[] { fx.Db.Id }, false, null));
        var doc = NativeFormat.Deserialize(text, null);
        // Selected session export brings its jump host and ancestor folders along.
        Assert.Equal(new[] { "bastion", "db-01" }, doc.Sessions.Select(s => s.Name).OrderBy(n => n));
        Assert.Equal(2, doc.Folders.Count);

        var target = new Folder { Name = "Imported" };
        env.Store.SaveFolder(target);
        env.CreateImportExport().Import(doc, target.Id);

        Assert.Equal(4, env.Store.Sessions.Count);
        var importedProd = env.Store.Folders.Single(f => f.Name == "Prod" && f.Id != fx.Parent.Id);
        Assert.Equal(target.Id, importedProd.ParentId);
        var copies = env.Store.Sessions.Where(s => s.Id != fx.Db.Id && s.Id != fx.Jump.Id).ToList();
        var dbCopy = copies.Single(s => s.Name == "db-01");
        var jumpCopy = copies.Single(s => s.Name == "bastion");
        Assert.Equal(jumpCopy.Id, dbCopy.Settings.JumpHostSessionId);
        Assert.NotEqual(fx.Db.FolderId, dbCopy.FolderId);
    }

    [Fact]
    public void EncryptedExportWithSecretsRestoresPasswordsAndKeys()
    {
        using var source = new TestEnv();
        var fx = Populate(source);
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: true, Passphrase: Passphrase));
        Assert.True(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("admin", text);

        using var target = new TestEnv();
        var report = target.CreateImportExport().Import(NativeFormat.Deserialize(text, Passphrase), null);
        Assert.Equal(1, report.Keys);
        var pwCred = target.Store.Credentials.Single(c => c.Name == "admin");
        Assert.Equal(Password, target.Credentials.GetPassword(pwCred));
        Assert.NotEqual(fx.PasswordCred.PasswordSecretId, pwCred.PasswordSecretId);
        var keyCred = target.Store.Credentials.Single(c => c.Name == "deploy");
        var key = target.Store.GetKey(keyCred.KeyId)!;
        Assert.Equal(fx.Key.FingerprintSha256, key.FingerprintSha256);
        Assert.NotEqual(fx.Key.Id, key.Id);
        var (bytes, _) = target.Credentials.GetPrivateKey(key);
        Assert.Equal(fx.Key.FingerprintSha256, SshKeyTools.Inspect(bytes, null).FingerprintSha256);
    }

    [Fact]
    public void ImportSkipsInvalidSessionsAndKnownHostsSafely()
    {
        using var env = new TestEnv();
        var (_, info) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "hk");
        var blob = SshKeyTools.ParsePublicLine(info.PublicKeyLine)!.Value.Blob;
        var doc = new ExportDocument
        {
            Sessions =
            {
                new Session { Name = "ok", Host = "ok.example.com" },
                new Session { Name = "bad", Host = "bad host!" },
                new Session { Name = "port", Host = "p.example.com", Port = 0 },
                new Session { Name = "proto", Host = "x.example.com", Protocol = (ConnectionProtocol)42 },
            },
            KnownHosts =
            {
                new KnownHost { Host = "kh.example.com", Port = 22, Algorithm = info.Algorithm, KeyBase64 = Convert.ToBase64String(blob), FingerprintSha256 = "SHA256:forged" },
                new KnownHost { Host = "bad host", Port = 22, Algorithm = info.Algorithm, KeyBase64 = Convert.ToBase64String(blob) },
            },
        };
        var report = env.CreateImportExport().Import(doc, null);
        Assert.Equal(1, report.Sessions);
        Assert.Equal(3, report.Warnings.Count);
        var kh = Assert.Single(env.Store.KnownHosts);
        Assert.Equal(info.FingerprintSha256, kh.FingerprintSha256); // recomputed, never trusted from the file
    }

    [Fact]
    public void ExportRdpUsesCredentialUserButNoPassword()
    {
        using var env = new TestEnv();
        var cred = env.Credentials.Save(new CredentialProfile { Name = "win", Kind = CredentialKind.Password, Username = "alice", Domain = "CORP" }, Password);
        var s = new Session { Name = "desk", Protocol = ConnectionProtocol.Rdp, Host = "desk.corp.local" };
        s.Settings.CredentialId = cred.Id;
        env.Store.SaveSession(s);
        var rdp = env.CreateImportExport().ExportRdp(s);
        Assert.Contains("username:s:CORP\\alice", rdp);
        Assert.DoesNotContain(Password, rdp);
        Assert.DoesNotContain("password", rdp, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImportRdpFilesFromDisk()
    {
        using var env = new TestEnv();
        var path = env.Dir.Combine("Office PC.rdp");
        File.WriteAllBytes(path, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("full address:s:office.corp.local\r\npassword 51:b:0102\r\n")).ToArray());
        var report = env.CreateImportExport().ImportRdpFiles(new[] { path, env.Dir.Combine("missing.rdp") }, null);
        Assert.Equal(1, report.Sessions);
        Assert.Contains(report.Warnings, w => w.Contains("password"));
        var s = Assert.Single(env.Store.Sessions);
        Assert.Equal("Office PC", s.Name);
        Assert.Equal("office.corp.local", s.Host);
    }

    [Fact]
    public void ImportOpenSshConfigWiresJumpHostsAndIdentityFiles()
    {
        using var env = new TestEnv();
        var (priv, info) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "id");
        File.WriteAllBytes(env.Dir.Combine("id_test"), priv);
        var config = """
            Host bastion
                HostName bastion.example.com
                User jump
                IdentityFile id_test
            Host app
                HostName app.internal
                Port 22
                User deploy
                IdentityFile id_test
                ProxyJump jump@bastion,other
                ServerAliveInterval 99999
            Host lost
                HostName lost.internal
                IdentityFile does_not_exist
                ProxyJump nowhere
            """;
        var report = env.CreateImportExport().ImportOpenSshConfig(config, null, env.Dir.Path);
        Assert.Equal(3, report.Sessions);
        Assert.Equal(1, report.Keys); // same key file imported once
        Assert.Equal(2, report.Credentials); // one per (key, user)

        var bastion = env.Store.Sessions.Single(s => s.Name == "bastion");
        var app = env.Store.Sessions.Single(s => s.Name == "app");
        Assert.Equal(bastion.Id, app.Settings.JumpHostSessionId);
        Assert.Null(app.Port);
        Assert.Equal(3600, app.Settings.KeepAliveSeconds); // clamped
        var cred = env.Store.GetCredential(app.Settings.CredentialId)!;
        Assert.Equal(CredentialKind.PrivateKey, cred.Kind);
        Assert.Equal("deploy", cred.Username);
        Assert.Equal(info.FingerprintSha256, env.Store.GetKey(cred.KeyId)!.FingerprintSha256);
        Assert.Contains(report.Warnings, w => w.Contains("first jump host"));
        Assert.Contains(report.Warnings, w => w.Contains("does_not_exist"));
        Assert.Contains(report.Warnings, w => w.Contains("nowhere"));
    }
}
