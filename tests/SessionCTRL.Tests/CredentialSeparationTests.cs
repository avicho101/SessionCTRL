using System.Text;
using Microsoft.Data.Sqlite;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class CredentialSeparationTests
{
    private const string Password = "Hunter2-Plaintext-Canary-98765";

    /// <summary>All bytes SQLite may have written for the database (main file plus WAL/SHM).</summary>
    private static byte[] ReadAllDatabaseBytes(TestEnv env)
    {
        env.FlushPendingWrites();
        SqliteConnection.ClearAllPools();
        var bytes = new List<byte>();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            var path = env.DbPath + suffix;
            if (!File.Exists(path)) continue;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            bytes.AddRange(ms.ToArray());
        }
        return bytes.ToArray();
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

    private static void AssertPlaintextAbsent(TestEnv env, string secret)
    {
        var bytes = ReadAllDatabaseBytes(env);
        Assert.True(bytes.Length > 0);
        Assert.False(Contains(bytes, Encoding.UTF8.GetBytes(secret)), "plaintext (UTF-8) found in the database files");
        Assert.False(Contains(bytes, Encoding.Unicode.GetBytes(secret)), "plaintext (UTF-16) found in the database files");
        Assert.False(Contains(bytes, Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)))), "base64 plaintext found in the database files");

        // And via SQL: no text column of any table contains it.
        using var c = new SqliteConnection($"Data Source={env.DbPath};Pooling=False");
        c.Open();
        var tables = Database.Query(c, "SELECT name FROM sqlite_master WHERE type = 'table';", r => r.GetString(0));
        foreach (var table in tables)
        {
            var rows = Database.Query(c, $"SELECT * FROM \"{table}\";", r =>
            {
                var values = new List<string>();
                for (var i = 0; i < r.FieldCount; i++)
                    values.Add(r.IsDBNull(i) ? "" : r.GetValue(i) is byte[] b ? Encoding.UTF8.GetString(b) : Convert.ToString(r.GetValue(i))!);
                return values;
            });
            foreach (var row in rows)
                Assert.DoesNotContain(row, v => v.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PasswordsNeverReachTheDatabaseInPlaintext()
    {
        using var env = new TestEnv();
        var cred = env.Credentials.Save(new CredentialProfile { Name = "admin", Kind = CredentialKind.Password, Username = "admin" }, Password);
        var session = new Session { Name = "srv", Host = "srv.example.com" };
        session.Settings.CredentialId = cred.Id;
        env.Store.SaveSession(session);

        Assert.True(env.Credentials.HasPassword(cred));
        Assert.Equal(Password, env.Credentials.GetPassword(cred));
        AssertPlaintextAbsent(env, Password);

        // The credentials table only holds a reference into the secrets table.
        var row = env.Db.Read(c => Database.Query(c, "SELECT password_secret_id FROM credentials WHERE id = $id;", r => r.GetString(0), ("$id", cred.Id.ToString())).Single());
        Assert.Equal(cred.PasswordSecretId.ToString(), row);
        var purpose = env.Db.Read(c => Database.Scalar(c, "SELECT purpose FROM secrets WHERE id = $id;", ("$id", row)));
        Assert.Equal("credential-password", purpose);
        // Session rows reference the credential, not the secret.
        var settingsJson = env.Db.Read(c => (string)Database.Scalar(c, "SELECT settings_json FROM sessions WHERE id = $id;", ("$id", session.Id.ToString()))!);
        Assert.Contains(cred.Id.ToString(), settingsJson);
        Assert.DoesNotContain(row, settingsJson);
    }

    [Fact]
    public void PasswordSurvivesReopenWithSameKeyStore()
    {
        using var dir = new TempDir();
        var keys = new InMemoryKeyStore();
        CredentialProfile cred;
        using (var env = new TestEnv(dir, keys))
            cred = env.Credentials.Save(new CredentialProfile { Name = "a", Kind = CredentialKind.Password, Username = "u" }, Password);
        using (var env = new TestEnv(dir, keys))
        {
            var loaded = env.Store.GetCredential(cred.Id)!;
            Assert.Equal(Password, env.Credentials.GetPassword(loaded));
            AssertPlaintextAbsent(env, Password);
        }
    }

    [Fact]
    public void LostMasterKeyMakesVaultUnavailableInsteadOfReturningGarbage()
    {
        using var dir = new TempDir();
        CredentialProfile cred;
        using (var env = new TestEnv(dir, new InMemoryKeyStore()))
            cred = env.Credentials.Save(new CredentialProfile { Name = "a", Kind = CredentialKind.Password, Username = "u" }, Password);
        using (var env = new TestEnv(dir, new InMemoryKeyStore()))
        {
            Assert.Equal(VaultStatus.KeyUnavailable, env.Vault.Status);
            Assert.Throws<VaultUnavailableException>(() => env.Credentials.GetPassword(env.Store.GetCredential(cred.Id)!));
            env.Vault.ResetVault();
            Assert.Equal(VaultStatus.Ready, env.Vault.Status);
            Assert.Equal(0, env.Vault.Count);
            Assert.Null(env.Db.Read(c => Database.Scalar(c, "SELECT password_secret_id FROM credentials;")) as string);
        }
    }

    [Fact]
    public void ChangingProfilePasswordAffectsEverySessionUsingIt()
    {
        using var env = new TestEnv();
        var cred = env.Credentials.Save(new CredentialProfile { Name = "shared", Kind = CredentialKind.Password, Username = "ops" }, "old-password-1");
        var folder = new Folder { Name = "F" };
        folder.Defaults.CredentialId = cred.Id;
        env.Store.SaveFolder(folder);
        var direct1 = new Session { Name = "a", Host = "a.example.com" };
        direct1.Settings.CredentialId = cred.Id;
        var direct2 = new Session { Name = "b", Host = "b.example.com" };
        direct2.Settings.CredentialId = cred.Id;
        var inherited = new Session { Name = "c", Host = "c.example.com", FolderId = folder.Id };
        env.Store.SaveSessions(new[] { direct1, direct2, inherited });
        Assert.Equal(3, env.Store.CountCredentialUsage(cred.Id));

        var originalSecretId = cred.PasswordSecretId;
        var updated = env.Credentials.Save(env.Store.GetCredential(cred.Id)!, "new-password-2");
        Assert.Equal(originalSecretId, updated.PasswordSecretId); // same vault entry, replaced in place
        Assert.Equal(1, env.Vault.Count);

        foreach (var s in env.Store.Sessions)
        {
            var resolved = env.Settings.Resolve(s);
            var profile = env.Store.GetCredential(resolved.CredentialId)!;
            Assert.Equal("new-password-2", env.Credentials.GetPassword(profile));
        }
        AssertPlaintextAbsent(env, "old-password-1");
        AssertPlaintextAbsent(env, "new-password-2");
    }

    [Fact]
    public void NullKeepsPasswordEmptyRemovesItAndKindChangeDeletesIt()
    {
        using var env = new TestEnv();
        var cred = env.Credentials.Save(new CredentialProfile { Name = "x", Kind = CredentialKind.Password, Username = "u" }, Password);
        var id = cred.PasswordSecretId;

        cred = env.Credentials.Save(env.Store.GetCredential(cred.Id)!, null);
        Assert.Equal(id, cred.PasswordSecretId);
        Assert.Equal(Password, env.Credentials.GetPassword(cred));

        cred = env.Credentials.Save(env.Store.GetCredential(cred.Id)!, "");
        Assert.Null(cred.PasswordSecretId);
        Assert.False(env.Vault.Exists(id));

        cred = env.Credentials.Save(env.Store.GetCredential(cred.Id)!, Password);
        var id2 = cred.PasswordSecretId;
        Assert.True(env.Vault.Exists(id2));
        var asPrompt = env.Store.GetCredential(cred.Id)!;
        asPrompt.Kind = CredentialKind.PromptOnConnect;
        cred = env.Credentials.Save(asPrompt, Password);
        Assert.Null(cred.PasswordSecretId);
        Assert.False(env.Vault.Exists(id2));
        Assert.Equal(0, env.Vault.Count);
    }

    [Fact]
    public void CiphertextIsBoundToItsIdSoSwappedRowsFailToDecrypt()
    {
        using var env = new TestEnv();
        var a = env.Vault.StoreString("test", "secret-value-A");
        var b = env.Vault.StoreString("test", "secret-value-B");
        Assert.Equal("secret-value-A", env.Vault.RetrieveString(a));
        Assert.Equal("secret-value-B", env.Vault.RetrieveString(b));

        // Swap the encrypted payloads between the two rows (an attacker with DB access re-pointing a secret).
        env.Db.Write((c, tx) =>
        {
            Database.Exec(c, "UPDATE secrets SET id = 'tmp' WHERE id = $a;", tx, ("$a", a.ToString()));
            Database.Exec(c, "UPDATE secrets SET id = $a WHERE id = $b;", tx, ("$a", a.ToString()), ("$b", b.ToString()));
            Database.Exec(c, "UPDATE secrets SET id = $b WHERE id = 'tmp';", tx, ("$b", b.ToString()));
        });
        Assert.Throws<VaultUnavailableException>(() => env.Vault.Retrieve(a));
        Assert.Throws<VaultUnavailableException>(() => env.Vault.Retrieve(b));

        // Tampering with a single byte is detected too.
        var c2 = env.Vault.StoreString("test", "secret-value-C");
        var ct = env.Db.Read(c => (byte[])Database.Scalar(c, "SELECT ciphertext FROM secrets WHERE id = $id;", ("$id", c2.ToString()))!);
        ct[0] ^= 0xFF;
        env.Db.Write((c, tx) => Database.Exec(c, "UPDATE secrets SET ciphertext = $ct WHERE id = $id;", tx, ("$ct", ct), ("$id", c2.ToString())));
        Assert.Throws<VaultUnavailableException>(() => env.Vault.Retrieve(c2));
    }

    [Fact]
    public void SameSecretEncryptsDifferentlyEachTime()
    {
        using var env = new TestEnv();
        var a = env.Vault.StoreString("t", "identical");
        var b = env.Vault.StoreString("t", "identical");
        var cts = env.Db.Read(c => Database.Query(c, "SELECT ciphertext, nonce FROM secrets;", r => (Ct: (byte[])r[0], Nonce: (byte[])r[1])));
        Assert.Equal(2, cts.Count);
        Assert.NotEqual(cts[0].Nonce, cts[1].Nonce);
        Assert.NotEqual(cts[0].Ct, cts[1].Ct);
        Assert.Null(env.Vault.Retrieve(Guid.NewGuid()));
        Assert.Null(env.Vault.RetrieveString(null));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void DeletingCredentialDeletesItsSecret()
    {
        using var env = new TestEnv();
        var keep = env.Credentials.Save(new CredentialProfile { Name = "keep", Kind = CredentialKind.Password, Username = "u" }, "keep-pw");
        var cred = env.Credentials.Save(new CredentialProfile { Name = "gone", Kind = CredentialKind.Password, Username = "u" }, Password);
        var secretId = cred.PasswordSecretId;
        Assert.True(env.Vault.Exists(secretId));
        Assert.Equal(2, env.Vault.Count);

        env.Credentials.Delete(cred.Id);

        Assert.False(env.Vault.Exists(secretId));
        Assert.Null(env.Store.GetCredential(cred.Id));
        Assert.Equal(1, env.Vault.Count);
        Assert.Equal("keep-pw", env.Credentials.GetPassword(keep));
        var dbRows = env.Db.Read(c => Database.Scalar(c, "SELECT COUNT(*) FROM credentials WHERE id = $id;", ("$id", cred.Id.ToString())));
        Assert.Equal(0L, dbRows);
        // Deleting an unknown id is a no-op.
        env.Credentials.Delete(Guid.NewGuid());
    }

    [Fact]
    public void PrivateKeysLiveOnlyInTheVault()
    {
        using var env = new TestEnv();
        var (priv, info) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "me@host");
        var privText = Encoding.ASCII.GetString(priv);
        var body = privText.Split('\n')[2];
        var key = env.Credentials.ImportKey("mine", priv, null, null);
        Assert.Equal(info.FingerprintSha256, key.FingerprintSha256);

        var bytes = ReadAllDatabaseBytes(env);
        Assert.False(Contains(bytes, Encoding.ASCII.GetBytes(body)));
        Assert.False(Contains(bytes, Encoding.ASCII.GetBytes("PRIVATE KEY")));
        // The public key is stored in clear (it is not secret).
        Assert.True(Contains(bytes, Encoding.UTF8.GetBytes(info.PublicKeyLine.Split(' ')[1])));

        var (roundTrip, passphrase) = env.Credentials.GetPrivateKey(key);
        Assert.Null(passphrase);
        Assert.Equal(info.FingerprintSha256, SshKeyTools.Inspect(roundTrip, null).FingerprintSha256);

        var cred = env.Credentials.Save(new CredentialProfile { Name = "k", Kind = CredentialKind.PrivateKey, KeyId = key.Id }, null);
        Assert.Equal(1, env.Credentials.CountKeyUsage(key.Id));
        env.Credentials.DeleteKey(key.Id);
        Assert.False(env.Vault.Exists(key.PrivateKeySecretId));
        Assert.Null(env.Store.GetCredential(cred.Id)!.KeyId);
    }

    [Fact]
    public void NonPrivateKeyProfilesDropKeyReference()
    {
        using var env = new TestEnv();
        var saved = env.Credentials.Save(new CredentialProfile { Name = "p", Kind = CredentialKind.Password, KeyId = Guid.NewGuid() }, null);
        Assert.Null(saved.KeyId);
    }
}
