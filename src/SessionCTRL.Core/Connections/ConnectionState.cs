namespace SessionCTRL.Core.Connections;

public enum ConnectionState
{
    Idle,
    Connecting,
    Connected,
    Reconnecting,
    Disconnected,
    Failed,
}

/// <summary>Categorised failure so the UI can suggest a concrete next step.</summary>
public enum FailureKind
{
    None,
    Network,
    Timeout,
    Authentication,
    HostKeyRejected,
    HostKeyChanged,
    Certificate,
    Protocol,
    Cancelled,
    Configuration,
    Unknown,
}

public sealed record ConnectionStatus(ConnectionState State, string? Message = null, FailureKind Failure = FailureKind.None, DateTimeOffset? Since = null)
{
    public static ConnectionStatus Idle { get; } = new(ConnectionState.Idle);

    public bool IsActive => State is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting;

    public string Label => State switch
    {
        ConnectionState.Idle => "Not connected",
        ConnectionState.Connecting => "Connecting…",
        ConnectionState.Connected => "Connected",
        ConnectionState.Reconnecting => "Reconnecting…",
        ConnectionState.Disconnected => "Disconnected",
        ConnectionState.Failed => "Failed",
        _ => State.ToString(),
    };

    /// <summary>Suggested remedy shown next to a failure.</summary>
    public string? Suggestion => Failure switch
    {
        FailureKind.Network => "Check the host name, port and your network or VPN, then retry.",
        FailureKind.Timeout => "The server did not answer in time. Check that it is reachable, or raise the connect timeout.",
        FailureKind.Authentication => "Check the user name and credential profile, or choose another authentication method.",
        FailureKind.HostKeyRejected => "The host key was not trusted. Reconnect to review it again.",
        FailureKind.HostKeyChanged => "The server's identity changed. Verify the new fingerprint with the administrator in Known hosts before connecting.",
        FailureKind.Certificate => "The server certificate could not be verified. Check the certificate policy or install the issuing CA.",
        FailureKind.Configuration => "Edit the session to fix its settings.",
        FailureKind.Protocol => "The server closed the connection or uses an unsupported protocol option.",
        _ => null,
    };
}

/// <summary>Exponential backoff with jitter for automatic reconnects.</summary>
public sealed class ReconnectPolicy
{
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxAttempts { get; init; } = 8;
    public double JitterFraction { get; init; } = 0.2;

    /// <summary>Delay before the given 1-based attempt, or null when attempts are exhausted.</summary>
    public TimeSpan? GetDelay(int attempt, Random? random = null)
    {
        if (attempt < 1 || attempt > MaxAttempts) return null;
        var baseMs = Math.Min(MaxDelay.TotalMilliseconds, InitialDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        var jitter = (random ?? Random.Shared).NextDouble() * 2 - 1; // [-1, 1)
        var ms = Math.Max(0, baseMs * (1 + jitter * JitterFraction));
        return TimeSpan.FromMilliseconds(Math.Min(ms, MaxDelay.TotalMilliseconds));
    }

    /// <summary>Only transient failures are retried automatically.</summary>
    public static bool IsRetryable(FailureKind kind) => kind is FailureKind.Network or FailureKind.Timeout or FailureKind.Protocol or FailureKind.Unknown;
}

public sealed record HostKeyInfo(string Host, int Port, string Algorithm, string FingerprintSha256, string KeyBase64, int KeyBits);

public enum HostKeyVerdict { Trusted, Unknown, Changed }

public enum HostKeyDecision { Reject, AcceptOnce, AcceptAndSave }

public sealed record HostKeyCheck(HostKeyInfo Presented, HostKeyVerdict Verdict, string? PreviousFingerprint, string? PreviousAlgorithm);
