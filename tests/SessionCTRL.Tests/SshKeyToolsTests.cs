using System.Text;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Ssh;

namespace SessionCTRL.Tests;

public class SshKeyToolsTests
{
    [Theory]
    [InlineData(KeyAlgorithmChoice.Ed25519, "ssh-ed25519", 256)]
    [InlineData(KeyAlgorithmChoice.Rsa3072, "ssh-rsa", 3072)]
    [InlineData(KeyAlgorithmChoice.Rsa4096, "ssh-rsa", 4096)]
    [InlineData(KeyAlgorithmChoice.EcdsaP256, "ecdsa-sha2-nistp256", 256)]
    [InlineData(KeyAlgorithmChoice.EcdsaP384, "ecdsa-sha2-nistp384", 384)]
    public void GeneratedKeyIsReadableAndFingerprintMatches(KeyAlgorithmChoice choice, string algorithm, int bits)
    {
        var (priv, info) = SshKeyTools.Generate(choice, "me@laptop");
        Assert.Equal(algorithm, info.Algorithm);
        Assert.Equal(bits, info.Bits);
        Assert.StartsWith("SHA256:", info.FingerprintSha256);
        Assert.DoesNotContain("=", info.FingerprintSha256);
        Assert.StartsWith(algorithm + " AAAA", info.PublicKeyLine);
        Assert.EndsWith(" me@laptop", info.PublicKeyLine);

        var inspected = SshKeyTools.Inspect(priv, null, "other");
        Assert.Equal(info.FingerprintSha256, inspected.FingerprintSha256);
        Assert.Equal(info.Algorithm, inspected.Algorithm);
        Assert.Equal(info.Bits, inspected.Bits);
        Assert.EndsWith(" other", inspected.PublicKeyLine);
        Assert.False(SshKeyTools.NeedsPassphrase(priv));

        // The fingerprint is the SHA-256 of the public blob in the public key line.
        var parsed = SshKeyTools.ParsePublicLine(info.PublicKeyLine)!.Value;
        Assert.Equal(algorithm, parsed.Type);
        Assert.Equal(info.FingerprintSha256, SshKeyTools.Fingerprint(parsed.Blob));
        Assert.Equal(info.FingerprintSha256, SshKeyTools.FingerprintFromBase64(info.PublicKeyLine.Split(' ')[1]));

        // Each generation produces a new key.
        Assert.NotEqual(info.FingerprintSha256, SshKeyTools.Generate(choice, "").Info.FingerprintSha256);
    }

    [KeyGenFact]
    public void GeneratedKeysAreAcceptedByOpenSsh()
    {
        using var dir = new TempDir("rhkeys");
        foreach (var choice in new[] { KeyAlgorithmChoice.Ed25519, KeyAlgorithmChoice.EcdsaP256, KeyAlgorithmChoice.Rsa3072 })
        {
            var (priv, info) = SshKeyTools.Generate(choice, "gen");
            var pubPath = dir.Combine(choice + ".pub");
            File.WriteAllText(pubPath, info.PublicKeyLine + "\n");
            var output = OpenSshTools.RunKeyGen("-l", "-E", "sha256", "-f", pubPath);
            Assert.Contains(info.FingerprintSha256, output);

            // ssh-keygen derives the same public key from the private key file.
            var privPath = dir.Combine(choice.ToString());
            File.WriteAllBytes(privPath, priv);
            var derived = OpenSshTools.RunKeyGen("-y", "-f", privPath);
            Assert.Equal(info.PublicKeyLine.Split(' ')[1], derived.Trim().Split(' ')[1]);
        }
    }

