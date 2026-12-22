namespace SessionCTRL.Core.Notifications;

/// <summary>Pure rules for connection-drop, reconnect and long-transfer notifications.</summary>
public static class NotificationRules
{
    /// <summary>Transfers that took at least this long send a completion notification.</summary>
    public const int LongTransferSeconds = 15;

    public static bool IsLongTransfer(TimeSpan elapsed) => elapsed.TotalSeconds >= LongTransferSeconds;

    /// <summary>
    /// A "background" session is a connection tab the user is not currently looking at: not the selected tab
    /// and not the tab of the focused detached window.
    /// </summary>
    public static bool IsBackground(bool isSelectedTab, bool isActiveDetachedTab) => !isSelectedTab && !isActiveDetachedTab;

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1) return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        if (duration.TotalMinutes >= 1) return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
        return $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))}s";
    }
}
