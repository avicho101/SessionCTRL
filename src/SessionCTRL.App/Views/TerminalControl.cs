using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SessionCTRL.App.Controls;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Shell;

namespace SessionCTRL.App.Views;

/// <summary>
/// Hosts xterm.js in WebView2 for one terminal pane. The page is served from the app folder via a
/// virtual host name; navigation anywhere else is blocked. Output is batched to one message per frame.
/// </summary>
public sealed class TerminalControl : Border, ITerminalSurface
{
    private static readonly Regex ShellOwnedGesture = new(@"^(Ctrl|Alt)\+[A-Z]$", RegexOptions.Compiled);

    private WebView2? _web;
    private ITerminalPane? _pane;
    private bool _pageReady;
    private bool _subscribed;
    private readonly object _outGate = new();
    private readonly List<byte[]> _pendingOut = new();
    private int _pendingBytes;
    private readonly DispatcherTimer _flushTimer;
    private TextBlock? _status;
    private int _restarts;
    private bool _clipboardPromptOpen;

    public TerminalControl()
    {
        Focusable = false;
        _flushTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _flushTimer.Tick += (_, _) => Flush();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => Attach(DataContext as ITerminalPane);
        Background = System.Windows.Media.Brushes.Transparent;
        // Local files dropped on an SSH terminal are uploaded over SFTP (handled by the pane's view model).
        AllowDrop = true;
        DragOver += OnFileDragOver;
        DragLeave += OnFileDragLeave;
        Drop += OnFileDrop;
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        var ok = _pane is { CanAcceptDroppedFiles: true } && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        if (ok) _pane!.SetFileDragOver(true);
        e.Handled = true;
    }

