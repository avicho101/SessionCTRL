using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SessionCTRL.App.Views;

/// <summary>Screen bounds of a window in device-independent units (reliable when maximized or on mixed-DPI setups).</summary>
internal static class WindowBounds
{
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    public static Rect Get(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
        var dpi = VisualTreeHelper.GetDpi(w);
        var rect = new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY, (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
        if (w.WindowState == WindowState.Maximized)
        {
            // Maximized chrome-less windows overhang the monitor by the resize border.
            rect.Inflate(-7, -7);
        }
        return rect;
    }
}
