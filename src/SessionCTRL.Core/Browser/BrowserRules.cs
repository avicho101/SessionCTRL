using System.Text.RegularExpressions;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Browser;

/// <summary>
/// Policy for the built-in browser: address/search resolution, navigation allow-listing, strict origin
/// matching and matching saved credentials to the page. Kept UI-free so it can be unit-tested.
/// </summary>
public static class BrowserRules
{
    public const int MaxAddressLength = 8192;
    public const string SearchUrlPrefix = "https://duckduckgo.com/?q=";

    private static readonly Regex SchemePrefix = new(@"^([a-zA-Z][a-zA-Z0-9+.\-]*):", RegexOptions.Compiled);

    /// <summary>True when the URL is an absolute http:// or https:// URI with a host.</summary>
    public static bool TryGetHttpUri(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        var text = url.Trim();
        if (text.Length > MaxAddressLength) return false;
        if (text.Any(char.IsWhiteSpace)) return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (!IsHttp(parsed) || string.IsNullOrWhiteSpace(parsed.Host)) return false;
        uri = parsed;
        return true;
    }

    public static bool IsHttp(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    public static bool IsHttps(string? url) => TryGetHttpUri(url, out var uri) && uri!.Scheme == Uri.UriSchemeHttps;

    /// <summary>An empty address or about:blank is the in-app "new tab" surface.</summary>
    public static bool IsBlankUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        return url.Trim().Equals("about:blank", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Only web pages are allowed as top-level browser navigations: http://, https:// and the internal
    /// about:blank new-tab page. file:, javascript:, data:, mailto:, ms-* and every other scheme are blocked.
    /// </summary>
    public static bool IsAllowedNavigation(string? url, out string scheme)
    {
        scheme = "";
        if (string.IsNullOrWhiteSpace(url)) return false;
        var text = url.Trim();
        if (text.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "about";
            return true;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        scheme = uri.Scheme.ToLowerInvariant();
        return IsHttp(uri) && !string.IsNullOrWhiteSpace(uri.Host);
    }

    /// <summary>
    /// Turns address-bar text into a navigation target. Explicit http(s) URLs and host-like text navigate;
    /// anything else becomes a DuckDuckGo search. Non-web schemes (mailto:, file:, javascript:, C:\...) are refused.
    /// </summary>
    public static bool TryResolveAddress(string? input, out Uri? target, out string? error)
    {
        target = null;
        error = null;
        var text = input?.Trim() ?? "";
        if (text.Length == 0) { error = "Enter a web address or search."; return false; }
        if (text.Length > MaxAddressLength) { error = "The address is too long."; return false; }

        var schemeMatch = SchemePrefix.Match(text);
        if (schemeMatch.Success)
        {
            var scheme = schemeMatch.Groups[1].Value.ToLowerInvariant();
            if (scheme is "http" or "https")
            {
                if (TryGetHttpUri(text, out var explicitUri)) { target = explicitUri; return true; }
                error = "Enter a valid http:// or https:// address.";
                return false;
            }
            // "localhost:3000" and "example.com:8080/path" look like a scheme prefix but are host:port addresses.
            if (!LooksLikeHostPort(text, schemeMatch.Length))
            {
                error = "Only http:// and https:// addresses can be opened in the built-in browser.";
                return false;
            }
        }

        if (text.Any(char.IsWhiteSpace)) return Search(text, out target, out error);

        var hostPart = text;
        var slash = text.IndexOfAny(new[] { '/', '?', '#' });
        if (slash >= 0) hostPart = text[..slash];
        var hostOnly = hostPart;
        var colon = hostOnly.LastIndexOf(':');
        if (colon > 0 && !hostOnly.EndsWith(']')) hostOnly = hostOnly[..colon];
        if (hostOnly.Length == 0 || hostOnly.Contains('@') || hostOnly.Contains('\\')) return Search(text, out target, out error);

        var local = IsLocalHostName(hostOnly.Trim('[', ']'));
        var dotted = hostOnly.Contains('.') && !hostOnly.StartsWith('.') && !hostOnly.EndsWith('.') && !hostOnly.Contains("..");
        if (local || dotted)
        {
            var candidate = (local ? "http://" : "https://") + text;
            if (TryGetHttpUri(candidate, out var uri)) { target = uri; return true; }
        }
        return Search(text, out target, out error);
    }

    private static bool Search(string query, out Uri? target, out string? error)
    {
        error = null;
        target = new Uri(SearchUrlPrefix + Uri.EscapeDataString(query));
        return true;
    }

    /// <summary>True when the text after "scheme:" is a numeric port (optionally followed by /, ? or #).</summary>
    private static bool LooksLikeHostPort(string text, int prefixLength)
    {
        var i = prefixLength;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i == prefixLength) return false;
        return i == text.Length || text[i] is '/' or '?' or '#';
    }

    private static bool IsLocalHostName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Strict web origin: lowercase scheme + host + non-default port (default ports are omitted).
    /// Returns false for non-http(s) URLs. With <paramref name="inferHttpsForBareHost"/>, a saved URL such as
    /// "example.com/login" is treated as https://example.com/login (matching how the Vault opens URLs).
    /// </summary>
    public static bool TryGetOrigin(string? url, out string origin, bool inferHttpsForBareHost = false)
    {
        origin = "";
        if (string.IsNullOrWhiteSpace(url)) return false;
        var text = url.Trim();
        if (inferHttpsForBareHost && !text.Contains("://", StringComparison.Ordinal))
        {
            if (text.Any(char.IsWhiteSpace)) return false;
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (!IsHttp(uri) || string.IsNullOrWhiteSpace(uri.Host)) return false;
        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.HostNameType == UriHostNameType.IPv6
            ? $"[{uri.IdnHost.Trim('[', ']').ToLowerInvariant()}]"
            : uri.IdnHost.ToLowerInvariant();
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        origin = $"{scheme}://{host}{port}";
        return true;
    }

    public static string? OriginOf(string? url, bool inferHttpsForBareHost = false)
        => TryGetOrigin(url, out var origin, inferHttpsForBareHost) ? origin : null;

    public static bool IsSameOrigin(string? first, string? second)
        => TryGetOrigin(first, out var a) && TryGetOrigin(second, out var b) && a == b;

    /// <summary>
    /// A saved credential is eligible only for Password profiles with a user name or stored password, and only
    /// when the credential's URL has exactly the same origin as the page. Subdomains, other ports and
    /// http/https mismatches never match.
    /// </summary>
    public static bool MatchesCredential(CredentialProfile? profile, string? pageUrl)
    {
        if (profile is not { Kind: CredentialKind.Password }) return false;
        if (string.IsNullOrWhiteSpace(profile.Username) && profile.PasswordSecretId == null) return false;
        if (!TryGetOrigin(profile.Url, out var credentialOrigin, inferHttpsForBareHost: true)) return false;
        if (!TryGetOrigin(pageUrl, out var pageOrigin)) return false;
        return credentialOrigin == pageOrigin;
    }

    /// <summary>Saved credentials matching the page's exact origin, favorites and recently used first. Never returns passwords.</summary>
    public static IReadOnlyList<CredentialProfile> FindMatchingCredentials(IEnumerable<CredentialProfile> profiles, string? pageUrl)
    {
        if (!TryGetOrigin(pageUrl, out _)) return Array.Empty<CredentialProfile>();
        return profiles
            .Where(p => MatchesCredential(p, pageUrl))
            .OrderByDescending(p => p.IsFavorite)
            .ThenByDescending(p => p.LastUsedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Host (with a non-default port) for titles, status text and logs. Never includes path or query.</summary>
    public static string DisplayHost(string? url)
    {
        if (!TryGetHttpUri(url, out var uri)) return "";
        return uri!.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }
}
