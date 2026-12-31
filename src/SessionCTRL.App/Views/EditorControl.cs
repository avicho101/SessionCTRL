using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

/// <summary>
/// Hosts the bundled CodeMirror 6 editor page in WebView2 for the Text editor tab. The page is served from the app
/// folder over a virtual host; navigation to anything else and new windows are blocked, and the page talks to the
/// host only through JSON web messages (document text, state snapshots and save/shortcut commands).
/// </summary>
public sealed class EditorControl : Border, IEditorSurface
{
    private const string DefaultFontFamily = "Cascadia Mono, Consolas, \"Courier New\", \"Segoe UI\", Arial, monospace";
    private const string UiFontFamily = "\"Segoe UI Variable Text\", \"Segoe UI\", Arial, sans-serif";

    private WebView2? _web;
    private TextEditorViewModel? _vm;
    private bool _ready;
    private bool _themeSubscribed;
    private TextBlock? _status;
    private readonly Dictionary<string, TaskCompletionSource<string?>> _pendingText = new();

    public EditorControl()
    {
        Focusable = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => Attach(DataContext as TextEditorViewModel);
        Background = System.Windows.Media.Brushes.Transparent;
        // Local files dragged from Explorer open in the editor.
        AllowDrop = true;
        DragOver += OnFileDragOver;
        Drop += OnFileDrop;
    }

