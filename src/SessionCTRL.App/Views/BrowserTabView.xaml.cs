using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Browser;

namespace SessionCTRL.App.Views;

/// <summary>
/// Hosts the built-in browser surface in WebView2. The toolbar and placeholder are WPF; only the page itself is
/// Chromium. No host objects or virtual-host mappings are added, and no app command can be invoked from page
/// content. The single page-to-host channel is a narrow, token-checked, same-origin login observer: it can only
/// ask whether to fill a saved login or offer to save the credentials the user just typed (always after a user
/// confirmation). Saved credentials are typed in only on explicit request through <see cref="BrowserCredentialFiller"/>
/// after a strict origin check.
/// </summary>
public partial class BrowserTabView : UserControl, IBrowserSurface
{
    private BrowserTabViewModel? _vm;
    private bool _initStarted;
    private bool _webReady;
    private bool _disposed;
    private string? _pendingUrl;
    private int _restarts;
    private readonly string _captureToken = Guid.NewGuid().ToString("N");

    public BrowserTabView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) => Dispose();
        DataContextChanged += (_, _) => Attach(DataContext as BrowserTabViewModel);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _vm is { IsNewTab: true }) FocusAddress();
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private static Hub Hub => App.Services.GetService(typeof(Hub)) as Hub ?? throw new InvalidOperationException();

    /// <summary>Constant guard injected before page scripts: window.close() does nothing (pages cannot close app tabs/windows).</summary>
    private const string WindowCloseGuardScript = """
(() => {
  try {
    Object.defineProperty(window, 'close', {
      configurable: false,
      enumerable: false,
      writable: false,
      value: function () { }
    });
  } catch (e) { }
})();
""";

    private void Attach(BrowserTabViewModel? vm)
    {
        if (_vm == vm) return;
        if (_vm != null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = vm;
        if (vm == null) return;
        vm.Surface = this;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        // Re-attaching after detach or full screen creates a fresh WebView2 view for the same tab: load the page
        // the tab is on now (not the URL it was originally opened with).
        _pendingUrl ??= vm.IsNewTab ? vm.InitialUrl : (!string.IsNullOrEmpty(vm.CurrentUrl) ? vm.CurrentUrl : vm.InitialUrl);
        UpdateSecurityIcon();
        SyncWebVisibility();
        if (IsLoaded && !_initStarted) _ = InitAsync();
    }

    private void UpdateSecurityIcon()
    {
        var secure = _vm?.IsSecure == true;
        LockIcon.Visibility = secure ? Visibility.Visible : Visibility.Collapsed;
        GlobeIcon.Visibility = secure ? Visibility.Collapsed : Visibility.Visible;
        AddressBox.ToolTip = secure ? "Secure HTTPS connection" : "Not an HTTPS connection";
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        SyncWebVisibility();
        if (!_initStarted) _ = InitAsync();
        if (_vm.IsNewTab) FocusAddress();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserTabViewModel.ShowPlaceholder))
        {
            SyncWebVisibility();
            if (IsVisible && _vm is { IsNewTab: true }) FocusAddress();
        }
        else if (e.PropertyName == nameof(BrowserTabViewModel.IsSecure))
        {
            UpdateSecurityIcon();
        }
    }

    private void SyncWebVisibility()
    {
        var showWeb = _vm is { ShowPlaceholder: false } && !_disposed;
        Web.Visibility = showWeb ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------- WebView2 setup and events

    private async Task InitAsync()
    {
        if (_disposed || _vm == null || _initStarted) return;
        _initStarted = true;
        if (TerminalEnvironment.RuntimeVersion == null)
        {
            _vm.SetWebUnavailable("The Microsoft Edge WebView2 Runtime is needed for the built-in browser. Install it from Microsoft, then reopen this tab.");
            return;
        }
        try
        {
            Web.Visibility = Visibility.Visible;
            var bg = TryFindResource("Brush.Window") as SolidColorBrush;
            if (bg != null) Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.Color.A, bg.Color.R, bg.Color.G, bg.Color.B);
            var env = await Hub.Browsers.GetAsync();
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or WebView2RuntimeNotFoundException or ArgumentException)
        {
            if (_disposed) return;
            Hub.Log.Error("browser", "WebView2 failed to start", ex);
            _vm?.SetWebUnavailable("The built-in browser could not start: " + ex.Message);
            return;
        }
        if (_disposed || _vm == null) return;
        var core = Web.CoreWebView2;
        if (core == null)
        {
            _vm.SetWebUnavailable("The built-in browser could not start. Reopen this tab to try again.");
            return;
        }
        Configure(core);
        try
        {
            // The WPF WebView2 control closes its parent window when a page calls window.close(). Web pages must
            // never be able to close SessionCTRL tabs or windows, so window.close is made a harmless no-op on every
            // document before any page script runs. (No app bridge or data is exposed by this tiny guard.)
            await core.AddScriptToExecuteOnDocumentCreatedAsync(WindowCloseGuardScript);
            // Constant, secret-free observer: reports sign-in forms and the credentials just submitted by the user.
            // The host validates the session token and top-level origin before doing anything with the message.
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserLoginCapture.BuildScript(_captureToken));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        if (_disposed || _vm == null) return;
        _webReady = true;
        var target = _pendingUrl;
        _pendingUrl = null;
        SyncWebVisibility();
        if (!string.IsNullOrEmpty(target) && !BrowserRules.IsBlankUrl(target))
        {
            try { core.Navigate(target); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
            {
                _vm.ReportStatus("That address could not be opened.");
            }
        }
        else
        {
            _vm.OnSourceChanged(core.Source, core.DocumentTitle);
        }
    }

    private void Configure(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        // Never let Edge/Chromium's own password manager or autofill compete with SessionCTRL's explicit fill.
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        // No privileged bridge to the app: no host objects. Page-to-host messages are accepted only by the
        // narrow login observer below (token + live top-level origin checked; user confirmation required to save).
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.IsBuiltInErrorPageEnabled = true;

        core.NavigationStarting += OnNavigationStarting;
        core.SourceChanged += OnSourceChanged;
        core.DocumentTitleChanged += OnDocumentTitleChanged;
        core.HistoryChanged += OnHistoryChanged;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += OnPermissionRequested;
        core.WindowCloseRequested += OnWindowCloseRequested;
        core.ProcessFailed += OnProcessFailed;
        core.WebMessageReceived += OnWebMessageReceived;
    }

    /// <summary>
    /// Handles the only page-to-host messages the browser accepts. Untrusted page data is token-checked, accepted
    /// only from a real http(s) document origin, and can only trigger a user-visible fill offer or save
    /// confirmation for that sender origin. No message can navigate, execute an app action, read a stored
    /// password or save anything by itself.
    /// </summary>
    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (_disposed || _vm == null) return;
            if (!BrowserLoginCapture.TryParseMessage(e.WebMessageAsJson, _captureToken, out var message) || message == null) return;
            var senderUrl = e.Source;
            if (!BrowserLoginCapture.IsHttpOrigin(senderUrl)) return;
            if (message.Kind == BrowserLoginMessageKind.LoginForm)
            {
                _vm.OnLoginFormDetected(senderUrl);
                return;
            }
            var password = message.Password;
            try
            {
                await _vm.HandleSubmittedLoginAsync(senderUrl!, message.Username, password);
            }
            finally
            {
                password = "";
                message = null;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or JsonException)
        {
            // A page navigating or closing while its observer message is being handled is harmless.
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_vm == null) { e.Cancel = true; return; }
        if (!BrowserRules.IsAllowedNavigation(e.Uri, out var scheme))
        {
            e.Cancel = true;
            if (e.IsUserInitiated)
                _vm.ReportStatus("Only http:// and https:// pages can be opened in the built-in browser" + (string.IsNullOrEmpty(scheme) ? "." : $" ({scheme}: links are blocked)."));
            return;
        }
        _vm.OnNavigationStarting(e.Uri);
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        var core = Web.CoreWebView2;
        if (core == null || _vm == null) return;
        _vm.OnSourceChanged(core.Source, core.DocumentTitle);
        UpdateHistory(core);
        SyncWebVisibility();
    }

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        _vm?.OnTitleChanged(Web.CoreWebView2?.DocumentTitle);
    }

    private void OnHistoryChanged(object? sender, object e)
    {
        var core = Web.CoreWebView2;
        if (core != null) UpdateHistory(core);
    }

    private void UpdateHistory(CoreWebView2 core) => _vm?.OnHistoryChanged(core.CanGoBack, core.CanGoForward);

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        var core = Web.CoreWebView2;
        if (core != null) UpdateHistory(core);
        _vm?.OnNavigationCompleted(e.IsSuccess, e.IsSuccess ? null : e.WebErrorStatus.ToString());
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Every pop-up/new-window request is handled by the app (never a Chromium popup with inherited state).
        e.Handled = true;
        if (_vm == null) return;
        if (!BrowserRules.IsAllowedNavigation(e.Uri, out _) || BrowserRules.IsBlankUrl(e.Uri))
        {
            if (e.IsUserInitiated) _vm.ReportStatus("Blocked a pop-up that is not an http:// or https:// page.");
            return;
        }
        if (!e.IsUserInitiated)
        {
            _vm.ReportStatus("Blocked an automatic pop-up. Choose a link yourself to open it in a new browser tab.");
            return;
        }
        _vm.OpenNewTab(e.Uri);
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var vm = _vm;
        if (_disposed || vm == null) { e.Cancel = true; return; }
        var operation = e.DownloadOperation;
        string target;
        try { target = BrowserDownloads.ChooseUniqueFilePath(e.ResultFilePath); }
        catch (Exception)
        {
            // Unusual download folder/permission issue: let WebView2 keep its own safe default path.
            target = e.ResultFilePath ?? "";
        }
        if (!string.IsNullOrWhiteSpace(target)) e.ResultFilePath = target;
        // Handled keeps WebView2's own download chrome out of the tab; the download itself continues normally.
        e.Handled = true;
        var name = "";
        try { name = Path.GetFileName(target); } catch (ArgumentException) { }
        if (string.IsNullOrWhiteSpace(name)) name = "download";
        var folder = "";
        try { folder = Path.GetDirectoryName(target) ?? ""; } catch (ArgumentException) { }
        vm.OnDownloadStarted(name, folder);

        void StateChanged(object? s, object args)
        {
            try
            {
                if (operation.State == CoreWebView2DownloadState.Completed)
                {
                    operation.StateChanged -= StateChanged;
                    var finalPath = string.IsNullOrWhiteSpace(operation.ResultFilePath) ? target : operation.ResultFilePath;
                    var finalName = Path.GetFileName(finalPath);
                    if (string.IsNullOrWhiteSpace(finalName)) finalName = name;
                    Dispatcher.BeginInvoke(() => { if (!_disposed) vm.OnDownloadCompleted(finalName, finalPath); });
                }
                else if (operation.State == CoreWebView2DownloadState.Interrupted)
                {
                    operation.StateChanged -= StateChanged;
                    var reason = DescribeDownloadInterrupt(operation.InterruptReason);
                    var cancelled = operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_disposed) return;
                        if (cancelled) vm.OnDownloadCancelled(name);
                        else vm.OnDownloadFailed(name, reason);
                    });
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        }
        if (operation != null) operation.StateChanged += StateChanged;
    }

    private static string DescribeDownloadInterrupt(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.NetworkFailed => "network error",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "network timeout",
        CoreWebView2DownloadInterruptReason.NetworkDisconnected => "network disconnected",
        CoreWebView2DownloadInterruptReason.NetworkServerDown => "server unavailable",
        CoreWebView2DownloadInterruptReason.NetworkInvalidRequest => "invalid request",
        CoreWebView2DownloadInterruptReason.ServerFailed => "server error",
        CoreWebView2DownloadInterruptReason.ServerNoRange => "server does not support resuming",
        CoreWebView2DownloadInterruptReason.ServerBadContent => "bad server content",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized => "server authorization required",
        CoreWebView2DownloadInterruptReason.ServerCertificateProblem => "server certificate problem",
        CoreWebView2DownloadInterruptReason.ServerForbidden => "server refused the download",
        CoreWebView2DownloadInterruptReason.ServerUnexpectedResponse => "unexpected server response",
        CoreWebView2DownloadInterruptReason.ServerContentLengthMismatch => "incomplete download",
        CoreWebView2DownloadInterruptReason.ServerCrossOriginRedirect => "cross-origin redirect blocked",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "access denied",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "not enough disk space",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "file name too long",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "file too large",
        CoreWebView2DownloadInterruptReason.FileMalicious => "blocked by the security check",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "blocked by policy",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "security check failed",
        CoreWebView2DownloadInterruptReason.FileHashMismatch => "file hash mismatch",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "download process stopped",
        CoreWebView2DownloadInterruptReason.UserShutdown => "browser closed",
        CoreWebView2DownloadInterruptReason.UserPaused => "paused",
        _ => "interrupted",
    };

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        e.State = CoreWebView2PermissionState.Deny;
        _vm?.ReportStatus($"Site permission request blocked ({DescribePermission(e.PermissionKind)}). The built-in browser does not grant camera, microphone, location, notification or clipboard permissions.");
    }

    private static string DescribePermission(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Microphone => "microphone",
        CoreWebView2PermissionKind.Camera => "camera",
        CoreWebView2PermissionKind.Geolocation => "location",
        CoreWebView2PermissionKind.Notifications => "notifications",
        CoreWebView2PermissionKind.ClipboardRead => "clipboard",
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => "MIDI",
        CoreWebView2PermissionKind.WindowManagement => "window management",
        _ => kind.ToString(),
    };

    private void OnWindowCloseRequested(object? sender, object e)
        => _vm?.ReportStatus("The page asked to close itself. Use the tab's close button if you want to close it.");

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Hub.Log.Warn("browser", $"Browser process failed: {e.ProcessFailedKind}");
        if (_vm == null) return;
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _vm.ReportStatus("The page stopped responding. Reloading…");
            try { Web.Reload(); } catch (Exception) { }
            return;
        }
        _vm.ReportStatus("The browser process stopped unexpectedly. Use Reload to try again.");
    }

    // ------------------------------------------------------------- toolbar / address bar

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_vm != null) _vm.GoToAddressCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_vm != null)
            {
                _vm.AddressText = _vm.CurrentUrl;
                if (_vm.IsNewTab) _vm.Focus();
                else FocusPage();
            }
            e.Handled = true;
        }
    }

    private void OnAddressGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus == AddressBox) Dispatcher.BeginInvoke(() => AddressBox.SelectAll(), DispatcherPriority.Input);
    }

    private void OnCredentialButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button || _vm == null || !_vm.CanFillCredentials) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnDismissStatus(object sender, RoutedEventArgs e) => _vm?.ReportStatus(null);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (key == Key.Left && mods == ModifierKeys.Alt) { _vm.BackCommand.Execute(null); e.Handled = true; }
        else if (key == Key.Right && mods == ModifierKeys.Alt) { _vm.ForwardCommand.Execute(null); e.Handled = true; }
        else if (key == Key.F5 || (key == Key.R && mods == ModifierKeys.Control)) { _vm.ReloadCommand.Execute(null); e.Handled = true; }
        else if (key == Key.D && mods == ModifierKeys.Alt) { FocusAddress(); e.Handled = true; }
        else if (key == Key.F6 && mods == ModifierKeys.None) { FocusAddress(); e.Handled = true; }
        else if (key == Key.T && mods == ModifierKeys.Control) { _vm.NewTabCommand.Execute(null); e.Handled = true; }
    }

    // ------------------------------------------------------------- IBrowserSurface

    public string? CurrentUrl => !string.IsNullOrEmpty(_vm?.CurrentUrl) ? _vm!.CurrentUrl : Web.CoreWebView2?.Source;
    public bool CanGoBack => Web.CoreWebView2?.CanGoBack == true;
    public bool CanGoForward => Web.CoreWebView2?.CanGoForward == true;

    public Task NavigateAsync(string url)
    {
        if (_disposed) return Task.CompletedTask;
        _pendingUrl = null;
        if (!_webReady || Web.CoreWebView2 == null)
        {
            _pendingUrl = url;
            if (IsLoaded && !_initStarted) _ = InitAsync();
            return Task.CompletedTask;
        }
        try { Web.CoreWebView2.Navigate(url); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            _vm?.ReportStatus("That address could not be opened.");
        }
        return Task.CompletedTask;
    }

    public async Task<CredentialFillOutcome> FillCredentialAsync(string credentialUrl, string? username, string? password)
    {
        var core = Web.CoreWebView2;
        if (_disposed || !_webReady || core == null)
            return CredentialFillOutcome.Mismatch("The browser surface is not ready yet.");
        return await BrowserCredentialFiller.FillAsync(core, credentialUrl, username, password);
    }

    public void GoBack()
    {
        var core = Web.CoreWebView2;
        if (core?.CanGoBack == true) core.GoBack();
    }

    public void GoForward()
    {
        var core = Web.CoreWebView2;
        if (core?.CanGoForward == true) core.GoForward();
    }

    public void Reload()
    {
        if (_disposed) return;
        if (_webReady && Web.CoreWebView2 != null)
        {
            try { Web.CoreWebView2.Reload(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { _ = ReinitializeAsync(); }
        }
        else
        {
            _ = ReinitializeAsync();
        }
    }

    private async Task ReinitializeAsync()
    {
        if (_disposed || ++_restarts > 3) return;
        _initStarted = false;
        _webReady = false;
        try
        {
            if (Web.CoreWebView2 != null) Web.Dispose();
        }
        catch (Exception) { }
        if (IsLoaded) await InitAsync();
    }

    public void Stop() => Web.CoreWebView2?.Stop();

    public void FocusPage()
    {
        if (Web.Visibility == Visibility.Visible) Web.Focus();
    }

    public void FocusAddress() => Dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }, DispatcherPriority.Input);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _webReady = false;
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            if (ReferenceEquals(_vm.Surface, this)) _vm.Surface = null;
        }
        try { Web.Dispose(); } catch (Exception) { }
    }
}
