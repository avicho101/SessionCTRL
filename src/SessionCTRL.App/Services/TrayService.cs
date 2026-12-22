using System.Windows;
using SessionCTRL.Infrastructure.Connections;
using Forms = System.Windows.Forms;

namespace SessionCTRL.App.Services;

/// <summary>One entry of the notification-area quick menu built by the app for the tray icon.</summary>
public sealed record TrayMenuEntry(string Text, Action? Invoke = null, bool IsSeparator = false, bool Enabled = true, bool Checked = false, bool Bold = false);

/// <summary>Contents of the notification-area quick menu (active sessions, recent sessions, TFTP, connect/disconnect).</summary>
public sealed record TrayMenuModel(IReadOnlyList<TrayMenuEntry> Items);

/// <summary>Optional notification-area icon (minimize/close to tray) with a quick menu.</summary>
public sealed class TrayService : IDisposable
{
    private Forms.NotifyIcon? _icon;
    private readonly ConnectionRegistry _registry;

    public TrayService(ConnectionRegistry registry)
    {
        _registry = registry;
        _registry.Added += OnRegistryChanged;
        _registry.Removed += OnRegistryChanged;
        _registry.StatusChanged += OnRegistryChanged;
    }

    public event EventHandler? RestoreRequested;
    public event EventHandler? ExitRequested;

    /// <summary>Builds the quick menu each time it opens (active sessions, recent sessions, TFTP, connect to, disconnect all).</summary>
    public Func<TrayMenuModel>? MenuProvider { get; set; }

    public bool IsVisible => _icon?.Visible == true;

    public void Show()
    {
        if (_icon == null)
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Opening += (_, _) => FillMenu(menu);
            _icon = new Forms.NotifyIcon
            {
                Text = "SessionCTRL",
                Icon = LoadTrayIcon(),
                ContextMenuStrip = menu,
            };
            _icon.DoubleClick += (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty);
            // Right-click opens ContextMenuStrip; rebuild it again if it is already open when the icon is shown.
        }
        UpdateText();
        _icon.Visible = true;
    }

    private void FillMenu(Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var model = MenuProvider?.Invoke();
        if (model == null || model.Items.Count == 0)
        {
            menu.Items.Add("Open SessionCTRL", null, (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));
            return;
        }
        foreach (var entry in model.Items)
        {
            if (entry.IsSeparator) { menu.Items.Add(new Forms.ToolStripSeparator()); continue; }
            var item = new Forms.ToolStripMenuItem(entry.Text) { Enabled = entry.Enabled, Checked = entry.Checked };
            if (entry.Bold) item.Font = new System.Drawing.Font(item.Font, System.Drawing.FontStyle.Bold);
            if (entry.Invoke is { } action)
                item.Click += (_, _) => RunOnUi(action);
            menu.Items.Add(item);
        }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void OnRegistryChanged(object? sender, ConnectionHandle handle) => UpdateText();

    private void UpdateText()
    {
        if (_icon == null) return;
        var active = _registry.ActiveCount;
        var text = active > 0 ? $"SessionCTRL — {active} active connection{(active == 1 ? "" : "s")}" : "SessionCTRL";
        RunOnUi(() => { if (_icon != null) _icon.Text = text.Length > 63 ? text[..63] : text; });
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
        _registry.Added -= OnRegistryChanged;
        _registry.Removed -= OnRegistryChanged;
        _registry.StatusChanged -= OnRegistryChanged;
        if (_icon == null) return;
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _icon = null;
    }
}