    private static Hub Hub => App.Services.GetService(typeof(Hub)) as Hub ?? throw new InvalidOperationException();

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm == null || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        _ = _vm.OpenPathsAsync(files);
    }

    private void Attach(TextEditorViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;
        Detach();
        _vm = vm;
        if (vm == null) return;
        vm.AttachSurface(this);
        if (IsLoaded && _web == null) _ = InitAsync();
    }

    private void Detach()
    {
        _vm?.DetachSurface();
        _ready = false;
        foreach (var tcs in _pendingText.Values) tcs.TrySetResult(null);
        _pendingText.Clear();
        DisposeWeb();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed) { Hub.Theme.ThemeChanged += OnThemeChanged; _themeSubscribed = true; }
        if (_vm != null)
        {
            _vm.AttachSurface(this);
            if (_web == null) _ = InitAsync();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_themeSubscribed) { Hub.Theme.ThemeChanged -= OnThemeChanged; _themeSubscribed = false; }
        var vm = _vm;
        Detach();
        _vm = vm; // keep the association if the tab is re-shown in the same window
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PostTheme);

    private async Task InitAsync()
    {
        if (TerminalEnvironment.RuntimeVersion == null)
        {
            ShowStatus("The Microsoft Edge WebView2 Runtime is required for the built-in text editor. Install it from Microsoft and restart SessionCTRL.");
            return;
        }
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 15, 20, 27), AllowExternalDrop = false };
        _web = web;
        Child = web;
        try
        {
            var env = await Hub.Editors.GetAsync();
            await web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or WebView2RuntimeNotFoundException or ArgumentException or IOException)
        {
            if (_web != web) return;
            Hub.Log.Error("editor", "WebView2 failed to start", ex);
            ShowStatus("The text editor could not start: " + ex.Message);
            return;
        }
        if (_web != web) return; // detached while starting

        var core = web.CoreWebView2;
        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = true; // native Cut/Copy/Paste/Select all on the local editor page (Reload is blocked above)
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = true;
        settings.IsSwipeNavigationEnabled = false;
        core.SetVirtualHostNameToFolderMapping(EditorEnvironment.HostName, Hub.Editors.AssetsFolder, CoreWebView2HostResourceAccessKind.DenyCors);
        var loadedOnce = false;
        core.NavigationStarting += (_, a) =>
        {
            // Only the bundled editor page may load; reloading it would silently drop unsaved edits, so later navigations are blocked.
            if (!a.Uri.StartsWith($"https://{EditorEnvironment.HostName}/", StringComparison.OrdinalIgnoreCase) || loadedOnce) a.Cancel = true;
            else loadedOnce = true;
        };
        core.NewWindowRequested += (_, a) => { a.Handled = true; };
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += OnProcessFailed;
        core.Navigate(Hub.Editors.StartUrl);
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Hub.Log.Warn("editor", $"Editor view process failed: {e.ProcessFailedKind}");
        _ready = false;
        ShowStatus("The editor view stopped unexpectedly. Files already saved are safe; close and reopen the tab to continue (unsaved edits cannot be recovered).");
    }

    private void ShowStatus(string text)
    {
        _status = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24),
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted"),
        };
        Child = _status;
    }

    private void DisposeWeb()
    {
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
        var vm = _vm;
        switch (t.GetString())
        {
            case "ready":
                _ready = true;
                PostTheme();
                vm?.AttachSurface(this);
                break;
            case "state":
                if (vm != null && m.TryGetProperty("id", out var idEl) && idEl.GetString() is { } id)
                {
                    vm.OnDocumentState(id, GetInt(m, "line", 1), GetInt(m, "col", 1), GetInt(m, "lines", 1), GetInt(m, "selected", 0),
                        GetBool(m, "dirty"), GetBool(m, "canUndo"), GetBool(m, "canRedo"));
                }
                break;
            case "command":
                if (vm != null && m.TryGetProperty("name", out var nameEl) && nameEl.GetString() is { } name) vm.OnSurfaceCommand(name);
                break;
            case "text":
                if (m.TryGetProperty("reqId", out var reqEl) && reqEl.GetString() is { } reqId && _pendingText.Remove(reqId, out var tcs))
                {
                    var text = m.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String ? txt.GetString() : null;
                    tcs.TrySetResult(text);
                }
                break;
        }
    }

    private static int GetInt(JsonElement m, string name, int fallback)
        => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

    private static bool GetBool(JsonElement m, string name)
        => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private void Post(object message)
    {
        if (!_ready) return;
        var core = _web?.CoreWebView2;
        if (core == null) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private void PostCommand(string name) => Post(new { t = "cmd", name });

    private void PostTheme()
    {
        var theme = Hub.Theme;
        var bg = theme.BrushHex("Brush.Input");
        var accent = theme.BrushHex("Brush.Accent");
        Post(new
        {
            t = "theme",
            opts = new
            {
                dark = theme.IsDark,
                bg,
                fg = theme.BrushHex("Brush.Text"),
                muted = theme.BrushHex("Brush.TextMuted"),
                border = theme.BrushHex("Brush.Border"),
                gutterBg = bg,
                gutterFg = theme.BrushHex("Brush.TextMuted"),
                // Keep the active-line tint translucent: CodeMirror draws the selection layer behind the text, so an
                // opaque active-line background would hide the selection highlight on the line the user is selecting.
                activeLine = accent + (theme.IsDark ? "1F" : "14"),
                activeGutter = accent + (theme.IsDark ? "33" : "24"),
                inputBg = theme.BrushHex("Brush.Input"),
                panelBg = theme.BrushHex("Brush.Surface"),
                buttonBg = theme.BrushHex("Brush.SurfaceAlt"),
                buttonHover = theme.BrushHex("Brush.Hover"),
                accent = theme.BrushHex("Brush.Accent"),
                accentFg = theme.BrushHex("Brush.AccentText"),
                warning = theme.BrushHex("Brush.Warning"),
                panel = theme.BrushHex("Brush.Surface"),
            },
        });
        if (_web != null)
        {
            try { _web.DefaultBackgroundColor = ParseColor(bg); } catch (Exception) { }
        }
    }

    private static System.Drawing.Color ParseColor(string hex)
    {
        try
        {
            var c = (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex);
            return System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch (FormatException) { return System.Drawing.Color.FromArgb(255, 15, 20, 27); }
    }

    // ------------------------------------------------------------- IEditorSurface

    public bool IsReady => _ready && _web?.CoreWebView2 != null;

    public void CreateDocument(string id, string text, string language)
        => Post(new { t = "docOpen", id, text, language, active = false });

    public void ActivateDocument(string id) => Post(new { t = "docActivate", id });
    public void CloseDocument(string id) => Post(new { t = "docClose", id });
    public void SetDocumentText(string id, string text) => Post(new { t = "setText", id, text });
    public void MarkSaved(string id, string text) => Post(new { t = "markSaved", id, text });
    public void SetLanguage(string id, string language) => Post(new { t = "setLanguage", id, language });

    public void ApplyPreferences(EditorPreferences prefs) => Post(new
    {
        t = "prefs",
        prefs = new
        {
            wrap = prefs.Wrap,
            direction = prefs.Direction,
            fontSize = prefs.FontSize,
            fontFamily = DefaultFontFamily,
            uiFontFamily = UiFontFamily,
            indentMode = prefs.IndentMode,
            indentSize = prefs.IndentSize,
        },
    });

    public void FocusEditor()
    {
        if (!IsReady) return;
        _web!.Focus();
        Post(new { t = "focus" });
    }

    public void Undo() { PostCommand("undo"); }
    public void Redo() { PostCommand("redo"); }
    public void OpenSearch() { PostCommand("find"); }
    public void OpenGoTo() { PostCommand("goto"); }

    public async Task<string?> GetTextAsync(string docId)
    {
        if (!IsReady) return null;
        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingText[reqId] = tcs;
        Post(new { t = "getText", reqId, id = docId });
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        if (done != tcs.Task)
        {
            _pendingText.Remove(reqId);
            return null;
        }
        return await tcs.Task;
    }
}
