using System.Globalization;
using System.Text;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.ImportExport;

public sealed record OpenSshHostEntry(
    string Alias,
    string HostName,
    int? Port,
    string? User,
    string? IdentityFile,
    string? ProxyJump,
    int? ServerAliveInterval,
    int? ConnectTimeout,
    IReadOnlyList<PortForwardRule> Forwards);

/// <summary>Imports and exports OpenSSH client config (~/.ssh/config) Host entries.</summary>
public static class OpenSshConfig
{
    public sealed record ParseResult(IReadOnlyList<OpenSshHostEntry> Hosts, IReadOnlyList<string> Warnings);

    public static ParseResult Parse(string text)
    {
        var hosts = new List<OpenSshHostEntry>();
        var warnings = new List<string>();
        List<string>? aliases = null;
        Dictionary<string, string> opts = new(StringComparer.OrdinalIgnoreCase);
        var forwards = new List<PortForwardRule>();
        var lineNo = 0;
        var inMatch = false;

        void Flush()
        {
            if (aliases == null) return;
            foreach (var alias in aliases)
            {
                if (alias.StartsWith('!')) continue;
                if (alias.IndexOfAny(new[] { '*', '?' }) >= 0)
                {
                    warnings.Add($"Skipped wildcard pattern “{alias}”. Set shared values as folder defaults instead.");
                    continue;
                }
                var hostName = opts.TryGetValue("hostname", out var hn) ? hn.Replace("%h", alias) : alias;
                if (HostValidator.Validate(hostName) is { } err)
                {
                    warnings.Add($"Host “{alias}”: {err}");
                    continue;
                }
                hosts.Add(new OpenSshHostEntry(
                    alias,
                    hostName,
                    opts.TryGetValue("port", out var p) && int.TryParse(p, out var pi) && pi is > 0 and < 65536 ? pi : null,
                    opts.GetValueOrDefault("user"),
                    opts.GetValueOrDefault("identityfile"),
                    opts.GetValueOrDefault("proxyjump"),
                    opts.TryGetValue("serveraliveinterval", out var sa) && int.TryParse(sa, out var sai) ? sai : null,
                    opts.TryGetValue("connecttimeout", out var ct) && int.TryParse(ct, out var cti) ? cti : null,
                    forwards.Select(f => f.Clone()).ToList()));
            }
        }

        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var (key, value) = SplitKeyValue(line);
            if (key == null) continue;

            if (key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                inMatch = false;
                aliases = Tokenize(value).ToList();
                opts = new(StringComparer.OrdinalIgnoreCase);
                forwards = new List<PortForwardRule>();
                continue;
            }
            if (key.Equals("Match", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                aliases = null;
                inMatch = true;
                warnings.Add($"Line {lineNo}: “Match” blocks are not imported.");
                continue;
            }
            if (inMatch || aliases == null) continue;

            switch (key.ToLowerInvariant())
            {
                case "localforward":
                case "remoteforward":
                    if (ParseForward(value, key.Equals("LocalForward", StringComparison.OrdinalIgnoreCase) ? PortForwardKind.Local : PortForwardKind.Remote) is { } f) forwards.Add(f);
                    else warnings.Add($"Line {lineNo}: could not read {key} “{value}”.");
                    break;
                case "dynamicforward":
                    if (ParseBind(value, out var bh, out var bp)) forwards.Add(new PortForwardRule { Kind = PortForwardKind.Dynamic, BindHost = bh, BindPort = bp, AutoStart = true });
                    else warnings.Add($"Line {lineNo}: could not read DynamicForward “{value}”.");
                    break;
                case "forwardagent":
                    if (value.Equals("yes", StringComparison.OrdinalIgnoreCase))
                        warnings.Add($"Line {lineNo}: ForwardAgent is not imported. Agent forwarding is not available in SessionCTRL.");
                    break;
                default:
                    // First value wins, as in OpenSSH.
                    opts.TryAdd(key, Unquote(value));
                    break;
            }
        }
        Flush();
        return new ParseResult(hosts, warnings);
    }

