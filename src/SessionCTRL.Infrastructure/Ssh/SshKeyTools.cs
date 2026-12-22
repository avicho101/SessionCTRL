using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Renci.SshNet;

namespace SessionCTRL.Infrastructure.Ssh;

public enum KeyAlgorithmChoice { Ed25519, Rsa3072, Rsa4096, EcdsaP256, EcdsaP384 }

public sealed record ParsedKey(string Algorithm, int Bits, string PublicKeyLine, string FingerprintSha256);

/// <summary>
/// Key generation and inspection. Cryptography is delegated to .NET and BouncyCastle; this class only
/// handles standard container formats (OpenSSH, PEM, PuTTY via SSH.NET).
/// </summary>
public static class SshKeyTools
{
    public const int MaxKeyFileBytes = 64 * 1024;

    /// <summary>Validates a private key (any format SSH.NET reads: OpenSSH, PEM/PKCS#1, PKCS#8, PuTTY .ppk) and describes it.</summary>
    public static ParsedKey Inspect(byte[] privateKey, string? passphrase, string comment = "")
    {
        using var ms = new MemoryStream(privateKey, writable: false);
        PrivateKeyFile pk;
        try { pk = string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(ms) : new PrivateKeyFile(ms, passphrase); }
        catch (Renci.SshNet.Common.SshPassPhraseNullOrEmptyException) { throw new KeyPassphraseRequiredException(); }
        catch (Renci.SshNet.Common.SshException ex) when (ex.Message.Contains("passphrase", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("MAC", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("decrypt", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("check bytes", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("padding", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(string.IsNullOrEmpty(passphrase) ? "The key is encrypted. Enter its passphrase." : "The passphrase is incorrect.", ex);
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or ArgumentException or FormatException or CryptographicException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("This file is not a supported private key (OpenSSH, PEM, PKCS#8 or PuTTY .ppk).", ex);
        }
        using (pk)
        {
            var blob = pk.Key is { } k ? new Renci.SshNet.Security.KeyHostAlgorithm(KeyTypeName(pk), k).Data : throw new InvalidDataException("The key could not be read.");
            var type = ReadFirstString(blob);
            var bits = pk.Key.KeyLength;
            var line = $"{type} {Convert.ToBase64String(blob)}" + (string.IsNullOrWhiteSpace(comment) ? "" : " " + comment.Trim());
            return new ParsedKey(type, bits, line, Fingerprint(blob));
        }
    }

    private static string KeyTypeName(PrivateKeyFile pk)
    {
        foreach (var alg in pk.HostKeyAlgorithms) return alg.Name;
        return "ssh-rsa";
    }

    /// <summary>Returns true when the key file needs a passphrase to open.</summary>
    public static bool NeedsPassphrase(byte[] privateKey)
    {
        try { Inspect(privateKey, null); return false; }
        catch (KeyPassphraseRequiredException) { return true; }
        catch (InvalidDataException ex) when (ex.Message.Contains("encrypted")) { return true; }
    }

    public static string Fingerprint(byte[] publicBlob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(publicBlob)).TrimEnd('=');

    public static string FingerprintFromBase64(string keyBase64)
    {
        try { return Fingerprint(Convert.FromBase64String(keyBase64)); }
        catch (FormatException) { return ""; }
    }

    /// <summary>Generates a new key pair. Returns the private key in a format SSH.NET and OpenSSH read, and its description.</summary>
    public static (byte[] PrivateKey, ParsedKey Info) Generate(KeyAlgorithmChoice choice, string comment)
    {
        byte[] pem = choice switch
        {
            KeyAlgorithmChoice.Ed25519 => GenerateEd25519(comment),
            KeyAlgorithmChoice.Rsa3072 => Encoding.ASCII.GetBytes(RSA.Create(3072).ExportRSAPrivateKeyPem()),
            KeyAlgorithmChoice.Rsa4096 => Encoding.ASCII.GetBytes(RSA.Create(4096).ExportRSAPrivateKeyPem()),
            KeyAlgorithmChoice.EcdsaP256 => Encoding.ASCII.GetBytes(ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportECPrivateKeyPem()),
            KeyAlgorithmChoice.EcdsaP384 => Encoding.ASCII.GetBytes(ECDsa.Create(ECCurve.NamedCurves.nistP384).ExportECPrivateKeyPem()),
            _ => throw new ArgumentOutOfRangeException(nameof(choice)),
        };
        return (pem, Inspect(pem, null, comment));
    }

    /// <summary>Writes an unencrypted OpenSSH-format Ed25519 key (openssh-key-v1).</summary>
    private static byte[] GenerateEd25519(string comment)
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var pair = gen.GenerateKeyPair();
        var priv = ((Ed25519PrivateKeyParameters)pair.Private).GetEncoded();
        var pub = ((Ed25519PublicKeyParameters)pair.Public).GetEncoded();
        try
        {
            var pubBlob = new SshWriter().Str("ssh-ed25519").Bytes(pub).ToArray();
            var check = RandomNumberGenerator.GetBytes(4);
            var privSection = new SshWriter().Raw(check).Raw(check).Str("ssh-ed25519").Bytes(pub)
                .Bytes(priv.Concat(pub).ToArray()).Str(comment ?? "");
            var padLen = 8 - (privSection.Length % 8);
            if (padLen == 8) padLen = 0;
            for (var i = 1; i <= padLen; i++) privSection.RawByte((byte)i);

            var body = new SshWriter().Raw(Encoding.ASCII.GetBytes("openssh-key-v1\0")).Str("none").Str("none").Bytes(Array.Empty<byte>())
                .UInt(1).Bytes(pubBlob).Bytes(privSection.ToArray()).ToArray();
            var b64 = Convert.ToBase64String(body);
            var sb = new StringBuilder("-----BEGIN OPENSSH PRIVATE KEY-----\n");
            for (var i = 0; i < b64.Length; i += 70) sb.Append(b64, i, Math.Min(70, b64.Length - i)).Append('\n');
            sb.Append("-----END OPENSSH PRIVATE KEY-----\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }
        finally { CryptographicOperations.ZeroMemory(priv); }
    }

    internal static string ReadFirstString(byte[] blob)
    {
        if (blob.Length < 4) return "unknown";
        var len = BinaryPrimitives.ReadInt32BigEndian(blob);
        if (len <= 0 || len > blob.Length - 4 || len > 64) return "unknown";
        return Encoding.ASCII.GetString(blob, 4, len);
    }

    /// <summary>Parses an OpenSSH public key or certificate line ("type base64 [comment]").</summary>
    public static (string Type, byte[] Blob)? ParsePublicLine(string line)
    {
        var parts = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        try
        {
            var blob = Convert.FromBase64String(parts[1]);
            return ReadFirstString(blob) == parts[0] ? (parts[0], blob) : null;
        }
        catch (FormatException) { return null; }
    }
}

public sealed class KeyPassphraseRequiredException : Exception
{
    public KeyPassphraseRequiredException() : base("The key is encrypted. Enter its passphrase.") { }
}

internal sealed class SshWriter
{
    private readonly MemoryStream _ms = new();
    public int Length => (int)_ms.Length;
    public SshWriter UInt(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); _ms.Write(b); return this; }
    public SshWriter Bytes(byte[] data) { UInt((uint)data.Length); _ms.Write(data); return this; }
    public SshWriter Str(string s) => Bytes(Encoding.UTF8.GetBytes(s));
    public SshWriter Raw(byte[] data) { _ms.Write(data); return this; }
    public SshWriter RawByte(byte b) { _ms.WriteByte(b); return this; }
    public byte[] ToArray() => _ms.ToArray();
}

internal ref struct SshReader
{
    private ReadOnlySpan<byte> _data;
    public SshReader(ReadOnlySpan<byte> data) { _data = data; }
    public bool End => _data.IsEmpty;
    public byte Byte() { var b = _data[0]; _data = _data[1..]; return b; }
    public uint UInt() { var v = BinaryPrimitives.ReadUInt32BigEndian(_data); _data = _data[4..]; return v; }
    public byte[] Bytes()
    {
        var len = (int)UInt();
        if (len < 0 || len > _data.Length) throw new InvalidDataException("Malformed SSH data.");
        var r = _data[..len].ToArray();
        _data = _data[len..];
        return r;
    }
    public string Str() => Encoding.UTF8.GetString(Bytes());
}
