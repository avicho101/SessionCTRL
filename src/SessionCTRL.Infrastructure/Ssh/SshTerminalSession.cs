using System.Text;
using SessionCTRL.Core;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Snippets;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Services;
using Renci.SshNet;
using Renci.SshNet.Common;
using Session = SessionCTRL.Core.Models.Session;

namespace SessionCTRL.Infrastructure.Ssh;

/// <summary>
/// One interactive SSH shell. Owns the connection, its tunnels, optional session log, and automatic
/// reconnect with backoff. Output is raw bytes (the terminal emulator decodes UTF-8).
/// </summary>
public sealed class SshTerminalSession : ConnectionHandle, IAsyncDisposable
{
    private readonly SshConnector _connector;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;
    private readonly AppLog _log;
    private readonly string _logFolder;
    private readonly object _gate = new();
    private SshLink<SshClient>? _link;
    private ShellStream? _shell;
    private SessionLogWriter? _sessionLog;
    private CancellationTokenSource? _lifetime;
    private bool _userDisconnect;
    private bool _disposed;
    private uint _cols = 120, _rows = 32;
    private int _connectGeneration;
    private System.Threading.Timer? _ciscoKeepAlive;
    private readonly object _keepAliveGate = new();
    private volatile bool _ciscoKeepAliveEligible;
    private static readonly TimeSpan CiscoKeepAliveInterval = TimeSpan.FromSeconds(30);

