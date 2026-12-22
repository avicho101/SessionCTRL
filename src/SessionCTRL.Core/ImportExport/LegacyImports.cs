using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using SessionCTRL.Core;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.ImportExport;

/// <summary>One connection discovered by a third-party importer (PuTTY, mRemoteNG, MobaXterm).</summary>
public sealed class ImportedConnection
{
    public string Name { get; init; } = "";
    public ConnectionProtocol Protocol { get; init; } = ConnectionProtocol.Ssh;
    public string Host { get; init; } = "";
    public int? Port { get; init; }
    public string? Username { get; init; }
    public string? Domain { get; init; }
    /// <summary>Private key / identity file path mentioned by the source, if any.</summary>
    public string? IdentityFile { get; init; }
    public string? Description { get; init; }
    /// <summary>Folder path (outermost first) the connection lives in at the source.</summary>
    public IReadOnlyList<string> FolderPath { get; init; } = Array.Empty<string>();
}

public sealed class LegacyImportResult
{
    public List<ImportedConnection> Connections { get; } = new();
    public List<string> Warnings { get; } = new();
    public int Skipped { get; set; }
}

internal static class ImportHelpers
{
    public static int? NormalizePort(int? port, ConnectionProtocol protocol)
    {
        var defaultPort = Session.DefaultPort(protocol);
        return port is > 0 and < 65536 && port != defaultPort ? port : null;
    }

    public static string? CleanUser(string? user)
    {
        if (string.IsNullOrWhiteSpace(user)) return null;
        var u = user.Trim();
        if (u.Equals("<default>", StringComparison.OrdinalIgnoreCase) || u == " ") return null;
        // MobaXterm shows logins taken from its stored credentials in square brackets.
        if (u.Length >= 2 && u[0] == '[' && u[^1] == ']') u = u[1..^1].Trim();
        return u.Length == 0 ? null : u;
    }

    public static string CleanName(string? name, string fallback)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) n = fallback.Trim();
        if (n.Length > 200) n = n[..200];
        return n;
    }
}

// ====================================================================== PuTTY

/// <summary>One PuTTY session read from the registry (values converted to strings; registry keys are percent-encoded).</summary>
public sealed record PuttyRegistryEntry(string RegistryName, IReadOnlyDictionary<string, string> Values);

/// <summary>Turns PuTTY registry sessions (HKCU\Software\SimonTatham\PuTTY\Sessions) into importable connections.</summary>
public static class PuttyImport
{
    public const string DefaultSessionName = "Default Settings";

    public static string DecodeRegistryName(string registryName)
    {
        try { return Uri.UnescapeDataString(registryName); }
        catch (UriFormatException) { return registryName; }
    }