    public static string Write(IEnumerable<(Session Session, SettingsBag Resolved, string? JumpAlias, string? User)> sessions)
    {
        var sb = new StringBuilder();
        sb.Append("# Exported by SessionCTRL on ").Append(DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (s, r, jump, user) in sessions)
        {
            if (s.Protocol == ConnectionProtocol.Rdp) continue;
            var alias = MakeAlias(s.Name);
            var baseAlias = alias;
            for (var i = 2; !used.Add(alias); i++) alias = $"{baseAlias}-{i}";
            sb.Append('\n').Append("Host ").Append(alias).Append('\n');
            sb.Append("    HostName ").Append(s.Host).Append('\n');
            if (s.Port is { } p && p != 22) sb.Append("    Port ").Append(p).Append('\n');
            if (!string.IsNullOrEmpty(user)) sb.Append("    User ").Append(user).Append('\n');
            if (!string.IsNullOrEmpty(jump)) sb.Append("    ProxyJump ").Append(jump).Append('\n');
            if (r.KeepAliveSeconds is > 0) sb.Append("    ServerAliveInterval ").Append(r.KeepAliveSeconds).Append('\n');
            if (r.ConnectTimeoutSeconds is > 0) sb.Append("    ConnectTimeout ").Append(r.ConnectTimeoutSeconds).Append('\n');
            foreach (var f in s.PortForwards)
            {
                var bind = f.BindHost is "127.0.0.1" or "localhost" or "" ? f.BindPort.ToString() : $"{f.BindHost}:{f.BindPort}";
                switch (f.Kind)
                {
                    case PortForwardKind.Local: sb.Append("    LocalForward ").Append(bind).Append(' ').Append(f.TargetHost).Append(':').Append(f.TargetPort).Append('\n'); break;
                    case PortForwardKind.Remote: sb.Append("    RemoteForward ").Append(bind).Append(' ').Append(f.TargetHost).Append(':').Append(f.TargetPort).Append('\n'); break;
                    case PortForwardKind.Dynamic: sb.Append("    DynamicForward ").Append(bind).Append('\n'); break;
                }
            }
        }
        return sb.ToString();
    }

    public static string MakeAlias(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-');
        var alias = sb.ToString().Trim('-');
        return alias.Length == 0 ? "host" : alias;
    }

    private static (string? Key, string Value) SplitKeyValue(string line)
    {
        var idx = line.IndexOfAny(new[] { ' ', '\t', '=' });
        if (idx <= 0) return (null, "");
        var key = line[..idx];
        var value = line[idx..].TrimStart(' ', '\t', '=').Trim();
        var hash = value.IndexOf(" #", StringComparison.Ordinal);
        if (hash >= 0) value = value[..hash].TrimEnd();
        return (key, value);
    }

    private static IEnumerable<string> Tokenize(string value)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in value)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static string Unquote(string v) => v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v[1..^1] : v;

    private static bool ParseBind(string text, out string host, out int port)
    {
        host = "127.0.0.1";
        text = text.Trim();
        var idx = text.LastIndexOf(':');
        var portText = idx >= 0 ? text[(idx + 1)..] : text;
        if (idx > 0)
        {
            host = text[..idx].Trim('[', ']');
            if (host is "*" or "") host = "0.0.0.0";
            if (host == "localhost") host = "127.0.0.1";
        }
        return int.TryParse(portText, out port) && port is >= 0 and <= 65535;
    }

    private static PortForwardRule? ParseForward(string value, PortForwardKind kind)
    {
        var parts = Tokenize(value).ToArray();
        if (parts.Length != 2) return null;
        if (!ParseBind(parts[0], out var bh, out var bp)) return null;
        var target = parts[1];
        var idx = target.LastIndexOf(':');
        if (idx <= 0 || !int.TryParse(target[(idx + 1)..], out var tp) || tp is < 1 or > 65535) return null;
        return new PortForwardRule
        {
            Kind = kind, BindHost = bh, BindPort = bp, TargetHost = target[..idx].Trim('[', ']'), TargetPort = tp, AutoStart = true,
        };
    }
}
