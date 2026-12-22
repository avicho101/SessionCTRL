using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using SessionCTRL.Infrastructure.Services;
using Windows.Security.Credentials.UI;

namespace SessionCTRL.App.Services;

/// <summary>Optional app lock using Windows Hello (face, fingerprint or PIN). Locks after idle time and/or on resume.</summary>
public sealed class AppLockService
{
    private readonly SettingsService _settings;
    private readonly AppLog _log;
    private readonly DispatcherTimer _idleTimer;
    private bool _locked;

    public AppLockService(SettingsService settings, AppLog log)
    {
        _settings = settings;
        _log = log;
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _idleTimer.Tick += (_, _) => CheckIdle();
    }

    public event EventHandler<bool>? LockChanged;

    public bool IsLocked => _locked;

    public void Start()
    {
        _idleTimer.Start();
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is SessionSwitchReason.SessionLock && _settings.Current.LockOnResume)
                Application.Current.Dispatcher.BeginInvoke(Lock);
        };
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Suspend && _settings.Current.LockOnResume)
                Application.Current.Dispatcher.BeginInvoke(Lock);
        };
    }

    public static async Task<(bool Available, string Message)> GetAvailabilityAsync()
    {
        try
        {
            var a = await UserConsentVerifier.CheckAvailabilityAsync();
            return a switch
            {
                UserConsentVerifierAvailability.Available => (true, "Windows Hello is available."),
                UserConsentVerifierAvailability.DeviceNotPresent => (false, "No Windows Hello device is present."),
                UserConsentVerifierAvailability.NotConfiguredForUser => (false, "Windows Hello is not set up for your account. Set up a PIN in Windows Settings → Accounts → Sign-in options."),
                UserConsentVerifierAvailability.DisabledByPolicy => (false, "Windows Hello is disabled by policy."),
                _ => (false, "Windows Hello is busy. Try again shortly."),
            };
        }
        catch (Exception ex)
        {
            return (false, "Windows Hello is unavailable: " + ex.Message);
        }
    }

    public bool IsEnabled => _settings.Current.LockAfterIdleMinutes > 0 || _settings.Current.LockOnResume;

    public void Lock()
    {
        if (_locked || !IsEnabled) return;
        _locked = true;
        _log.Info("lock", "SessionCTRL locked");
        LockChanged?.Invoke(this, true);
    }

    /// <summary>Manual lock from the command palette or shortcut (works even when automatic locking is off).</summary>
    public void LockNow()
    {
        if (_locked) return;
        _locked = true;
        LockChanged?.Invoke(this, true);
    }

    public async Task<bool> UnlockAsync(Window owner)
    {
        var (available, message) = await GetAvailabilityAsync();
        if (!available)
        {
            _log.Warn("lock", message);
            // Without Windows Hello the lock cannot be verified; keep the data locked but tell the user why.
            return false;
        }
        UserConsentVerificationResult result;
        try
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd, "Unlock SessionCTRL");
        }
        catch (Exception ex)
        {
            _log.Warn("lock", "Windows Hello interop failed: " + ex.Message);
            result = await UserConsentVerifier.RequestVerificationAsync("Unlock SessionCTRL");
        }
        if (result != UserConsentVerificationResult.Verified) return false;
        _locked = false;
        LockChanged?.Invoke(this, false);
        return true;
    }

    private void CheckIdle()
    {
        var minutes = _settings.Current.LockAfterIdleMinutes;
        if (minutes <= 0 || _locked) return;
        if (IdleTime() >= TimeSpan.FromMinutes(minutes)) Lock();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }
}