    private void OnFileDragLeave(object sender, DragEventArgs e) => _pane?.SetFileDragOver(false);

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        _pane?.SetFileDragOver(false);
        e.Handled = true;
        if (_pane is not { CanAcceptDroppedFiles: true } pane) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) pane.UploadDroppedFiles(files);
    }

    private static Hub Hub => App.Services.GetService(typeof(Hub)) as Hub ?? throw new InvalidOperationException();

    private void Attach(ITerminalPane? pane)
    {
        if (_pane == pane) return;
        Detach();
        _pane = pane;
        if (pane != null) pane.Surface = this;
        if (IsLoaded && pane != null) _ = InitAsync();
    }

    private void Detach()
    {
        if (_pane != null)
        {
            if (_subscribed) _pane.Unsubscribe(OnOutput);
            if (_pane.Surface == this) _pane.Surface = null;
        }
        _subscribed = false;
        _pageReady = false;
        DisposeWeb();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_pane != null && _web == null) _ = InitAsync();
        Hub.Theme.ThemeChanged += OnThemeChanged;
        Hub.Settings.Changed += OnSettingsChanged;
        Hub.Commands.GesturesChanged += OnSettingsChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Hub.Theme.ThemeChanged -= OnThemeChanged;
        Hub.Settings.Changed -= OnSettingsChanged;
        Hub.Commands.GesturesChanged -= OnSettingsChanged;
        var pane = _pane;
        Detach();
        _pane = pane; // keep the association so re-loading (split, detach) restores from the replay buffer
        if (pane != null && pane.Surface == null) pane.Surface = this;
    }

    private void OnThemeChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(ApplyOptions);
    private void OnSettingsChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(ApplyOptions);

    private async Task InitAsync()
    {
        if (TerminalEnvironment.RuntimeVersion == null)
        {
            ShowStatus("The Microsoft Edge WebView2 Runtime is not installed, so terminals cannot be displayed. Install it from Microsoft and restart SessionCTRL.");
            return;
        }
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 15, 17, 23), AllowExternalDrop = false };
        _web = web;
        Child = web;
        try
        {
            var env = await Hub.Terminals.GetAsync();
            await web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or WebView2RuntimeNotFoundException or ArgumentException)
        {
            if (_web != web) return;
            Hub.Log.Error("terminal", "WebView2 failed to start", ex);
            ShowStatus("The terminal view could not start: " + ex.Message);
            return;
        }
        if (_web != web) return; // detached while initializing
        var core = web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.IsSwipeNavigationEnabled = false;
        core.SetVirtualHostNameToFolderMapping(TerminalEnvironment.HostName, Hub.Terminals.AssetsFolder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, a) =>
        {
            if (!a.Uri.StartsWith($"https://{TerminalEnvironment.HostName}/", StringComparison.OrdinalIgnoreCase)) a.Cancel = true;
        };
        core.NewWindowRequested += (_, a) => { a.Handled = true; OpenLink(a.Uri); };
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += OnProcessFailed;
        core.Navigate(Hub.Terminals.StartUrl);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Hub.Log.Warn("terminal", $"Terminal view process failed: {e.ProcessFailedKind}");
        Dispatcher.BeginInvoke(async () =>
        {
            var pane = _pane;
            Detach();
            _pane = pane;
            if (pane == null) return;
            if (++_restarts > 3) { ShowStatus("The terminal view stopped repeatedly. Close and reopen the tab."); return; }
            pane.Surface = this;
            await InitAsync();
        });
    }

    private void ShowStatus(string text)
    {
        _status = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted") };
        Child = _status;
    }

    private void DisposeWeb()
    {
        _flushTimer.Stop();
        lock (_outGate) { _pendingOut.Clear(); _pendingBytes = 0; }
        var web = _web;
        _web = null;
        Child = null;
        if (web != null)
        {
            try { web.Dispose(); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------- messages

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch (JsonException) { return; }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("t", out var t)) return;
        var pane = _pane;
        switch (t.GetString())
        {
            case "loaded":
                Post(new { t = "init", opts = BuildOptions() });
                break;
            case "ready":
                _pageReady = true;
                if (pane != null)
                {
                    if (!_subscribed)
                    {
                        var snapshot = pane.Subscribe(OnOutput);
                        _subscribed = true;
                        if (snapshot.Length > 0) Post(new { t = "out", d = Convert.ToBase64String(snapshot) });
                    }
                    if (m.TryGetProperty("cols", out var c) && m.TryGetProperty("rows", out var r)) pane.Resize((uint)c.GetInt32(), (uint)r.GetInt32());
                    if (pane.ShouldFocus) FocusTerminal();
                }
                break;
            case "in":
                if (pane != null && m.TryGetProperty("d", out var d) && d.GetString() is { } text) pane.Input(text);
                break;
            case "bin":
                if (pane != null && m.TryGetProperty("d", out var b) && b.GetString() is { } b64)
                {
                    try { pane.InputBinary(Convert.FromBase64String(b64)); } catch (FormatException) { }
                }
                break;
            case "resize":
                if (pane != null && m.TryGetProperty("cols", out var cols) && m.TryGetProperty("rows", out var rows))
                    pane.Resize((uint)Math.Clamp(cols.GetInt32(), 2, 1000), (uint)Math.Clamp(rows.GetInt32(), 1, 500));
                break;
            case "title":
                if (pane != null && m.TryGetProperty("d", out var title)) pane.RemoteTitle = title.GetString();
                break;
            case "copy":
                if (m.TryGetProperty("d", out var sel) && sel.GetString() is { Length: > 0 } selection)
                {
                    try { Clipboard.SetText(selection); } catch (COMException) { Hub.Notify.Warning("The clipboard is busy", "Copy again."); }
                }
                break;
            case "paste":
                pane?.RequestPaste();
                break;
            case "key":
                if (m.TryGetProperty("g", out var g) && g.GetString() is { } gesture) Hub.Commands.TryExecute(gesture);
                break;
            case "focus":
                pane?.Focused();
                break;
            case "link":
                if (m.TryGetProperty("url", out var url) && url.GetString() is { } u) OpenLink(u);
                break;
            case "cwd":
                if (pane is TerminalPaneViewModel ssh && m.TryGetProperty("d", out var cwd))
                    ssh.CurrentDirectory = Osc7.ParseDirectory(cwd.GetString());
                break;
            case "osc52":
                if (m.TryGetProperty("d", out var osc52)) HandleOsc52(pane, osc52.GetString() ?? "");
                break;
            case "menu":
                if (pane != null)
                    ShowTerminalMenu(pane,
                        m.TryGetProperty("selection", out var hasSel) && hasSel.ValueKind == JsonValueKind.True,
                        m.TryGetProperty("scrollback", out var hasScroll) && hasScroll.ValueKind == JsonValueKind.True,
                        m.TryGetProperty("content", out var hasContent) && hasContent.ValueKind == JsonValueKind.True);
                break;
            case "dump":
                if (m.TryGetProperty("id", out var id) && id.GetString() is { } key && _dumps.Remove(key, out var tcs))
                    tcs.TrySetResult(m.TryGetProperty("d", out var dump) ? dump.GetString() ?? "" : "");
                break;
            case "bell":
                pane?.Bell();
                break;
        }
    }

    private void OpenLink(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            Hub.Notify.Warning("Link blocked", "Only http and https links can be opened from the terminal.");
            return;
        }
        Hub.Fire(async () =>
        {
            var result = await Hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "Open link?",
                Message = u.ToString(),
                Detail = "The link comes from text shown in the terminal. Check the address before opening it. Choose SessionCTRL's built-in browser or your default external browser.",
                PrimaryText = "Open in SessionCTRL browser",
                SecondaryText = "Open in default browser",
                CancelText = "Cancel",
            });
            if (result == null) return;
            if (result.Secondary)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true });
                return;
            }
            if (result.Confirmed)
            {
                if (App.Services.GetService(typeof(MainViewModel)) is MainViewModel main) main.OpenBrowserTab(u.ToString());
                else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true });
            }
        }, "Could not open the link");
    }

    // ------------------------------------------------------------- OSC 52 clipboard policy

    private void HandleOsc52(ITerminalPane? pane, string data)
    {
        var request = Osc52Protocol.Parse(data);
        if (request.Kind == ClipboardRequestKind.TooLarge)
        {
            Hub.Notify.Warning("Remote clipboard request blocked", $"A remote program tried to copy more than {Osc52Protocol.MaxTextBytes / 1024} KB to the clipboard.");
            return;
        }
        var policy = pane?.TerminalSession is { } session
            ? Hub.Settings.Resolve(session).Osc52Clipboard ?? Osc52Policy.Ask
            : Hub.Settings.Current.ConnectionDefaults.Osc52Clipboard ?? Osc52Policy.Ask;
        var decision = Osc52PolicyRules.Decide(policy, request);
        if (decision == Osc52Decision.Ignore) return;
        if (decision == Osc52Decision.Allow)
        {
            if (TrySetClipboard(request.Text)) Hub.Notify.Success("Clipboard updated", "A remote program copied text to your clipboard (OSC 52).");
            return;
        }
        if (_clipboardPromptOpen) return;
        _clipboardPromptOpen = true;
        Hub.Fire(async () =>
        {
            try
            {
                var source = pane?.TerminalSession?.Name ?? "A remote program";
                var normalized = request.Text.Replace("\r\n", "\n").Replace('\r', '\n');
                var lines = normalized.Split('\n');
                var items = lines.Take(6).Select(l => l.Length > 140 ? l[..140] + "…" : l).ToList();
                if (lines.Length > 6) items.Add($"… and {lines.Length - 6} more line(s)");
                var result = await Hub.Dialogs.ShowAsync(new ConfirmDialog
                {
                    Title = "Copy remote text to your clipboard?",
                    Message = $"“{source}” sent an OSC 52 request to replace your clipboard with the text below.",
                    Detail = "Only allow this if you trust what is running on the remote side. Change the policy in Settings › Terminal › Remote clipboard (OSC 52).",
                    Items = items,
                    PrimaryText = "Copy to clipboard",
                    CancelText = "Cancel",
                });
                if (result?.Confirmed == true && TrySetClipboard(request.Text))
                    Hub.Notify.Success("Clipboard updated", "Remote text was copied to your clipboard.");
            }
            finally { _clipboardPromptOpen = false; }
        }, "Remote clipboard request failed");
    }

    private bool TrySetClipboard(string text)
    {
        try { Clipboard.SetText(text ?? ""); return true; }
        catch (COMException)
        {
            Hub.Notify.Warning("The clipboard is busy", "The text could not be copied. Try again.");
            return false;
        }
    }

    // ------------------------------------------------------------- terminal context menu

    private static Geometry? MenuIcon(string key) => Application.Current?.TryFindResource(key) as Geometry;

    private static MenuItem BuildMenuItem(ContextMenu menu, string header, string iconKey, string gesture, bool enabled, string? disabledReason, Action action)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
        if (MenuIcon(iconKey) is { } icon) Ui.SetIcon(item, icon);
        AutomationProperties.SetName(item, enabled
            ? (gesture.Length > 0 ? $"{header} ({gesture})" : header)
            : $"{header} — unavailable: {disabledReason ?? "not available"}");
        if (!string.IsNullOrEmpty(disabledReason)) item.ToolTip = disabledReason;
        item.Click += (_, _) =>
        {
            menu.Tag = true;
            try { action(); }
            catch (Exception ex) { Hub.Log.Error("terminal", "Context menu action failed", ex); }
        };
        menu.Items.Add(item);
        return item;
    }

    private void ShowTerminalMenu(ITerminalPane pane, bool hasSelection, bool hasScrollback, bool hasContent)
    {
        if (_web == null) return;
        var ssh = pane as TerminalPaneViewModel;
        if (ssh != null) ssh.Tab.ActivePane = ssh;
        var canPaste = false;
        try { canPaste = Clipboard.ContainsText() && Clipboard.GetText().Length > 0; }
        catch (COMException) { }

        var menu = new ContextMenu { PlacementTarget = _web, Placement = PlacementMode.MousePoint };
        menu.Closed += (_, _) => { if (menu.Tag is not true) FocusTerminal(); };

        BuildMenuItem(menu, "Copy", "Icon.Copy", "Ctrl+Shift+C", hasSelection, "select text first",
            () => { Post(new { t = "copy" }); FocusTerminal(); });
        BuildMenuItem(menu, "Paste", "Icon.Paste", "Ctrl+Shift+V", canPaste, "the clipboard has no text",
            () => pane.RequestPaste());
        BuildMenuItem(menu, "Select all", "Icon.SelectAll", "Ctrl+Shift+A", hasContent, "the terminal is empty",
            () => { Post(new { t = "selectAll" }); FocusTerminal(); });
        BuildMenuItem(menu, "Find…", "Icon.Search", "Ctrl+Shift+F", true, null,
            () => OpenSearch());
        menu.Items.Add(new Separator());
        BuildMenuItem(menu, "Clear scrollback", "Icon.Erase", "", hasScrollback, "there is no scrollback yet",
            () => { ClearScrollback(); FocusTerminal(); });
        BuildMenuItem(menu, "Reset terminal", "Icon.Refresh", "", true, null,
            () => { ResetTerminal(); FocusTerminal(); });
        menu.Items.Add(new Separator());
        var save = BuildMenuItem(menu, "Save output…", "Icon.Save", "Ctrl+Shift+S", ssh != null, "only available in SSH terminals",
            () => ssh?.Tab.SaveOutputCommand.Execute(null));
        var splitRight = BuildMenuItem(menu, "Split right", "Icon.SplitRight", "Alt+Shift+=", ssh != null, "only available in SSH terminals",
            () => ssh?.Tab.Split(true));
        var splitDown = BuildMenuItem(menu, "Split down", "Icon.SplitDown", "Alt+Shift+-", ssh != null, "only available in SSH terminals",
            () => ssh?.Tab.Split(false));
        if (ssh == null)
        {
            save.Visibility = Visibility.Collapsed;
            splitRight.Visibility = Visibility.Collapsed;
            splitDown.Visibility = Visibility.Collapsed;
        }
        menu.IsOpen = true;
    }

    private void Post(object message)
    {
        var core = _web?.CoreWebView2;
        if (core == null) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    // ------------------------------------------------------------- output batching

    private void OnOutput(byte[] data)
    {
        lock (_outGate)
        {
            _pendingOut.Add(data);
            _pendingBytes += data.Length;
        }
        Dispatcher.BeginInvoke(() => { if (!_flushTimer.IsEnabled) _flushTimer.Start(); });
    }

    private void Flush()
    {
        _flushTimer.Stop();
        if (!_pageReady) return;
        byte[] chunk;
        lock (_outGate)
        {
            if (_pendingBytes == 0) return;
            chunk = new byte[_pendingBytes];
            var o = 0;
            foreach (var p in _pendingOut) { Buffer.BlockCopy(p, 0, chunk, o, p.Length); o += p.Length; }
            _pendingOut.Clear();
            _pendingBytes = 0;
        }
        Post(new { t = "out", d = Convert.ToBase64String(chunk) });
    }

    // ------------------------------------------------------------- options

    private object BuildOptions()
    {
        var hub = Hub;
        var session = _pane?.TerminalSession;
        var r = session != null ? hub.Settings.Resolve(session) : hub.Settings.Current.ConnectionDefaults;
        var scheme = TerminalSchemes.Get(_pane?.TerminalSchemeName ?? r.TerminalScheme, hub.Theme.IsDark);
        var shortcuts = hub.Commands.AllGestures.Where(g => GestureText.IsGlobal(g) && !ShellOwnedGesture.IsMatch(g)).ToArray();
        return new
        {
            fontFamily = r.TerminalFontFamily ?? "Cascadia Mono, Consolas, monospace",
            fontSize = r.TerminalFontSize ?? 13,
            scrollback = r.ScrollbackLines ?? 10000,
            cursorStyle = (r.CursorStyle ?? TerminalCursorStyle.Block) switch { TerminalCursorStyle.Bar => "bar", TerminalCursorStyle.Underline => "underline", _ => "block" },
            theme = scheme.ToXtermTheme(),
            panel = hub.Theme.BrushHex("Brush.SurfaceRaised"),
            border = hub.Theme.BrushHex("Brush.BorderStrong"),
            accent = hub.Theme.BrushHex("Brush.Accent"),
            reduceMotion = hub.Theme.ReduceMotion,
            copyOnSelect = r.CopyOnSelect == true,
            middleClickPaste = hub.Settings.Current.MiddleClickPaste,
            shortcuts,
            screenReader = ScreenReaderActive(),
        };
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);

    private static bool ScreenReaderActive()
    {
        var on = false;
        return SystemParametersInfo(0x0046 /* SPI_GETSCREENREADER */, 0, ref on, 0) && on;
    }

    // ------------------------------------------------------------- ITerminalSurface

    public void FocusTerminal()
    {
        if (_web == null) return;
        _web.Focus();
        Post(new { t = "focus" });
    }

    public void OpenSearch() { _web?.Focus(); Post(new { t = "search" }); }
    public void ClearScreen() => Post(new { t = "clear" });
    public void ClearScrollback() => Post(new { t = "clearScrollback" });
    public void ResetTerminal() => Post(new { t = "reset" });
    public void SelectAll() => Post(new { t = "selectAll" });
    public void CopySelection() => Post(new { t = "copy" });
    public void Paste(string text, bool pressEnter = false) => Post(new { t = "paste", d = text, enter = pressEnter });
    public void ApplyOptions() { if (_pageReady) Post(new { t = "opts", opts = BuildOptions() }); }
    public void ShowZoom(int percent, double fontSize) => Post(new { t = "zoom", percent, fontSize });
    private readonly Dictionary<string, TaskCompletionSource<string?>> _dumps = new();

    /// <summary>The terminal's text (scrollback and screen), or null when the page is not ready.</summary>
    public async Task<string?> GetBufferTextAsync()
    {
        if (!_pageReady || _web?.CoreWebView2 == null) return null;
        var key = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dumps[key] = tcs;
        Post(new { t = "dump", id = key });
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        _dumps.Remove(key);
        return done == tcs.Task ? await tcs.Task : null;
    }

    public void WriteNotice(string text) => Post(new { t = "write", d = "\r\n\x1b[38;5;244m" + text + "\x1b[0m\r\n" });
}
