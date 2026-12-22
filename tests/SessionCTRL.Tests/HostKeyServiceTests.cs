using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class HostKeyServiceTests
{
    private sealed record TestKey(string Algorithm, byte[] Blob)
    {
        public string Base64 => Convert.ToBase64String(Blob);
        public string Fingerprint => SshKeyTools.Fingerprint(Blob);
        public HostKeyInfo Info(string host, int port = 22) => new(host, port, Algorithm, Fingerprint, Base64, 256);
    }

    private static TestKey NewKey(KeyAlgorithmChoice choice = KeyAlgorithmChoice.Ed25519)
    {
        var (_, info) = SshKeyTools.Generate(choice, "");
        var parsed = SshKeyTools.ParsePublicLine(info.PublicKeyLine)!.Value;
        return new TestKey(parsed.Type, parsed.Blob);
    }

    private static DataStore Reopen(TestEnv env)
    {
        var s = new DataStore(new Database(env.DbPath));
        s.Load();
        return s;
    }

    [Fact]
    public void UnknownThenAcceptAndSaveThenTrusted()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var key = NewKey();

        var first = svc.Check(key.Info("server.example.com"));
        Assert.Equal(HostKeyVerdict.Unknown, first.Verdict);
        Assert.Null(first.PreviousFingerprint);

        svc.Apply(first, HostKeyDecision.AcceptAndSave, "trusted in test");
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(key.Info("server.example.com")).Verdict);

        var stored = Assert.Single(env.Store.KnownHosts);
        Assert.Equal("server.example.com", stored.Host);
        Assert.Equal(22, stored.Port);
        Assert.Equal(key.Algorithm, stored.Algorithm);
        Assert.Equal(key.Fingerprint, stored.FingerprintSha256);
        Assert.Equal(key.Base64, stored.KeyBase64);
        Assert.Equal("trusted in test", stored.Comment);

        // Persisted: a new service over a freshly loaded store trusts it too.
        env.FlushPendingWrites();
        Assert.Equal(HostKeyVerdict.Trusted, new HostKeyService(Reopen(env)).Check(key.Info("server.example.com")).Verdict);
    }

    [Fact]
    public void ChangedKeyIsReportedAndNeverTrusted()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var original = NewKey();
        var attacker = NewKey();
        svc.Apply(svc.Check(original.Info("db", 2222)), HostKeyDecision.AcceptAndSave);

        for (var i = 0; i < 3; i++)
        {
            var check = svc.Check(attacker.Info("db", 2222));
            Assert.Equal(HostKeyVerdict.Changed, check.Verdict);
            Assert.Equal(original.Fingerprint, check.PreviousFingerprint);
            Assert.Equal(original.Algorithm, check.PreviousAlgorithm);
        }
        Assert.True(HostKeyService.MayPrompt(svc.Check(attacker.Info("db", 2222)), HostKeyPolicy.StrictKnownOnly));

        // A key of a different algorithm for a known endpoint is also a change (possible downgrade).
        var ecdsa = NewKey(KeyAlgorithmChoice.EcdsaP256);
        var algCheck = svc.Check(ecdsa.Info("db", 2222));
        Assert.Equal(HostKeyVerdict.Changed, algCheck.Verdict);
        Assert.Equal(original.Fingerprint, algCheck.PreviousFingerprint);

        // Rejecting stores nothing; the original stays trusted.
        svc.Apply(svc.Check(attacker.Info("db", 2222)), HostKeyDecision.Reject);
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(original.Info("db", 2222)).Verdict);
        Assert.Equal(original.Fingerprint, Assert.Single(env.Store.KnownHosts).FingerprintSha256);
    }

    [Fact]
    public void ExplicitAcceptAndSaveOfChangedKeyReplacesTheOldOne()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var oldKey = NewKey();
        var newKey = NewKey(KeyAlgorithmChoice.EcdsaP256);
        svc.Apply(svc.Check(oldKey.Info("h")), HostKeyDecision.AcceptAndSave);
        var change = svc.Check(newKey.Info("h"));
        Assert.Equal(HostKeyVerdict.Changed, change.Verdict);

        svc.Apply(change, HostKeyDecision.AcceptAndSave);
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(newKey.Info("h")).Verdict);
        Assert.Equal(HostKeyVerdict.Changed, svc.Check(oldKey.Info("h")).Verdict);
        Assert.Equal(newKey.Fingerprint, Assert.Single(Reopen(env).KnownHosts).FingerprintSha256);
    }

    [Fact]
    public void AcceptOnceIsNotPersisted()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var key = NewKey();
        svc.Apply(svc.Check(key.Info("once.example.com")), HostKeyDecision.AcceptOnce);

        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(key.Info("once.example.com")).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, svc.Check(NewKey().Info("once.example.com")).Verdict); // bound to that key
        Assert.Empty(env.Store.KnownHosts);
        Assert.Equal(0L, env.Db.Read(c => Database.Scalar(c, "SELECT COUNT(*) FROM known_hosts;")));
        Assert.Equal(HostKeyVerdict.Unknown, new HostKeyService(env.Store).Check(key.Info("once.example.com")).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, new HostKeyService(Reopen(env)).Check(key.Info("once.example.com")).Verdict);
    }

    [Fact]
    public void HostNamesAreNormalisedAndPortsAreDistinct()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var key = NewKey();
        svc.Apply(svc.Check(key.Info(" Example.COM. ")), HostKeyDecision.AcceptAndSave);
        Assert.Equal("example.com", Assert.Single(env.Store.KnownHosts).Host);
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(key.Info("EXAMPLE.com")).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, svc.Check(key.Info("example.com", 2222)).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, svc.Check(key.Info("other.example.com")).Verdict);
        Assert.Equal("[example.com]:2222", new KnownHost { Host = "example.com", Port = 2222 }.Endpoint);
        Assert.Equal("example.com", new KnownHost { Host = "example.com", Port = 22 }.Endpoint);
    }

    [Theory]
    [InlineData(HostKeyVerdict.Unknown, HostKeyPolicy.AskOnFirstConnect, true)]
    [InlineData(HostKeyVerdict.Unknown, HostKeyPolicy.StrictKnownOnly, false)]
    [InlineData(HostKeyVerdict.Changed, HostKeyPolicy.AskOnFirstConnect, true)]
    [InlineData(HostKeyVerdict.Changed, HostKeyPolicy.StrictKnownOnly, true)]
    public void MayPrompt(HostKeyVerdict verdict, HostKeyPolicy policy, bool expected)
    {
        var check = new HostKeyCheck(new HostKeyInfo("h", 22, "ssh-ed25519", "SHA256:x", "", 256), verdict, null, null);
        Assert.Equal(expected, HostKeyService.MayPrompt(check, policy));
    }

    [Fact]
    public void KnownHostsImportSkipsHashedAndPatternEntriesAndNeverReplacesKeys()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var a = NewKey();
        var b = NewKey();
        var c = NewKey();
        // Pre-existing trust: conflict.example has key A, same.example has key A.
        svc.Apply(svc.Check(a.Info("conflict.example")), HostKeyDecision.AcceptAndSave);
        svc.Apply(svc.Check(a.Info("same.example")), HostKeyDecision.AcceptAndSave);

        var text = string.Join("\n",
            "# comment line",
            "",
            $"plain.example {a.Algorithm} {a.Base64} user@laptop",
            $"[ported.example]:2222 {b.Algorithm} {b.Base64}",
            $"multi1.example,multi2.example,192.0.2.10 {c.Algorithm} {c.Base64}",
            $"|1|F1E1KeoE/eEWhi10WpGv4OdiO6Y=|3988QV0VE8wmZL7suNrYQLITLCg= {b.Algorithm} {b.Base64}",
            $"@cert-authority *.example {b.Algorithm} {b.Base64}",
            $"@revoked revoked.example {b.Algorithm} {b.Base64}",
            $"*.wild.example {b.Algorithm} {b.Base64}",
            $"host?.example {b.Algorithm} {b.Base64}",
            $"!negated.example {b.Algorithm} {b.Base64}",
            "broken-line-without-key",
            $"badb64.example {b.Algorithm} not-base64!!",
            $"mismatch.example ssh-rsa {a.Base64}",
            $"conflict.example {b.Algorithm} {b.Base64}",
            $"same.example {a.Algorithm} {a.Base64}\r");

        var (imported, skipped) = svc.ImportOpenSshKnownHosts(text);
        Assert.Equal(5, imported);
        Assert.Equal(11, skipped);

        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(a.Info("plain.example")).Verdict);
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(b.Info("ported.example", 2222)).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, svc.Check(b.Info("ported.example")).Verdict);
        foreach (var h in new[] { "multi1.example", "multi2.example", "192.0.2.10" })
            Assert.Equal(HostKeyVerdict.Trusted, svc.Check(c.Info(h)).Verdict);
        Assert.Equal(HostKeyVerdict.Unknown, svc.Check(b.Info("revoked.example")).Verdict);

        // The conflicting entry did not replace the existing trust.
        Assert.Equal(HostKeyVerdict.Trusted, svc.Check(a.Info("conflict.example")).Verdict);
        Assert.Equal(HostKeyVerdict.Changed, svc.Check(b.Info("conflict.example")).Verdict);
        Assert.Equal(a.Fingerprint, env.Store.FindKnownHosts("conflict.example", 22).Single().FingerprintSha256);
        Assert.Equal(7, env.Store.KnownHosts.Count);
    }

    [Fact]
    public void KnownHostsExportRoundTrips()
    {
        using var env = new TestEnv();
        var svc = new HostKeyService(env.Store);
        var a = NewKey();
        var b = NewKey();
        svc.Apply(svc.Check(a.Info("one.example")), HostKeyDecision.AcceptAndSave);
        svc.Apply(svc.Check(b.Info("two.example", 2200)), HostKeyDecision.AcceptAndSave);
        var exported = svc.ExportOpenSshKnownHosts();
        Assert.Contains($"one.example {a.Algorithm} {a.Base64}\n", exported);
        Assert.Contains($"[two.example]:2200 {b.Algorithm} {b.Base64}\n", exported);

        using var other = new TestEnv();
        var otherSvc = new HostKeyService(other.Store);
        Assert.Equal((2, 0), otherSvc.ImportOpenSshKnownHosts(exported));
        Assert.Equal(HostKeyVerdict.Trusted, otherSvc.Check(b.Info("two.example", 2200)).Verdict);
        // Importing the same file again changes nothing.
        Assert.Equal((0, 2), otherSvc.ImportOpenSshKnownHosts(exported));
    }
}
