using System.Net;
using System.Text.RegularExpressions;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Shortcuts;

/// <summary>A shortcut suggestion extracted from a drag-and-drop payload.</summary>
public sealed record ShortcutDropCandidate(ShortcutKind Kind, string Target, string? Name);

/// <summary>Parsing, validation and naming rules shared by the Shortcuts section and its tests.</summary>
public static class ShortcutRules
{
    private static readonly Regex HtmlAnchor = new(@"<a\b[^>]*?href\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HtmlTitle = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex MetaTitle = new(@"<meta\b[^>]*?(?:property|name)\s*=\s*[""'](?:og:title|twitter:title)[""'][^>]*?content\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UrlInText = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tags = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Accepts http/https links, including a bare host like <c>example.com/path</c> (https is added).</summary>
    public static bool TryNormalizeUrl(string? input, out Uri uri)
    {
        uri = null!;
        var text = input?.Trim().Trim('"', '\'', '<', '>');
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (text.Contains(' ') || !text.Contains('.') || text.StartsWith('.') || text.StartsWith('/')) return false;
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        if (string.IsNullOrWhiteSpace(parsed.Host)) return false;
        uri = parsed;
        return true;
    }

    public static string DefaultNameForUrl(Uri uri)
    {
        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length > 0 && path != "/")
        {
            var last = path[(path.LastIndexOf('/') + 1)..];
            if (last.Length > 0) last = Uri.UnescapeDataString(last).Replace('-', ' ').Replace('_', ' ');
            if (last.Length > 2 && last.Length <= 44) return $"{last} · {host}";
        }
        return host;
    }

    public static string DefaultNameForPath(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name)) name = path;
        if (File.Exists(path))
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            if (!string.IsNullOrWhiteSpace(stem)) name = stem;
        }
        return name;
    }

    public static ShortcutKind GuessKind(string target)
    {
        if (TryNormalizeUrl(target, out _)) return ShortcutKind.Url;
        if (Directory.Exists(target)) return ShortcutKind.Folder;
        if (File.Exists(target)) return ShortcutKind.File;
        return ShortcutKind.Command;
    }

    /// <summary>
    /// Extracts a URL (and optional page/link title) from the text/HTML/URI-list payloads browsers place on the
    /// clipboard or drag-and-drop data object when a link or address-bar URL is dragged.
    /// </summary>
    public static ShortcutDropCandidate? ParseUrlDrop(string? text = null, string? uriList = null, string? mozUrl = null, string? html = null)
    {
        // Firefox: "url\ntitle" (some versions send title then url); Chrome/Edge may send a fragment with <a href>.
        if (!string.IsNullOrWhiteSpace(mozUrl))
        {
            var lines = mozUrl.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string? url = null, title = null;
            foreach (var line in lines)
            {
                if (url == null && TryNormalizeUrl(line, out var u)) url = u.ToString();
                else if (title == null && line.Length > 1 && !line.Contains("://", StringComparison.Ordinal)) title = CleanText(line);
            }
            if (url != null) return new ShortcutDropCandidate(ShortcutKind.Url, url, title);
        }

        if (!string.IsNullOrWhiteSpace(uriList))
        {
            foreach (var raw in uriList.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw.StartsWith('#') || !TryNormalizeUrl(raw, out var u)) continue;
                return new ShortcutDropCandidate(ShortcutKind.Url, u.ToString(), null);
            }
        }

        if (!string.IsNullOrWhiteSpace(html))
        {
            var anchor = HtmlAnchor.Match(html);
            if (anchor.Success && TryNormalizeUrl(WebUtility.HtmlDecode(anchor.Groups[1].Value), out var u))
            {
                var title = CleanText(anchor.Groups[2].Value);
                return new ShortcutDropCandidate(ShortcutKind.Url, u.ToString(), title.Length > 0 ? title : null);
            }
            var meta = MetaTitle.Match(html);
            var titleTag = HtmlTitle.Match(html);
            string? title2 = meta.Success ? CleanText(meta.Groups[1].Value) : titleTag.Success ? CleanText(titleTag.Groups[1].Value) : null;
            var href = Regex.Match(html, @"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (href.Success && TryNormalizeUrl(WebUtility.HtmlDecode(href.Groups[1].Value), out var u2))
                return new ShortcutDropCandidate(ShortcutKind.Url, u2.ToString(), string.IsNullOrWhiteSpace(title2) ? null : title2);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 2)
            {
                if (TryNormalizeUrl(lines[0], out var first)) return new ShortcutDropCandidate(ShortcutKind.Url, first.ToString(), NullIfEmpty(CleanText(lines[1])));
                if (TryNormalizeUrl(lines[1], out var second)) return new ShortcutDropCandidate(ShortcutKind.Url, second.ToString(), NullIfEmpty(CleanText(lines[0])));
            }
            if (TryNormalizeUrl(text, out var single))
                return new ShortcutDropCandidate(ShortcutKind.Url, single.ToString(), null);
            var match = UrlInText.Match(text);
            if (match.Success && TryNormalizeUrl(match.Value.TrimEnd('.', ',', ')', ']', ';'), out var found))
                return new ShortcutDropCandidate(ShortcutKind.Url, found.ToString(), null);
        }
        return null;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    /// <summary>Creates file/folder candidates for dropped paths (Explorer files, desktop shortcuts).</summary>
    public static IReadOnlyList<ShortcutDropCandidate> FromPaths(IEnumerable<string> paths)
    {
        var list = new List<ShortcutDropCandidate>();
        foreach (var raw in paths)
        {
            var path = raw?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (Directory.Exists(path)) list.Add(new ShortcutDropCandidate(ShortcutKind.Folder, path, DefaultNameForPath(path)));
            else if (File.Exists(path)) list.Add(new ShortcutDropCandidate(ShortcutKind.File, path, DefaultNameForPath(path)));
            else if (Uri.TryCreate(path, UriKind.Absolute, out var u) && u.IsFile && File.Exists(u.LocalPath))
                list.Add(new ShortcutDropCandidate(ShortcutKind.File, u.LocalPath, DefaultNameForPath(u.LocalPath)));
            else if (TryNormalizeUrl(path, out var url)) list.Add(new ShortcutDropCandidate(ShortcutKind.Url, url.ToString(), DefaultNameForUrl(url)));
        }
        return list;
    }

    /// <summary>Returns an error text for an invalid shortcut, or null when it is valid.</summary>
    public static string? Validate(ShortcutKind kind, string? name, string? target)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give the shortcut a name.";
        if (name.Trim().Length > 120) return "Use 120 characters or fewer for the name.";
        var t = target?.Trim();
        if (string.IsNullOrWhiteSpace(t)) return kind == ShortcutKind.Url ? "Enter a URL." : "Enter a target.";
        switch (kind)
        {
            case ShortcutKind.Url:
                if (!TryNormalizeUrl(t, out var uri)) return "Enter a valid http:// or https:// URL.";
                if (t.Length > 2048) return "The URL is too long.";
                break;
            case ShortcutKind.File:
                if (t.Length > 1024) return "The path is too long.";
                break;
            case ShortcutKind.Folder:
                if (t.Length > 1024) return "The path is too long.";
                break;
            case ShortcutKind.Command:
                if (t.Length > 8192) return "The command is too long.";
                break;
        }
        return null;
    }

    public static string CleanText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var text = WebUtility.HtmlDecode(Tags.Replace(html, " "));
        text = Spaces.Replace(text, " ").Trim();
        return text.Length > 120 ? text[..120].TrimEnd() + "…" : text;
    }
}
