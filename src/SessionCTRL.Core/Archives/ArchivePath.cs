using System.Text;

namespace SessionCTRL.Core.Archives;

/// <summary>
/// Safe handling of paths stored inside archives. Archive entry names are attacker-controlled, so every name is
/// normalised and checked before it is turned into a local path (zip-slip / path traversal, absolute and UNC
/// paths, drive letters, invalid characters and reserved DOS device names).
/// </summary>
public static class ArchivePath
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] InvalidChars = { '<', '>', ':', '"', '|', '?', '*', '\\', '/' };

    /// <summary>
    /// Normalises an archive entry name into a safe relative path using forward slashes, or returns null when the
    /// entry escapes the extraction root (for example <c>../evil.txt</c> or <c>C:\Windows\x</c>) or is empty.
    /// </summary>
    public static string? Sanitize(string? entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey)) return null;
        var key = entryKey.Replace('\\', '/').Replace('\0', ' ');
        // A leading slash or drive prefix (C:/, C:) is an absolute path: refuse it instead of silently anchoring it.
        if (key.StartsWith('/')) return null;
        if (key.Length >= 2 && key[1] == ':' && char.IsLetter(key[0])) return null;

        var segments = new List<string>();
        foreach (var raw in key.Split('/'))
        {
            var segment = raw.Trim();
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) return null;   // would escape the extraction root
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(CleanSegment(segment));
        }
        if (segments.Count == 0) return null;
        return string.Join("/", segments);
    }

    /// <summary>Sanitises one path segment: invalid characters and control characters become '_', trailing dots/spaces are dropped and reserved device names are escaped.</summary>
    public static string CleanSegment(string segment)
    {
        var sb = new StringBuilder(segment.Length);
        foreach (var ch in segment)
            sb.Append(ch < 32 || Array.IndexOf(InvalidChars, ch) >= 0 ? '_' : ch);
        var cleaned = sb.ToString().TrimEnd(' ', '.');
        if (cleaned.Length == 0) cleaned = "_";
        var stem = cleaned;
        var dot = stem.IndexOf('.');
        if (dot >= 0) stem = stem[..dot];
        if (ReservedDeviceNames.Contains(stem)) cleaned = "_" + cleaned;
        return cleaned;
    }

    /// <summary>Converts a sanitised relative path to the Windows separator form.</summary>
    public static string ToLocalRelative(string sanitized) => sanitized.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>True when an entry name is safe to extract (does not escape the root).</summary>
    public static bool IsSafe(string? entryKey) => Sanitize(entryKey) != null;

    /// <summary>
    /// Combines <paramref name="destinationRoot"/> and an archive entry key. Returns null when the entry key is
    /// unsafe or the resulting full path would fall outside the destination root.
    /// </summary>
    public static string? Resolve(string destinationRoot, string entryKey, bool keepPaths = true)
    {
        var sanitized = Sanitize(entryKey);
        if (sanitized == null) return null;
        if (!keepPaths)
        {
            // Flat extraction: keep only the final file name (still sanitised).
            sanitized = sanitized[(sanitized.LastIndexOf('/') + 1)..];
            if (sanitized.Length == 0) return null;
        }
        var root = Path.GetFullPath(destinationRoot);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, ToLocalRelative(sanitized)));
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) return null;
        return full;
    }

    /// <summary>True when <paramref name="fullPath"/> is strictly inside <paramref name="root"/>.</summary>
    public static bool IsUnderRoot(string root, string fullPath)
    {
        var r = Path.GetFullPath(root);
        if (!r.EndsWith(Path.DirectorySeparatorChar)) r += Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(fullPath);
        return f.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns a non-existing path based on <paramref name="fullPath"/> by appending " (2)", " (3)", … before the extension.</summary>
    public static string MakeUnique(string fullPath)
    {
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath)) return fullPath;
        var dir = Path.GetDirectoryName(fullPath) ?? "";
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var ext = Path.GetExtension(fullPath);
        for (var i = 2; i < 100000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return fullPath;
    }

    /// <summary>Human-friendly display name for an entry key (final segment, or the whole key for single-file formats).</summary>
    public static string DisplayName(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        var trimmed = key.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>Parent folder of an entry key using forward slashes, or "" at the root.</summary>
    public static string ParentFolder(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        var trimmed = key.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash > 0 ? trimmed[..slash] : "";
    }

    /// <summary>Sanitises a top-level source name (a file or folder the user adds to a new archive).</summary>
    public static string SourceName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name))
        {
            // A drive root such as D:\ — fall back to a readable name.
            var root = Path.GetPathRoot(trimmed);
            name = string.IsNullOrEmpty(root) ? "drive" : "Drive_" + root.TrimEnd('\\', ':').Replace(':', '_');
        }
        return CleanSegment(name);
    }
}
