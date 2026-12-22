using System.Net;
using System.Text.RegularExpressions;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core;

public static partial class HostValidator
{
    [GeneratedRegex(@"^(?=.{1,253}$)([A-Za-z0-9_](?:[A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)(\.[A-Za-z0-9_](?:[A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)*\.?$")]
    private static partial Regex HostNameRegex();

    /// <summary>Returns an error message, or null when the host is a valid DNS name or IP address.</summary>
    public static string? Validate(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "Host is required.";
        if (host.Length > 253) return "Host name is too long.";
        if (host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return "Host name cannot contain spaces.";
        if (host.Contains(':'))
            return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? null : "“" + host + "” is not a valid IPv6 address.";
        if (System.Text.RegularExpressions.Regex.IsMatch(host, @"^\d{1,3}(\.\d{1,3}){3}$"))
            return host.Split('.').All(o => int.Parse(o) <= 255) ? null : "“" + host + "” is not a valid IPv4 address.";
        return HostNameRegex().IsMatch(host) ? null : "“" + host + "” is not a valid host name.";
    }
}

public sealed record ValidationIssue(string Field, string Message);

public static class SessionValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(Session session)
    {
        var issues = new List<ValidationIssue>();
        if (string.IsNullOrWhiteSpace(session.Name)) issues.Add(new("Name", "Give the session a name."));
        else if (session.Name.Length > 200) issues.Add(new("Name", "Name must be 200 characters or fewer."));

        if (!session.IsTemplate || !string.IsNullOrWhiteSpace(session.Host))
        {
            var hostError = HostValidator.Validate(session.Host);
            if (hostError != null) issues.Add(new("Host", hostError));
        }

        if (session.Port is { } p && (p < 1 || p > 65535)) issues.Add(new("Port", "Port must be between 1 and 65535."));
        if (!string.IsNullOrWhiteSpace(session.MacAddress) && !Networking.WakeOnLan.TryParseMac(session.MacAddress, out _))
            issues.Add(new("MacAddress", "Enter a MAC address like AA:BB:CC:DD:EE:FF."));

        var s = session.Settings;
        if (s.ConnectTimeoutSeconds is { } t && (t < 2 || t > 300)) issues.Add(new("ConnectTimeoutSeconds", "Timeout must be between 2 and 300 seconds."));
        if (s.KeepAliveSeconds is { } k && (k < 0 || k > 3600)) issues.Add(new("KeepAliveSeconds", "Keepalive must be between 0 and 3600 seconds."));
        if (s.ProxyPort is { } pp && (pp < 1 || pp > 65535)) issues.Add(new("ProxyPort", "Proxy port must be between 1 and 65535."));
        if (s.ProxyType is { } pt && pt != ProxyKind.None && s.ProxyHost != null && HostValidator.Validate(s.ProxyHost) is { } pe)
            issues.Add(new("ProxyHost", "Proxy: " + pe));
        if (!string.IsNullOrWhiteSpace(s.GatewayHost) && HostValidator.Validate(s.GatewayHost) is { } ge)
            issues.Add(new("GatewayHost", "Gateway: " + ge));
        if (s.JumpHostSessionId is { } j && j == session.Id) issues.Add(new("JumpHostSessionId", "A session cannot be its own jump host."));
        if (!string.IsNullOrWhiteSpace(s.EnvironmentVariables) && EnvironmentVariableParser.Validate(s.EnvironmentVariables) is { } ee)
            issues.Add(new("EnvironmentVariables", ee));
        if (s.TerminalType is { Length: > 0 } term && !Regex.IsMatch(term, "^[A-Za-z0-9._+-]{1,64}$"))
            issues.Add(new("TerminalType", "TERM may contain only letters, digits, '.', '_', '+' and '-'."));
        if (s.TerminalFontSize is { } fs && (fs < 6 || fs > 48)) issues.Add(new("TerminalFontSize", "Font size must be between 6 and 48."));
        if (s.ScrollbackLines is { } sb && (sb < 100 || sb > 200000)) issues.Add(new("ScrollbackLines", "Scrollback must be between 100 and 200,000 lines."));

        foreach (var tag in session.Tags)
            if (tag.Length > 40 || tag.Any(char.IsControl)) issues.Add(new("Tags", $"Tag “{tag}” is too long or contains invalid characters."));

        var ports = new HashSet<(string, int)>();
        foreach (var f in session.PortForwards)
        {
            if (f.BindPort is < 0 or > 65535) issues.Add(new("PortForwards", $"{f.Describe()}: listen port must be 0–65535."));
            if (!ports.Add((f.BindHost, f.BindPort)) && f.BindPort != 0) issues.Add(new("PortForwards", $"Listen address {f.BindHost}:{f.BindPort} is used twice."));
            if (f.Kind != PortForwardKind.Dynamic)
            {
                if (HostValidator.Validate(f.TargetHost) is { } te) issues.Add(new("PortForwards", $"{f.Describe()}: {te}"));
                if (f.TargetPort is < 1 or > 65535) issues.Add(new("PortForwards", $"{f.Describe()}: destination port must be 1–65535."));
            }
            if (HostValidator.Validate(f.BindHost) is { } be && f.BindHost != "*" && f.BindHost != "")
                issues.Add(new("PortForwards", $"{f.Describe()}: listen address {be}"));
        }
        return issues;
    }
}

public static class EnvironmentVariableParser
{
    private static readonly Regex NameRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static IReadOnlyList<KeyValuePair<string, string>> Parse(string? text)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var part in text.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var name = part[..eq].Trim();
            if (!NameRegex.IsMatch(name)) continue;
            list.Add(new(name, part[(eq + 1)..]));
        }
        return list;
    }

    public static string? Validate(string text)
    {
        foreach (var part in text.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) return $"“{part}” must look like NAME=value.";
            if (!NameRegex.IsMatch(part[..eq].Trim())) return $"“{part[..eq]}” is not a valid variable name.";
        }
        return null;
    }

    /// <summary>Produces a POSIX shell line that exports the variables with safe single-quoting.</summary>
    public static string ToExportCommand(IEnumerable<KeyValuePair<string, string>> vars)
    {
        var items = vars.Select(v => $"{v.Key}={ShellQuote(v.Value)}").ToList();
        return items.Count == 0 ? "" : "export " + string.Join(' ', items);
    }

    public static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
