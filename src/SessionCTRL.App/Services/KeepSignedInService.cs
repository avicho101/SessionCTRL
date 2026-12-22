using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.App.Services;

/// <summary>
/// Opt-in: keeps Windows from locking or signing this PC out for inactivity while at least one SessionCTRL session
/// is connected, even when a screensaver, idle lock or domain policy ("Interactive logon: Machine inactivity
/// limit") would otherwise do so. While active it holds the display/system execution state and, every 25 seconds,
/// sends a zero-net mouse nudge (+1 px then -1 px in one batch, skipped while a mouse button is held). That resets
/// Windows' last-input timer, which is what inactivity policies look at. It never sends keystrokes, so nothing
/// reaches the terminal or remote desktop, and it does nothing when the setting is off or no session is active.
/// </summary>
public sealed partial class KeepSignedInService : ObservableObject, IDisposable
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const int VkLButton = 0x01, VkRButton = 0x02, VkMButton = 0x04;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(25);

    private readonly SettingsService _settings;
    private readonly ConnectionRegistry _registry;
    private readonly AppLog _log;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _disposed;
    private int _failedNudges;

    /// <summary>True while SessionCTRL is actively keeping this PC signed in (bound to the status bar indicator).</summary>
    [ObservableProperty] private bool _isPreventing;

    public KeepSignedInService(SettingsService settings, ConnectionRegistry registry, AppLog log)
    {
        _settings = settings;
        _registry = registry;
        _log = log;
        settings.Changed += (_, _) => _wake.Set();
        registry.Added += (_, _) => _wake.Set();
        registry.Removed += (_, _) => _wake.Set();
        registry.StatusChanged += (_, _) => _wake.Set();
        _thread = new Thread(Loop) { IsBackground = true, Name = "SessionCTRL stay signed in" };
        _thread.Start();
    }

    private bool ShouldRun => !_disposed && _settings.Current.KeepSignedInDuringSessions && _registry.ActiveCount > 0;

    private void Loop()
    {
        var holding = false;
        while (!_disposed)
        {
            var active = ShouldRun;
            if (active)
            {
                if (!holding)
                {
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
                    holding = true;
                    _log.Info("stayawake", "Keeping this PC signed in while a session is connected");
                }
                NudgeMouse();
            }
            else if (holding)
            {
                SetThreadExecutionState(ES_CONTINUOUS);
                holding = false;
                _log.Info("stayawake", "Stopped keeping this PC signed in");
            }
            SetPreventing(active);

            if (active) _wake.WaitOne(Interval);
            else _wake.WaitOne();
            while (_wake.WaitOne(0)) { } // drain queued signals; the next pass re-evaluates the state
        }
        SetThreadExecutionState(ES_CONTINUOUS);
        SetPreventing(false);
    }

    private void SetPreventing(bool value)
    {
        try
        {
            if (System.Windows.Application.Current is { } app && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(() => IsPreventing = value);
            else
                IsPreventing = value;
        }
        catch (Exception) { /* shutting down */ }
    }

    private void NudgeMouse()
    {
        // Never disturb an actual drag or selection that is in progress; the next tick will try again.
        if ((GetAsyncKeyState(VkLButton) & 0x8000) != 0 || (GetAsyncKeyState(VkRButton) & 0x8000) != 0 || (GetAsyncKeyState(VkMButton) & 0x8000) != 0)
            return;
        var inputs = new[]
        {
            new INPUT { type = 0, mouse = new MOUSEINPUT { dx = 1, dy = 0, dwFlags = MOUSEEVENTF_MOVE } },
            new INPUT { type = 0, mouse = new MOUSEINPUT { dx = -1, dy = 0, dwFlags = MOUSEEVENTF_MOVE } },
        };
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == inputs.Length)
        {
            Interlocked.Exchange(ref _failedNudges, 0);
            return;
        }
        if (Interlocked.Increment(ref _failedNudges) == 1)
            _log.Warn("stayawake", "Windows ignored the inactivity reset, so a sign-out policy may still sign this PC out.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wake.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        _wake.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
