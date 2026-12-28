using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.ImportExport;

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create(indented: false);
    public static readonly JsonSerializerOptions Indented = Create(indented: true);

    private static JsonSerializerOptions Create(bool indented)
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            MaxDepth = 32,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // e.g. an unset window position (NaN)
        };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }
}

/// <summary>The SessionCTRL export document. Secrets appear only in <see cref="Secrets"/>, and only inside an encrypted envelope.</summary>
public sealed class ExportDocument
{
    public const string FormatName = "sessionctrl-export";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? Application { get; set; }
    public List<Folder> Folders { get; set; } = new();
    public List<Session> Sessions { get; set; } = new();
    public List<CredentialProfile> Credentials { get; set; } = new();
    public List<SshKeyEntry> Keys { get; set; } = new();
    public List<Snippet> Snippets { get; set; } = new();
    public List<KnownHost> KnownHosts { get; set; } = new();
    /// <summary>Secret id → base64 secret bytes. Only ever written inside an encrypted envelope.</summary>
    public Dictionary<Guid, string>? Secrets { get; set; }
}

public sealed class EncryptedEnvelope
{
    public const string FormatName = "sessionctrl-encrypted";
    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    public string Kdf { get; set; } = "PBKDF2-SHA256";
    public int Iterations { get; set; } = 600_000;
    public string Salt { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Ciphertext { get; set; } = "";
}

public sealed class ExportFormatException : Exception
{
    public ExportFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Serializes export documents, optionally encrypted with a passphrase (PBKDF2-SHA256 + AES-256-GCM).</summary>
public static class NativeFormat
{
    public const int MaxImportBytes = 50 * 1024 * 1024;
    public const int MinPassphraseLength = 10;

    public static string Serialize(ExportDocument doc, string? passphrase)
    {
        if (doc.Secrets is { Count: > 0 } && string.IsNullOrEmpty(passphrase))
            throw new InvalidOperationException("Secrets can only be exported inside an encrypted file.");
        var json = JsonSerializer.Serialize(doc, Json.Indented);
        if (string.IsNullOrEmpty(passphrase)) return json;
        return JsonSerializer.Serialize(Encrypt(Encoding.UTF8.GetBytes(json), passphrase), Json.Indented);
    }

    public static bool IsEncrypted(string text)
    {
        try
        {
            using var d = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return d.RootElement.ValueKind == JsonValueKind.Object
                && d.RootElement.TryGetProperty("format", out var f) && f.GetString() == EncryptedEnvelope.FormatName;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>True when the text is a plain (unencrypted) SessionCTRL export document (by its <c>format</c> marker). Never throws.</summary>
    public static bool LooksLikeNativeExport(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var d = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return d.RootElement.ValueKind == JsonValueKind.Object
                && d.RootElement.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String
                && f.GetString() == ExportDocument.FormatName;
        }
        catch (Exception) { return false; }
    }

    public static ExportDocument Deserialize(string text, string? passphrase)
    {
        if (text.Length > MaxImportBytes) throw new ExportFormatException("The file is too large to import.");
        string json = text;
        if (IsEncrypted(text))
        {
            if (string.IsNullOrEmpty(passphrase)) throw new ExportFormatException("This file is encrypted. Enter its passphrase.");
            var env = JsonSerializer.Deserialize<EncryptedEnvelope>(text, Json.Options) ?? throw new ExportFormatException("The encrypted file is damaged.");
            json = Encoding.UTF8.GetString(Decrypt(env, passphrase));
        }

        ExportDocument? doc;
        try { doc = JsonSerializer.Deserialize<ExportDocument>(json, Json.Options); }
        catch (JsonException ex) { throw new ExportFormatException("The file is not a valid SessionCTRL export: " + ex.Message, ex); }
        if (doc == null || doc.Format != ExportDocument.FormatName) throw new ExportFormatException("The file is not a SessionCTRL export.");
        if (doc.Version > ExportDocument.CurrentVersion) throw new ExportFormatException($"The file was created by a newer SessionCTRL (format {doc.Version}).");
        doc.Folders ??= new(); doc.Sessions ??= new(); doc.Credentials ??= new(); doc.Keys ??= new(); doc.Snippets ??= new(); doc.KnownHosts ??= new();
        if (doc.Sessions.Count > 100_000 || doc.Folders.Count > 20_000) throw new ExportFormatException("The file contains too many items.");
        return doc;
    }

    public static EncryptedEnvelope Encrypt(byte[] plaintext, string passphrase, int iterations = 600_000)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            var ct = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plaintext, ct, tag, Encoding.ASCII.GetBytes(EncryptedEnvelope.FormatName));
            return new EncryptedEnvelope
            {
                Iterations = iterations,
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Ciphertext = Convert.ToBase64String(ct),
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static byte[] Decrypt(EncryptedEnvelope env, string passphrase)
    {
        if (env.Kdf != "PBKDF2-SHA256" || env.Iterations is < 10_000 or > 10_000_000) throw new ExportFormatException("Unsupported encryption parameters.");
        byte[] salt, nonce, tag, ct;
        try
        {
            salt = Convert.FromBase64String(env.Salt);
            nonce = Convert.FromBase64String(env.Nonce);
            tag = Convert.FromBase64String(env.Tag);
            ct = Convert.FromBase64String(env.Ciphertext);
        }
        catch (FormatException ex) { throw new ExportFormatException("The encrypted file is damaged.", ex); }
        if (nonce.Length != 12 || tag.Length != 16) throw new ExportFormatException("The encrypted file is damaged.");

        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, env.Iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            var pt = new byte[ct.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ct, tag, pt, Encoding.ASCII.GetBytes(EncryptedEnvelope.FormatName));
            return pt;
        }
        catch (AuthenticationTagMismatchException ex) { throw new ExportFormatException("Wrong passphrase, or the file was modified.", ex); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
