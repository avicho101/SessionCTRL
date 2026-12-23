using System.Net;
using System.Text;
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

    /// <summary>
    /// Decodes a drag-and-drop / clipboard payload into text. Browser formats disagree on encoding:
    /// Chromium sends UTF-8 HTML/uri-list while Windows browsers send UTF-16LE for
    /// <c>UniformResourceLocatorW</c> and <c>text/x-moz-url</c> (often without a BOM).
    /// </summary>
    public static string DecodeDropText(byte[]? bytes, string? format = null)
    {
        if (bytes == null || bytes.Length == 0) return "";
        var fmt = format ?? "";
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).TrimEnd('\0');
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2).TrimEnd('\0');
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).TrimEnd('\0');
        var sample = Math.Min(bytes.Length, 128);
        int evenZero = 0, oddZero = 0;
        for (var i = 0; i < sample; i++)
            if (bytes[i] == 0) { if ((i & 1) == 0) evenZero++; else oddZero++; }
        var wideHint = fmt.EndsWith("W", StringComparison.Ordinal) || fmt.Contains("moz-url", StringComparison.OrdinalIgnoreCase);
        var utf16 = (wideHint && oddZero > 0) || (oddZero >= Math.Max(4, sample / 4) && oddZero > evenZero * 2);
        if (utf16) return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        return Encoding.UTF8.GetString(bytes).Replace("\0", "");
    }

    /// <summary>Trims a category name and collapses whitespace; empty becomes null.</summary>
    public static string? NormalizeCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        var text = Spaces.Replace(category.Trim(), " ");
        if (text.Length > 60) text = text[..60].TrimEnd();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Reads a Windows Internet Shortcut (.url) file and returns its HTTP(S) URL and display name.
    /// Dragging a desktop/Start-menu web shortcut into the deck should add a Link, not a file card.
    /// </summary>
    public static bool TryReadInternetShortcut(string? path, out string url, out string? name)
    {
        url = "";
        name = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            if (!Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase)) return false;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > 256 * 1024) return false;
            string text;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            else text = Encoding.Latin1.GetString(bytes);
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('[')) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0 || !line[..eq].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase)) continue;
                var candidate = line[(eq + 1)..].Trim().Trim('"', '\'');
                if (TryNormalizeUrl(candidate, out var uri))
                {
                    url = uri.ToString();
                    var baseName = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrWhiteSpace(baseName)) name = baseName.Trim();
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return false;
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
        text = text?.Replace("\0", "");
        uriList = uriList?.Replace("\0", "");
        mozUrl = mozUrl?.Replace("\0", "");
        html = html?.Replace("\0", "");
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
            var localPath = path;
            if (Uri.TryCreate(path, UriKind.Absolute, out var fileUri) && fileUri.IsFile) localPath = fileUri.LocalPath;
            if (TryReadInternetShortcut(localPath, out var shortcutUrl, out var shortcutName))
                list.Add(new ShortcutDropCandidate(ShortcutKind.Url, shortcutUrl, shortcutName));
            else if (Directory.Exists(path)) list.Add(new ShortcutDropCandidate(ShortcutKind.Folder, path, DefaultNameForPath(path)));
            else if (File.Exists(path)) list.Add(new ShortcutDropCandidate(ShortcutKind.File, path, DefaultNameForPath(path)));
            else if (fileUri != null && fileUri.IsFile && File.Exists(fileUri.LocalPath))
                list.Add(new ShortcutDropCandidate(ShortcutKind.File, fileUri.LocalPath, DefaultNameForPath(fileUri.LocalPath)));
            else if (TryNormalizeUrl(path, out var url)) list.Add(new ShortcutDropCandidate(ShortcutKind.Url, url.ToString(), DefaultNameForUrl(url)));
        }
        return list;
    }

    /// <summary>Returns an error text for an invalid shortcut, or null when it is valid.</summary>
    public static string? Validate(ShortcutKind kind, string? name, string? target, string? category = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give the shortcut a name.";
        if (name.Trim().Length > 120) return "Use 120 characters or fewer for the name.";
        if (!string.IsNullOrWhiteSpace(category) && Spaces.Replace(category.Trim(), " ").Length > 60) return "Use 60 characters or fewer for the category.";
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
