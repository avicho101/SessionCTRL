using System.Security.Cryptography;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Vault;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Services;

/// <summary>Credential profiles and keys: metadata in <see cref="DataStore"/>, secret values only in <see cref="SecretVault"/>.</summary>
public sealed class CredentialService
{
    private readonly DataStore _store;
    private readonly SecretVault _vault;

    public CredentialService(DataStore store, SecretVault vault)
    {
        _store = store;
        _vault = vault;
    }

    public SecretVault Vault => _vault;

    /// <summary>Saves a profile. <paramref name="newPassword"/>: null keeps the stored password, "" removes it.</summary>
    public CredentialProfile Save(CredentialProfile profile, string? newPassword)
    {
        var copy = profile.Clone();
        var now = DateTimeOffset.UtcNow;
        copy.UpdatedUtc = now;
        if (copy.CreatedUtc == default) copy.CreatedUtc = now;
        copy.Tags = TagList.Parse(string.Join(",", copy.Tags ?? new List<string>()));
        if (copy.Kind != CredentialKind.Password && copy.PasswordSecretId != null)
        {
            _vault.Delete(copy.PasswordSecretId);
            copy.PasswordSecretId = null;
        }
        if (copy.Kind == CredentialKind.Password)
        {
            if (newPassword != null)
            {
                if (newPassword.Length == 0)
                {
                    _vault.Delete(copy.PasswordSecretId);
                    copy.PasswordSecretId = null;
                    copy.PasswordChangedUtc = null;
                }
                else
                {
                    copy.PasswordSecretId = _vault.StoreString("credential-password", newPassword, copy.PasswordSecretId);
                    copy.PasswordChangedUtc = now;
                }
            }
            else if (copy.PasswordSecretId == null || !_vault.Exists(copy.PasswordSecretId))
            {
                copy.PasswordChangedUtc = null;
            }
        }
        else copy.PasswordChangedUtc = null;
        if (copy.Kind != CredentialKind.PrivateKey) copy.KeyId = null;
        _store.SaveCredential(copy);
        return copy;
    }

    /// <summary>Marks a credential as just used (copied secret or opened URL) without changing its edited timestamp.</summary>
    public void MarkUsed(Guid id) => _store.TouchCredentialUsed(id);

    /// <summary>Links a credential to its KeePass entry UUID without changing the edited timestamp or secret.</summary>
    public void SetKeePassUuid(Guid id, string? uuid) => _store.SetCredentialKeePassUuid(id, uuid);

