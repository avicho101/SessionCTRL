using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App.Rdp;

/// <summary>The IUnknown-only interface that accepts the password (not reachable through IDispatch).</summary>
[ComImport, Guid("C1E6743A-41C1-4A74-832A-0DD06C1C7A0E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsTscNonScriptable
{
    void put_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string password);
}

/// <summary>
/// Drives one embedded Remote Desktop connection. All calls must be made on the UI thread
/// (the ActiveX control is apartment-threaded); the control itself connects asynchronously.
/// </summary>
public sealed class RdpSessionController : ConnectionHandle, IDisposable
{
    private readonly Hub _hub;
    private RdpAxHost? _host;
    private dynamic? _rdp;
    private IDisposable? _advice;
    private RdpEventSink? _sink;
    private bool _loggedIn;
    private bool _userDisconnect;
    private int _width = 1280, _height = 800;
    private double _scale = 1.0;
    private SettingsBag _resolved = new();
    private bool _fullScreen;
    private bool _smartSizingForced;
    private (int W, int H) _remoteSize;
    private (int W, int H)? _pendingResize;
    private System.Windows.Threading.DispatcherTimer? _resizeCheck;
    private bool _multimonRequested;
    private bool _connectedMultiMonitor;
    private TaskCompletionSource<bool>? _disconnectWait;
    private TaskCompletionSource<bool>? _signOutWait;
    private string? _signInUser;
    private string? _signInDomain;
    private string? _signInPassword;
    private bool _signOutPending;
    private bool _signedOutRecorded;
    private bool _signOutWasLoggedIn;

    public RdpSessionController(Session session, Hub hub) : base(session, ConnectionKind.RemoteDesktop)
    {
        _hub = hub;
    }

    /// <summary>The control asked to enter (true) or leave (false) full screen, e.g. Ctrl+Alt+Break.</summary>
    public event EventHandler<bool>? FullScreenRequested;
    /// <summary>The control's minimize request (from inside the session).</summary>
    public event EventHandler? MinimizeRequested;
    /// <summary>Raised after the ActiveX control was discarded (an error left it unusable) so the view can host a new one.</summary>
    public event EventHandler? HostDiscarded;

    /// <summary>The remote desktop size reported by the server (0 × 0 until connected).</summary>
    public (int Width, int Height) RemoteSize => _remoteSize;
    public string? ControlName => _host?.ControlName;
    public bool IsLoggedIn => _loggedIn;

    /// <summary>True while a Sign out request is running (prevents starting a second one).</summary>
    public bool IsSigningOut => _signOutPending;

    /// <summary>True when the current connection was established with multi-monitor mode enabled.</summary>
    public bool IsMultiMonitorConnection => _connectedMultiMonitor;

    /// <summary>Requests (or stops requesting) multi-monitor mode for the next connection: each local display covered by the window becomes a separate remote monitor.</summary>
    public void SetMultiMonitorRequested(bool on) => _multimonRequested = on;

    /// <summary>
    /// Sends one of the "Send keys" presets (Ctrl+Alt+Del, Alt+Tab, Windows key, …) to the connected remote desktop
    /// through the control's <c>SendKeys</c> API. The sequence goes straight to the remote session, never through
    /// the local keyboard queue, so it works even when SessionCTRL is in the background and cannot leak keys locally.
    /// </summary>
    public bool SendKeyPreset(string preset)
    {
        if (!_loggedIn || _host is not { IsHandleCreated: true } host || (object?)_rdp is not { } ocx) return false;
        if (RdpKeyPresets.For(preset) is not { } keys)
        {
            _hub.Log.Warn("rdp", $"{Session.Name}: unknown remote key preset '{preset}'");
            return false;
        }
        // SendKeys fails with E_FAIL while the toolbar button still owns keyboard focus; hand focus back to the
        // remote surface first (the menu item that triggered this is owned by the same foreground window).
        host.Select();
        host.Focus();
        var ok = RdpKeyboard.TrySend(ocx, keys, out var error);
        if (!ok) _hub.Log.Warn("rdp", $"{Session.Name}: could not send remote keys '{preset}'" + (error != null ? $" ({error})" : ""));
        return ok;
    }

    /// <summary>
    /// Ends the current remote session without destroying the ActiveX control. Used before switching between
    /// single-screen and multi-monitor mode: those are connection-time settings, so the tab changes the flag and
    /// calls <see cref="ConnectAsync"/> again on the same control (disposing the control while it is being
    /// re-parented can deadlock the OLE in-place deactivation).
    /// </summary>
    public async Task<bool> DisconnectForSwitchAsync(TimeSpan timeout)
    {
        if (_rdp == null) return false;
        if (!_loggedIn) return true;
        _pendingResize = null;
        _resizeCheck?.Stop();
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _disconnectWait = wait;
        try
        {
            _rdp.Disconnect();
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException)
        {
            _disconnectWait = null;
            return false;
        }
        var finished = await Task.WhenAny(wait.Task, Task.Delay(timeout)).ConfigureAwait(true);
        _disconnectWait = null;
        return finished == wait.Task;
    }

    public static bool IsEmbeddingAvailable => RdpAxHost.FindAvailable() != null;

    /// <summary>Creates the WinForms ActiveX host. Returns null when no RDP control is registered.</summary>
    public System.Windows.Forms.Control? CreateHostControl()
    {
        if (_host != null) return _host;
        var found = RdpAxHost.FindAvailable();
        if (found == null) return null;
        _host = new RdpAxHost(found.Value.Clsid, found.Value.Name) { Dock = System.Windows.Forms.DockStyle.Fill };
        return _host;
    }

    /// <summary>
    /// Throws away the ActiveX control after a COM failure. Some errors leave the control in a state where every
    /// later Connect fails with E_FAIL; the view then hosts a fresh control for the next attempt.
    /// </summary>
    public void DiscardHost()
    {
        _advice?.Dispose();
        _advice = null;
        _sink = null;
        _rdp = null;
        _loggedIn = false;
        _connectedMultiMonitor = false;
        _signOutPending = false;
        ClearSignInSecret();
        _pendingResize = null;
        _resizeCheck?.Stop();
        try { _host?.Dispose(); } catch (Exception) { }
        _host = null;
        HostDiscarded?.Invoke(this, EventArgs.Empty);
    }

    public void SetViewSize(int pixelWidth, int pixelHeight, double scale)
    {
        _width = Math.Clamp(pixelWidth & ~1, 640, 8192);
        _height = Math.Clamp(pixelHeight, 480, 8192);
        _scale = scale;
    }

    private static async Task<ConnectionStatus?> ProbeAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ConnectionStatus(ConnectionState.Disconnected, "Connection cancelled.", FailureKind.Cancelled);
        }
        catch (OperationCanceledException)
        {
            return new ConnectionStatus(ConnectionState.Failed, $"{host}:{port} did not respond within {timeout.TotalSeconds:0} seconds.", FailureKind.Timeout);
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            var msg = ex.SocketErrorCode switch
            {
                System.Net.Sockets.SocketError.ConnectionRefused => $"{host} refused the connection on port {port}. Remote Desktop may be off, or a firewall is blocking it.",
                System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData => $"The name {host} could not be resolved.",
                System.Net.Sockets.SocketError.HostUnreachable or System.Net.Sockets.SocketError.NetworkUnreachable => $"{host} is not reachable from this network.",
                _ => $"Could not reach {host}:{port} ({ex.SocketErrorCode}).",
            };
            return new ConnectionStatus(ConnectionState.Failed, msg, FailureKind.Network);
        }
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (_host == null) throw new InvalidOperationException("The remote desktop view is not ready.");
        var session = _hub.Store.GetSession(Session.Id) ?? Session;
        UpdateSession(session);
        _resolved = _hub.Settings.Resolve(session);
        _userDisconnect = false;
        _loggedIn = false;
        _signOutPending = false;
        _signedOutRecorded = false;
        ClearSignInSecret();

        SetStatus(new ConnectionStatus(ConnectionState.Connecting, $"Connecting to {session.Host}…"));

        // Check reachability first (unless a gateway relays the connection) so nobody types a password for a dead host.
        if ((_resolved.GatewayMode ?? RdpGatewayMode.Off) == RdpGatewayMode.Off)
        {
            var probe = await ProbeAsync(session.Host, session.EffectivePort, TimeSpan.FromSeconds(Math.Clamp(_resolved.ConnectTimeoutSeconds ?? 15, 3, 60)), ct);
            if (probe != null) { SetStatus(probe); return; }
        }

        // Credentials: the RDP-specific credential profile (when set) replaces the general profile for RDP sessions only.
        // If that profile no longer exists, fall back to the general credential profile. The session user name overrides the profile's.
        var cred = _hub.Store.GetCredential(_resolved.EffectiveCredentialId(ConnectionProtocol.Rdp)) ?? _hub.Store.GetCredential(_resolved.CredentialId);
        var user = !string.IsNullOrWhiteSpace(_resolved.Username) ? _resolved.Username : cred?.Username;
        var domain = !string.IsNullOrWhiteSpace(_resolved.Domain) ? _resolved.Domain : cred?.Domain;
        if (user != null && user.Contains('\\') && string.IsNullOrEmpty(domain))
        {
            var parts = user.Split('\\', 2);
            domain = parts[0];
            user = parts[1];
        }
        string? password = cred is { Kind: CredentialKind.Password } ? _hub.Credentials.GetPassword(cred) : null;
        if (password == null)
        {
            var r = await _hub.Dialogs.ShowAsync(new SecretDialog
            {
                Title = $"Sign in to {session.Name}",
                Width = 560,
                Hub = _hub,
                OfferCredentialProfiles = true,
                Host = session.Host,
                Message = $"Enter the password for {(string.IsNullOrEmpty(user) ? "your account" : (string.IsNullOrEmpty(domain) ? user : $"{domain}\\{user}"))} on {session.Host}. You can pick a saved credential profile, create a new one, or type the password.",
                AskUsername = string.IsNullOrEmpty(user),
                Username = user ?? "",
                OfferSave = cred?.Kind != CredentialKind.PromptOnConnect && _hub.Settings.Current.OfferSavePromptedPasswords,
            });
            ct.ThrowIfCancellationRequested();
            if (r == null)
            {
                SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Sign-in was cancelled.", FailureKind.Cancelled));
                return;
            }
            password = r.Secret;
            if (!string.IsNullOrEmpty(r.Username))
            {
                user = r.Username;
                if (user.Contains('\\')) { var parts = user.Split('\\', 2); domain = parts[0]; user = parts[1]; }
            }
            if (r.CredentialId is { } savedId && _hub.Store.GetCredential(savedId) is { Kind: CredentialKind.Password } chosen)
            {
                cred = chosen;
                if (string.IsNullOrWhiteSpace(user) && !string.IsNullOrWhiteSpace(chosen.Username))
                {
                    user = chosen.Username;
                    if (user.Contains('\\')) { var parts = user.Split('\\', 2); domain ??= parts[0]; user = parts[1]; }
                }
                if (string.IsNullOrWhiteSpace(domain) && !string.IsNullOrWhiteSpace(chosen.Domain)) domain = chosen.Domain;
                LinkSavedCredential(session, chosen.Id);
            }
            else if (r.Save) SavePassword(session, cred, user, domain, password);
        }

        try
        {
            if (!_host.Created) _host.CreateControl();
            _rdp ??= _host.Ocx ?? throw new InvalidOperationException("The Remote Desktop control could not be created.");
            Attach();
            Configure(session, user, domain, password);
            // Kept in memory only while the connection is active so Sign out can log the remote session off with
            // the same account; cleared on disconnect, discard and dispose (never logged or persisted).
            _signInUser = user;
            _signInDomain = domain;
            _signInPassword = password;
            password = null;
            _rdp!.Connect();
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidOperationException or InvalidCastException)
        {
            _hub.Log.Error("rdp", "Could not start the remote desktop connection", ex);
            // A control left in a bad state by an earlier error keeps failing; discard it so the next
            // Connect attempt starts with a fresh control instead of failing with E_FAIL forever.
            DiscardHost();
            SetStatus(new ConnectionStatus(ConnectionState.Failed, "The Remote Desktop control rejected the settings: " + ex.Message, FailureKind.Configuration));
        }
    }

    private void LinkSavedCredential(Session session, Guid credentialId)
    {
        try
        {
            if (_hub.Store.GetSession(session.Id) is not { } stored) return;
            // RDP sessions resolve the RDP-specific profile first (an inherited folder/default RDP
            // profile would otherwise hide a change to the general credential), so link it there.
            if (stored.Protocol == ConnectionProtocol.Rdp) stored.Settings.RdpCredentialId = credentialId;
            else stored.Settings.CredentialId = credentialId;
            _hub.Store.SaveSession(stored);
            var name = _hub.Store.GetCredential(credentialId)?.Name ?? "saved credential";
            _hub.Audit.Record(AuditKind.Security, $"Linked credential {name} to session", session);
        }
        catch (Exception ex)
        {
            _hub.Log.Warn("rdp", "Could not link saved credential to session: " + ex.Message);
        }
    }

    private void SavePassword(Session session, CredentialProfile? cred, string? user, string? domain, string password)
    {
        try
        {
            var profile = cred?.Clone() ?? new CredentialProfile { Name = $"{user ?? "user"} @ {session.Name}", Kind = CredentialKind.Password, Username = user, Domain = domain };
            profile.Kind = CredentialKind.Password;
            var saved = _hub.Credentials.Save(profile, password);
            if (cred == null && _hub.Store.GetSession(session.Id) is { } stored)
            {
                if (stored.Protocol == ConnectionProtocol.Rdp) stored.Settings.RdpCredentialId = saved.Id;
                else stored.Settings.CredentialId = saved.Id;
                _hub.Store.SaveSession(stored);
            }
            _hub.Audit.Record(AuditKind.Security, $"Saved password for {saved.Name}", session);
        }
        catch (Exception ex)
        {
            _hub.Notify.Warning("Password not saved", ex.Message);
        }
    }

    private void Attach()
    {
        if (_advice != null) return;
        _sink = new RdpEventSink
        {
            Connecting = () => SetStatus(new ConnectionStatus(ConnectionState.Connecting, $"Connecting to {Session.Host}…")),
            Connected = () => SetStatus(new ConnectionStatus(ConnectionState.Connecting, "Signing in…")),
            LoginComplete = OnLoginComplete,
            Disconnected = OnDisconnected,
            FatalError = code => SetStatus(new ConnectionStatus(ConnectionState.Failed, RdpReasons.DescribeFatal(code), FailureKind.Unknown)),
            LogonError = code => { if (code != -2) _hub.Log.Warn("rdp", $"{Session.Name}: logon error {code}"); },
            Warning = code => _hub.Log.Warn("rdp", $"{Session.Name}: control warning {code}"),
            AuthWarningShown = () => _hub.Audit.Record(AuditKind.Security, "Remote Desktop showed a server identity warning", Session),
            FullScreenRequested = on => { if (on != _fullScreen) FullScreenRequested?.Invoke(this, on); },
            MinimizeRequested = () => MinimizeRequested?.Invoke(this, EventArgs.Empty),
            DesktopSizeChanged = (w, h) =>
            {
                _remoteSize = (w, h);
                _hub.Log.Debug("rdp", $"{Session.Name}: remote desktop is now {w} × {h}");
                if (_pendingResize == _remoteSize) { _pendingResize = null; _resizeCheck?.Stop(); }
                if (_remoteSize == (_width, _height)) RestoreSmartSizing();
                RefreshDetails();
            },
            AutoReconnecting = (_, attempt) => SetStatus(new ConnectionStatus(ConnectionState.Reconnecting, $"Connection lost. Reconnecting (attempt {attempt})…", FailureKind.Network)),
            AutoReconnected = () =>
            {
                _loggedIn = true;
                SetStatus(new ConnectionStatus(ConnectionState.Connected, "Reconnected."));
                UpdateDisplay();
            },
        };
        _advice = RdpEvents.Advise((object)_rdp!, _sink);
    }

    private void Configure(Session session, string? user, string? domain, string? password)
    {
        var rdp = _rdp!;
        var r = _resolved;
        rdp.Server = session.Host;
        if (!string.IsNullOrEmpty(user)) rdp.UserName = user;
        if (!string.IsNullOrEmpty(domain)) rdp.Domain = domain;

        var display = r.RdpDisplay ?? RdpDisplayMode.FitToTab;
        // In SessionCTRL's full screen the view already has the monitor's size, so the session starts at that resolution.
        if (display == RdpDisplayMode.Fixed && !_fullScreen) { rdp.DesktopWidth = r.RdpWidth ?? 1920; rdp.DesktopHeight = r.RdpHeight ?? 1080; }
        else { rdp.DesktopWidth = _width; rdp.DesktopHeight = _height; }
        _remoteSize = ((int)rdp.DesktopWidth, (int)rdp.DesktopHeight);
        rdp.ColorDepth = (int)(r.RdpColorDepth ?? RdpColorDepth.Bpp32);
        rdp.ConnectingText = $"Connecting to {session.Name}…";
        rdp.DisconnectedText = "Disconnected.";

        var adv = Advanced(rdp);
        adv.RDPPort = session.EffectivePort;
        adv.EnableCredSspSupport = true;
        adv.AuthenticationLevel = (r.RdpCertificatePolicy ?? RdpCertificatePolicy.WarnAndAsk) == RdpCertificatePolicy.Block ? 1u : 2u;
        adv.SmartSizing = r.RdpSmartSizing == true;
        adv.RedirectClipboard = r.RedirectClipboard == true;
        adv.RedirectDrives = r.RedirectDrives == true;
        adv.RedirectPrinters = r.RedirectPrinters == true;
        adv.RedirectSmartCards = r.RedirectSmartCards == true;
        adv.RedirectPorts = false;
        adv.EnableAutoReconnect = r.AutoReconnect == true;
        adv.MaxReconnectAttempts = 20;
        // Allow the Windows key and combinations like Alt+Tab (and the Send keys menu) to reach the remote session.
        // Newer controls (AdvancedSettings9) dropped this property, so it is set on the newest interface that has it.
        TrySet(() => { LegacyAdvanced(rdp).EnableWindowsKey = true; });
        // Full screen is SessionCTRL's own window (any monitor, real resolution); the control always stays windowed.
        adv.ContainerHandledFullScreen = 1;
        adv.DisplayConnectionBar = false;
        adv.BitmapPersistence = 1;
        TrySet(() => adv.AudioCaptureRedirectionMode = r.RedirectMicrophone == true);
        TrySet(() => adv.NetworkConnectionType = (uint)((r.RdpQuality ?? RdpQuality.AutoDetect) switch { RdpQuality.Modem => 1, RdpQuality.Broadband => 4, RdpQuality.Lan => 6, _ => 7 }));
        TrySet(() => adv.BandwidthDetection = r.RdpQuality is null or RdpQuality.AutoDetect);

        TrySet(() =>
        {
            var sec = rdp.SecuredSettings3;
            sec.AudioRedirectionMode = (int)(r.RedirectAudio ?? RdpAudioMode.PlayOnThisComputer);
            sec.KeyboardHookMode = 2; // Windows key combinations go to the remote computer in full screen only.
        });

        if (r.GatewayMode is RdpGatewayMode.Always or RdpGatewayMode.Detect && !string.IsNullOrWhiteSpace(r.GatewayHost))
        {
            var t = rdp.TransportSettings2;
            t.GatewayHostname = r.GatewayHost;
            t.GatewayUsageMethod = r.GatewayMode == RdpGatewayMode.Always ? 1u : 2u;
            t.GatewayProfileUsageMethod = 1u;
            var gwCred = _hub.Store.GetCredential(r.GatewayCredentialId);
            if (gwCred != null)
            {
                t.GatewayCredSharing = 0u;
                t.GatewayCredsSource = 0u;
                if (gwCred.Username != null) t.GatewayUsername = gwCred.Username;
                if (gwCred.Domain != null) t.GatewayDomain = gwCred.Domain;
                if (_hub.Credentials.GetPassword(gwCred) is { } gp) t.GatewayPassword = gp;
            }
            else
            {
                t.GatewayCredSharing = 1u;
                t.GatewayCredsSource = 0u;
            }
        }
        else
        {
            TrySet(() => rdp.TransportSettings.GatewayUsageMethod = 0u);
        }

        if (!string.IsNullOrEmpty(password))
            ((IMsTscNonScriptable)(object)rdp).put_ClearTextPassword(password);

        // Must be set before Connect: with multi-monitor on, a window covering several displays presents each
        // display as its own remote monitor (true extended multi-monitor RDP) instead of one wide desktop.
        if (!RdpMultimon.TrySetUseMultimon((object)rdp, _multimonRequested) && _multimonRequested)
            _hub.Log.Warn("rdp", "This Remote Desktop control does not support multi-monitor mode; using one wide desktop instead.");
    }

    /// <summary>True when the session's display setting asks for full screen on connect.</summary>
    public bool WantsFullScreenOnConnect => (_hub.Settings.Resolve(_hub.Store.GetSession(Session.Id) ?? Session).RdpDisplay ?? RdpDisplayMode.FitToTab) == RdpDisplayMode.FullScreen;

    /// <summary>The newest advanced-settings interface that still exposes the classic properties (AdvancedSettings8…2).</summary>
    private static dynamic LegacyAdvanced(dynamic rdp)
    {
        foreach (var name in new[] { "AdvancedSettings8", "AdvancedSettings7", "AdvancedSettings6", "AdvancedSettings5", "AdvancedSettings4", "AdvancedSettings3" })
        {
            try
            {
                return name switch
                {
                    "AdvancedSettings8" => rdp.AdvancedSettings8,
                    "AdvancedSettings7" => rdp.AdvancedSettings7,
                    "AdvancedSettings6" => rdp.AdvancedSettings6,
                    "AdvancedSettings5" => rdp.AdvancedSettings5,
                    "AdvancedSettings4" => rdp.AdvancedSettings4,
                    _ => rdp.AdvancedSettings3,
                };
            }
            catch (RuntimeBinderException) { }
            catch (COMException) { }
        }
        return rdp.AdvancedSettings2;
    }

    private static dynamic Advanced(dynamic rdp)
    {
        foreach (var name in new[] { "AdvancedSettings9", "AdvancedSettings8", "AdvancedSettings7" })
        {
            try
            {
                return name switch
                {
                    "AdvancedSettings9" => rdp.AdvancedSettings9,
                    "AdvancedSettings8" => rdp.AdvancedSettings8,
                    _ => rdp.AdvancedSettings7,
                };
            }
            catch (RuntimeBinderException) { }
            catch (COMException) { }
        }
        return rdp.AdvancedSettings2;
    }

    private void TrySet(Action set)
    {
        try { set(); }
        catch (Exception ex) when (ex is RuntimeBinderException or COMException) { _hub.Log.Debug("rdp", "Optional setting not supported by this control: " + ex.Message); }
    }

    private void OnLoginComplete()
    {
        _loggedIn = true;
        _connectedMultiMonitor = _multimonRequested;
        if (_connectedMultiMonitor && (object?)_rdp is { } ocx)
        {
            var count = RdpMultimon.RemoteMonitorCount(ocx);
            var box = RdpMultimon.RemoteBoundingBox(ocx);
            _hub.Log.Info("rdp", $"{Session.Name}: multi-monitor RDP connected with {count} remote monitor(s)" +
                (box is { } b ? $", remote layout {b.Right - b.Left} × {b.Bottom - b.Top} at ({b.Left}, {b.Top})" : ""));
        }
        SetStatus(new ConnectionStatus(ConnectionState.Connected, "Connected."));
        Route = Session.Port is { } p ? $"{Session.Host}:{p}" : Session.Host;
        RefreshDetails();
        _hub.Store.MarkConnected(Session.Id);
        _hub.Audit.Record(AuditKind.Connect, "Remote Desktop connected", Session);
        if (_fullScreen) TrySet(() => _rdp!.FullScreen = true);
        UpdateDisplay();
    }

    private void RefreshDetails()
    {
        if (_rdp == null) return;
        var details = new List<KeyValuePair<string, string>>
        {
            new("Protocol", "RDP"),
            new("Control", _host?.ControlName ?? ""),
            new("Desktop", $"{_remoteSize.W} × {_remoteSize.H}, {(int)_rdp.ColorDepth}-bit{(_fullScreen ? ", full screen" : "")}"),
        };
        if (_resolved.GatewayMode is RdpGatewayMode.Always or RdpGatewayMode.Detect && !string.IsNullOrEmpty(_resolved.GatewayHost))
            details.Add(new("Gateway", _resolved.GatewayHost!));
        Details = details;
    }

    private void OnDisconnected(int reason)
    {
        var wasLoggedIn = _loggedIn;
        var signedOut = _signOutPending || _signedOutRecorded;
        _loggedIn = false;
        _connectedMultiMonitor = false;
        _pendingResize = null;
        _resizeCheck?.Stop();
        if (signedOut)
        {
            RecordSignedOut(wasLoggedIn || _signOutWasLoggedIn);
            _signOutPending = false;
            ClearSignInSecret();
            _disconnectWait?.TrySetResult(true);
            _signOutWait?.TrySetResult(true);
            return;
        }
        string text;
        try
        {
            int ext = _rdp!.ExtendedDisconnectReason;
            string d = _rdp.GetErrorDescription((uint)reason, (uint)ext);
            text = string.IsNullOrWhiteSpace(d) ? RdpReasons.Describe(reason) : d.Trim();
        }
        catch (Exception ex) when (ex is RuntimeBinderException or COMException) { text = RdpReasons.Describe(reason); }

        if (_userDisconnect || RdpReasons.IsUserInitiated(reason))
        {
            SetStatus(new ConnectionStatus(ConnectionState.Disconnected, _userDisconnect ? "Disconnected." : text));
            if (wasLoggedIn) _hub.Audit.Record(AuditKind.Disconnect, "Remote Desktop disconnected", Session);
        }
        else
        {
            var kind = text.Contains("certificate", StringComparison.OrdinalIgnoreCase) || text.Contains("identity", StringComparison.OrdinalIgnoreCase) ? FailureKind.Certificate
                : text.Contains("password", StringComparison.OrdinalIgnoreCase) || text.Contains("credential", StringComparison.OrdinalIgnoreCase) || text.Contains("sign", StringComparison.OrdinalIgnoreCase) ? FailureKind.Authentication
                : FailureKind.Network;
            SetStatus(new ConnectionStatus(wasLoggedIn ? ConnectionState.Disconnected : ConnectionState.Failed, text, kind));
            _hub.Audit.Record(wasLoggedIn ? AuditKind.Disconnect : AuditKind.ConnectFailed, $"Remote Desktop: {text}", Session);
        }
        ClearSignInSecret();
        _disconnectWait?.TrySetResult(true);
        _signOutWait?.TrySetResult(true);
    }

    /// <summary>Whether Sign out can run now, and a plain explanation when it cannot.</summary>
    public RdpSignOutAvailability GetSignOutAvailability()
    {
        var latest = _hub.Store.GetSession(Session.Id) ?? Session;
        var external = _hub.Settings.Resolve(latest).RdpMultiMonitor == true;
        return RdpSignOutPolicy.Evaluate(new RdpSignOutContext(
            external,
            _rdp != null && _host != null,
            Status.State,
            Session.Host,
            _signInUser,
            _signInDomain,
            _signInPassword != null));
    }

    private void RecordSignedOut(bool wasLoggedIn)
    {
        if (_signedOutRecorded) return;
        _signedOutRecorded = true;
        SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Signed out. The remote session ended and its apps were closed."));
        if (wasLoggedIn) _hub.Audit.Record(AuditKind.Disconnect, "Remote Desktop signed out", Session);
    }

    private void ClearSignInSecret()
    {
        _signInUser = null;
        _signInDomain = null;
        _signInPassword = null;
        _signOutWasLoggedIn = false;
    }

    public string? SignOutUserName => _signInUser;
    public string? SignOutDomain => _signInDomain;

    /// <summary>
    /// Ends the remote Windows session completely (logs the user off and closes remote apps). Unlike
    /// <see cref="Disconnect"/>, which only drops the client connection and leaves the session signed in on the
    /// remote computer. Uses the same account/password that opened the RDP connection over WinRM or the SMB agent.
    /// </summary>
    public async Task<RemoteSignOutResult> SignOutAsync(CancellationToken ct = default)
    {
        var availability = GetSignOutAvailability();
        if (!availability.CanSignOut)
            return new RemoteSignOutResult(false, null, availability.Reason, ServiceTransportUsed.Local);
        if (_signOutPending)
            return new RemoteSignOutResult(false, null, "Sign out is already in progress.", ServiceTransportUsed.Local);
        if (_signInUser is not { Length: > 0 } user || _signInPassword is null)
            return new RemoteSignOutResult(false, null, "Sign out needs the user name and password used for this Remote Desktop connection.", ServiceTransportUsed.Local);

        var host = Session.Host;
        var password = _signInPassword;
        var domain = _signInDomain;
        _signOutPending = true;
        _signOutWasLoggedIn = _loggedIn;
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _signOutWait = wait;
        try
        {
            var service = new RemoteSignOutService(_hub.Paths);
            var result = await Task.Run(() => service.SignOutAsync(host, user, password, domain, null, ServiceTransportPreference.Auto, ct)).ConfigureAwait(true);
            if (!result.Ok)
            {
                _signOutPending = false;
                _signOutWait = null;
                _hub.Log.Warn("rdp", $"{Session.Name}: sign out failed: {result.Error}");
                return result;
            }
            _hub.Log.Info("rdp", $"{Session.Name}: sign out requested via {ServiceTransport.Label(result.Transport)}: {result.Status}");
            if (!wait.Task.IsCompleted)
            {
                var finished = await Task.WhenAny(wait.Task, Task.Delay(TimeSpan.FromSeconds(8), ct)).ConfigureAwait(true);
                if (finished != wait.Task)
                {
                    // The remote session is already logged off; make sure the local control lets go even if its
                    // disconnect event is delayed.
                    _hub.Log.Warn("rdp", $"{Session.Name}: remote sign out completed but the control has not disconnected yet; closing the local connection");
                    RecordSignedOut(true);
                    try
                    {
                        if (_rdp is { } control && (int)control.Connected != 0) control.Disconnect();
                    }
                    catch (Exception ex) when (ex is COMException or RuntimeBinderException) { }
                    ClearSignInSecret();
                }
            }
            _signOutPending = false;
            _signOutWait = null;
            return result;
        }
        catch (OperationCanceledException)
        {
            _signOutPending = false;
            _signOutWait = null;
            return new RemoteSignOutResult(false, null, "Sign out was cancelled.", ServiceTransportUsed.Local);
        }
        catch (Exception ex)
        {
            _signOutPending = false;
            _signOutWait = null;
            var message = Core.Security.Redactor.Redact(ex.Message);
            _hub.Log.Error("rdp", "Sign out failed", ex);
            return new RemoteSignOutResult(false, null, message, ServiceTransportUsed.Local);
        }
    }

    /// <summary>
    /// Switches between the tab and SessionCTRL's full screen. In full screen the remote desktop is resized to the
    /// monitor's real resolution and scale when the server supports dynamic resolution; otherwise the picture is
    /// scaled with SmartSizing. The session is never disconnected or reconnected to change its size.
    /// </summary>
    public void SetFullScreenMode(bool on)
    {
        if (_fullScreen == on) return;
        _fullScreen = on;
        // Keeps the control's own idea of full screen in step, so Windows key combinations go to the remote
        // computer and Ctrl+Alt+Break leaves full screen. The control only asks; SessionCTRL's window does the work.
        if (_rdp != null && _loggedIn) TrySet(() => { if ((bool)_rdp!.FullScreen != on) _rdp!.FullScreen = on; });
        // The view reports its new size as it lays out in the tab or the full screen window (OnViewResized calls
        // UpdateDisplay), so no resize is requested here with the dimensions of the window it just left.
        _pendingResize = null;
        _resizeCheck?.Stop();
        RefreshDetails();
    }

    /// <summary>Asks the server to match the view: always in full screen, otherwise when dynamic resize is on.</summary>
    public void UpdateDisplay()
    {
        if (!_loggedIn || _rdp == null) return;
        var display = _resolved.RdpDisplay ?? RdpDisplayMode.FitToTab;
        var dynamicTab = display == RdpDisplayMode.FitToTab && _resolved.RdpDynamicResize == true;
        (int W, int H)? target = _fullScreen || dynamicTab ? (_width, _height) : null;
        if (target is not { } t)
        {
            _pendingResize = null;
            _resizeCheck?.Stop();
            RestoreSmartSizing();
            return;
        }
        if (t == _remoteSize)
        {
            _pendingResize = null;
            _resizeCheck?.Stop();
            RestoreSmartSizing();
            return;
        }
        if (_pendingResize == t) return; // the same resize request is already in flight
        var scale = (uint)Math.Clamp(Math.Round(_scale * 100 / 25) * 25, 100, 500);
        try
        {
            _rdp!.UpdateSessionDisplaySettings((uint)t.W, (uint)t.H, 0u, 0u, 0u, scale, 100u);
            _pendingResize = t;
            WatchResize(t);
            return;
        }
        catch (Exception ex) when (ex is RuntimeBinderException or COMException or ArgumentException)
        {
            _hub.Log.Debug("rdp", "Dynamic resolution not available: " + ex.Message);
        }
        // The control or server cannot resize the session live: scale the picture instead of reconnecting.
        _pendingResize = null;
        _resizeCheck?.Stop();
        UseSmartSizingFallback();
    }

    /// <summary>
    /// Servers without dynamic resolution ignore the request. If the remote size did not follow after a short wait,
    /// keep the session connected and scale the picture with SmartSizing. Never force a reconnect to resize.
    /// </summary>
    private void WatchResize((int W, int H) target)
    {
        _resizeCheck?.Stop();
        _resizeCheck = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _resizeCheck.Tick += (_, _) =>
        {
            _resizeCheck?.Stop();
            if (_pendingResize != target) return;
            _pendingResize = null;
            if (_loggedIn && _remoteSize != target)
            {
                _hub.Log.Info("rdp", $"{Session.Name}: remote desktop stayed at {_remoteSize.W} × {_remoteSize.H} instead of {target.W} × {target.H}; scaling the picture instead");
                UseSmartSizingFallback();
            }
        };
        _resizeCheck.Start();
    }

    /// <summary>Scales the remote picture to fill the control, so a server without dynamic resize still fills full screen.</summary>
    private void UseSmartSizingFallback()
    {
        if (_rdp == null || _resolved.RdpSmartSizing == true) return;
        try
        {
            Advanced(_rdp).SmartSizing = true;
            _smartSizingForced = true;
        }
        catch (Exception ex) when (ex is RuntimeBinderException or COMException) { }
    }

    private void RestoreSmartSizing()
    {
        if (!_smartSizingForced || _rdp == null) return;
        // Keep scaling while the remote desktop still differs from the view, so nothing gets cut off.
        if (_remoteSize != (_width, _height)) return;
        _smartSizingForced = false;
        try { Advanced(_rdp).SmartSizing = _resolved.RdpSmartSizing == true; }
        catch (Exception ex) when (ex is RuntimeBinderException or COMException) { }
    }

    public void Disconnect()
    {
        _userDisconnect = true;
        if (_rdp == null) { ClearSignInSecret(); SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Disconnected.")); return; }
        try
        {
            if ((int)_rdp.Connected != 0) _rdp.Disconnect();
            else SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Disconnected."));
        }
        catch (COMException) { SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Disconnected.")); }
    }

    /// <summary>
    /// Fallback: opens the session in the Windows Remote Desktop client (mstsc) using a temporary .rdp file
    /// that never contains a password. Used for spanning multiple monitors and when embedding is unavailable.
    /// </summary>
    public static void OpenExternal(Hub hub, Session session)
    {
        var content = hub.ImportExport.ExportRdp(session);
        var dir = Path.Combine(Path.GetTempPath(), "SessionCTRL");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "*.rdp"))
        {
            try { if (File.GetCreationTimeUtc(old) < DateTime.UtcNow.AddMinutes(-10)) File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var file = Path.Combine(dir, $"{Guid.NewGuid():N}.rdp");
        File.WriteAllText(file, content, new System.Text.UnicodeEncoding(false, true));
        var mstsc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mstsc.exe");
        Process.Start(new ProcessStartInfo(mstsc, $"\"{file}\"") { UseShellExecute = false });
        hub.Audit.Record(AuditKind.Connect, "Opened in Remote Desktop Connection", session);
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
    }

    public void Dispose()
    {
        _userDisconnect = true;
        _signOutPending = false;
        ClearSignInSecret();
        _resizeCheck?.Stop();
        try { if (_rdp != null && (int)_rdp!.Connected != 0) _rdp!.Disconnect(); } catch (Exception ex) when (ex is COMException or RuntimeBinderException) { }
        _advice?.Dispose();
        _advice = null;
        _rdp = null;
        try { _host?.Dispose(); } catch (Exception) { }
        _host = null;
    }
}
