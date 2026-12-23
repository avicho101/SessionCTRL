namespace SessionCTRL.Core.Transfers;

public enum SmbSuggestionKind { Share, Folder }

public enum SmbCompletionLevel { ServerShares, Folder }

/// <summary>What part of a typed destination path a completion request refers to.</summary>
public sealed record SmbDestinationQuery(
    string Input,
    SmbCompletionLevel Level,
    bool IsLocal,
    string? Server,
    string? Share,
    /// <summary>Local folder or UNC path to list (never includes the partial leaf being typed).</summary>
    string DirectoryPath,
    /// <summary>The user's text up to and including the separator before the partial leaf (or after the server/share).</summary>
    string TextPrefix,
    /// <summary>The incomplete share or folder name after the last separator ("" after a trailing separator).</summary>
    string Partial,
    string Separator);

/// <summary>One selectable folder or share suggestion.</summary>
public sealed record SmbSuggestion(string Name, string Path, string DisplayPath, SmbSuggestionKind Kind, bool IsLocal)
{
    public string IconKey => Kind == SmbSuggestionKind.Share ? "Icon.Server" : "Icon.Folder";
    public override string ToString() => Name;
}

/// <summary>
/// Pure parser/filter for SMB copy destination path completion. It understands UNC paths
/// (<c>\\server\share\folder</c>), the shorter network form used in the destination box (<c>10.5.45.7/c$/</c>)
/// and local drive paths (<c>D:\Backups</c>). Share level lists shares on the server; after the share separator
/// it lists folders inside the share, and updates at every deeper separator.
/// </summary>
public static class SmbDestinationCompletion
{
    public const int MaxSuggestions = 200;
    private static readonly char[] Separators = { '\\', '/' };

    public static bool TryParseQuery(string? input, out SmbDestinationQuery query)
    {
        query = null!;
        var text = (input ?? "").Trim();
        if (text.Length == 0 || text[0] == '"' || text[0] == '\'') return false;

        // Local drive path: C:\..., C:/...
        if (text.Length >= 2 && char.IsLetter(text[0]) && text[1] == ':')
        {
            if (text.Length == 2) return false;
            if (text[2] is not ('\\' or '/')) return false;
            var lastSep = text.LastIndexOfAny(Separators);
            if (lastSep < 2) return false;
            var trailing = lastSep == text.Length - 1;
            var prefix = text[..(lastSep + 1)];
            var partial = trailing ? "" : text[(lastSep + 1)..];
            var directory = prefix.TrimEnd('\\', '/');
            if (directory.Length == 2 && directory[1] == ':') directory += "\\";
            if (directory.Length == 0) return false;
            query = new SmbDestinationQuery(text, SmbCompletionLevel.Folder, true, null, null, directory, prefix, partial, text[lastSep].ToString());
            return true;
        }

        // UNC path: \\server\share\folder (also //server/share/folder)
        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
            return TryParseNetwork(text, contentStart: 2, query: out query);

        // Short network form: 10.5.45.7/c$/folder or server\share
        var firstSep = text.IndexOfAny(Separators);
        if (firstSep <= 0) return false;
        return TryParseNetwork(text, contentStart: 0, query: out query);
    }

    private static bool TryParseNetwork(string text, int contentStart, out SmbDestinationQuery query)
    {
        query = null!;
        var firstSep = text.IndexOfAny(Separators, contentStart);
        if (firstSep <= contentStart) return false; // no separator after the server, or empty server
        var server = text[contentStart..firstSep];
        if (!IsPlausibleServer(server)) return false;
        var serverSep = text[firstSep].ToString();
        var prefixAfterServer = text[..(firstSep + 1)];
        var remainder = text[(firstSep + 1)..];

        if (remainder.Length == 0)
        {
            // \\server\ -> list shares on the server
            query = new SmbDestinationQuery(text, SmbCompletionLevel.ServerShares, false, server, null, $@"\\{server}", prefixAfterServer, "", serverSep);
            return true;
        }

        var secondRel = remainder.IndexOfAny(Separators);
        if (secondRel < 0)
        {
            // \\server\part or 10.5.45.7/part -> shares starting with "part"
            query = new SmbDestinationQuery(text, SmbCompletionLevel.ServerShares, false, server, null, $@"\\{server}", prefixAfterServer, remainder, serverSep);
            return true;
        }

        var share = remainder[..secondRel];
        if (share.Length == 0 || share == "." || share == "..") return false;
        var afterShare = remainder[(secondRel + 1)..];
        var prefixAfterShare = text[..(firstSep + 1 + secondRel + 1)];
        var shareSep = text[firstSep + 1 + secondRel].ToString();
        var shareRoot = $@"\\{server}\{share}";
        if (afterShare.Length == 0)
        {
            // 10.5.45.7/c$/ -> list folders in the share root
            query = new SmbDestinationQuery(text, SmbCompletionLevel.Folder, false, server, share, shareRoot, prefixAfterShare, "", shareSep);
            return true;
        }

        var lastRel = afterShare.LastIndexOfAny(Separators);
        string inner;
        string partial;
        string prefix;
        if (lastRel < 0)
        {
            inner = "";
            partial = afterShare;
            prefix = prefixAfterShare;
        }
        else
        {
            inner = afterShare[..lastRel];
            var trailing = lastRel == afterShare.Length - 1;
            partial = trailing ? "" : afterShare[(lastRel + 1)..];
            prefix = text[..(firstSep + 1 + secondRel + 1 + lastRel + 1)];
            if (inner.Length > 0)
            {
                // Reject doubled separators in the middle of a folder path unless it is a trailing separator.
                if (inner.StartsWith('\\') || inner.StartsWith('/') || inner.Contains(@"\\", StringComparison.Ordinal) || inner.Contains("//", StringComparison.Ordinal))
                    return false;
            }
        }
        var directory = shareRoot;
        if (inner.Length > 0) directory += "\\" + inner.Replace('/', '\\');
        query = new SmbDestinationQuery(text, SmbCompletionLevel.Folder, false, server, share, directory, prefix, partial, text[Math.Min(prefix.Length - 1, text.Length - 1)].ToString());
        return true;
    }

    private static bool IsPlausibleServer(string server)
    {
        if (server.Length == 0 || server.Length > 255) return false;
        if (server is "." or "..") return false;
        foreach (var ch in server)
        {
            if (ch < 33 || ch is '/' or '\\' or '"' or '<' or '>' or '|' or '?' or '*') return false;
        }
        return true;
    }

    /// <summary>Filters and sorts names for the query, producing selectable paths that keep the user's typed prefix and separator style.</summary>
    public static IReadOnlyList<SmbSuggestion> Filter(SmbDestinationQuery query, IEnumerable<string>? names, SmbSuggestionKind kind)
    {
        var result = new List<SmbSuggestion>();
        if (names == null) return result;
        var partial = query.Partial;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<string>();
        foreach (var raw in names)
        {
            var name = (raw ?? "").Trim();
            if (name.Length == 0 || name is "." or "..") continue;
            if (name.Contains('\\') || name.Contains('/')) continue;
            if (partial.Length > 0 && !name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(name)) continue;
            matches.Add(name);
        }
        matches.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var name in matches)
        {
            if (result.Count >= MaxSuggestions) break;
            var display = query.TextPrefix + name;
            var path = display + query.Separator;
            result.Add(new SmbSuggestion(name, path, display, kind, query.IsLocal));
        }
        return result;
    }
}
