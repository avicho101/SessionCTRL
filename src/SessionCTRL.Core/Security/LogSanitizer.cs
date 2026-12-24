using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace SessionCTRL.Core.Security;

/// <summary>Which kinds of sensitive values a sanitized log export should replace with placeholders.</summary>
public sealed class LogSanitizationOptions
{
    public bool IpAddresses { get; set; } = true;
    public bool HostNames { get; set; } = true;
    public bool UserNames { get; set; } = true;
    public bool Names { get; set; } = true;
    public bool PathsAndUrls { get; set; } = true;
    public bool MacAddresses { get; set; } = true;
    public IReadOnlyList<string> CustomTerms { get; set; } = Array.Empty<string>();
}

/// <summary>Values known to the application (local machine/user, saved sessions and credentials) to hide as well.</summary>
public sealed class KnownLogTerms
{
    public IReadOnlyList<string> HostNames { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> UserNames { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Domains { get; set; } = Array.Empty<string>();
    /// <summary>Session, folder and credential profile names.</summary>
    public IReadOnlyList<string> Names { get; set; } = Array.Empty<string>();
}

/// <summary>Summary of what a sanitized log export replaced. Never contains the original sensitive values.</summary>
public sealed class LogSanitizationReport
{
    private readonly Dictionary<string, int> _occurrences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _display = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(string category, string singular, string plural)
    {
        _display[category] = plural;
        _occurrences.TryGetValue(category, out var n);
        _occurrences[category] = n + 1;
        _singular ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _singular[category] = singular;
    }

    private Dictionary<string, string>? _singular;

    public int TotalReplacements => _occurrences.Values.Sum();
    public int UniqueValues { get; internal set; }
    public bool HasRedactions => TotalReplacements > 0;

    public IReadOnlyDictionary<string, int> Occurrences => _occurrences;

    public string DescribeCategory(string category)
    {
        if (!_occurrences.TryGetValue(category, out var n)) return "";
        var singular = _singular != null && _singular.TryGetValue(category, out var s) ? s : _display[category];
        return $"{n:N0} {(n == 1 ? singular : _display[category])}";
    }

    public string Summary
    {
        get
        {
            if (!HasRedactions) return "No sensitive values matched.";
            var parts = new List<string>();
            foreach (var category in _display.Keys)
            {
                if (_occurrences.TryGetValue(category, out var n) && n > 0) parts.Add(DescribeCategory(category));
            }
            return $"{TotalReplacements:N0} sensitive value{(TotalReplacements == 1 ? "" : "s")} hidden ({string.Join(", ", parts)}; {UniqueValues:N0} unique).";
        }
    }
}

/// <summary>
/// Produces a shareable version of an application log. On top of the standard secret redactor, it replaces
/// IP addresses, host/computer names, user names, domains, e-mails, MAC addresses, paths/URLs and known
/// session or credential names with consistent numbered placeholders such as <c>[IP-1]</c>, <c>[HOST-2]</c>
/// or <c>[NAME-1]</c>. One sanitizer instance keeps the same placeholder for the same value across every
/// exported line and file. No original-to-placeholder mapping is written to the export.
/// </summary>
public sealed class LogSanitizer
{
    public const string CatIp = "IP", CatHost = "HOST", CatUser = "USER", CatDomain = "DOMAIN", CatEmail = "EMAIL",
        CatPath = "PATH", CatUrl = "URL", CatMac = "MAC", CatName = "NAME", CatTerm = "TERM";

    private const char TokenStart = '\uE000';
    private const char TokenEnd = '\uE001';
    private static readonly Regex TokenPattern = new("\uE000[^\uE001]+\uE001", RegexOptions.Compiled);

    private static readonly Dictionary<string, (string Singular, string Plural)> Labels = new()
    {
        [CatIp] = ("IP address", "IP addresses"),
        [CatHost] = ("host name", "host names"),
        [CatUser] = ("user name", "user names"),
        [CatDomain] = ("domain", "domains"),
        [CatEmail] = ("e-mail address", "e-mail addresses"),
        [CatPath] = ("file path", "file paths"),
        [CatUrl] = ("URL", "URLs"),
        [CatMac] = ("MAC address", "MAC addresses"),
        [CatName] = ("session/credential name", "session/credential names"),
        [CatTerm] = ("custom term", "custom terms"),
    };

    private static readonly HashSet<string> CommonNonHostWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "failed", "failure", "is", "was", "did", "does", "do", "not", "returned", "refused", "timed", "could", "cannot",
        "can", "name", "address", "port", "on", "at", "to", "for", "from", "with", "and", "the", "a", "an", "or",
        "error", "errors", "message", "connected", "disconnected", "unreachable", "reachable", "unavailable", "available",
        "responded", "closed", "opened", "started", "stopped", "completed", "cancelled", "canceled", "timeout", "timedout",
    };

    private static readonly HashSet<string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "log", "txt", "text", "json", "xml", "yaml", "yml", "db", "sqlite", "exe", "dll", "sys", "cmd", "bat", "ps1",
        "psm1", "psd1", "msi", "zip", "7z", "rar", "gz", "tar", "bin", "dat", "tmp", "temp", "bak", "old", "part",
        "md", "rtf", "pdf", "doc", "docx", "xls", "xlsx", "csv", "ini", "cfg", "conf", "config", "xml", "xaml", "cs",
        "py", "js", "ts", "html", "htm", "css", "png", "jpg", "jpeg", "gif", "bmp", "ico", "svg", "wav", "mp3", "mp4",
        "wsm", "manifest", "pdb", "lock", "cache", "state", "key", "crt", "cer", "pem", "pfx", "ed25519", "rsa",
    };

