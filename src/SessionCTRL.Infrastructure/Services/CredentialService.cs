using System.Security.Cryptography;
using SessionCTRL.Core.Models;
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
        if (copy.Kind != CredentialKind.Password && copy.PasswordSecretId != null)
        {
            _vault.Delete(copy.PasswordSecretId);
            copy.PasswordSecretId = null;
        }
        if (copy.Kind == CredentialKind.Password && newPassword != null)
        {
            if (newPassword.Length == 0)
            {
                _vault.Delete(copy.PasswordSecretId);
                copy.PasswordSecretId = null;
            }
            else copy.PasswordSecretId = _vault.StoreString("credential-password", newPassword, copy.PasswordSecretId);
        }
        if (copy.Kind != CredentialKind.PrivateKey) copy.KeyId = null;
        _store.SaveCredential(copy);
        return copy;
    }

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
