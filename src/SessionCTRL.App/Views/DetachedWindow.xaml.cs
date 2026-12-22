using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Models;

namespace SessionCTRL.App.Views;

/// <summary>
/// A session tab detached into its own top-level window (any session type, like a detached tab in other session
/// managers). The same window also provides SessionCTRL's session full screen: borderless, exactly covering one
/// monitor in physical pixels, with an auto-hiding bar at the top edge.
/// </summary>
public partial class DetachedWindow : Window
{
    private readonly MainViewModel _main;
    private readonly TabViewModel _tab;
    private readonly int? _returnIndex;
    private bool _force;
    private bool _closing;
    private FullScreenBar? _bar;
    private Int32Rect _boundsBeforeFullScreen = Int32Rect.Empty;
    private Rect _placementBeforeFullScreen = Rect.Empty;
    private Point _headerDragStart;
    private bool _headerDragCandidate;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private FullScreenArea? _pendingArea;
    private DateTime _shownUtc;

    /// <param name="returnIndex">When set, the window exists only for full screen: leaving full screen puts the tab back at this index.</param>
    public DetachedWindow(MainViewModel main, TabViewModel tab, int? returnIndex = null)
    {
        InitializeComponent();
        _main = main;
        _tab = tab;
        _returnIndex = returnIndex;
        DataContext = tab;
        tab.IsSelected = true;
        Owner = null; // independent: own taskbar button, free placement on any monitor
        Loaded += (_, _) => { _shownUtc = DateTime.UtcNow; tab.Focus(); };
        Activated += (_, _) => tab.Focus();
        tab.FullScreenToggleRequested += OnTabFullScreenToggle;
        tab.MinimizeRequested += OnTabMinimize;
        SourceInitialized += (_, _) => { if (_pendingArea is { } a) { _pendingArea = null; ApplyFullScreen(a); } };
        Closed += (_, _) =>
        {
            tab.FullScreenToggleRequested -= OnTabFullScreenToggle;
            tab.MinimizeRequested -= OnTabMinimize;
            _bar?.Close();
        };
    }

    public TabViewModel Tab => _tab;
    public bool IsFullScreen => _tab.IsSessionFullScreen;

    private void OnTabFullScreenToggle(object? sender, bool on)
    {
        if (on && !IsFullScreen) EnterFullScreen(Monitors.Of(this) is { } m ? FullScreenArea.ForMonitor(m) : null);
        else if (!on && IsFullScreen) ExitFullScreen();
    }

    private void OnTabMinimize(object? sender, EventArgs e)
    {
        // The Remote Desktop control asks its container to minimize when it is re-parented into this window
        // while detaching or entering full screen. Ignore requests during the first moments after the window
        // appears, and only honour real requests aimed at an active window.
        if (!IsLoaded || !IsActive || (DateTime.UtcNow - _shownUtc).TotalMilliseconds < 1500) return;
        if (WindowState != WindowState.Minimized) WindowState = WindowState.Minimized;
    }

    /// <summary>The window's current position/size for workspace persistence (works in full screen too).</summary>
    public DetachedWindowState CapturePlacement()
    {
        var b = IsFullScreen ? _placementBeforeFullScreen
            : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        if (b.IsEmpty || !double.IsFinite(b.Left) || !double.IsFinite(b.Top) || !double.IsFinite(b.Width) || !double.IsFinite(b.Height) || b.Width < 100 || b.Height < 100)
            b = new Rect(double.NaN, double.NaN, Math.Max(MinWidth, 1000), Math.Max(MinHeight, 660));
        return new DetachedWindowState
        {
            Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height,
            Maximized = !IsFullScreen && WindowState == WindowState.Maximized,
        };
    }

    // ------------------------------------------------------------------ drag back to reattach

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _headerDragCandidate = !IsFullScreen && FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(e.OriginalSource as DependencyObject) == null;
        _headerDragStart = e.GetPosition(this);
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_headerDragCandidate || IsFullScreen || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _headerDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _headerDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _headerDragCandidate = false;
        DragDrop.DoDragDrop(Header, new DataObject("SessionCTRL.DetachedTab", _tab), DragDropEffects.Move);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    // ------------------------------------------------------------------ full screen

