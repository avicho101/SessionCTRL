using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionCTRL.Core.Vault;

/// <summary>One credential entry transferred to or from CSV/JSON (contains the plaintext password in memory only).</summary>
public sealed record VaultExportEntry(
    string Name,
    string Username,
    string Password,
    string Url,
    string Notes,
    string Folder,
    IReadOnlyList<string> Tags,
    bool Favorite);

/// <summary>
/// CSV and JSON import/export for the password vault. CSV export is explicitly plaintext (the UI warns first);
/// JSON export is always encrypted with a passphrase using PBKDF2-SHA256 + AES-256-GCM. Secrets are never logged.
/// </summary>
public static class VaultTransfer
{
    public const string CsvHeader = "name,username,password,url,notes,folder,tags,favorite";
    public const string FormatName = "SessionCTRL-Vault";
    public const int FormatVersion = 1;
    public const int DefaultIterations = 300_000;

    // ---------------------------------------------------------------- CSV

    public static string ToCsv(IEnumerable<VaultExportEntry> entries)
    {
        var sb = new StringBuilder();
        sb.Append(CsvHeader).Append('\n');
        foreach (var e in entries)
        {
            sb.Append(CsvField(e.Name)).Append(',')
              .Append(CsvField(e.Username)).Append(',')
              .Append(CsvField(e.Password)).Append(',')
              .Append(CsvField(e.Url)).Append(',')
              .Append(CsvField(e.Notes)).Append(',')
              .Append(CsvField(e.Folder)).Append(',')
              .Append(CsvField(string.Join(";", e.Tags ?? Array.Empty<string>()))).Append(',')
              .Append(e.Favorite ? "true" : "false").Append('\n');
        }
        return sb.ToString();
    }

    private static string CsvField(string? value)
    {
        value ??= "";
        if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static IReadOnlyList<VaultExportEntry> ParseCsv(string text)
    {
        var rows = ParseCsvRows(text);
        if (rows.Count == 0) throw new InvalidDataException("The CSV file is empty.");
        var headers = rows[0].Select(h => (h ?? "").Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names)
        {
            foreach (var name in names)
            {
                var i = headers.IndexOf(name);
                if (i >= 0) return i;
            }
            return -1;
        }
        string At(List<string> row, int i) => i >= 0 && i < row.Count ? (row[i] ?? "").Trim() : "";
        var nameCol = Col("name", "title", "account", "account name");
        var userCol = Col("username", "user", "login", "login name", "login_username", "user name");
        var passCol = Col("password", "login_password");
        var urlCol = Col("url", "website", "web site", "login_uri", "login uri");
        var notesCol = Col("notes", "note", "comments", "comment", "extra");
        var folderCol = Col("folder", "group", "grouping", "category");
        var tagsCol = Col("tags");
        var favCol = Col("favorite", "fav");
        if (nameCol < 0 && userCol < 0 && passCol < 0 && urlCol < 0)
            throw new InvalidDataException("The CSV file was not recognized. Expected columns such as name, username, password, url, notes (SessionCTRL, KeePass, Bitwarden or LastPass exports work).");

        var entries = new List<VaultExportEntry>();
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var name = At(row, nameCol);
            var user = At(row, userCol);
            var pass = At(row, passCol);
            var url = At(row, urlCol);
            var notes = At(row, notesCol);
            var folder = At(row, folderCol);
            var tags = TagList.Parse(At(row, tagsCol).Replace(';', ','));
            var favText = At(row, favCol).ToLowerInvariant();
            var fav = favText is "1" or "true" or "yes" or "y";
            if (name.Length == 0 && user.Length == 0 && pass.Length == 0 && url.Length == 0) continue;
            if (name.Length == 0) name = user.Length > 0 ? user : url;
            entries.Add(new VaultExportEntry(name, user, pass, url, notes, folder, tags, fav));
        }
        return entries;
    }

