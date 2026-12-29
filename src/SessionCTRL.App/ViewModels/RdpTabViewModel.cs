using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Rdp;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;

namespace SessionCTRL.App.ViewModels;

/// <summary>An embedded Remote Desktop tab.</summary>
public sealed partial class RdpTabViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private CancellationTokenSource? _cts;
    private bool _pendingConnect;

    public RdpTabViewModel(MainViewModel main, Hub hub, Session session)
    {
        _main = main;
        _hub = hub;
        SessionModel = session;
        Title = session.Name;
        Subtitle = session.Host;
        Controller = new RdpSessionController(session, hub);
        Controller.StatusChanged += (_, s) => Hub.OnUi(() => OnStatus(s));
        Controller.FullScreenRequested += (_, on) => Hub.OnUi(() => RequestFullScreen(on));
        Controller.MinimizeRequested += (_, _) => Hub.OnUi(RequestMinimize);
        Controller.HostDiscarded += (_, _) => Hub.OnUi(ResetSurface);
        Status = Controller.Status;
        hub.Registry.Register(Controller);
        var resolved = hub.Settings.Resolve(session);
        UsesExternalClient = resolved.RdpMultiMonitor == true;
        EmbeddingAvailable = RdpSessionController.IsEmbeddingAvailable;
    }

    public Session SessionModel { get; private set; }
    public override Session? Session => SessionModel;
    public RdpSessionController Controller { get; }
    public override string IconKey => "Icon.Desktop";
    public override string? WorkspaceKind => "rdp";
    public override bool IsConnectionTab => true;
    public override TabCategory Category => TabCategory.Rdp;

    public bool EmbeddingAvailable { get; }
    [ObservableProperty] private bool _usesExternalClient;
    [ObservableProperty] private bool _openedExternally;
    [ObservableProperty] private bool _showDesktop;

    public bool CanReconnect => Status is null || Status.State is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Idle;
    public bool IsBusy => Status?.State is ConnectionState.Connecting or ConnectionState.Reconnecting;
    public bool ShowOverlay => !ShowDesktop;
    public string? FailureSuggestion => Status?.Suggestion;
    public bool IsCertificateProblem => Status?.Failure == FailureKind.Certificate;

    /// <summary>The native host of the Remote Desktop control. Owned by the tab so it moves between windows with it.</summary>
    public System.Windows.Forms.Integration.WindowsFormsHost? SurfaceHost { get; set; }

    /// <summary>Raised after the control was discarded so the view puts a fresh native host in place.</summary>
    public event EventHandler? SurfaceReset;

    private void ResetSurface()
    {
        var old = SurfaceHost;
        SurfaceHost = null;
        ViewReady = false;
        try { old?.Dispose(); } catch (Exception) { }
        SurfaceReset?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sends a key combination (Ctrl+Alt+Del, Alt+Tab, Windows key, …) to the remote session.</summary>
    public void SendRemoteKeys(string preset) => Controller.SendKeyPreset(preset);

    [RelayCommand] private void Detach() => _main.MoveToNewWindow(this);

    /// <summary>Set by the view once the ActiveX control has a window.</summary>
    public bool ViewReady { get; private set; }

    private bool _switchingDisplayMode;

    private void OnStatus(ConnectionStatus s)
    {
        var justConnected = s.State == ConnectionState.Connected && Status?.State != ConnectionState.Connected;
        Status = s;
        if (justConnected)
        {
            // The extended-display preference applies to a normal connect, not to the internal reconnect that
            // switches between single-screen and two-screen mode.
            var switching = _switchingDisplayMode;
            _switchingDisplayMode = false;
            if (!IsSessionFullScreen && !switching)
            {
                var resolved = _hub.Settings.Resolve(_hub.Store.GetSession(SessionModel.Id) ?? SessionModel);
                if (resolved.RdpExtendedAllDisplays == true && FullScreenArea.AllDisplays() != null)
                    _main.ShowSessionFullScreenAllDisplays(this);
                else if (Controller.WantsFullScreenOnConnect)
                    _main.ShowSessionFullScreen(this, null);
            }
        }
        else if (s.State == ConnectionState.Failed || (s.State == ConnectionState.Disconnected && s.Failure == FailureKind.Cancelled))
        {
            // A failed or cancelled attempt ends the display-mode switch; the deliberate disconnect in between
            // (which may carry a network failure kind from the control) must keep the switch flag alive.
            _switchingDisplayMode = false;
        }
        // The native control is shown while connecting too: it owns the certificate and credential warnings.
        ShowDesktop = s.State is ConnectionState.Connecting or ConnectionState.Connected or ConnectionState.Reconnecting && !UsesExternalClient;
        OnPropertyChanged(nameof(CanReconnect));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ShowOverlay));
        OnPropertyChanged(nameof(FailureSuggestion));
        OnPropertyChanged(nameof(IsCertificateProblem));
        ReconnectCommand.NotifyCanExecuteChanged();
        _main.OnTabStatusChanged(this);
    }

    partial void OnShowDesktopChanged(bool value) => OnPropertyChanged(nameof(ShowOverlay));

    public void OnViewReady()
    {
        ViewReady = true;
        if (_pendingConnect) { _pendingConnect = false; _hub.Fire(ConnectAsync, "Remote Desktop failed"); }
    }

    public void OnViewResized(int width, int height, double scale)
    {
        Controller.SetViewSize(width, height, scale);
        Controller.UpdateDisplay();
    }

    public async Task ConnectAsync()
    {
        var latest = _hub.Store.GetSession(SessionModel.Id) ?? SessionModel;
        SessionModel = latest;
        Title = latest.Name;
        UsesExternalClient = _hub.Settings.Resolve(latest).RdpMultiMonitor == true;
        if (UsesExternalClient || !EmbeddingAvailable)
        {
            OpenExternalCore();
            return;
        }
        if (!ViewReady) { _pendingConnect = true; return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        await Controller.ConnectAsync(_cts.Token);
    }

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private void Reconnect() => _hub.Fire(ConnectAsync, "Remote Desktop failed");

    [RelayCommand]
    private void Disconnect() => Controller.Disconnect();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignOutCommand))]
    private bool _isSigningOut;

    private bool CanSignOut() => !IsSigningOut;

    /// <summary>
    /// Sign out logs the user off the remote computer (closing remote apps). It always confirms first, and when it
    /// is not possible right now (not connected, external client, missing credentials) it explains why in a dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSignOut))]
    private async Task SignOutAsync()
    {
        var availability = Controller.GetSignOutAvailability();
        if (!availability.CanSignOut)
        {
            await _hub.Dialogs.ShowMessageAsync("Sign out unavailable", availability.Reason ?? "Sign out is not available for this Remote Desktop session right now.",
                "Disconnect only closes the Remote Desktop window and leaves you signed in on the remote computer. Sign out ends your Windows session there and closes its apps.");
            return;
        }

        var account = RdpSessionAccount.Format(Controller.SignOutUserName, Controller.SignOutDomain);
        var who = string.IsNullOrWhiteSpace(account) ? "the remote user" : account;
        var confirmed = await _hub.Dialogs.ConfirmAsync(
            "Sign out of the remote computer?",
            $"Sign out of “{SessionModel.Name}” ({SessionModel.Host})?\n\nThis logs {who} off and closes every app and open file in that remote session. Unsaved work will be lost.",
            "Sign out", danger: true,
            detail: "Disconnect is different: it only closes the Remote Desktop window and leaves you signed in on the remote computer. Sign out ends the session completely.");
        if (!confirmed) return;

        IsSigningOut = true;
        try
        {
            Status = new ConnectionStatus(ConnectionState.Connected, "Signing out…");
            var result = await Controller.SignOutAsync();
            if (!result.Ok)
            {
                Status = Controller.Status;
                await _hub.Dialogs.ShowMessageAsync("Could not sign out the remote session", result.Error ?? "Windows did not end the remote session.",
                    "The Remote Desktop connection is still open. You can try again, check the credential saved on this session, or choose Disconnect to leave the session signed in.");
                return;
            }
            _hub.Notify.Success("Signed out of the remote computer", result.Status ?? $"The Remote Desktop session for {who} ended.");
        }
        catch (Exception ex)
        {
            _hub.Log.Error("rdp", "Sign out failed", ex);
            await _hub.Dialogs.ShowMessageAsync("Could not sign out the remote session", Core.Security.Redactor.Redact(ex.Message));
        }
        finally
        {
            IsSigningOut = false;
        }
    }

    /// <summary>Full screen on the monitor that shows the tab (null) or on a chosen monitor.</summary>
    [RelayCommand]
    private void FullScreen(MonitorInfo? monitor) => _main.ShowSessionFullScreen(this, monitor);

    /// <summary>One wide desktop across all connected displays (extended), available when two or more are connected.</summary>
    public bool HasMultipleMonitors => FullScreenArea.AllDisplays() != null;

    [RelayCommand]
    private void FullScreenAllDisplays() => _main.ShowSessionFullScreenAllDisplays(this);

    protected override void OnFullScreenChanged(bool on) => ApplyFullScreenState(on);

    protected override void OnFullScreenModeChanged() => ApplyFullScreenState(IsSessionFullScreen);

    /// <summary>
    /// Keeps the controller in step with the window. In all-displays full screen the session should use true
    /// multi-monitor RDP (each screen is a separate remote monitor); in a tab or single-display full screen it
    /// should not. That is a connection-time setting, so a connected session reconnects once when the mode
    /// changes (a fresh control is hosted, then ConnectAsync runs with the new setting).
    /// </summary>
    private void ApplyFullScreenState(bool on)
    {
        var allDisplays = on && IsMultiMonitorFullScreen;
        var leavingExtended = on && !allDisplays && Controller.IsMultiMonitorConnection;
        Controller.SetMultiMonitorRequested(allDisplays);
        Controller.SetFullScreenMode(on);
        // Choosing two-screen mode (toolbar, tab menu, full-screen bar) is remembered for this session so the
        // next connect opens on all displays directly. Explicitly picking a single display clears the preference;
        // simply leaving full screen keeps it.
        if (allDisplays) RememberExtendedDisplays(true);
        else if (leavingExtended) RememberExtendedDisplays(false);
        if (Controller.IsLoggedIn && Controller.IsMultiMonitorConnection != allDisplays)
            ScheduleDisplayModeSwitch();
    }

    /// <summary>Stores whether this saved session should open on all displays (extended) next time it connects.</summary>
    private void RememberExtendedDisplays(bool value)
    {
        if (SessionModel is not { } s) return;
        var stored = _hub.Store.GetSession(s.Id);
        if (stored == null) return; // unsaved quick-connect tab
        if ((_hub.Settings.Resolve(stored).RdpExtendedAllDisplays == true) == value) return;
        stored.Settings.RdpExtendedAllDisplays = value;
        _hub.Store.SaveSession(stored);
        SessionModel = stored;
        _hub.Log.Info("rdp", $"{stored.Name}: remembered " + (value ? "open on all displays (extended)" : "single display") + " for this session");
    }

    private void ScheduleDisplayModeSwitch()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Run() => _hub.Fire(SwitchDisplayModeAsync, "Could not switch the display mode");
        // Run after the current layout pass: when leaving full screen the tab finishes docking into the main
        // window first, so the connection is switched while the tab's view is in its final place.
        if (dispatcher != null) dispatcher.BeginInvoke(Run, System.Windows.Threading.DispatcherPriority.Background);
        else Run();
    }

    /// <summary>
    /// Switches between single-monitor and multi-monitor RDP. Multi-monitor is a connection-time setting, so the
    /// current remote session is disconnected and the same ActiveX control connects again with the new mode.
    /// The control is reused on purpose: disposing it while its host window is being re-parented can deadlock.
    /// </summary>
    private async Task SwitchDisplayModeAsync()
    {
        if (_switchingDisplayMode) return;
        var allDisplays = IsSessionFullScreen && IsMultiMonitorFullScreen;
        if (!Controller.IsLoggedIn || Controller.IsMultiMonitorConnection == allDisplays) return;
        _switchingDisplayMode = true;
        _hub.Log.Info("rdp", $"{Title}: switching display mode (multi-monitor {Controller.IsMultiMonitorConnection} → {allDisplays})");
        _hub.Notify.Info(allDisplays ? "Switching to two screens" : "Leaving two-screen mode",
            allDisplays
                ? "The remote desktop reconnects once so Windows can use both displays as separate extended monitors."
                : "The remote desktop reconnects once to return to a single screen.");
        if (!await Controller.DisconnectForSwitchAsync(TimeSpan.FromSeconds(8)))
        {
            _switchingDisplayMode = false;
            _hub.Log.Warn("rdp", $"{Title}: display mode switch timed out waiting for the session to disconnect");
            _hub.Notify.Warning("Could not switch the display mode", "The remote desktop did not disconnect in time. Disconnect and reconnect the session to apply the display mode.");
            return;
        }
        // Use the mode the window is in now (it could have changed again while the session disconnected).
        Controller.SetMultiMonitorRequested(IsSessionFullScreen && IsMultiMonitorFullScreen);
        await ConnectAsync();
        _hub.Log.Info("rdp", $"{Title}: display mode switch reconnect started (status {Status?.State})");
    }

    [RelayCommand]
    private void OpenExternal() => OpenExternalCore();

    private void OpenExternalCore()
    {
        try
        {
            RdpSessionController.OpenExternal(_hub, _hub.Store.GetSession(SessionModel.Id) ?? SessionModel);
            OpenedExternally = true;
        }
        catch (Exception ex)
        {
            _hub.Notify.Error("Could not start Remote Desktop Connection", ex.Message);
        }
    }

    [RelayCommand] private void EditSession() => _main.EditSession(SessionModel.Id);
    [RelayCommand] private void Duplicate() => _main.Duplicate(this);

    public override async Task<bool> CloseAsync()
    {
        if (Controller.Status.IsActive && _hub.Settings.Current.ConfirmCloseActive)
        {
            if (!await _hub.Dialogs.ConfirmAsync("Close active remote desktop?", $"“{SessionModel.Name}” is connected. Closing the tab disconnects it. Programs keep running on the remote computer.", "Disconnect and close"))
                return false;
        }
        _cts?.Cancel();
        Controller.Dispose();
        _hub.Registry.Unregister(Controller);
        SurfaceHost?.Dispose();
        SurfaceHost = null;
        return true;
    }
}