    public SshTerminalSession(Session session, SshConnector connector, SettingsService settings, AuditService audit, AppLog log, string logFolder)
        : base(session, ConnectionKind.Terminal)
    {
        _connector = connector;
        _settings = settings;
        _audit = audit;
        _log = log;
        _logFolder = logFolder;
        Tunnels.Initialize(session.PortForwards, session.Name);
        // Applies the on/off toggle to sessions that are already connected as well as new ones.
        _settings.Changed += OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_ciscoKeepAliveEligible || Status.State != ConnectionState.Connected) return;
        if (_settings.Current.KeepCiscoSessionsAlive) EnsureCiscoKeepAliveTimer();
        else StopCiscoKeepAlive();
    }

    public TunnelManager Tunnels { get; } = new();

    /// <summary>Raised on a background thread with terminal output bytes.</summary>
    public event Action<byte[]>? Output;

    public SshClient? Client => _link?.Client;

    public string? LogFile => _sessionLog?.FilePath;

    public async Task ConnectAsync(uint cols, uint rows, CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SshTerminalSession));
        _cols = Math.Max(cols, 2);
        _rows = Math.Max(rows, 2);
        _userDisconnect = false;
        _lifetime?.Cancel();
        _lifetime = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        SetStatus(new ConnectionStatus(ConnectionState.Connecting, $"Connecting to {Session.Host}…"));
        try
        {
            await OpenAsync(linked.Token, isReconnect: false).ConfigureAwait(false);
        }
        catch (ConnectionFailedException ex)
        {
            Fail(ex.Kind, ex.Message);
            if (ex.Kind != FailureKind.Cancelled) _audit.Record(AuditKind.ConnectFailed, ex.Message, Session);
            throw;
        }
        catch (OperationCanceledException)
        {
            Fail(FailureKind.Cancelled, "Connection cancelled.");
            throw;
        }
    }

    private async Task OpenAsync(CancellationToken ct, bool isReconnect)
    {
        var resolved = _settings.Resolve(Session);
        var link = await _connector.ConnectSshAsync(Session, ct).ConfigureAwait(false);
        var generation = Interlocked.Increment(ref _connectGeneration);
        ShellStream shell;
        try
        {
            var term = string.IsNullOrWhiteSpace(resolved.TerminalType) ? "xterm-256color" : resolved.TerminalType!;
            var modes = new Dictionary<TerminalModes, uint> { [TerminalModes.ECHO] = 1, [TerminalModes.IUTF8] = 1 };
            shell = await Task.Run(() => link.Client.CreateShellStream(term, _cols, _rows, 0, 0, 64 * 1024, modes), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            link.Dispose();
            throw new ConnectionFailedException(FailureKind.Protocol, "The server did not open a shell: " + ex.Message, ex);
        }

        lock (_gate)
        {
            _link = link;
            _shell = shell;
        }
        Route = link.Route;
        Details = new List<KeyValuePair<string, string>>
        {
            new("Route", link.Route),
            new("Server", link.ServerVersion ?? "unknown"),
            new("Cipher", link.Cipher ?? "unknown"),
            new("Key exchange", link.KeyExchange ?? "unknown"),
            new("Host key", link.HostKeyAlgorithm ?? "unknown"),
        };

        shell.DataReceived += (_, e) =>
        {
            if (generation != _connectGeneration) return;
            _sessionLog?.Append(e.Data);
            Output?.Invoke(e.Data);
        };
        shell.Closed += (_, _) => OnRemoteClosed(generation, "The remote shell closed.");
        shell.ErrorOccurred += (_, e) => OnRemoteClosed(generation, e.Exception.Message);
        link.Client.ErrorOccurred += (_, e) => OnRemoteClosed(generation, e.Exception.Message);

        if (resolved.SessionLogging == true && _sessionLog == null)
        {
            try { _sessionLog = new SessionLogWriter(_logFolder, Session.Name, redact: true); }
            catch (Exception ex) { _log.Error("terminal", "Could not create session log", ex); }
        }
        _sessionLog?.Note(isReconnect ? "Reconnected" : $"Connected via {link.Route}");

        Tunnels.Attach(link.Client, startAuto: true);
        SetStatus(new ConnectionStatus(ConnectionState.Connected, $"Connected via {link.Route}"));
        _audit.Record(AuditKind.Connect, isReconnect ? "SSH reconnected" : $"SSH connected via {link.Route}", Session);
        StartCiscoKeepAliveIfNeeded(link.ServerVersion);

        if (!isReconnect)
        {
            var startup = new StringBuilder();
            var env = EnvironmentVariableParser.Parse(resolved.EnvironmentVariables);
            if (env.Count > 0) startup.Append(EnvironmentVariableParser.ToExportCommand(env)).Append('\n');
            if (!string.IsNullOrWhiteSpace(resolved.StartupCommand))
            {
                var vars = SnippetExpander.BuildVariables(Session.Host, Session.EffectivePort, link.Client.ConnectionInfo.Username, Session.Name);
                startup.Append(SnippetExpander.Expand(resolved.StartupCommand!, vars)).Append('\n');
            }
            if (startup.Length > 0) Send(startup.ToString());
        }
    }

    private void StartCiscoKeepAliveIfNeeded(string? serverVersion)
    {
        StopCiscoKeepAlive();
        var detected = DeviceIdentification.FromSshBanner(serverVersion ?? "");
        _ciscoKeepAliveEligible = DeviceIdentification.IsCisco(Session.DeviceKind, Session.DetectedDevice)
            || detected == DetectedDeviceKind.Cisco;
        if (_ciscoKeepAliveEligible && _settings.Current.KeepCiscoSessionsAlive) EnsureCiscoKeepAliveTimer();
    }

    private void EnsureCiscoKeepAliveTimer()
    {
        lock (_keepAliveGate)
        {
            if (_ciscoKeepAlive != null || _disposed) return;
            // Cisco IOS exec-timeout counts user input, not SSH transport keepalives. A space followed by a
            // backspace is harmless line-editor input that resets the idle timer without running a command.
            _ciscoKeepAlive = new System.Threading.Timer(_ => SendCiscoKeepAlive(), null, CiscoKeepAliveInterval, CiscoKeepAliveInterval);
        }
    }

    private void SendCiscoKeepAlive()
    {
        if (_disposed || _userDisconnect) return;
        if (!_settings.Current.KeepCiscoSessionsAlive || Status.State != ConnectionState.Connected) return;
        Send(Encoding.ASCII.GetBytes(" \x7f"));
    }

    private void StopCiscoKeepAlive()
    {
        System.Threading.Timer? timer;
        lock (_keepAliveGate)
        {
            timer = _ciscoKeepAlive;
            _ciscoKeepAlive = null;
        }
        try { timer?.Dispose(); } catch (Exception) { }
    }

    private void OnRemoteClosed(int generation, string reason)
    {
        if (generation != _connectGeneration || _userDisconnect || _disposed) return;
        if (Status.State is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Reconnecting) return;
        Interlocked.Increment(ref _connectGeneration);
        CloseLink();
        _sessionLog?.Note("Connection lost: " + reason);
        _audit.Record(AuditKind.Disconnect, "Connection lost: " + reason, Session);
        var auto = _settings.Resolve(Session).AutoReconnect == true;
        if (!auto)
        {
            SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Connection lost: " + reason, FailureKind.Network));
            return;
        }
        _ = ReconnectLoopAsync(reason);
    }

    private async Task ReconnectLoopAsync(string reason)
    {
        var policy = new ReconnectPolicy();
        var token = _lifetime?.Token ?? CancellationToken.None;
        for (var attempt = 1; ; attempt++)
        {
            var delay = policy.GetDelay(attempt);
            if (delay == null)
            {
                SetStatus(new ConnectionStatus(ConnectionState.Disconnected, $"Could not reconnect after {attempt - 1} attempts. ({reason})", FailureKind.Network));
                return;
            }
            SetStatus(new ConnectionStatus(ConnectionState.Reconnecting, $"Connection lost. Reconnecting (attempt {attempt}) in {delay.Value.TotalSeconds:0}s…"));
            try { await Task.Delay(delay.Value, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (_userDisconnect || _disposed) return;
            try
            {
                await OpenAsync(token, isReconnect: true).ConfigureAwait(false);
                Output?.Invoke(Encoding.UTF8.GetBytes("\r\n\x1b[38;5;114m[SessionCTRL] Reconnected.\x1b[0m\r\n"));
                return;
            }
            catch (ConnectionFailedException ex) when (ReconnectPolicy.IsRetryable(ex.Kind))
            {
                reason = ex.Message;
            }
            catch (ConnectionFailedException ex)
            {
                Fail(ex.Kind, ex.Message);
                return;
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Fail(FailureKind kind, string message)
        => SetStatus(new ConnectionStatus(kind == FailureKind.Cancelled ? ConnectionState.Disconnected : ConnectionState.Failed, message, kind));

    public void Send(string text) => Send(Encoding.UTF8.GetBytes(text));

    public void Send(byte[] data)
    {
        ShellStream? shell;
        lock (_gate) shell = _shell;
        if (shell == null || Status.State != ConnectionState.Connected) return;
        try
        {
            shell.Write(data, 0, data.Length);
            shell.Flush();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SshException or IOException)
        {
            OnRemoteClosed(_connectGeneration, ex.Message);
        }
    }

    public void Resize(uint cols, uint rows)
    {
        if (cols < 2 || rows < 2) return;
        _cols = cols;
        _rows = rows;
        ShellStream? shell;
        lock (_gate) shell = _shell;
        try { shell?.ChangeWindowSize(cols, rows, 0, 0); }
        catch (Exception ex) when (ex is ObjectDisposedException or SshException or InvalidOperationException) { }
    }

    public Task DisconnectAsync()
    {
        _userDisconnect = true;
        _lifetime?.Cancel();
        Interlocked.Increment(ref _connectGeneration);
        return Task.Run(() =>
        {
            var wasActive = Status.IsActive;
            CloseLink();
            _sessionLog?.Dispose();
            _sessionLog = null;
            if (wasActive) _audit.Record(AuditKind.Disconnect, "SSH disconnected by user", Session);
            SetStatus(new ConnectionStatus(ConnectionState.Disconnected, "Disconnected."));
        });
    }

    private void CloseLink()
    {
        StopCiscoKeepAlive();
        SshLink<SshClient>? link;
        ShellStream? shell;
        lock (_gate)
        {
            link = _link;
            shell = _shell;
            _link = null;
            _shell = null;
        }
        Tunnels.Detach();
        try { shell?.Dispose(); } catch (Exception) { }
        try { link?.Dispose(); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        StopCiscoKeepAlive();
        await DisconnectAsync().ConfigureAwait(false);
        _lifetime?.Dispose();
    }
}
