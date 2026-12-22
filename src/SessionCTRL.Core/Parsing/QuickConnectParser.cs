using System.Globalization;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Parsing;

public sealed record QuickConnectTarget(
    ConnectionProtocol Protocol,
    string Host,
    int? Port,
    string? Username,
    string? Domain,
    string? RemotePath,
    bool ProtocolWasExplicit)
{
    public int EffectivePort => Port ?? Session.DefaultPort(Protocol);

    public string DisplayName
    {
        get
        {
            var user = Username is { Length: > 0 } ? (Domain is { Length: > 0 } ? $"{Domain}\\{Username}@" : Username + "@") : "";
            var host = Host.Contains(':') ? $"[{Host}]" : Host;
            var port = Port is { } p && p != Session.DefaultPort(Protocol) ? $":{p}" : "";
            return user + host + port;
        }
    }

    public Session ToSession()
    {
        var s = new Session
        {
            Name = DisplayName,
            Protocol = Protocol,
            Host = Host,
            Port = Port is { } p && p != Session.DefaultPort(Protocol) ? p : null,
        };
        if (!string.IsNullOrEmpty(Username)) s.Settings.Username = Username;
        if (!string.IsNullOrEmpty(Domain)) s.Settings.Domain = Domain;
        if (!string.IsNullOrEmpty(RemotePath)) s.Settings.InitialRemotePath = RemotePath;
        return s;
    }
}

public sealed record QuickConnectParseResult(QuickConnectTarget? Target, string? Error)
{
    public bool Success => Target != null;
}

/// <summary>
/// Parses quick-connect input such as <c>user@host:port</c>, <c>ssh://host</c>, <c>rdp host</c>,
/// <c>ssh -p 2222 user@host</c>, <c>DOMAIN\user@host:3389</c> or <c>[2001:db8::1]:22</c>.
/// </summary>
public static class QuickConnectParser
{
    private static readonly Dictionary<string, ConnectionProtocol> Schemes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ssh"] = ConnectionProtocol.Ssh,
        ["sftp"] = ConnectionProtocol.Sftp,
        ["scp"] = ConnectionProtocol.Sftp,
        ["rdp"] = ConnectionProtocol.Rdp,
        ["mstsc"] = ConnectionProtocol.Rdp,
    };

    public static QuickConnectParseResult Parse(string? input, ConnectionProtocol defaultProtocol = ConnectionProtocol.Ssh)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return Fail("Enter a host, for example user@server:22.");
        if (text.Length > 1024) return Fail("Input is too long.");
        if (text.Any(char.IsControl)) return Fail("Input contains control characters.");

        ConnectionProtocol? protocol = null;
        int? port = null;
        string? path = null;

        // URI form: scheme://...
        var schemeIdx = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx > 0)
        {
            var scheme = text[..schemeIdx];
            if (!Schemes.TryGetValue(scheme, out var p)) return Fail($"Unknown protocol “{scheme}”. Use ssh, sftp or rdp.");
            protocol = p;
            text = text[(schemeIdx + 3)..];
            var slash = text.IndexOf('/');
            if (slash >= 0)
            {
                path = Uri.UnescapeDataString(text[slash..]);
                text = text[..slash];
                if (path == "/") path = null;
            }
        }
        else
        {
            // Command forms: "ssh user@host -p 22", "rdp host", "sftp host"
            var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 1 && Schemes.TryGetValue(tokens[0], out var p))
            {
                protocol = p;
                tokens = tokens[1..];
            }

            var rest = new List<string>();
            for (var i = 0; i < tokens.Length; i++)
            {
                if (tokens[i] is "-p" or "-P" or "--port")
                {
                    if (i + 1 >= tokens.Length || !TryParsePort(tokens[i + 1], out var pp)) return Fail("“-p” must be followed by a port between 1 and 65535.");
                    port = pp;
                    i++;
                }
                else if (tokens[i] is "-l" && i + 1 < tokens.Length)
                {
                    rest.Insert(0, tokens[i + 1] + "@");
                    i++;
                }
                else rest.Add(tokens[i]);
            }
            if (rest.Count == 0) return Fail("Enter a host name.");
            if (rest.Count > 2 || (rest.Count == 2 && !rest[0].EndsWith('@'))) return Fail("Unexpected text. Use the form user@host:port.");
            text = string.Concat(rest);
        }

        // user part (last '@' so that user names containing '@' such as UPNs work)
        string? user = null, domain = null;
        var at = text.LastIndexOf('@');
        if (at >= 0)
        {
            user = Uri.UnescapeDataString(text[..at]);
            text = text[(at + 1)..];
            if (user.Length == 0) return Fail("User name before “@” is empty.");
            var semi = user.IndexOf(';');
            if (semi >= 0) user = user[..semi]; // ssh://user;fingerprint=...@host
            var bs = user.IndexOf('\\');
            if (bs > 0)
            {
                domain = user[..bs];
                user = user[(bs + 1)..];
            }
        }

        // host[:port], [ipv6]:port, or bare ipv6
        string host;
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) return Fail("Missing “]” after IPv6 address.");
            host = text[1..close];
            var after = text[(close + 1)..];
            if (after.Length > 0)
            {
                if (!after.StartsWith(':') || !TryParsePort(after[1..], out var pp)) return Fail("Invalid port after IPv6 address.");
                if (port != null && port != pp) return Fail("Port given twice with different values.");
                port = pp;
            }
        }
        else
        {
            var colonCount = text.Count(c => c == ':');
            if (colonCount == 1)
            {
                var colon = text.IndexOf(':');
                host = text[..colon];
                var portText = text[(colon + 1)..];
                if (!TryParsePort(portText, out var pp)) return Fail($"“{portText}” is not a valid port (1–65535).");
                if (port != null && port != pp) return Fail("Port given twice with different values.");
                port = pp;
            }
            else host = text; // hostname, or IPv6 without brackets
        }

        host = host.Trim();
        var hostError = HostValidator.Validate(host);
        if (hostError != null) return Fail(hostError);

        var explicitProtocol = protocol != null;
        if (protocol == null)
        {
            protocol = port == 3389 || (domain != null) ? ConnectionProtocol.Rdp : defaultProtocol;
        }

        return new QuickConnectParseResult(new QuickConnectTarget(protocol.Value, host, port, user, domain, path, explicitProtocol), null);
    }

    private static bool TryParsePort(string text, out int port)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private static QuickConnectParseResult Fail(string error) => new(null, error);
}
