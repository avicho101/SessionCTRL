using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionCTRL.Core.Networking;

/// <summary>How one ping task reaches its target: directly from this PC, or through the configured ping proxy PC.</summary>
public enum PingRouteMode
{
    Direct = 0,
    Proxy = 1,
}

/// <summary>One persisted ping task: its target host and the route mode chosen for that task.</summary>
public sealed record PingTaskState(string Host, PingRouteMode Mode);

/// <summary>
/// Persistence format and migration rules for Ping monitor tasks. The route mode is stored on each task
/// record (under <see cref="StateKey"/>) so it survives restarting the application. Configurations saved
/// before per-task routing existed have no task list; new tasks default to Proxy when a proxy PC is
/// configured (the previous global behavior) and Direct otherwise. Records missing a valid mode fall back
/// to the same default.
/// </summary>
public static class PingTaskStateStore
{
    public const string StateKey = "ping.tasks";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    /// <summary>Default route for a newly added task, preserving the pre-per-task behavior.</summary>
    public static PingRouteMode DefaultMode(bool proxyConfigured)
        => proxyConfigured ? PingRouteMode.Proxy : PingRouteMode.Direct;

    public static string Serialize(IEnumerable<PingTaskState>? tasks)
    {
        var entries = new List<TaskEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tasks != null)
        {
            foreach (var task in tasks)
            {
                if (task == null) continue;
                var host = NormalizeHost(task.Host);
                if (!PingAddressParser.IsValidHost(host) || !seen.Add(host)) continue;
                var mode = Enum.IsDefined(typeof(PingRouteMode), task.Mode) ? task.Mode : PingRouteMode.Direct;
                entries.Add(new TaskEntry { Host = host, Mode = mode.ToString() });
            }
        }
        return JsonSerializer.Serialize(new TaskFile { Version = FormatVersion, Tasks = entries }, Options);
    }

    public static IReadOnlyList<PingTaskState> Deserialize(string? json, bool proxyConfigured)
    {
        var fallback = DefaultMode(proxyConfigured);
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<PingTaskState>();
        TaskFile? file;
        try { file = JsonSerializer.Deserialize<TaskFile>(json, Options); }
        catch (JsonException) { return Array.Empty<PingTaskState>(); }
        catch (NotSupportedException) { return Array.Empty<PingTaskState>(); }
        if (file?.Tasks == null) return Array.Empty<PingTaskState>();

        var result = new List<PingTaskState>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in file.Tasks)
        {
            if (entry == null) continue;
            var host = NormalizeHost(entry.Host);
            if (!PingAddressParser.IsValidHost(host) || !seen.Add(host)) continue;
            var mode = fallback;
            if (!string.IsNullOrWhiteSpace(entry.Mode)
                && Enum.TryParse<PingRouteMode>(entry.Mode.Trim(), ignoreCase: true, out var parsed)
                && Enum.IsDefined(typeof(PingRouteMode), parsed))
                mode = parsed;
            result.Add(new PingTaskState(host, mode));
        }
        return result;
    }

    private static string NormalizeHost(string? host)
    {
        var value = (host ?? "").Trim();
        if (value.Length > 2 && value[0] == '[' && value[^1] == ']') value = value[1..^1];
        return value;
    }

    private sealed class TaskFile
    {
        public int Version { get; set; } = FormatVersion;
        public List<TaskEntry>? Tasks { get; set; }
    }

    private sealed class TaskEntry
    {
        public string? Host { get; set; }
        public string? Mode { get; set; }
    }
}
