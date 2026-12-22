using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace SessionCTRL.App.Services;

/// <summary>
/// Copies secrets (passwords, keys) to the Windows clipboard and clears the clipboard automatically after 30 seconds
/// when the clipboard still holds that secret. Copying a new secret restarts the countdown.
/// </summary>
public static class SecretClipboard
{
    public const int ClearSeconds = 30;
    private static int _generation;
    private static DispatcherTimer? _timer;

    public static bool Copy(string? secret, Action? cleared = null)
    {
        if (string.IsNullOrEmpty(secret)) return false;
        try { Clipboard.SetText(secret); }
        catch (COMException) { return false; }
        var generation = ++_generation;
        _timer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ClearSeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (generation != _generation) return;
            try
            {
                if (Clipboard.ContainsText() && Clipboard.GetText() == secret) Clipboard.Clear();
            }
            catch (COMException) { /* clipboard busy: leave it */ }
            cleared?.Invoke();
        };
        _timer = timer;
        timer.Start();
        return true;
    }

    /// <summary>Cancels a pending automatic clear (for example when leaving the app).</summary>
    public static void Cancel()
    {
        _generation++;
        _timer?.Stop();
        _timer = null;
    }
}