    private static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        if (text.Length > 0 && text[0] == '\uFEFF') i = 1;
        while (i < text.Length)
        {
            var c = text[i++];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i < text.Length && text[i] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i < text.Length && text[i] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    // ---------------------------------------------------------------- JSON (encrypted backup)

    private sealed class EncryptedEnvelope
    {
        [JsonPropertyName("format")] public string Format { get; set; } = FormatName;
        [JsonPropertyName("version")] public int Version { get; set; } = FormatVersion;
        [JsonPropertyName("encrypted")] public bool Encrypted { get; set; } = true;
        [JsonPropertyName("kdf")] public string Kdf { get; set; } = "PBKDF2-SHA256";
        [JsonPropertyName("iterations")] public int Iterations { get; set; } = DefaultIterations;
        [JsonPropertyName("salt")] public string Salt { get; set; } = "";
        [JsonPropertyName("nonce")] public string Nonce { get; set; } = "";
        [JsonPropertyName("tag")] public string Tag { get; set; } = "";
        [JsonPropertyName("ciphertext")] public string Ciphertext { get; set; } = "";
    }

    private sealed class PlainVault
    {
        [JsonPropertyName("version")] public int Version { get; set; } = FormatVersion;
        [JsonPropertyName("entries")] public List<JsonEntry> Entries { get; set; } = new();
    }

    private sealed class JsonEntry
    {
        public string Name { get; set; } = "";
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string Url { get; set; } = "";
        public string Notes { get; set; } = "";
        public string Folder { get; set; } = "";
        public List<string> Tags { get; set; } = new();
        public bool Favorite { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string EncryptJson(IEnumerable<VaultExportEntry> entries, string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase)) throw new ArgumentException("A passphrase is required to encrypt the vault export.", nameof(passphrase));
        var payload = JsonSerializer.SerializeToUtf8Bytes(new PlainVault
        {
            Entries = entries.Select(e => new JsonEntry
            {
                Name = e.Name, Username = e.Username, Password = e.Password, Url = e.Url, Notes = e.Notes, Folder = e.Folder,
                Tags = e.Tags?.ToList() ?? new List<string>(), Favorite = e.Favorite,
            }).ToList(),
        });
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, DefaultIterations, HashAlgorithmName.SHA256, 32);
        var cipher = new byte[payload.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, payload, cipher, tag);
            var envelope = new EncryptedEnvelope
            {
                Salt = Convert.ToBase64String(salt), Nonce = Convert.ToBase64String(nonce), Tag = Convert.ToBase64String(tag), Ciphertext = Convert.ToBase64String(cipher),
            };
            return JsonSerializer.Serialize(envelope, new JsonSerializerOptions { WriteIndented = true });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    public static bool IsEncryptedJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("encrypted", out var enc) && enc.ValueKind == JsonValueKind.True
                && doc.RootElement.TryGetProperty("ciphertext", out _);
        }
        catch (JsonException) { return false; }
    }

    public static IReadOnlyList<VaultExportEntry> DecryptJson(string text, string passphrase)
    {
        EncryptedEnvelope? envelope;
        try { envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(text, JsonOptions); }
        catch (JsonException ex) { throw new InvalidDataException("The encrypted vault export is not valid JSON.", ex); }
        if (envelope == null || envelope.Format != FormatName || envelope.Version > FormatVersion || !envelope.Encrypted || envelope.Kdf != "PBKDF2-SHA256")
            throw new InvalidDataException("This file is not a SessionCTRL encrypted vault export (or was created by a newer version).");
        if (envelope.Iterations is < 10_000 or > 10_000_000) throw new InvalidDataException("Unsupported encryption parameters in the vault export.");
        byte[] salt, nonce, tag, cipher;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            tag = Convert.FromBase64String(envelope.Tag);
            cipher = Convert.FromBase64String(envelope.Ciphertext);
        }
        catch (FormatException ex) { throw new InvalidDataException("The encrypted vault export is damaged.", ex); }
        if (nonce.Length != 12 || tag.Length != 16) throw new InvalidDataException("The encrypted vault export is damaged.");
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase ?? "", salt, envelope.Iterations, HashAlgorithmName.SHA256, 32);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            try { aes.Decrypt(nonce, cipher, tag, plain); }
            catch (CryptographicException ex) { throw new InvalidDataException("Wrong passphrase, or the vault export file is damaged.", ex); }
            var payload = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return ParsePlainJson(payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static IReadOnlyList<VaultExportEntry> ParsePlainJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            List<JsonEntry>? list;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                list = doc.RootElement.Deserialize<List<JsonEntry>>(JsonOptions);
            else if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                list = entries.Deserialize<List<JsonEntry>>(JsonOptions);
            else if (IsEncryptedJson(text)) throw new InvalidDataException("This vault export is encrypted. Enter its passphrase to import it.");
            else throw new InvalidDataException("The JSON file does not contain a vault entry list.");
            return (list ?? new List<JsonEntry>()).Where(e => e != null && (!string.IsNullOrWhiteSpace(e.Name) || !string.IsNullOrWhiteSpace(e.Username) || !string.IsNullOrEmpty(e.Password)))
                .Select(e => new VaultExportEntry(string.IsNullOrWhiteSpace(e.Name) ? (string.IsNullOrWhiteSpace(e.Username) ? "Imported credential" : e.Username) : e.Name.Trim(),
                    (e.Username ?? "").Trim(), e.Password ?? "", (e.Url ?? "").Trim(), e.Notes ?? "", (e.Folder ?? "").Trim(), TagList.Parse(string.Join(",", e.Tags ?? new List<string>())), e.Favorite)).ToList();
        }
        catch (JsonException ex) { throw new InvalidDataException("The JSON file is not a valid vault import: " + ex.Message, ex); }
    }
}
