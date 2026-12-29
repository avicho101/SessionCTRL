using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SessionCTRL.App.Services;

namespace SessionCTRL.App.Views;

/// <summary>
/// The bar shown at the top edge of a full screen session. It is a separate top-most window because native
/// surfaces (Remote Desktop, the terminal) cannot be overlapped by WPF content. It appears when the pointer
/// touches the top edge of that monitor and hides again shortly after the pointer leaves it, unless pinned.
/// </summary>
public partial class FullScreenBar : Window
{
    private readonly DetachedWindow _owner;
    private readonly DispatcherTimer _poll;
    private FullScreenArea? _area;
    private MonitorInfo? _anchor;
    private DateTime _hideAfter = DateTime.MinValue;
    private bool _pinned;

    public FullScreenBar(DetachedWindow owner, string title)
    {
        InitializeComponent();
        _owner = owner;
        Owner = owner;
        TitleText.Text = title;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _poll.Tick += (_, _) => Poll();
        SizeChanged += (_, _) => Position();
    }

    public void Attach(FullScreenArea area)
    {
        _area = area;
        _anchor = AnchorFor(area);
        DisplayText.Text = $"{char.ToUpperInvariant(area.Label[0])}{area.Label[1..]} · {area.Description}";
        DisplayButton.Visibility = Monitors.All().Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _hideAfter = DateTime.UtcNow.AddSeconds(3); // show briefly so people learn where it is
        Reveal();
        _poll.Start();
    }

    public void Detach()
    {
        _poll.Stop();
        Hide();
    }

    private void Reveal()
    {
        if (!IsVisible) Show();
        Position();
    }

    private static MonitorInfo? AnchorFor(FullScreenArea area)
    {
        if (area.Monitor != null) return area.Monitor;
        var all = Monitors.All();
        return all.FirstOrDefault(m => m.IsPrimary && Intersects(m.Bounds, area.Bounds))
               ?? all.FirstOrDefault(m => Intersects(m.Bounds, area.Bounds))
               ?? all.FirstOrDefault();
    }

    private void Position()
    {
        if (_area is not { } area || !IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        var h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        // Centre the bar on ONE display (the one whose top edge the pointer touched, or for an all-displays
        // session the primary display inside the spanned area) so it never straddles the seam between two monitors.
        var anchor = _anchor ?? AnchorFor(area);
        if (anchor == null) return;
        var ab = anchor.Bounds;
        var left = ab.X + Math.Max(0, (ab.Width - w) / 2);
        Monitors.Place(this, new Int32Rect(left, ab.Y, w, h));
    }

    private static bool Intersects(Int32Rect a, Int32Rect b)
        => a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;

    private void Poll()
    {
        if (_area is not { } a) return;
        if (!_owner.IsVisible || _owner.WindowState == WindowState.Minimized) { if (IsVisible) Hide(); return; }
        var (x, y) = Monitors.CursorPosition();
        // Detect the top edge of EVERY display covered by this full screen area, not just the top of the
        // combined bounding box: on a multi-monitor extended session the second display can have a different
        // top offset, and moving the pointer to its top edge must reveal the bar too.
        MonitorInfo? topEdgeMonitor = null;
        foreach (var m in Monitors.All())
        {
            if (!Intersects(m.Bounds, a.Bounds)) continue;
            var mb = m.Bounds;
            if (x >= mb.X && x < mb.X + mb.Width && y >= mb.Y && y <= mb.Y + 2)
            {
                topEdgeMonitor = m;
                break;
            }
        }
        var bar = IsVisible ? Monitors.BoundsOf(this) : Int32Rect.Empty;
        var overBar = !bar.IsEmpty && x >= bar.X - 12 && x <= bar.X + bar.Width + 12 && y >= bar.Y && y <= bar.Y + bar.Height + 24;
        if (topEdgeMonitor != null && _anchor?.DeviceName != topEdgeMonitor.DeviceName)
        {
            _anchor = topEdgeMonitor;
            if (IsVisible) Position();
        }
        if (_pinned || topEdgeMonitor != null || overBar)
        {
            _hideAfter = DateTime.UtcNow.AddMilliseconds(900);
            if (!IsVisible) Reveal();
        }
        else if (IsVisible && DateTime.UtcNow > _hideAfter && !IsKeyboardFocusWithin && DisplayButton.ContextMenu?.IsOpen != true)
        {
            Hide();
        }
    }

    private void OnPinChanged(object sender, RoutedEventArgs e) => _pinned = PinButton.IsChecked == true;

    private void OnMinimize(object sender, RoutedEventArgs e) => _owner.WindowState = WindowState.Minimized;

    private void OnExit(object sender, RoutedEventArgs e) => _owner.ExitFullScreen();

    private void OnDisplays(object sender, RoutedEventArgs e)
    {
        var menu = DetachedWindow.BuildDisplayMenu(a => _owner.MoveFullScreen(a), _area);
        menu.PlacementTarget = DisplayButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        DisplayButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _poll.Stop();
        base.OnClosed(e);
    }
}
