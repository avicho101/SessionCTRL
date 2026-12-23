using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace ADUserStatus.Core;

/// <summary>userAccountControl / msDS-User-Account-Control-Computed flags.</summary>
[Flags]
public enum UacFlags
{
    None = 0,
    AccountDisable = 0x0002,
    Lockout = 0x0010,
    PasswordNotRequired = 0x0020,
    PasswordCantChange = 0x0040,
    NormalAccount = 0x0200,
    DontExpirePassword = 0x10000,
    SmartcardRequired = 0x40000,
    PasswordExpired = 0x800000,
}

/// <summary>One entry of msDS-ReplAttributeMetaData.</summary>
public sealed record ReplAttributeMetadata(string AttributeName, DateTime LastOriginatingChange, string? OriginatingDsaDn, int Version)
{
    /// <summary>Extracts the DC name from "CN=NTDS Settings,CN=DC01,CN=Servers,...".</summary>
    public string? OriginatingDc => AdUtil.DcNameFromNtdsDn(OriginatingDsaDn);
}

public static class AdUtil
{
    /// <summary>accountExpires values that mean "never".</summary>
    public const long NeverExpires = 0x7FFFFFFFFFFFFFFF;

    /// <summary>Converts an AD FILETIME (100ns since 1601 UTC) to local time; 0 / max = null.</summary>
    public static DateTime? FromFileTime(long value)
    {
        if (value <= 0 || value == NeverExpires) return null;
        try { return DateTime.FromFileTimeUtc(value).ToLocalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Converts an AD negative interval (e.g. lockoutDuration) to a TimeSpan.</summary>
    public static TimeSpan FromInterval(long value)
    {
        if (value == long.MinValue) return TimeSpan.MaxValue; // "forever"
        return TimeSpan.FromTicks(Math.Abs(value));
    }

    /// <summary>Escapes a value for use inside an LDAP filter (RFC 4515).</summary>
    public static string EscapeLdap(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\5c"); break;
                case '*': sb.Append(@"\2a"); break;
                case '(': sb.Append(@"\28"); break;
                case ')': sb.Append(@"\29"); break;
                case '\0': sb.Append(@"\00"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Normalises "DOMAIN\user", "user@domain" or "user" to the bare logon name.</summary>
    public static string NormalizeLogonName(string input)
    {
        var s = input.Trim();
        var slash = s.LastIndexOf('\\');
        if (slash >= 0) s = s[(slash + 1)..];
        return s;
    }

    public static string? DcNameFromNtdsDn(string? dn)
    {
        if (string.IsNullOrEmpty(dn)) return null;
        // CN=NTDS Settings,CN=DC01,CN=Servers,CN=Site,CN=Sites,CN=Configuration,...
        var parts = dn.Split(',');
        if (parts.Length > 1 && parts[0].StartsWith("CN=NTDS Settings", StringComparison.OrdinalIgnoreCase)
            && parts[1].StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            return parts[1][3..];
        return null;
    }

    /// <summary>Parses the XML blobs returned by msDS-ReplAttributeMetaData.</summary>
    public static IReadOnlyList<ReplAttributeMetadata> ParseReplMetadata(IEnumerable<string> xmlValues)
    {
        var list = new List<ReplAttributeMetadata>();
        foreach (var raw in xmlValues)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                // Values are null-terminated XML fragments.
                var x = XElement.Parse(raw.TrimEnd('\0'));
                var name = (string?)x.Element("pszAttributeName") ?? "";
                var time = (string?)x.Element("ftimeLastOriginatingChange");
                var dsa = (string?)x.Element("pszLastOriginatingDsaDN");
                var ver = (int?)x.Element("dwVersion") ?? 0;
                if (time is null) continue;
                var dt = DateTime.Parse(time, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).ToLocalTime();
                list.Add(new ReplAttributeMetadata(name, dt, dsa, ver));
            }
            catch (Exception) { /* ignore malformed entries */ }
        }
        return list;
    }

    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnpqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%^&*-_=+?";

    /// <summary>Generates a strong random password that satisfies AD complexity rules.</summary>
    public static string GeneratePassword(int length = 16)
    {
        if (length < 8) throw new ArgumentOutOfRangeException(nameof(length), "Minimum length is 8.");
        var all = Upper + Lower + Digits + Symbols;
        var chars = new char[length];
        chars[0] = Upper[RandomNumberGenerator.GetInt32(Upper.Length)];
        chars[1] = Lower[RandomNumberGenerator.GetInt32(Lower.Length)];
        chars[2] = Digits[RandomNumberGenerator.GetInt32(Digits.Length)];
        chars[3] = Symbols[RandomNumberGenerator.GetInt32(Symbols.Length)];
        for (var i = 4; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        // Fisher-Yates shuffle
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars);
    }

    /// <summary>Checks the AD "complexity" rule: 3 of 4 character classes and minimum length.</summary>
    public static bool MeetsComplexity(string password, int minLength = 8)
    {
        if (password.Length < minLength) return false;
        var classes = 0;
        if (password.Any(char.IsUpper)) classes++;
        if (password.Any(char.IsLower)) classes++;
        if (password.Any(char.IsDigit)) classes++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) classes++;
        return classes >= 3;
    }

    public static string Humanize(TimeSpan span)
    {
        if (span == TimeSpan.MaxValue) return "until an administrator unlocks it";
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays} d {span.Hours} h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} h {span.Minutes} min";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes} min";
        return $"{Math.Max(0, (int)span.TotalSeconds)} s";
    }
}
