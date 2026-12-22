using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SessionCTRL.App.Controls;

/// <summary>Button with a line icon and optional label.</summary>
public class IconButton : Button
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(IconButton));
    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(nameof(IconSize), typeof(double), typeof(IconButton), new PropertyMetadata(16.0));

    public Geometry? Icon { get => (Geometry?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
}

/// <summary>Toggle button with a line icon.</summary>
public class IconToggleButton : ToggleButton
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(IconToggleButton));
    public Geometry? Icon { get => (Geometry?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
}

/// <summary>Stroked 16×16 icon.</summary>
public class IconView : Control
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(IconView));
    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(IconView), new PropertyMetadata(1.35));
    public static readonly DependencyProperty FillIconProperty = DependencyProperty.Register(nameof(FillIcon), typeof(bool), typeof(IconView));

    static IconView()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(IconView), new FrameworkPropertyMetadata(typeof(IconView)));
        FocusableProperty.OverrideMetadata(typeof(IconView), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(IconView), new FrameworkPropertyMetadata(false));
    }

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public bool FillIcon { get => (bool)GetValue(FillIconProperty); set => SetValue(FillIconProperty, value); }
}

/// <summary>Attached helpers: placeholder text, focus on load, selection on focus.</summary>
public static class Ui
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string? v) => o.SetValue(PlaceholderProperty, v);

    public static readonly DependencyProperty FocusOnLoadProperty = DependencyProperty.RegisterAttached(
        "FocusOnLoad", typeof(bool), typeof(Ui), new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement fe && (bool)e.NewValue)
                fe.Loaded += (_, _) => fe.Dispatcher.BeginInvoke(() => { fe.Focus(); Keyboard.Focus(fe); if (fe is TextBox tb) tb.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
        }));

    public static bool GetFocusOnLoad(DependencyObject o) => (bool)o.GetValue(FocusOnLoadProperty);
    public static void SetFocusOnLoad(DependencyObject o, bool v) => o.SetValue(FocusOnLoadProperty, v);

    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(Geometry), typeof(Ui), new FrameworkPropertyMetadata(null));

    public static Geometry? GetIcon(DependencyObject o) => (Geometry?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, Geometry? v) => o.SetValue(IconProperty, v);

    /// <summary>Lets a PasswordBox participate in placeholder display.</summary>
    public static readonly DependencyProperty HasTextProperty = DependencyProperty.RegisterAttached(
        "HasText", typeof(bool), typeof(Ui), new PropertyMetadata(false));

    public static bool GetHasText(DependencyObject o) => (bool)o.GetValue(HasTextProperty);
    public static void SetHasText(DependencyObject o, bool v) => o.SetValue(HasTextProperty, v);

    public static readonly DependencyProperty TrackPasswordProperty = DependencyProperty.RegisterAttached(
        "TrackPassword", typeof(bool), typeof(Ui), new PropertyMetadata(false, (d, e) =>
        {
            if (d is PasswordBox pb && (bool)e.NewValue)
                pb.PasswordChanged += (_, _) => SetHasText(pb, pb.SecurePassword.Length > 0);
        }));

    public static bool GetTrackPassword(DependencyObject o) => (bool)o.GetValue(TrackPasswordProperty);
    public static void SetTrackPassword(DependencyObject o, bool v) => o.SetValue(TrackPasswordProperty, v);
}

/// <summary>
/// Hosts every open tab's view at once (only the selected one visible). A plain ItemsControl exposes its items
/// to UI Automation as opaque data items, hiding the tab content from screen readers; this peer exposes the views.
/// </summary>
public class TabsHost : ItemsControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()
        => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
}
