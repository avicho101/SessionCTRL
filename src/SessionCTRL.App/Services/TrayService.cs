using System.Windows;
using SessionCTRL.Infrastructure.Connections;
using Forms = System.Windows.Forms;

namespace SessionCTRL.App.Services;

/// <summary>Optional notification-area icon (minimize/close to tray).</summary>
public sealed class TrayService : IDisposable
{
    private Forms.NotifyIcon? _icon;
    private readonly ConnectionRegistry _registry;

    public TrayService(ConnectionRegistry registry) { _registry = registry; }

    public event EventHandler? RestoreRequested;
    public event EventHandler? ExitRequested;

    public bool IsVisible => _icon?.Visible == true;

    public void Show()
    {
        if (_icon == null)
        {
            _icon = new Forms.NotifyIcon
            {
                Text = "SessionCTRL",
                Icon = LoadTrayIcon(),
                ContextMenuStrip = new Forms.ContextMenuStrip(),
            };
            _icon.ContextMenuStrip.Items.Add("Open SessionCTRL", null, (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty));
            _icon.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
            _icon.ContextMenuStrip.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));
            _icon.DoubleClick += (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty);
        }
        var active = _registry.ActiveCount;
        _icon.Text = active > 0 ? $"SessionCTRL — {active} active connection{(active == 1 ? "" : "s")}" : "SessionCTRL";
        _icon.Visible = true;
    }

    /// <summary>The small (compact) variant of the app icon, sized for the notification area at the current DPI.</summary>
    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/SessionCTRL;component/Assets/SessionCTRL.ico", UriKind.Absolute));
            if (res != null)
            {
                using var s = res.Stream;
                return new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception) { }
        return Environment.ProcessPath is { } exe ? System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? System.Drawing.SystemIcons.Application : System.Drawing.SystemIcons.Application;
    }

    public void Hide()
    {
        if (_icon != null) _icon.Visible = false;
    }

    public void Notify(string title, string text)
    {
        if (_icon is { Visible: true }) _icon.ShowBalloonTip(3000, title, text, Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        if (_icon == null) return;
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}