    [KeyGenFact]
    public void PassphraseProtectedOpenSshKey()
    {
        using var dir = new TempDir("rhkeys");
        var path = dir.Combine("enc_key");
        OpenSshTools.RunKeyGen("-q", "-t", "ed25519", "-N", "correct passphrase", "-C", "enc", "-f", path);
        var bytes = File.ReadAllBytes(path);
        var expected = OpenSshTools.RunKeyGen("-l", "-E", "sha256", "-f", path + ".pub");

        Assert.True(SshKeyTools.NeedsPassphrase(bytes));
        var info = SshKeyTools.Inspect(bytes, "correct passphrase");
        Assert.Contains(info.FingerprintSha256, expected);
        Assert.Equal("ssh-ed25519", info.Algorithm);
        Assert.Throws<InvalidDataException>(() => SshKeyTools.Inspect(bytes, "wrong passphrase"));
        var missing = Record.Exception(() => SshKeyTools.Inspect(bytes, null));
        Assert.True(missing is KeyPassphraseRequiredException or InvalidDataException, missing?.GetType().Name);

        // Through the credential service: the passphrase is stored in the vault as well.
        using var env = new TestEnv();
        var entry = env.Credentials.ImportKey("enc", bytes, "correct passphrase", null);
        Assert.NotNull(entry.PassphraseSecretId);
        var (key, pass) = env.Credentials.GetPrivateKey(entry);
        Assert.Equal(bytes, key);
        Assert.Equal("correct passphrase", pass);
        Assert.Throws<InvalidDataException>(() => env.Credentials.ImportKey("bad", bytes, "nope", null));
    }

    [Fact]
    public void WrongPassphraseIsReportedAsSuch()
    {
        if (!OpenSshTools.HasKeyGen) return;
        using var dir = new TempDir("rhkeys");
        var path = dir.Combine("enc_key");
        OpenSshTools.RunKeyGen("-q", "-t", "ed25519", "-N", "correct passphrase", "-f", path);
        var wrong = Assert.Throws<InvalidDataException>(() => SshKeyTools.Inspect(File.ReadAllBytes(path), "wrong passphrase"));
        Assert.Contains("passphrase", wrong.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----\n")]
    public void GarbageIsRejected(string text)
        => Assert.Throws<InvalidDataException>(() => SshKeyTools.Inspect(Encoding.ASCII.GetBytes(text), null));

    [Fact]
    public void ParsePublicLineValidatesTypeAgainstBlob()
    {
        var (_, info) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "c");
        var b64 = info.PublicKeyLine.Split(' ')[1];
        Assert.NotNull(SshKeyTools.ParsePublicLine($"ssh-ed25519 {b64}"));
        Assert.NotNull(SshKeyTools.ParsePublicLine($"  ssh-ed25519 {b64} with a comment  "));
        Assert.Null(SshKeyTools.ParsePublicLine($"ssh-rsa {b64}"));
        Assert.Null(SshKeyTools.ParsePublicLine("ssh-ed25519"));
        Assert.Null(SshKeyTools.ParsePublicLine("ssh-ed25519 !!!notbase64"));
        Assert.Equal("", SshKeyTools.FingerprintFromBase64("!!!"));
        Assert.Equal("unknown", SshKeyTools.ReadFirstString(new byte[] { 0, 0 }));
        Assert.Equal("unknown", SshKeyTools.ReadFirstString(new byte[] { 0, 0, 0, 99, 1 }));
    }

    [Fact]
    public void CertificateMustMatchKeyType()
    {
        using var env = new TestEnv();
        var (priv, info) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "c");
        // A public key line is not a certificate.
        Assert.Throws<InvalidDataException>(() => env.Credentials.ImportKey("k", priv, null, info.PublicKeyLine));
        Assert.Empty(env.Store.Keys);
        var entry = env.Credentials.ImportKey("k", priv, null, null);
        Assert.Throws<InvalidDataException>(() => env.Credentials.SetCertificate(entry.Id, "garbage"));
        env.Credentials.SetCertificate(entry.Id, "  ");
        Assert.Null(env.Store.GetKey(entry.Id)!.Certificate);
    }

    [Fact]
    public void GenerateKeyThroughCredentialServiceStoresPrivatePartInVault()
    {
        using var env = new TestEnv();
        var entry = env.Credentials.GenerateKey("generated", KeyAlgorithmChoice.EcdsaP256);
        Assert.Equal("ecdsa-sha2-nistp256", entry.Algorithm);
        Assert.True(env.Vault.Exists(entry.PrivateKeySecretId));
        var (bytes, _) = env.Credentials.GetPrivateKey(entry);
        Assert.Equal(entry.FingerprintSha256, SshKeyTools.Inspect(bytes, null).FingerprintSha256);
        Assert.Equal(entry.PublicKey, env.Store.GetKey(entry.Id)!.PublicKey);
        Assert.Equal(CredentialKind.PrivateKey, env.Credentials.Save(new CredentialProfile { Name = "x", Kind = CredentialKind.PrivateKey, KeyId = entry.Id }, null).Kind);
    }
}