    public static LegacyImportResult Parse(IEnumerable<PuttyRegistryEntry> entries)
    {
        var result = new LegacyImportResult();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedProtocols = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = DecodeRegistryName(entry.RegistryName).Trim();
            if (name.Length == 0 || name.Equals(DefaultSessionName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(name)) continue;

            string Value(string key) => entry.Values.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";
            var protocol = Value("Protocol");
            if (protocol.Length == 0) protocol = "ssh";
            if (!protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase))
            {
                skippedProtocols[protocol.ToLowerInvariant()] = skippedProtocols.GetValueOrDefault(protocol.ToLowerInvariant()) + 1;
                result.Skipped++;
                continue;
            }
            var host = Value("HostName");
            if (HostValidator.Validate(host) is { } hostError)
            {
                result.Warnings.Add($"PuTTY session “{name}”: {hostError}");
                result.Skipped++;
                continue;
            }
            int? port = null;
            if (int.TryParse(Value("PortNumber"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536) port = p;
            var identity = Value("PublicKeyFile");
            if (identity.Length > 0)
            {
                try { identity = Environment.ExpandEnvironmentVariables(identity); } catch (ArgumentException) { }
            }
            else identity = "";
            result.Connections.Add(new ImportedConnection
            {
                Name = name,
                Protocol = ConnectionProtocol.Ssh,
                Host = host,
                Port = ImportHelpers.NormalizePort(port, ConnectionProtocol.Ssh),
                Username = ImportHelpers.CleanUser(Value("UserName")),
                IdentityFile = identity.Length > 0 ? identity : null,
            });
        }
        if (skippedProtocols.Count > 0)
        {
            var detail = string.Join(", ", skippedProtocols.Select(kv => $"{kv.Value} {kv.Key.ToUpperInvariant()}"));
            result.Warnings.Add($"Skipped PuTTY sessions that are not SSH ({detail}). Only SSH sessions can be imported.");
        }
        return result;
    }
}

// ====================================================================== MobaXterm

/// <summary>
/// Reads MobaXterm session exports (.mxtsessions / .moba) and the [Bookmarks*] sections of MobaXterm.ini.
/// Each section is one folder named by SubRep; each other key is a session line
/// "Name=#icon#type%host%port%user%...". Only SSH, SFTP and RDP sessions are imported; passwords are never read.
/// </summary>
public static class MobaXtermImport
{
    public static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // MobaXterm writes Windows-1252; Latin-1 keeps every byte intact for the ASCII session fields we read.
            return Encoding.Latin1.GetString(bytes);
        }
    }

    public static bool LooksLikeMobaXterm(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.StartsWith('[') && line.EndsWith(']') && IsBookmarksHeader(line[1..^1])) return true;
        }
        return false;
    }

    private static bool IsBookmarksHeader(string header)
    {
        var h = header.Trim();
        return h.Equals("Bookmarks", StringComparison.OrdinalIgnoreCase)
            || h.StartsWith("Bookmarks_", StringComparison.OrdinalIgnoreCase);
    }

    public static LegacyImportResult Parse(string text)
    {
        var result = new LegacyImportResult();
        var skippedTypes = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sections = new List<(string Header, string? SubRep, List<KeyValuePair<string, string>> Values)>();
        (string Header, string? SubRep, List<KeyValuePair<string, string>> Values)? current = null;

        void Flush()
        {
            if (current is { } c) sections.Add(c);
            current = null;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                var header = line[1..^1].Trim();
                if (IsBookmarksHeader(header)) current = (header, null, new List<KeyValuePair<string, string>>());
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (current is { } sec)
            {
                if (key.Equals("SubRep", StringComparison.OrdinalIgnoreCase)) current = (sec.Header, value, sec.Values);
                else if (!key.Equals("ImgNum", StringComparison.OrdinalIgnoreCase)) sec.Values.Add(new KeyValuePair<string, string>(key, value));
            }
            else if (value.HasPrefixHash())
            {
                // A single-session .moba export can contain just the session line without a [Bookmarks] section.
                sections.Add(("", null, new List<KeyValuePair<string, string>> { new(key, value) }));
            }
        }
        Flush();

        var bookmarks = sections.Where(s => s.Header.Length == 0 || IsBookmarksHeader(s.Header)).ToList();
        if (bookmarks.Count == 0)
        {
            result.Warnings.Add("This file has no MobaXterm [Bookmarks] sections, so no sessions were imported.");
            return result;
        }
        foreach (var section in bookmarks)
        {
            var folder = ParseFolder(section.SubRep);
            foreach (var pair in section.Values)
            {
                var name = Decode(pair.Key).Trim();
                if (name.Length == 0) continue;
                if (!pair.Value.TrimStart().StartsWith('#'))
                {
                    result.Warnings.Add($"MobaXterm session “{name}”: the session line could not be read and was skipped.");
                    result.Skipped++;
                    continue;
                }
                if (!TryParseSession(pair.Value, out var kind, out var fields))
                {
                    result.Warnings.Add($"MobaXterm session “{name}”: the session line could not be read and was skipped.");
                    result.Skipped++;
                    continue;
                }
                ConnectionProtocol protocol;
                switch (kind)
                {
                    case 0: protocol = ConnectionProtocol.Ssh; break;
                    case 4: protocol = ConnectionProtocol.Rdp; break;
                    case 7: protocol = ConnectionProtocol.Sftp; break;
                    default:
                        var t = kind.ToString(CultureInfo.InvariantCulture);
                        skippedTypes[t] = skippedTypes.GetValueOrDefault(t) + 1;
                        result.Skipped++;
                        continue;
                }
                var host = Decode(Field(fields, 1));
                if (HostValidator.Validate(host) is { } hostError)
                {
                    result.Warnings.Add($"MobaXterm session “{name}”: {hostError}");
                    result.Skipped++;
                    continue;
                }
                int? port = int.TryParse(Field(fields, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0 && p < 65536 ? p : null;
                var user = ImportHelpers.CleanUser(Decode(Field(fields, 3)));
                result.Connections.Add(new ImportedConnection
                {
                    Name = name,
                    Protocol = protocol,
                    Host = host,
                    Port = ImportHelpers.NormalizePort(port, protocol),
                    Username = user,
                    FolderPath = folder,
                });
            }
        }
        if (skippedTypes.Count > 0)
            result.Warnings.Add($"Skipped {skippedTypes.Values.Sum()} MobaXterm session(s) of unsupported types ({string.Join(", ", skippedTypes.Select(kv => $"type {kv.Key}: {kv.Value}"))}). Only SSH, SFTP and RDP sessions can be imported.");
        return result;
    }

    private static bool TryParseSession(string value, out int kind, out string[] fields)
    {
        kind = -1;
        fields = Array.Empty<string>();
        var groups = value.Trim().TrimStart('#').Split('#');
        for (var i = 0; i < groups.Length; i++)
        {
            var g = groups[i];
            if (!g.Contains('%')) continue;
            var f = g.Split('%');
            if (f.Length >= 4 && int.TryParse(f[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var k))
            {
                kind = k;
                fields = f;
                return true;
            }
        }
        return false;
    }

    private static string Field(string[] fields, int index) => index >= 0 && index < fields.Length ? fields[index].Trim() : "";

    private static IReadOnlyList<string> ParseFolder(string? subRep)
    {
        if (string.IsNullOrWhiteSpace(subRep)) return Array.Empty<string>();
        var parts = subRep.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Decode(p.Trim())).Where(p => p.Length > 0).ToList();
        return parts.Count == 0 ? Array.Empty<string>() : parts;
    }

    /// <summary>Decodes MobaXterm's placeholder escapes in names, folders, hosts and user names.</summary>
    public static string Decode(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value
            .Replace("__PIPE__", "|", StringComparison.Ordinal)
            .Replace("__DIEZE__", "#", StringComparison.Ordinal)
            .Replace("__PERCENT__", "%", StringComparison.Ordinal)
            .Replace("__PTVIRG__", ";", StringComparison.Ordinal)
            .Replace("__DBLQUO__", "\"", StringComparison.Ordinal);
    }
}

internal static class MobaStringExtensions
{
    public static bool HasPrefixHash(this string value) => value.TrimStart().StartsWith('#');
}

// ====================================================================== mRemoteNG

/// <summary>
/// Reads mRemoteNG connection exports / confCons.xml (&lt;Connections&gt; with nested &lt;Node&gt; elements).
/// Containers become folders; SSH1/SSH2, RDP and SFTP connections are imported. Passwords are encrypted in
/// mRemoteNG exports and are never read.
/// </summary>
public static class MRemoteNgImport
{
    public static bool LooksLikeMRemoteNg(string text)
    {
        var i = text.IndexOf("<Connections", StringComparison.OrdinalIgnoreCase);
        if (i < 0) i = text.IndexOf(":Connections", StringComparison.OrdinalIgnoreCase);
        return i >= 0 || text.Contains("<Node ", StringComparison.OrdinalIgnoreCase);
    }

    public static LegacyImportResult Parse(string xml)
    {
        var result = new LegacyImportResult();
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException("Not a valid mRemoteNG XML export: " + ex.Message, ex);
        }
        var root = doc.Root;
        if (root == null || !root.Name.LocalName.Equals("Connections", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Not an mRemoteNG connections export (the root element is not <Connections>).");

        var skippedCount = 0;
        var passwords = 0;
        var unsupported = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void Walk(XElement parent, List<string> folders)
        {
            foreach (var node in parent.Elements())
            {
                if (!node.Name.LocalName.Equals("Node", StringComparison.OrdinalIgnoreCase)) continue;
                var type = Attr(node, "Type") ?? "";
                var name = (Attr(node, "Name") ?? "").Trim();
                if (type.Equals("Container", StringComparison.OrdinalIgnoreCase))
                {
                    var next = new List<string>(folders);
                    if (name.Length > 0) next.Add(ImportHelpers.CleanName(name, "Folder"));
                    Walk(node, next);
                    continue;
                }
                Walk(node, folders);
                var rawProtocol = (Attr(node, "Protocol") ?? "").Trim();
                var host = (Attr(node, "Hostname") ?? "").Trim();
                if (host.Length == 0 && rawProtocol.Length == 0) continue; // placeholder / unknown node
                ConnectionProtocol protocol;
                switch (rawProtocol.ToUpperInvariant())
                {
                    case "SSH":
                    case "SSH1":
                    case "SSH2": protocol = ConnectionProtocol.Ssh; break;
                    case "RDP": protocol = ConnectionProtocol.Rdp; break;
                    case "SFTP": protocol = ConnectionProtocol.Sftp; break;
                    default:
                        var label = rawProtocol.Length == 0 ? "(none)" : rawProtocol;
                        unsupported[label] = unsupported.GetValueOrDefault(label) + 1;
                        skippedCount++;
                        continue;
                }
                if (!string.IsNullOrEmpty(Attr(node, "Password"))) passwords++;
                if (HostValidator.Validate(host) is { } hostError)
                {
                    result.Warnings.Add($"mRemoteNG connection “{(name.Length > 0 ? name : host)}”: {hostError}");
                    skippedCount++;
                    continue;
                }
                int? port = int.TryParse(Attr(node, "Port"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0 && p < 65536 ? p : null;
                var descr = (Attr(node, "Descr") ?? Attr(node, "Description") ?? "").Trim();
                result.Connections.Add(new ImportedConnection
                {
                    Name = ImportHelpers.CleanName(name, host),
                    Protocol = protocol,
                    Host = host,
                    Port = ImportHelpers.NormalizePort(port, protocol),
                    Username = ImportHelpers.CleanUser(Attr(node, "Username")),
                    Domain = string.IsNullOrWhiteSpace(Attr(node, "Domain")) ? null : Attr(node, "Domain")!.Trim(),
                    Description = descr.Length > 0 ? descr : null,
                    FolderPath = folders.ToList(),
                });
            }
        }

        Walk(root, new List<string>());
        if (skippedCount > 0)
            result.Warnings.Add($"Skipped {skippedCount} mRemoteNG connection(s) that are not SSH, RDP or SFTP{(unsupported.Count > 0 ? " (" + string.Join(", ", unsupported.Select(kv => $"{kv.Key}: {kv.Value}")) + ")" : "")}.");
        if (passwords > 0)
            result.Warnings.Add($"Passwords in the mRemoteNG export are encrypted and were not imported ({passwords} connection(s)); you will be asked for them on connect, or select a saved credential.");
        result.Skipped = skippedCount;
        return result;
    }

    private static string? Attr(XElement e, string localName)
    {
        foreach (var a in e.Attributes())
            if (a.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase)) return a.Value;
        return null;
    }
}
