using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Infrastructure.Connections;

public enum ConnectionKind { Terminal, Files, RemoteDesktop }

/// <summary>Base for every live connection (terminal, file browser, remote desktop). Status changes flow through the registry.</summary>
public abstract class ConnectionHandle
{
    private ConnectionStatus _status = ConnectionStatus.Idle;

    protected ConnectionHandle(Session session, ConnectionKind kind)
    {
        Session = session;
        Kind = kind;
    }

    public Guid HandleId { get; } = Guid.NewGuid();
    public Session Session { get; protected set; }
    public ConnectionKind Kind { get; }
    public ConnectionStatus Status => _status;
    public DateTimeOffset? ConnectedSince { get; private set; }
    /// <summary>Human-readable route, e.g. "bastion:22 → db:22".</summary>
    public string? Route { get; protected set; }
    /// <summary>Protocol details for the connection info panel (cipher, server version...).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Details { get; protected set; } = Array.Empty<KeyValuePair<string, string>>();

    public event EventHandler<ConnectionStatus>? StatusChanged;

    protected void SetStatus(ConnectionStatus status)
    {
        if (status.State == ConnectionState.Connected && _status.State != ConnectionState.Connected) ConnectedSince = DateTimeOffset.Now;
        if (status.State is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Idle) ConnectedSince = null;
        _status = status with { Since = DateTimeOffset.Now };
        StatusChanged?.Invoke(this, _status);
    }

    public void UpdateSession(Session session) => Session = session;
}

/// <summary>Central list of live connections so every tab, panel and the tray stay consistent.</summary>
public sealed class ConnectionRegistry
{
    private readonly object _gate = new();
    private readonly List<ConnectionHandle> _handles = new();

    public event EventHandler<ConnectionHandle>? Added;
    public event EventHandler<ConnectionHandle>? Removed;
    public event EventHandler<ConnectionHandle>? StatusChanged;

    public IReadOnlyList<ConnectionHandle> Handles { get { lock (_gate) return _handles.ToList(); } }

    public int ActiveCount { get { lock (_gate) return _handles.Count(h => h.Status.IsActive); } }

    public void Register(ConnectionHandle handle)
    {
        lock (_gate)
        {
            if (_handles.Contains(handle)) return;
            _handles.Add(handle);
        }
        handle.StatusChanged += OnStatusChanged;
        Added?.Invoke(this, handle);
    }

    public void Unregister(ConnectionHandle handle)
    {
        bool removed;
        lock (_gate) removed = _handles.Remove(handle);
        if (!removed) return;
        handle.StatusChanged -= OnStatusChanged;
        Removed?.Invoke(this, handle);
    }

    /// <summary>Aggregated state of a saved session across all its open connections (used by the explorer).</summary>
    public ConnectionState? GetSessionState(Guid sessionId)
    {
        lock (_gate)
        {
            var states = _handles.Where(h => h.Session.Id == sessionId).Select(h => h.Status.State).ToList();
            if (states.Count == 0) return null;
            if (states.Contains(ConnectionState.Connected)) return ConnectionState.Connected;
            if (states.Contains(ConnectionState.Reconnecting)) return ConnectionState.Reconnecting;
            if (states.Contains(ConnectionState.Connecting)) return ConnectionState.Connecting;
            if (states.Contains(ConnectionState.Failed)) return ConnectionState.Failed;
            return ConnectionState.Disconnected;
        }
    }

    private void OnStatusChanged(object? sender, ConnectionStatus e)
    {
        if (sender is ConnectionHandle h) StatusChanged?.Invoke(this, h);
    }
}
