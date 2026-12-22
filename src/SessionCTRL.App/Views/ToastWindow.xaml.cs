using System.Windows;
using SessionCTRL.App.Services;

namespace SessionCTRL.App.Views;

/// <summary>
/// Non-blocking notifications. A separate owned window so toasts float above the terminal (WebView2) and
/// RDP (ActiveX) surfaces, which would otherwise hide WPF content drawn on top of them.
/// </summary>
public partial class ToastWindow : Window
{
    private readonly Window _owner;
    private readonly NotificationService _notify;

    public ToastWindow(Window owner, NotificationService notify)
    {
        InitializeComponent();
        _owner = owner;
        _notify = notify;
        Owner = owner;
        DataContext = notify;
        List.ItemsSource = notify.Visible;
        notify.Visible.CollectionChanged += (_, _) => UpdateVisibility();
        owner.LocationChanged += (_, _) => Reposition();
        owner.SizeChanged += (_, _) => Reposition();
        owner.StateChanged += (_, _) => UpdateVisibility();
        owner.IsVisibleChanged += (_, _) => UpdateVisibility();
        SizeChanged += (_, _) => Reposition();
    }

    private void UpdateVisibility()
    {
        var show = _notify.Visible.Count > 0 && _owner.IsVisible && _owner.WindowState != WindowState.Minimized;
        if (show && !IsVisible) { Show(); Reposition(); }
        else if (!show && IsVisible) Hide();
    }

    private void Reposition()
    {
        if (!IsVisible) return;
        // Bottom-right of the owner, above its status bar.
        var b = WindowBounds.Get(_owner);
        Left = b.Right - ActualWidth - 12;
        Top = b.Bottom - ActualHeight - 34;
    }
}