    private readonly LogSanitizationOptions _options;
    private readonly Dictionary<string, string> _tokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _rendered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _nextIds = new(StringComparer.OrdinalIgnoreCase);
    private int _nextTokenId;
    private readonly List<(string Term, string Category)> _terms = new();
    private readonly LogSanitizationReport _report = new();

    public LogSanitizer(LogSanitizationOptions options, KnownLogTerms? known = null)
    {
        _options = options ?? new LogSanitizationOptions();
        known ??= new KnownLogTerms();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTerms(IEnumerable<string>? values, string category, bool enabled)
        {
            if (!enabled || values == null) return;
            foreach (var raw in values)
            {
                var term = (raw ?? "").Trim();
                if (term.Length < 2) continue;
                if (!seen.Add(term)) continue;
                _terms.Add((term, category));
            }
        }
        AddTerms(known.HostNames, CatHost, _options.HostNames);
        AddTerms(known.UserNames, CatUser, _options.UserNames);
        AddTerms(known.Domains, CatDomain, _options.UserNames);
        AddTerms(known.Names, CatName, _options.Names);
        AddTerms(_options.CustomTerms, CatTerm, true);
        // Longest first so "PC01.domain" is replaced before "PC01", and full machine names before user names inside them.
        _terms.Sort((a, b) => b.Term.Length.CompareTo(a.Term.Length));
    }

    public LogSanitizationReport Report => _report;

    public string SanitizeLine(string? line)
    {
        if (string.IsNullOrEmpty(line)) return "";
        // Strip our private-use placeholder markers from the source so input cannot forge placeholders.
        var text = Redactor.Redact(line).Replace(TokenStart, ' ').Replace(TokenEnd, ' ');

        if (_options.PathsAndUrls)
        {
            text = ReplaceUrls(text);
            text = ReplacePaths(text);
        }
        if (_options.MacAddresses) text = ReplaceMac(text);
        if (_options.UserNames)
        {
            text = ReplaceEmails(text);
            text = ReplaceAccounts(text);
        }
        if (_options.IpAddresses)
        {
            text = ReplaceIPv4(text);
            text = ReplaceIPv6(text);
        }
        if (_options.HostNames)
        {
            text = ReplaceHostPorts(text);
            text = ReplaceContextHosts(text);
            text = ReplaceFqdns(text);
        }
        if (_terms.Count > 0) text = ReplaceKnownTerms(text);
        return RenderTokens(text);
    }

