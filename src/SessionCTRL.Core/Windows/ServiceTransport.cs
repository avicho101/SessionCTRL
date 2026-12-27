namespace SessionCTRL.Core.Windows;

/// <summary>Which transport the user wants for remote Services: automatic, WinRM only, or the SMB agent only.</summary>
public enum ServiceTransportPreference { Auto, WinRm, SmbAgent }

/// <summary>Which transport actually served a Services request.</summary>
public enum ServiceTransportUsed { Local, WinRm, SmbAgent }

public sealed record ServiceListResult(IReadOnlyList<WindowsServiceInfo> Services, string? Error, ServiceTransportUsed Transport)
{
    public bool Ok => Error == null;
}

public sealed record ServiceChangeResult(bool Ok, string? Status, string? Error, ServiceTransportUsed Transport);

/// <summary>Pure transport selection rules for the Services feature (unit-testable).</summary>
public static class ServiceTransport
{
    public static string Label(ServiceTransportUsed used) => used switch
    {
        ServiceTransportUsed.Local => "local",
        ServiceTransportUsed.WinRm => "WinRM",
        _ => "SMB agent",
    };

    /// <summary>
    /// True when a failed WinRM attempt should be retried over the SMB agent: only in Auto mode, only when a saved
    /// password credential is available (the SMB agent runs a permanent LocalSystem service and needs an
    /// administrator), and
    /// only when the WinRM error looks like a connectivity / remoting-unavailable problem rather than a service or
    /// permission error returned by a working WinRM session.
    /// </summary>
    public static bool ShouldFallbackToSmbAgent(ServiceTransportPreference preference, bool hasSavedCredential, string? winrmError)
    {
        if (preference != ServiceTransportPreference.Auto || !hasSavedCredential) return false;
        return IsWinRmConnectivityError(winrmError);
    }

    public static bool IsWinRmConnectivityError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return false;
        var e = error.ToLowerInvariant();
        if (e.Contains("winrm", StringComparison.Ordinal) || e.Contains("ws-management", StringComparison.Ordinal)) return true;
        if (e.Contains("5985", StringComparison.Ordinal) || e.Contains("cannot find the computer", StringComparison.Ordinal)
            || e.Contains("cannot process the request", StringComparison.Ordinal) || e.Contains("connecting to remote server", StringComparison.Ordinal)
            || e.Contains("timed out", StringComparison.Ordinal) || e.Contains("actively refused", StringComparison.Ordinal)
            || e.Contains("no connection could be made", StringComparison.Ordinal) || e.Contains("the winrm client", StringComparison.Ordinal)
            || e.Contains("powershell remoting", StringComparison.Ordinal) || e.Contains("could not start powershell", StringComparison.Ordinal)
            || e.Contains("cannot add type", StringComparison.Ordinal)
            || e.Contains("network path", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Merges a WinRM failure and a failed SMB fallback into one actionable message.</summary>
    public static string CombineFallbackErrors(string winrmError, string smbError)
        => $"{winrmError.Trim()} SMB agent fallback also failed: {smbError.Trim()}";
}