    /// <summary>Covers <paramref name="area"/> (null: the monitor that shows the window now).</summary>
    public void EnterFullScreen(FullScreenArea? area)
    {
        area ??= Monitors.Of(this) is { } m ? FullScreenArea.ForMonitor(m) : null;
        if (area == null) return;
        if (!IsLoaded && PresentationSource.FromVisual(this) == null)
        {
            // Not shown yet: start borderless so the window never flashes at its normal size.
            _pendingArea = area;
            Header.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            return;
        }
        ApplyFullScreen(area);
    }

    private void ApplyFullScreen(FullScreenArea area)
    {
        if (!IsFullScreen)
        {
            _stateBeforeFullScreen = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _placementBeforeFullScreen = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowState = WindowState.Normal;
            _boundsBeforeFullScreen = _returnIndex == null ? Monitors.BoundsOf(this) : Int32Rect.Empty;
        }
        Header.Visibility = Visibility.Collapsed;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal;
        Monitors.Cover(this, area.Bounds);
        _tab.IsMultiMonitorFullScreen = area.Monitor == null;
        _tab.IsSessionFullScreen = true;
        Activate();
        _bar ??= new FullScreenBar(this, _tab.Title);
        _bar.Attach(area);
        _main.Notify.Info($"{_tab.Title} is full screen · {area.Label}", "Move the pointer to the top edge of the screen for the full screen bar. F11 or Ctrl+Alt+Break also leaves it.");
    }

    public void ExitFullScreen()
    {
        if (!IsFullScreen) return;
        _bar?.Detach();
        _tab.IsSessionFullScreen = false;
        _tab.IsMultiMonitorFullScreen = false;
        if (_returnIndex is { } index)
        {
            _main.DockBack(_tab, index); // the main window closes this window
            return;
        }
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        Header.Visibility = Visibility.Visible;
        if (!_boundsBeforeFullScreen.IsEmpty) Monitors.Place(this, _boundsBeforeFullScreen);
        WindowState = _stateBeforeFullScreen;
        Activate();
    }

    public void MoveFullScreen(FullScreenArea area) => ApplyFullScreen(area);

    private void OnFullScreenButton(object sender, RoutedEventArgs e) => EnterFullScreen(null);

    private void OnFullScreenMenu(object sender, RoutedEventArgs e)
    {
        var menu = BuildDisplayMenu(a => EnterFullScreen(a));
        menu.PlacementTarget = DisplayMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>A menu with one entry per display, plus "All displays (extended)" when two or more are connected.</summary>
    public static ContextMenu BuildDisplayMenu(Action<FullScreenArea> pick, FullScreenArea? current = null)
    {
        var menu = new ContextMenu();
        foreach (var m in Monitors.All())
        {
            var area = FullScreenArea.ForMonitor(m);
            var item = new MenuItem { Header = $"Full screen on {m.Label}", InputGestureText = m.Description, IsChecked = current != null && current.Bounds == area.Bounds };
            item.Click += (_, _) => pick(area);
            menu.Items.Add(item);
        }
        if (FullScreenArea.AllDisplays() is { } all)
        {
            menu.Items.Add(new Separator());
            var item = new MenuItem { Header = "All displays (extended)", InputGestureText = all.Description, IsChecked = current != null && current.Bounds == all.Bounds };
            item.Click += (_, _) => pick(all);
            menu.Items.Add(item);
        }
        return menu;
    }

    // ------------------------------------------------------------------ dock back / close

    private void OnDockBack(object sender, RoutedEventArgs e)
    {
        if (IsFullScreen) { _tab.IsSessionFullScreen = false; _tab.IsMultiMonitorFullScreen = false; }
        _main.DockBack(_tab);
    }

    public void CloseWithoutPrompt()
    {
        _force = true;
        Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F4 && Keyboard.Modifiers == ModifierKeys.Control) { Close(); e.Handled = true; }
        else if (key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None) { if (IsFullScreen) ExitFullScreen(); else EnterFullScreen(null); e.Handled = true; }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_force) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        try
        {
            if (await _main.CloseDetachedAsync(_tab)) { _force = true; Close(); }
        }
        finally { _closing = false; }
    }
}
