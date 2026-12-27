using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SessionCTRL.App.Services;

/// <summary>A display as Windows reports it. <see cref="Bounds"/> is in physical pixels.</summary>
public sealed record MonitorInfo(int Number, string DeviceName, Int32Rect Bounds, bool IsPrimary, double Scale)
{
    /// <summary>The monitor's work area (the part not covered by the taskbar) in physical pixels.</summary>
    public Int32Rect WorkArea { get; init; }

    public string Label => $"Display {Number}{(IsPrimary ? " (main)" : "")}";
    public string Description => $"{Bounds.Width} × {Bounds.Height}{(Math.Abs(Scale - 1) > 0.01 ? $" at {Scale * 100:0}%" : "")}";
    public override string ToString() => $"{Label} — {Description}";
}

/// <summary>A monitor's full bounds and its work area (the part not covered by the taskbar), in physical pixels.</summary>
public sealed record WorkArea(Int32Rect Monitor, Int32Rect Work, double Scale);

/// <summary>A rectangle a session can go full screen over: one display, or every display combined (extended desktop).</summary>
public sealed record FullScreenArea(Int32Rect Bounds, string Label, string Description, MonitorInfo? Monitor)
{
    public static FullScreenArea ForMonitor(MonitorInfo m) => new(m.Bounds, m.Label, m.Description, m);

    /// <summary>One wide desktop across all connected displays; null when only one display is connected.</summary>
    public static FullScreenArea? AllDisplays()
    {
        var all = Monitors.All();
        if (all.Count < 2) return null;
        var left = all.Min(m => m.Bounds.X);
        var top = all.Min(m => m.Bounds.Y);
        var right = all.Max(m => m.Bounds.X + m.Bounds.Width);
        var bottom = all.Max(m => m.Bounds.Y + m.Bounds.Height);
        var u = new Int32Rect(left, top, right - left, bottom - top);
        return new FullScreenArea(u, "all displays (extended)", $"{u.Width} × {u.Height} across {all.Count} displays", null);
    }
}

/// <summary>Monitor enumeration and exact, DPI-correct window placement (per-monitor DPI aware).</summary>
public static class Monitors
{
    /// <summary>The monitor nearest to a window and its work area, for handling WM_GETMINMAXINFO.</summary>
    public static WorkArea? WorkAreaOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var h = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (h == IntPtr.Zero) return null;
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(h, ref mi)) return null;
        var m = mi.rcMonitor;
        var w = mi.rcWork;
        return new WorkArea(
            new Int32Rect(m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top),
            new Int32Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top),
            ScaleOf(h));
    }

    public static IReadOnlyList<MonitorInfo> All()
    {
        var list = new List<(IntPtr Handle, MONITORINFOEX Info)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi)) list.Add((h, mi));
            return true;
        }, IntPtr.Zero);

        // Number displays the way Windows Settings does where possible (\\.\DISPLAY2 → 2), else left to right.
        var ordered = list.OrderBy(m => m.Info.rcMonitor.Left).ThenBy(m => m.Info.rcMonitor.Top).ToList();
        var result = new List<MonitorInfo>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var (h, mi) = ordered[i];
            var name = mi.szDevice ?? "";
            var digits = new string(name.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
            var number = int.TryParse(digits, out var n) && n > 0 ? n : i + 1;
            var r = mi.rcMonitor;
            var w = mi.rcWork;
            result.Add(new MonitorInfo(number, name, new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (mi.dwFlags & 1) != 0, ScaleOf(h))
            {
                WorkArea = new Int32Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top),
            });
        }
        // Keep numbers unique even if the device names are unusual.
        if (result.Select(m => m.Number).Distinct().Count() != result.Count)
            result = result.Select((m, i) => m with { Number = i + 1 }).ToList();
        return result.OrderBy(m => m.Number).ToList();
    }

    /// <summary>The monitor that contains most of the window.</summary>
    public static MonitorInfo? Of(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return All().FirstOrDefault(m => m.IsPrimary);
        var h = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(h, ref mi)) return null;
        return All().FirstOrDefault(m => m.DeviceName == mi.szDevice) ?? All().FirstOrDefault();
    }

    /// <summary>
    /// Sizes the window to exactly cover the monitor, in physical pixels. Applied twice: moving to a monitor with
    /// a different DPI makes WPF rescale the window once the DPI change arrives.
    /// </summary>
    public static void Cover(Window window, MonitorInfo monitor) => Cover(window, monitor.Bounds);

    /// <summary>Same as <see cref="Cover(Window, MonitorInfo)"/> for any physical-pixel rectangle (e.g. all displays).</summary>
    public static void Cover(Window window, Int32Rect bounds)
    {
        void Apply()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0004 /* NOZORDER */ | 0x0020 /* FRAMECHANGED */ | 0x0010 /* NOACTIVATE */);
        }
        Apply();
        window.Dispatcher.BeginInvoke(Apply, System.Windows.Threading.DispatcherPriority.Loaded);
        window.Dispatcher.BeginInvoke(Apply, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Places a window at a physical-pixel rectangle.</summary>
    public static void Place(Window window, Int32Rect rect)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height, 0x0004 | 0x0010);
    }

    /// <summary>The window's outer rectangle in physical pixels.</summary>
    public static Int32Rect BoundsOf(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return Int32Rect.Empty;
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static (int X, int Y) CursorPosition() => GetCursorPos(out var p) ? (p.X, p.Y) : (int.MinValue, int.MinValue);

    private static double ScaleOf(IntPtr monitor)
    {
        try { return GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var x, out _) == 0 && x > 0 ? x / 96.0 : 1.0; }
        catch (Exception) { return 1.0; }
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