    public string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        for (var i = 0; i < lines.Length; i++) lines[i] = SanitizeLine(lines[i]);
        return string.Join(Environment.NewLine, lines);
    }

    private string Token(string category, string value)
    {
        var key = category + "\0" + value.ToLowerInvariant();
        if (!_tokens.TryGetValue(key, out var token))
        {
            _nextIds.TryGetValue(category, out var id);
            id++;
            _nextIds[category] = id;
            // Tokens contain only private-use characters and a global counter so no later pattern or known term
            // can match inside one, and different categories never share the same token.
            var tokenId = ++_nextTokenId;
            token = TokenStart + string.Concat(tokenId.ToString(CultureInfo.InvariantCulture).Select(d => (char)('\uE100' + (d - '0')))) + TokenEnd;
            _tokens[key] = token;
            _rendered[token] = $"[{category}-{id}]";
            _report.UniqueValues++;
        }
        var labels = Labels[category];
        _report.Add(category, labels.Singular, labels.Plural);
        return token;
    }

    private string RenderTokens(string text)
        => TokenPattern.Replace(text, m => _rendered.TryGetValue(m.Value, out var rendered) ? rendered : m.Value);

    private static (string Core, string Suffix) TrimTrailing(string value)
    {
        var end = value.Length;
        while (end > 0 && ".,;:'\"".IndexOf(value[end - 1]) >= 0) end--;
        return (value[..end], value[end..]);
    }

    private string ReplaceUrls(string text)
        => Regex.Replace(text, @"(?i)\b(?:https?|ftp|ssh|sftp|scp|rdp|smb|file)://[^\s""'<>]+", m =>
        {
            var (core, suffix) = TrimTrailing(m.Value);
            return Token(CatUrl, core) + suffix;
        });

    private string ReplacePaths(string text)
    {
        // UNC paths: \\server\share\... (the whole path is replaced, hiding the server, share and folders).
        text = Regex.Replace(text, @"\\\\[^\\\s""'<>|]+\\[^\s""'<>|]+", m =>
        {
            var (core, suffix) = TrimTrailing(m.Value);
            return Token(CatPath, core) + suffix;
        });
        // Forward-slash UNC share paths //server/share/...
        text = Regex.Replace(text, @"(?<![:/])//[^/\s""'<>|]+/[^\s""'<>|]+", m =>
        {
            var (core, suffix) = TrimTrailing(m.Value);
            return Token(CatPath, core) + suffix;
        });
        // Windows drive paths C:\folder\file and extended \\?\C:\folder paths.
        text = Regex.Replace(text, @"(?i)\b[A-Za-z]:\\[^\s""'<>|]*", m =>
        {
            var (core, suffix) = TrimTrailing(m.Value);
            return core.Length <= 3 ? m.Value : Token(CatPath, core) + suffix;
        });
        // Common Unix paths.
        text = Regex.Replace(text, @"(?<![\w.])/(?:home|Users|var|etc|tmp|opt|mnt|srv|root|usr)/[^\s""'<>|]+", m =>
        {
            var (core, suffix) = TrimTrailing(m.Value);
            return Token(CatPath, core) + suffix;
        });
        return text;
    }

    private string ReplaceMac(string text)
        => Regex.Replace(text, @"(?i)(?<![0-9A-F])[0-9A-F]{2}(?:[:-][0-9A-F]{2}){5}(?![0-9A-F])", m => Token(CatMac, m.Value));

    private string ReplaceEmails(string text)
        => Regex.Replace(text, @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", m => Token(CatEmail, m.Value));

    private string ReplaceAccounts(string text)
        => Regex.Replace(text, @"(?<![\\\w])(?<domain>[A-Za-z0-9][A-Za-z0-9.-]*)\\(?<user>[A-Za-z0-9._$-]+)\b", m =>
        {
            var domain = m.Groups["domain"].Value;
            var user = m.Groups["user"].Value;
            // MachineName\user and DOMAIN\user are both account-qualified names.
            return Token(CatDomain, domain) + "\\" + Token(CatUser, user);
        });

    private string ReplaceIPv4(string text)
        => Regex.Replace(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", m =>
        {
            var parts = m.Value.Split('.');
            foreach (var part in parts)
                if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return m.Value;
            // SessionCTRL 0.110.0.0 / version 0.110.0.0 are product versions, not addresses.
            var start = Math.Max(0, m.Index - 24);
            var before = text[start..m.Index];
            if (Regex.IsMatch(before, @"(?i)\b(?:SessionCTRL|version|ver\.?)\s*$")) return m.Value;
            return Token(CatIp, m.Value);
        });

    private string ReplaceIPv6(string text)
    {
        static bool TryAddress(string value, out string canonical)
        {
            canonical = "";
            var candidate = value.Trim().Trim('[', ']');
            var zone = candidate.IndexOf('%');
            if (zone >= 0) candidate = candidate[..zone];
            if (!candidate.Contains(':') || candidate.Count(c => c == ':') < 2) return false;
            if (!IPAddress.TryParse(candidate, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
            canonical = value.Trim().Trim('[', ']');
            return true;
        }
        // Bracketed literals such as [fe80::1] or [2001:db8::1]:3389 (optionally with a port after the bracket).
        text = Regex.Replace(text, @"(?i)\[[0-9A-Fa-f:.%]{2,45}\]", m =>
            TryAddress(m.Value, out var canonical) ? Token(CatIp, canonical) : m.Value);
        // Bare IPv6 literals; timestamps like 10:17:01 fail IPAddress.TryParse and stay unchanged.
        return Regex.Replace(text, @"(?<![0-9A-Za-z:.])(?=[0-9A-Fa-f:]*:)[0-9A-Fa-f:]{2,45}(?![0-9A-Za-z:.])", m =>
            TryAddress(m.Value, out var canonical) ? Token(CatIp, canonical) : m.Value);
    }

    private string ReplaceHostPorts(string text)
        => Regex.Replace(text, @"(?<![A-Za-z0-9._-])(?<host>[A-Za-z][A-Za-z0-9.-]{1,253}):(?<port>\d{1,5})\b", m =>
        {
            var host = m.Groups["host"].Value;
            if (IsSchemeWord(host)) return m.Value;
            return Token(CatHost, host) + ":" + m.Groups["port"].Value;
        });

    private static bool IsSchemeWord(string value)
        => value.Equals("http", StringComparison.OrdinalIgnoreCase) || value.Equals("https", StringComparison.OrdinalIgnoreCase)
           || value.Equals("ssh", StringComparison.OrdinalIgnoreCase) || value.Equals("rdp", StringComparison.OrdinalIgnoreCase)
           || value.Equals("ftp", StringComparison.OrdinalIgnoreCase) || value.Equals("sftp", StringComparison.OrdinalIgnoreCase)
           || value.Equals("smb", StringComparison.OrdinalIgnoreCase) || value.Equals("file", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeHost(string value)
    {
        if (value.Length < 2 || CommonNonHostWords.Contains(value)) return false;
        if (value.Contains('.') || value.Contains('-') || value.Any(char.IsDigit)) return true;
        // Single-label computer names are usually upper-case (DC01, FILESERVER) or mixed case; plain lower-case words are not.
        return value.Any(char.IsUpper);
    }

    private string ReplaceContextHosts(string text)
        => Regex.Replace(text, @"(?i)\b(?<lead>remote server|server|host|hostname|computer|machine|target)\s+(?<host>[A-Za-z0-9][A-Za-z0-9.-]{1,253})", m =>
        {
            var lead = m.Groups["lead"].Value;
            var host = m.Groups["host"].Value;
            var remote = lead.Equals("remote server", StringComparison.OrdinalIgnoreCase);
            if (!LooksLikeHost(host) && !(remote && !CommonNonHostWords.Contains(host))) return m.Value;
            var hostStart = m.Groups["host"].Index - m.Index;
            return m.Value[..hostStart] + Token(CatHost, host);
        });

    private string ReplaceFqdns(string text)
        => Regex.Replace(text, @"\b(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,}\b", m =>
        {
            var value = m.Value;
            var dot = value.LastIndexOf('.');
            var extension = dot >= 0 ? value[(dot + 1)..] : "";
            if (FileExtensions.Contains(extension)) return value;
            if (value.Equals("e.g", StringComparison.OrdinalIgnoreCase) || value.Equals("i.e", StringComparison.OrdinalIgnoreCase)) return value;
            return Token(CatHost, value);
        });

    private string ReplaceKnownTerms(string text)
    {
        foreach (var (term, category) in _terms)
        {
            var pattern = $@"(?<![A-Za-z0-9_]){Regex.Escape(term)}(?![A-Za-z0-9_])";
            text = Regex.Replace(text, pattern, m => Token(category, m.Value), RegexOptions.IgnoreCase);
        }
        return text;
    }
}
