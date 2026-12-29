using SessionCTRL.Core.Browser;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Search;

/// <summary>
/// Ranking and display helpers for the top-bar smart search / quick-connect suggestions:
/// saved sessions, saved Links and Shortcuts (websites, files, folders, commands) and recent hosts.
/// </summary>
public static class TopSearchMatcher
{
    public const int EmptyQueryScore = 1000;

    public static int ScoreSession(string query, Session session, string? username)
    {
        if (string.IsNullOrWhiteSpace(query)) return EmptyQueryScore;
        var protocol = session.Protocol switch
        {
            ConnectionProtocol.Rdp => "rdp remote desktop",
            ConnectionProtocol.Sftp => "sftp files",
            _ => "ssh terminal",
        };
        var tags = session.Tags is { Count: > 0 } ? string.Join(" ", session.Tags) : null;
        var score = FuzzyMatcher.BestScore(query.Trim(), (session.Name, 4), (session.Host, 2), (username, 1),
            (tags, 1), (session.Notes, 1), (protocol, 1));
        return score > 0 ? score : 0;
    }

    public static int ScoreShortcut(string query, Shortcut shortcut)
    {
        if (string.IsNullOrWhiteSpace(query)) return EmptyQueryScore;
        var host = shortcut.Kind == ShortcutKind.Url ? TryHost(shortcut.Target) : null;
        var kind = shortcut.Kind switch
        {
            ShortcutKind.Url => "link url website site shortcut",
            ShortcutKind.File => "file document shortcut",
            ShortcutKind.Folder => "folder directory shortcut",
            _ => "command powershell script shortcut",
        };
        var score = FuzzyMatcher.BestScore(query.Trim(), (shortcut.Name, 4), (shortcut.Target, 2), (host, 2),
            (shortcut.Description, 1), (shortcut.Category, 1), (kind, 1));
        return score > 0 ? score : 0;
    }

    /// <summary>Human-friendly subtitle for a saved link/shortcut suggestion.</summary>
    public static string ShortcutDetail(Shortcut shortcut)
    {
        if (shortcut.Kind == ShortcutKind.Url)
        {
            if (Uri.TryCreate(shortcut.Target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
                var path = uri.AbsolutePath.Trim('/');
                return "Link - " + host + (path.Length > 0 ? "/" + path : "");
            }
            return "Link - " + shortcut.Target;
        }
        return shortcut.Kind switch
        {
            ShortcutKind.File => "File - " + shortcut.Target,
            ShortcutKind.Folder => "Folder - " + shortcut.Target,
            _ => "Command - " + shortcut.Target,
        };
    }

    private static string? TryHost(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host)) return null;
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }
}
