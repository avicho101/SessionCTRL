using System.ComponentModel;
using System.Windows;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

/// <summary>Opaque owned window covering the main window while SessionCTRL is locked.</summary>
public partial class LockWindow : Window
{
    private readonly MainWindow _owner;
    private readonly MainViewModel _vm;
    private bool _allowClose;
    private bool _busy;

    public LockWindow(MainWindow owner, MainViewModel vm)
    {
        InitializeComponent();
        _owner = owner;
        _vm = vm;
        Owner = owner;
        Track();
        owner.LocationChanged += (_, _) => Track();
        owner.SizeChanged += (_, _) => Track();
        owner.StateChanged += (_, _) => Track();
        Loaded += (_, _) => UnlockButton.Focus();
    }

    private void Track()
    {
        if (_owner.WindowState == WindowState.Minimized) return;
        var b = WindowBounds.Get(_owner);
        Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height;
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        UnlockButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            if (!await _vm.Hub.Lock.UnlockAsync(this))
            {
                var (available, message) = await Services.AppLockService.GetAvailabilityAsync();
                ErrorText.Text = available ? "Verification was cancelled or failed. Try again." : message + " You can exit SessionCTRL instead.";
                ErrorText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            ErrorText.Text = "Windows Hello failed: " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _busy = false;
            UnlockButton.IsEnabled = true;
        }
    }

    private void OnExit(object sender, RoutedEventArgs e) => _owner.ForceExit();

    public void CloseUnlocked()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) e.Cancel = true;
        base.OnClosing(e);
    }
}
