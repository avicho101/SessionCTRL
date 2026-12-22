using System.Globalization;
using System.Text;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.ImportExport;

/// <summary>Reads and writes Microsoft Remote Desktop (.rdp) files. Passwords are never read or written.</summary>
public static class RdpFile
{
    public const int MaxFileBytes = 1024 * 1024;

    public sealed record ParseResult(Session Session, IReadOnlyList<string> Warnings);

    public static Dictionary<string, (string Type, string Value)> ParseEntries(string text)
    {
        var entries = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            var first = line.IndexOf(':');
            if (first <= 0) continue;
            var second = line.IndexOf(':', first + 1);
            if (second < 0) continue;
            var key = line[..first].Trim();
            var type = line[(first + 1)..second].Trim();
            var value = line[(second + 1)..];
            if (type is not ("s" or "i" or "b")) continue;
            if (key.Length > 100 || value.Length > 4096) continue;
            entries[key] = (type, value);
        }
        return entries;
    }

    public static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        // Heuristic: UTF-16LE without BOM has many zero bytes at odd positions.
        if (bytes.Length > 4 && bytes[1] == 0 && bytes[3] == 0) return Encoding.Unicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    public static ParseResult Parse(string text, string fallbackName)
    {
        var warnings = new List<string>();
        var e = ParseEntries(text);
        string? S(string key) => e.TryGetValue(key, out var v) ? v.Value.Trim() : null;
        int? I(string key) => e.TryGetValue(key, out var v) && int.TryParse(v.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

        var address = S("full address") ?? S("alternate full address") ?? "";
        string host = address;
        int? port = null;
        if (address.StartsWith('['))
        {
            var close = address.IndexOf(']');
            if (close > 0)
            {
                host = address[1..close];
                if (address.Length > close + 2 && int.TryParse(address[(close + 2)..], out var p)) port = p;
            }
        }
        else if (address.Count(c => c == ':') == 1)
        {
            var idx = address.IndexOf(':');
            host = address[..idx];
            if (int.TryParse(address[(idx + 1)..], out var p)) port = p;
        }
        if (I("server port") is { } sp && port == null) port = sp;
        if (port == 3389) port = null;

        var session = new Session
        {
            Name = string.IsNullOrWhiteSpace(fallbackName) ? host : fallbackName,
            Protocol = ConnectionProtocol.Rdp,
            Host = host,
            Port = port,
        };
        var s = session.Settings;

        var user = S("username");
        if (!string.IsNullOrEmpty(user))
        {
            var bs = user.IndexOf('\\');
            if (bs > 0) { s.Domain = user[..bs]; s.Username = user[(bs + 1)..]; }
            else s.Username = user;
        }
        if (S("domain") is { Length: > 0 } dom) s.Domain = dom;

        if (I("screen mode id") == 2) s.RdpDisplay = RdpDisplayMode.FullScreen;
        if (I("desktopwidth") is { } w && I("desktopheight") is { } h && w > 0 && h > 0 && I("screen mode id") == 1)
        {
            s.RdpDisplay = RdpDisplayMode.Fixed;
            s.RdpWidth = w;
            s.RdpHeight = h;
        }
        if (I("smart sizing") is { } ss) s.RdpSmartSizing = ss == 1;
        if (I("dynamic resolution") is { } dr) s.RdpDynamicResize = dr == 1;
        if (I("session bpp") is { } bpp && Enum.IsDefined(typeof(RdpColorDepth), bpp)) s.RdpColorDepth = (RdpColorDepth)bpp;
        if (I("use multimon") is { } mm) s.RdpMultiMonitor = mm == 1;
        if (I("redirectclipboard") is { } rc) s.RedirectClipboard = rc == 1;
        if (I("audiomode") is { } am && am is >= 0 and <= 2) s.RedirectAudio = (RdpAudioMode)am;
        if (I("audiocapturemode") is { } ac) s.RedirectMicrophone = ac == 1;
        if (I("redirectprinters") is { } rp) s.RedirectPrinters = rp == 1;
        if (I("redirectsmartcards") is { } rsc) s.RedirectSmartCards = rsc == 1;
        if (S("drivestoredirect") is { } drives) s.RedirectDrives = drives.Length > 0;
        if (I("autoreconnection enabled") is { } ar) s.AutoReconnect = ar == 1;
        if (I("authentication level") is { } al) s.RdpCertificatePolicy = al == 1 ? RdpCertificatePolicy.Block : RdpCertificatePolicy.WarnAndAsk;
        if (I("connection type") is { } ct)
            s.RdpQuality = ct switch { 1 => RdpQuality.Modem, 2 or 3 or 4 => RdpQuality.Broadband, 6 => RdpQuality.Lan, _ => RdpQuality.AutoDetect };

        var gw = S("gatewayhostname");
        var gwUsage = I("gatewayusagemethod");
        if (!string.IsNullOrEmpty(gw) && gwUsage is 1 or 2)
        {
            s.GatewayHost = gw;
            s.GatewayMode = gwUsage == 1 ? RdpGatewayMode.Always : RdpGatewayMode.Detect;
        }

        if (e.ContainsKey("password 51")) warnings.Add("The file contained an encrypted password; it was ignored. Assign a credential profile instead.");
        if (string.IsNullOrEmpty(host)) warnings.Add("The file does not contain a computer name (full address).");
        else if (HostValidator.Validate(host) is { } err) warnings.Add(err);
        return new ParseResult(session, warnings);
    }

    /// <summary>Writes an .rdp file. Never writes passwords. <paramref name="resolved"/> holds effective settings.</summary>
    public static string Write(Session session, SettingsBag resolved, string? username)
    {
        var sb = new StringBuilder();
        void Line(string key, char type, object value) => sb.Append(key).Append(':').Append(type).Append(':').Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append("\r\n");

        var host = session.Host.Contains(':') ? $"[{session.Host}]" : session.Host;
        Line("full address", 's', session.Port is { } p && p != 3389 ? $"{host}:{p}" : host);
        var user = username ?? resolved.Username;
        if (!string.IsNullOrEmpty(user))
            Line("username", 's', string.IsNullOrEmpty(resolved.Domain) ? user : $"{resolved.Domain}\\{user}");
        var display = resolved.RdpDisplay ?? RdpDisplayMode.FitToTab;
        Line("screen mode id", 'i', display == RdpDisplayMode.FullScreen ? 2 : 1);
        if (display == RdpDisplayMode.Fixed)
        {
            Line("desktopwidth", 'i', resolved.RdpWidth ?? 1920);
            Line("desktopheight", 'i', resolved.RdpHeight ?? 1080);
        }
        Line("smart sizing", 'i', resolved.RdpSmartSizing == true ? 1 : 0);
        Line("dynamic resolution", 'i', resolved.RdpDynamicResize == true ? 1 : 0);
        Line("session bpp", 'i', (int)(resolved.RdpColorDepth ?? RdpColorDepth.Bpp32));
        Line("use multimon", 'i', resolved.RdpMultiMonitor == true ? 1 : 0);
        Line("redirectclipboard", 'i', resolved.RedirectClipboard == true ? 1 : 0);
        Line("audiomode", 'i', (int)(resolved.RedirectAudio ?? RdpAudioMode.PlayOnThisComputer));
        Line("audiocapturemode", 'i', resolved.RedirectMicrophone == true ? 1 : 0);
        Line("redirectprinters", 'i', resolved.RedirectPrinters == true ? 1 : 0);
        Line("redirectsmartcards", 'i', resolved.RedirectSmartCards == true ? 1 : 0);
        Line("drivestoredirect", 's', resolved.RedirectDrives == true ? "*" : "");
        Line("autoreconnection enabled", 'i', resolved.AutoReconnect == true ? 1 : 0);
        Line("authentication level", 'i', resolved.RdpCertificatePolicy == RdpCertificatePolicy.Block ? 1 : 2);
        Line("prompt for credentials", 'i', 0);
        Line("enablecredsspsupport", 'i', 1);
        Line("connection type", 'i', (resolved.RdpQuality ?? RdpQuality.AutoDetect) switch { RdpQuality.Modem => 1, RdpQuality.Broadband => 4, RdpQuality.Lan => 6, _ => 7 });
        Line("networkautodetect", 'i', resolved.RdpQuality is null or RdpQuality.AutoDetect ? 1 : 0);
        if (resolved.GatewayMode is RdpGatewayMode.Always or RdpGatewayMode.Detect && !string.IsNullOrEmpty(resolved.GatewayHost))
        {
            Line("gatewayhostname", 's', resolved.GatewayHost);
            Line("gatewayusagemethod", 'i', resolved.GatewayMode == RdpGatewayMode.Always ? 1 : 2);
            Line("gatewayprofileusagemethod", 'i', 1);
            Line("gatewaycredentialssource", 'i', 4);
        }
        else Line("gatewayusagemethod", 'i', 0);
        return sb.ToString();
    }
}
