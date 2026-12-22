namespace SessionCTRL.Core.Networking;

/// <summary>Result of one ping attempt against a target host.</summary>
public sealed record PingOutcome(bool Success, int LatencyMs, string? Error = null, string? Address = null);

/// <summary>One recorded ping sample: success with latency in ms, or failure (LatencyMs = -1).</summary>
public sealed record PingSample(DateTimeOffset Time, bool Success, int LatencyMs);

/// <summary>Kind of ping alert raised by <see cref="PingTargetTracker"/>.</summary>
public enum PingAlertKind { Drop, Recovery }

/// <summary>
/// Pure per-target ping statistics and state machine used by the Ping monitor. It remembers the last
/// <see cref="HistoryLimit"/> samples, computes latency/loss statistics and decides when to alert:
/// a <see cref="PingAlertKind.Drop"/> is raised when a target that has answered successfully stops replying
/// (after <c>dropThreshold</c> consecutive failures), once per outage; a <see cref="PingAlertKind.Recovery"/>
/// is raised when it starts replying again after such an alert.
/// </summary>
public sealed class PingTargetTracker
{
    public const int HistoryLimit = 60;

    private readonly Queue<PingSample> _history = new();
    private bool _dropAlerted;

    public int Sent { get; private set; }
    public int Received { get; private set; }
    public int Lost => Sent - Received;
    public double LossPercent => Sent == 0 ? 0 : Lost * 100.0 / Sent;
    public int LastLatencyMs { get; private set; }
    public int MinLatencyMs { get; private set; }
    public int MaxLatencyMs { get; private set; }
    public double AverageLatencyMs { get; private set; }
    public int ConsecutiveSuccesses { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public bool HasEverSucceeded { get; private set; }
    public bool HasResult { get; private set; }
    public bool IsOnline { get; private set; }
    public DateTimeOffset? LastResultAt { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }
    public DateTimeOffset? DownSince { get; private set; }
    public TimeSpan LastDowntime { get; private set; }

    /// <summary>Snapshot of the most recent samples (oldest first), capped at <see cref="HistoryLimit"/>.</summary>
    public IReadOnlyList<PingSample> History => _history.ToArray();

    public PingTargetTracker()
    {
        MinLatencyMs = int.MaxValue;
    }

    public PingAlertKind? Record(PingOutcome outcome, DateTimeOffset now, int dropThreshold = 1)
    {
        Sent++;
        HasResult = true;
        LastResultAt = now;
        PingAlertKind? alert = null;

        if (outcome.Success)
        {
            Received++;
            ConsecutiveSuccesses++;
            ConsecutiveFailures = 0;
            LastLatencyMs = Math.Max(0, outcome.LatencyMs);
            if (Received == 1)
            {
                MinLatencyMs = LastLatencyMs;
                MaxLatencyMs = LastLatencyMs;
            }
            else
            {
                if (LastLatencyMs < MinLatencyMs) MinLatencyMs = LastLatencyMs;
                if (LastLatencyMs > MaxLatencyMs) MaxLatencyMs = LastLatencyMs;
            }
            AverageLatencyMs += (LastLatencyMs - AverageLatencyMs) / Received;
            HasEverSucceeded = true;
            IsOnline = true;
            LastSuccessAt = now;
            if (_dropAlerted)
            {
                LastDowntime = DownSince is { } downSince ? now - downSince : TimeSpan.Zero;
                _dropAlerted = false;
                alert = PingAlertKind.Recovery;
            }
            DownSince = null;
        }
        else
        {
            ConsecutiveSuccesses = 0;
            ConsecutiveFailures++;
            IsOnline = false;
            if (HasEverSucceeded && !_dropAlerted && ConsecutiveFailures >= Math.Max(1, dropThreshold))
            {
                _dropAlerted = true;
                DownSince = now;
                alert = PingAlertKind.Drop;
            }
        }

        _history.Enqueue(new PingSample(now, outcome.Success, outcome.Success ? LastLatencyMs : -1));
        while (_history.Count > HistoryLimit) _history.Dequeue();
        return alert;
    }
}

/// <summary>Parses the free-text host input of the Ping monitor.</summary>
public static class PingAddressParser
{
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n', '|' };

    /// <summary>
    /// Splits <paramref name="text"/> on commas, semicolons, whitespace or pipes, trims entries, strips surrounding
    /// brackets from IPv6 literals, drops invalid tokens (paths, schemes, anything with odd characters) and removes
    /// case-insensitive duplicates while preserving order.
    /// </summary>
    public static IReadOnlyList<string> Parse(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var host = raw.Trim();
            if (host.Length > 2 && host[0] == '[' && host[^1] == ']') host = host[1..^1];
            if (!IsValidHost(host)) continue;
            if (seen.Add(host)) result.Add(host);
        }
        return result;
    }

    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim();
        if (host.Length == 0 || host.Length > 255) return false;
        foreach (var c in host)
        {
            var ok = char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '%';
            if (!ok) return false;
        }
        return true;
    }
}
