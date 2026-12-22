using System.Text.Json;

namespace SessionCTRL.Core.Storage;

/// <summary>Small helper for "recently used" path lists persisted in app_state (most recent first, no duplicates).</summary>
public static class RecentPaths
{
    public const int DefaultMax = 8;

    public static List<string> Add(IEnumerable<string>? existing, string? path, int max = DefaultMax)
    {
        var list = existing?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList() ?? new List<string>();
        var value = (path ?? "").Trim();
        if (value.Length == 0) return list;
        list.RemoveAll(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, value);
        if (max > 0 && list.Count > max) list.RemoveRange(max, list.Count - max);
        return list;
    }

    public static List<string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            return list.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(DefaultMax).ToList();
        }
        catch (JsonException) { return new List<string>(); }
    }

    public static string Serialize(IEnumerable<string> paths)
        => JsonSerializer.Serialize(paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(DefaultMax).ToList());
}
