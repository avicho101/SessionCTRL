using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Security;

/// <summary>Stores the vault master key.</summary>
public interface IMasterKeyStore
{
    string Description { get; }
    byte[]? Load(string vaultId);
    void Save(string vaultId, byte[] key);
    void Delete(string vaultId);
}

/// <summary>
/// Master key protected with DPAPI (current user) and stored as a generic credential in Windows
/// Credential Manager. Only the same Windows user on the same machine can recover it.
/// </summary>
public sealed class WindowsCredentialKeyStore : IMasterKeyStore
{
    // Legacy DPAPI entropy from RemoteHub releases: never change it, or existing saved secrets cannot be decrypted.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RemoteHub.Vault.MasterKey.v1");

    public string Description => "Windows Credential Manager (DPAPI, current user)";

    private static string Target(string vaultId) => $"SessionCTRL/VaultKey/{vaultId}";
    // Credential Manager entry written by releases up to 0.90.0.
    private static string LegacyTarget(string vaultId) => $"RemoteHub/VaultKey/{vaultId}";

    public byte[]? Load(string vaultId)
    {
        var blob = CredentialManager.Read(Target(vaultId));
        var legacy = false;
        if (blob == null)
        {
            blob = CredentialManager.Read(LegacyTarget(vaultId));
            legacy = blob != null;
        }
        if (blob == null) return null;
        try
        {
            var key = ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser);
            if (legacy)
            {
                // Move the master key to the new SessionCTRL credential entry; keep it usable if migration fails.
                try
                {
                    var protectedKey = ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser);
                    CredentialManager.Write(Target(vaultId), "SessionCTRL", protectedKey, "SessionCTRL vault key. Deleting it makes saved passwords and keys unreadable.");
                    CredentialManager.Delete(LegacyTarget(vaultId));
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or CryptographicException) { }
            }
            return key;
        }
        catch (CryptographicException) { return null; }
        finally { CryptographicOperations.ZeroMemory(blob); }
    }

    public void Save(string vaultId, byte[] key)
    {
        var protectedKey = ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser);
        CredentialManager.Write(Target(vaultId), "SessionCTRL", protectedKey, "SessionCTRL vault key. Deleting it makes saved passwords and keys unreadable.");
    }

    public void Delete(string vaultId)
    {
        CredentialManager.Delete(Target(vaultId));
        try { CredentialManager.Delete(LegacyTarget(vaultId)); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

public sealed class InMemoryKeyStore : IMasterKeyStore
{
    private readonly Dictionary<string, byte[]> _keys = new();
    public string Description => "In-memory (tests)";
    public byte[]? Load(string vaultId) => _keys.TryGetValue(vaultId, out var k) ? (byte[])k.Clone() : null;
    public void Save(string vaultId, byte[] key) => _keys[vaultId] = (byte[])key.Clone();
    public void Delete(string vaultId) => _keys.Remove(vaultId);
}

public enum VaultStatus { Ready, KeyUnavailable }

public sealed class VaultUnavailableException : Exception
{
    public VaultUnavailableException() : base("The secret vault key is not available for this Windows user. Saved passwords and keys cannot be read; re-enter them in the credential profiles.") { }
}

/// <summary>
/// Encrypted secret storage. Each secret is AES-256-GCM encrypted with the master key, bound to its id
/// as associated data, and stored in a dedicated table separate from session metadata.
/// </summary>
public sealed class SecretVault
{
    private readonly Database _db;
    private readonly IMasterKeyStore _keyStore;
    private readonly object _gate = new();
    private byte[]? _key;
    private string? _vaultId;

    public SecretVault(Database db, IMasterKeyStore keyStore)
    {
        _db = db;
        _keyStore = keyStore;
    }

    public string KeyStoreDescription => _keyStore.Description;

    public VaultStatus Status
    {
        get
        {
            try { EnsureKey(); return VaultStatus.Ready; }
            catch (VaultUnavailableException) { return VaultStatus.KeyUnavailable; }
        }
    }

    public int Count => _db.Read(c => Convert.ToInt32(Database.Scalar(c, "SELECT COUNT(*) FROM secrets;")));

    private byte[] EnsureKey()
    {
        lock (_gate)
        {
            if (_key != null) return _key;
            _vaultId ??= _db.Read(c => Database.Scalar(c, "SELECT value FROM app_state WHERE key = 'vault.id';") as string);
            if (_vaultId == null)
            {
                _vaultId = Guid.NewGuid().ToString("N");
                var id = _vaultId;
                _db.Write((c, tx) => Database.Exec(c, "INSERT OR REPLACE INTO app_state (key, value) VALUES ('vault.id', $v);", tx, ("$v", id)));
            }
            var key = _keyStore.Load(_vaultId);
            if (key == null)
            {
                var hasSecrets = Count > 0;
                if (hasSecrets) throw new VaultUnavailableException();
                key = RandomNumberGenerator.GetBytes(32);
                _keyStore.Save(_vaultId, key);
            }
            _key = key;
            return _key;
        }
    }

    /// <summary>
    /// Recovers from a lost key by discarding unreadable secrets and creating a new key. References to
    /// deleted secrets resolve to "not set" so the user is asked to re-enter them.
    /// </summary>
    public void ResetVault()
    {
        lock (_gate)
        {
            _db.Write((c, tx) =>
            {
                Database.Exec(c, "DELETE FROM secrets;", tx);
                Database.Exec(c, "UPDATE credentials SET password_secret_id = NULL;", tx);
            });
            if (_vaultId != null) _keyStore.Delete(_vaultId);
            if (_key != null) CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
        EnsureKey();
    }

    public Guid Store(string purpose, ReadOnlySpan<byte> secret, Guid? id = null)
    {
        var key = EnsureKey();
        var secretId = id ?? Guid.NewGuid();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ct = new byte[secret.Length];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, secret, ct, tag, Aad(secretId));
        _db.Write((c, tx) => Database.Exec(c,
            "INSERT OR REPLACE INTO secrets (id, purpose, nonce, tag, ciphertext, created_utc) VALUES ($id, $p, $n, $t, $c, $d);", tx,
            ("$id", secretId.ToString()), ("$p", purpose), ("$n", nonce), ("$t", tag), ("$c", ct), ("$d", DateTimeOffset.UtcNow.Iso())));
        return secretId;
    }

    public Guid StoreString(string purpose, string secret, Guid? id = null)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        try { return Store(purpose, bytes, id); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>Returns the decrypted secret, or null when it does not exist. Callers should zero the array when done.</summary>
    public byte[]? Retrieve(Guid id)
    {
        var row = _db.Read(c => Database.Query(c, "SELECT nonce, tag, ciphertext FROM secrets WHERE id = $id;",
            r => (Nonce: r.Blob("nonce"), Tag: r.Blob("tag"), Ct: r.Blob("ciphertext")), ("$id", id.ToString())).FirstOrDefault());
        if (row.Ct == null) return null;
        var key = EnsureKey();
        var pt = new byte[row.Ct.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(row.Nonce, row.Ct, row.Tag, pt, Aad(id));
            return pt;
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new VaultUnavailableException();
        }
    }

    public string? RetrieveString(Guid? id)
    {
        if (id is not { } g) return null;
        var bytes = Retrieve(g);
        if (bytes == null) return null;
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public bool Exists(Guid? id) => id is { } g && _db.Read(c => Database.Scalar(c, "SELECT 1 FROM secrets WHERE id = $id;", ("$id", g.ToString()))) != null;

    public void Delete(Guid? id)
    {
        if (id is not { } g) return;
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM secrets WHERE id = $id;", tx, ("$id", g.ToString())));
    }

    // Legacy associated-data prefix from RemoteHub releases: also never change, existing secrets are bound to it.
    private static byte[] Aad(Guid id) => Encoding.ASCII.GetBytes("remotehub-secret:" + id.ToString("N"));
}

internal static class CredentialManager
{
    private const int CRED_TYPE_GENERIC = 1;
    private const int CRED_PERSIST_LOCAL_MACHINE = 2;
    private const int ERROR_NOT_FOUND = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public static byte[]? Read(string target)
    {
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr))
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ERROR_NOT_FOUND) return null;
            throw new System.ComponentModel.Win32Exception(err, "Could not read from Windows Credential Manager.");
        }
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            var data = new byte[cred.CredentialBlobSize];
            if (cred.CredentialBlobSize > 0) Marshal.Copy(cred.CredentialBlob, data, 0, cred.CredentialBlobSize);
            return data;
        }
        finally { CredFree(ptr); }
    }

    public static void Write(string target, string user, byte[] blob, string comment)
    {
        var handle = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                Comment = comment,
                CredentialBlobSize = blob.Length,
                CredentialBlob = handle.AddrOfPinnedObject(),
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = user,
            };
            if (!CredWrite(ref cred, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not write to Windows Credential Manager.");
        }
        finally { handle.Free(); }
    }

    public static void Delete(string target)
    {
        if (!CredDelete(target, CRED_TYPE_GENERIC, 0) && Marshal.GetLastWin32Error() != ERROR_NOT_FOUND)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not delete from Windows Credential Manager.");
    }
}
