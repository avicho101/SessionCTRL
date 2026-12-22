using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Threading;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class RdpTabView : UserControl
{
    private readonly DispatcherTimer _resizeTimer;
    private RdpTabViewModel? _vm;
    private int _generation;

    public RdpTabView()
    {
        InitializeComponent();
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); PushSize(); };
        DataContextChanged += (_, _) => AttachVm();
        Loaded += (_, _) => { _generation++; AttachVm(); AttachHost(); };
        Unloaded += (_, _) => { _generation++; if (_vm != null) _vm.SurfaceReset -= OnSurfaceReset; };
        // The desktop area (the slot itself is collapsed while the status card shows, so measure its parent).
        DesktopArea.SizeChanged += (_, _) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
    }

    private void AttachVm()
    {
        if (_vm != null) _vm.SurfaceReset -= OnSurfaceReset;
        _vm = DataContext as RdpTabViewModel;
        if (IsLoaded && _vm != null) _vm.SurfaceReset += OnSurfaceReset;
    }

    private void OnSurfaceReset(object? sender, EventArgs e)
    {
        // Ignore a reset scheduled just before this view was unloaded (e.g. the tab docked back into the main
        // window); the view that loads next creates its own host.
        var generation = _generation;
        Dispatcher.BeginInvoke(() =>
        {
            if (generation == _generation && IsLoaded) AttachHost();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Creates or moves the native host (with the live ActiveX control) into this view's slot.</summary>
    private void AttachHost()
    {
        if (_vm == null || !IsLoaded) return;
        var host = _vm.SurfaceHost;
        if (host == null)
        {
            var control = _vm.Controller.CreateHostControl();
            if (control == null) return;
            host = new WindowsFormsHost { Background = Brushes.Black, Child = control };
            _vm.SurfaceHost = host;
        }
        // Detach, reattach and full screen re-create this view in another window. The host (and with it the
        // live ActiveX control) moves here: WPF parks a host's native window while it is out of the tree
        // instead of destroying it, so the remote session keeps running.
        if (!ReferenceEquals(host.Parent, HostSlot))
        {
            if (host.Parent is Border old) old.Child = null;
            HostSlot.Child = host;
        }
        PushSize();
        if (!_vm.ViewReady) Dispatcher.BeginInvoke(() => _vm?.OnViewReady(), DispatcherPriority.ApplicationIdle);
    }

    private void PushSize()
    {
        if (_vm == null || DesktopArea.ActualWidth < 1) return;
        // The area's real size in physical pixels: in full screen this is exactly the monitor's resolution.
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Round(Math.Max(DesktopArea.ActualWidth, 640) * dpi.DpiScaleX);
        var h = (int)Math.Round(Math.Max(DesktopArea.ActualHeight, 480) * dpi.DpiScaleY);
        _vm.OnViewResized(w, h, dpi.DpiScaleX);
    }

    private void OnFullScreenMenu(object sender, ContextMenuEventArgs e)
    {
        if (_vm != null) DisplayMenus.Fill(sender, e, m => _vm.FullScreenCommand.Execute(m), () => _vm.FullScreenAllDisplaysCommand.Execute(null));
    }

    private void OnSendKeysClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void OnSendKeyItem(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string preset })
        {
            var vm = _vm;
            // Let the menu close first so keyboard focus can move back to the remote desktop before the keys are sent.
            Dispatcher.BeginInvoke(() => vm?.SendRemoteKeys(preset), DispatcherPriority.Background);
        }
        e.Handled = true;
    }
}