    /// <summary>
    /// Imports password entries (from CSV, JSON or KeePass) as credential profiles. Entries whose name and user name
    /// already exist are skipped. Returns the number imported and skipped.
    /// </summary>
    public (int Imported, int Skipped) ImportEntries(IReadOnlyList<VaultExportEntry> entries)
    {
        var imported = 0;
        var skipped = 0;
        foreach (var entry in entries)
        {
            var title = Truncate((entry.Name ?? "").Trim(), 200);
            var user = Truncate((entry.Username ?? "").Trim(), 256);
            if (string.IsNullOrEmpty(title)) title = string.IsNullOrEmpty(user) ? "Imported credential" : user;
            if (_store.Credentials.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)
                                            && string.Equals(c.Username ?? "", user, StringComparison.OrdinalIgnoreCase)))
            {
                skipped++;
                continue;
            }
            var profile = new CredentialProfile
            {
                Name = title, Kind = CredentialKind.Password,
                Username = string.IsNullOrEmpty(user) ? null : user,
                Url = Truncate(string.IsNullOrWhiteSpace(entry.Url) ? null : entry.Url.Trim(), 2000),
                Folder = Truncate(string.IsNullOrWhiteSpace(entry.Folder) ? null : entry.Folder.Trim(), 200),
                Tags = TagList.Parse(string.Join(",", entry.Tags ?? Array.Empty<string>())),
                Notes = Truncate(string.IsNullOrWhiteSpace(entry.Notes) ? null : entry.Notes.Trim(), 4000),
                IsFavorite = entry.Favorite,
            };
            Save(profile, string.IsNullOrEmpty(entry.Password) ? null : entry.Password);
            imported++;
        }
        return (imported, skipped);
    }

    private static string? Truncate(string? value, int max) => value == null ? null : value.Length <= max ? value : value[..max];

    public bool HasPassword(CredentialProfile profile) => profile.PasswordSecretId is { } id && _vault.Exists(id);

    public string? GetPassword(CredentialProfile profile) => _vault.RetrieveString(profile.PasswordSecretId);

    public void Delete(Guid id)
    {
        var c = _store.GetCredential(id);
        if (c == null) return;
        _vault.Delete(c.PasswordSecretId);
        _store.DeleteCredential(id);
    }

    // ---------- Keys ----------
    public SshKeyEntry ImportKey(string name, byte[] keyFileBytes, string? passphrase, string? certificateLine)
    {
        if (keyFileBytes.Length > SshKeyTools.MaxKeyFileBytes) throw new InvalidDataException("The key file is too large.");
        var info = SshKeyTools.Inspect(keyFileBytes, passphrase, name);
        ValidateCertificate(certificateLine, info);
        var entry = new SshKeyEntry
        {
            Name = name,
            Algorithm = info.Algorithm,
            Bits = info.Bits,
            FingerprintSha256 = info.FingerprintSha256,
            PublicKey = info.PublicKeyLine,
            Certificate = string.IsNullOrWhiteSpace(certificateLine) ? null : certificateLine.Trim(),
            PrivateKeySecretId = _vault.Store("ssh-private-key", keyFileBytes),
        };
        if (!string.IsNullOrEmpty(passphrase)) entry.PassphraseSecretId = _vault.StoreString("ssh-key-passphrase", passphrase);
        _store.SaveKey(entry);
        return entry;
    }

    public SshKeyEntry GenerateKey(string name, KeyAlgorithmChoice algorithm)
    {
        var (priv, info) = SshKeyTools.Generate(algorithm, name);
        try
        {
            var entry = new SshKeyEntry
            {
                Name = name,
                Algorithm = info.Algorithm,
                Bits = info.Bits,
                FingerprintSha256 = info.FingerprintSha256,
                PublicKey = info.PublicKeyLine,
                PrivateKeySecretId = _vault.Store("ssh-private-key", priv),
            };
            _store.SaveKey(entry);
            return entry;
        }
        finally { CryptographicOperations.ZeroMemory(priv); }
    }

    public void SetCertificate(Guid keyId, string? certificateLine)
    {
        var key = _store.GetKey(keyId) ?? throw new InvalidOperationException("The key no longer exists.");
        ValidateCertificate(certificateLine, null);
        key.Certificate = string.IsNullOrWhiteSpace(certificateLine) ? null : certificateLine.Trim();
        _store.SaveKey(key);
    }

    private static void ValidateCertificate(string? line, ParsedKey? key)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var parsed = SshKeyTools.ParsePublicLine(line);
        if (parsed == null || !parsed.Value.Type.Contains("-cert-v01@openssh.com", StringComparison.Ordinal))
            throw new InvalidDataException("This is not an OpenSSH certificate (expected a line such as “ssh-ed25519-cert-v01@openssh.com AAAA…”).");
        if (key != null && !parsed.Value.Type.StartsWith(key.Algorithm.Replace("rsa-sha2-512", "ssh-rsa").Replace("rsa-sha2-256", "ssh-rsa"), StringComparison.Ordinal)
            && !(key.Algorithm == "ssh-rsa" && parsed.Value.Type.StartsWith("ssh-rsa", StringComparison.Ordinal)))
            throw new InvalidDataException($"The certificate type {parsed.Value.Type} does not match the key type {key.Algorithm}.");
    }

    /// <summary>Returns the private key bytes (caller must zero) and the stored passphrase, if any.</summary>
    public (byte[] Key, string? Passphrase) GetPrivateKey(SshKeyEntry entry)
    {
        var key = _vault.Retrieve(entry.PrivateKeySecretId) ?? throw new InvalidOperationException($"The private key for “{entry.Name}” is missing from the vault. Import it again.");
        return (key, _vault.RetrieveString(entry.PassphraseSecretId));
    }

    public void DeleteKey(Guid id)
    {
        var k = _store.GetKey(id);
        if (k == null) return;
        _vault.Delete(k.PrivateKeySecretId);
        _vault.Delete(k.PassphraseSecretId);
        _store.DeleteKey(id);
    }

    public int CountKeyUsage(Guid keyId) => _store.Credentials.Count(c => c.KeyId == keyId);
}
