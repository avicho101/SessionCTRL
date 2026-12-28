using System.Globalization;
using System.Text.RegularExpressions;

namespace SessionCTRL.Core.Archives;

/// <summary>Parses and formats split-volume sizes ("10m", "700m", "4g", "65536k", "1048576" bytes) and human-readable sizes.</summary>
public static class ArchiveVolumeSize
{
    public const long Kilobyte = 1024;
    public const long Megabyte = 1024 * Kilobyte;
    public const long Gigabyte = 1024 * Megabyte;

    private static readonly Regex SizeRegex = new(@"^\s*(?<num>\d+(?:[.,]\d+)?)\s*(?<unit>b|bytes?|k|kb|kib|m|mb|mib|g|gb|gib|t|tb|tib)?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Parses a volume size. A bare number is bytes when <paramref name="bareIsMegabytes"/> is false (the default)
    /// or megabytes when true. Returns false for empty, negative or zero values.
    /// </summary>
    public static bool TryParse(string? text, out long bytes, bool bareIsMegabytes = false)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = SizeRegex.Match(text);
        if (!m.Success) return false;
        var numText = m.Groups["num"].Value.Replace(',', '.');
        if (!double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0) return false;
        var unit = m.Groups["unit"].Value.ToLowerInvariant();
        var multiplier = unit switch
        {
            "" or "b" or "byte" or "bytes" => bareIsMegabytes ? Megabyte : 1L,
            "k" or "kb" or "kib" => Kilobyte,
            "m" or "mb" or "mib" => Megabyte,
            "g" or "gb" or "gib" => Gigabyte,
            "t" or "tb" or "tib" => Gigabyte * 1024,
            _ => 0L,
        };
        if (multiplier == 0) return false;
        var result = value * multiplier;
        if (result < 1 || result > 1024d * 1024 * 1024 * 1024 * 1024) return false;
        bytes = (long)Math.Round(result);
        return bytes > 0;
    }

    /// <summary>Formats a byte count as "512 B", "1.5 KB", "700 MB", "4.2 GB" (binary units).</summary>
    public static string Format(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < Kilobyte) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double v = bytes;
        string[] units = { "KB", "MB", "GB", "TB" };
        var unit = -1;
        do { v /= 1024; unit++; } while (v >= 1024 && unit < units.Length - 1);
        var format = v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00";
        return v.ToString(format, CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>Formats a compression ratio (compressed / original) as a percentage, e.g. "42%".</summary>
    public static string FormatRatio(long compressed, long original)
    {
        if (original <= 0) return "-";
        var pct = 100d * compressed / original;
        return pct >= 100 ? Math.Round(pct).ToString(CultureInfo.InvariantCulture) + "%" : pct.ToString("0.#", CultureInfo.InvariantCulture) + "%";
    }

    private static readonly (long Bytes, string Label)[] Presets =
    {
        (700 * Megabyte, "700 MB (CD)"),
        (1024 * Megabyte, "1 GB"),
        (4480 * Megabyte, "4.37 GB (DVD)"),
        (50 * Megabyte, "50 MB"),
        (100 * Megabyte, "100 MB"),
        (200 * Megabyte, "200 MB"),
    };

    /// <summary>Common volume size presets offered in the create dialog.</summary>
    public static IReadOnlyList<(long Bytes, string Label)> CommonPresets => Presets;
}
