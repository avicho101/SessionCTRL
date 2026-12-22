using SessionCTRL.Core.Settings;

namespace SessionCTRL.Core.Transfers;

public enum ConflictDecision { Overwrite, Skip, Rename, Resume }

public sealed record FileFacts(long Size, DateTimeOffset? ModifiedUtc);

public sealed record ConflictOutcome(ConflictDecision Decision, string TargetName);

/// <summary>Pure conflict-handling logic shared by uploads and downloads.</summary>
public static class ConflictResolver
{
    /// <summary>
    /// Decides what to do when <paramref name="targetName"/> already exists. <paramref name="ask"/> is only
    /// consulted for <see cref="ConflictPolicy.Ask"/>. <paramref name="exists"/> checks sibling names for auto-rename.
    /// </summary>
    public static ConflictOutcome Resolve(
        ConflictPolicy policy,
        string targetName,
        FileFacts source,
        FileFacts existing,
        Func<string, bool> exists,
        Func<ConflictDecision>? ask = null)
    {
        var decision = policy switch
        {
            ConflictPolicy.Overwrite => ConflictDecision.Overwrite,
            ConflictPolicy.Skip => ConflictDecision.Skip,
            ConflictPolicy.Rename => ConflictDecision.Rename,
            ConflictPolicy.OverwriteIfNewer => IsNewer(source, existing) ? ConflictDecision.Overwrite : ConflictDecision.Skip,
            _ => ask?.Invoke() ?? ConflictDecision.Skip,
        };

        return decision switch
        {
            ConflictDecision.Rename => new(decision, NextAvailableName(targetName, exists)),
            ConflictDecision.Resume when existing.Size >= source.Size => new(ConflictDecision.Skip, targetName),
            _ => new(decision, targetName),
        };
    }

    public static bool IsNewer(FileFacts source, FileFacts existing)
    {
        if (source.ModifiedUtc is not { } s) return true;
        if (existing.ModifiedUtc is not { } e) return true;
        // Allow 2 seconds of slack for file systems with coarse timestamps.
        return s > e.AddSeconds(2);
    }

    /// <summary>"report.txt" → "report (1).txt", "report (2).txt"…; "archive.tar.gz" keeps ".tar.gz".</summary>
    public static string NextAvailableName(string name, Func<string, bool> exists)
    {
        var (stem, ext) = SplitName(name);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!exists(candidate)) return candidate;
        }
        return $"{stem} ({Guid.NewGuid():N}){ext}";
    }

    internal static (string Stem, string Ext) SplitName(string name)
    {
        if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase))
        {
            var idx = name.LastIndexOf(".tar.", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) return (name[..idx], name[idx..]);
        }
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? (name, "") : (name[..dot], name[dot..]);
    }
}

/// <summary>Validates and sanitizes file names coming from servers or archives (untrusted input).</summary>
public static class SafeNames
{
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Turns a server-supplied file name into a safe single Windows path segment. Returns null when the
    /// name cannot be used at all (".", "..", empty, or traversal).
    /// </summary>
    public static string? ToLocalFileName(string remoteName)
    {
        if (string.IsNullOrEmpty(remoteName) || remoteName is "." or "..") return null;
        if (remoteName.Contains('/') || remoteName.Contains('\\')) return null;
        var invalid = Path.GetInvalidFileNameChars();
        var chars = remoteName.Select(c => invalid.Contains(c) || c < 32 || c == ':' ? '_' : c).ToArray();
        var name = new string(chars).TrimEnd('.', ' ');
        if (name.Length == 0) return null;
        var stem = name.Split('.')[0];
        if (ReservedWindowsNames.Contains(stem)) name = "_" + name;
        if (name.Length > 240) name = name[..240];
        return name;
    }

    /// <summary>Returns true when <paramref name="candidate"/> resolves inside <paramref name="root"/>.</summary>
    public static bool IsInside(string root, string candidate)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(candidate);
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Validates a name typed by the user for a remote file or folder.</summary>
    public static string? ValidateRemoteName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Name cannot be empty.";
        if (name is "." or "..") return "Name cannot be “.” or “..”.";
        if (name.Contains('/')) return "Name cannot contain “/”.";
        if (name.Any(c => c < 32)) return "Name cannot contain control characters.";
        return name.Length > 255 ? "Name is too long." : null;
    }

    public static string CombineRemote(string dir, string name)
        => dir.EndsWith('/') ? dir + name : dir + "/" + name;

    public static string RemoteParent(string path)
    {
        if (path is "/" or "") return "/";
        var trimmed = path.TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        return idx <= 0 ? "/" : trimmed[..idx];
    }

    public static string RemoteFileName(string path)
    {
        var trimmed = path.TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        return idx < 0 ? trimmed : trimmed[(idx + 1)..];
    }
}
