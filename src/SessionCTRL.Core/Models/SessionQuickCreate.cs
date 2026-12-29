using System.Globalization;

namespace SessionCTRL.Core.Models;

/// <summary>Defaults shared by the minimal "quick create" session form.</summary>
public static class SessionQuickCreate
{
    public const string DefaultSessionName = "New session";

    /// <summary>
    /// Name used when the optional Name box is left empty: the host (IPv6 wrapped in brackets) plus
    /// ":port" only when a non-default port was given. Truncated to the 200-character name limit.
    /// </summary>
    public static string DefaultName(string? host, int? port, ConnectionProtocol protocol)
    {
        var h = (host ?? "").Trim();
        if (h.Length == 0) return DefaultSessionName;
        var display = h.Contains(':') && !h.StartsWith('[') ? $"[{h}]" : h;
        if (port is { } p && p is >= 1 and <= 65535 && p != Session.DefaultPort(protocol))
            display += ":" + p.ToString(CultureInfo.InvariantCulture);
        return display.Length > 200 ? display[..200] : display;
    }

    /// <summary>Parses an optional port box; blank or the protocol's default port becomes null (inherit the default).</summary>
    public static int? NormalizePort(string? portText, ConnectionProtocol protocol)
    {
        if (!int.TryParse((portText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)) return null;
        if (port is < 1 or > 65535) return null;
        return port == Session.DefaultPort(protocol) ? null : port;
    }

    /// <summary>
    /// Suggested credential profile name for a password typed in Quick create: "user@host" (or the session name
    /// when there is no user name), made unique against the existing profile names by adding " (2)", " (3)"...
    /// </summary>
    public static string CredentialName(string? username, string? host, string? sessionName, IEnumerable<string>? existingNames = null)
    {
        var u = (username ?? "").Trim();
        var h = (host ?? "").Trim();
        var s = (sessionName ?? "").Trim();
        var baseName = u.Length > 0 && h.Length > 0 ? $"{u}@{h}"
            : s.Length > 0 ? s
            : u.Length > 0 ? u
            : "Session credential";
        if (baseName.Length > 190) baseName = baseName[..190];
        var existing = new HashSet<string>(existingNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var name = baseName;
        for (var i = 2; existing.Contains(name); i++) name = $"{baseName} ({i})";
        return name;
    }
}
