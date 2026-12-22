using SessionCTRL.Core.Models;
using Renci.SshNet;

namespace SessionCTRL.Infrastructure.Ssh;

public enum TunnelState { Stopped, Running, Failed }

/// <summary>A port forward attached to a live SSH connection.</summary>
public sealed class Tunnel
{
    internal ForwardedPort? Port;
    internal bool WantRunning;

    public Tunnel(PortForwardRule rule, string sessionName)
    {
        Rule = rule;
        SessionName = sessionName;
    }

    public PortForwardRule Rule { get; }
    public string SessionName { get; }
    public TunnelState State { get; internal set; }
    public string? Error { get; internal set; }
    public int ActiveBindPort { get; internal set; }
    public long RequestCount { get; internal set; }

    public string Description => Rule.Kind switch
    {
        PortForwardKind.Local => $"{Rule.BindHost}:{(ActiveBindPort > 0 ? ActiveBindPort : Rule.BindPort)} → {Rule.TargetHost}:{Rule.TargetPort}",
        PortForwardKind.Remote => $"remote {Rule.BindHost}:{Rule.BindPort} → {Rule.TargetHost}:{Rule.TargetPort}",
        _ => $"SOCKS {Rule.BindHost}:{(ActiveBindPort > 0 ? ActiveBindPort : Rule.BindPort)}",
    };
}

/// <summary>Starts and stops local, remote and dynamic forwards on one <see cref="SshClient"/>.</summary>
public sealed class TunnelManager
{
    private readonly object _gate = new();
    private readonly List<Tunnel> _tunnels = new();
    private SshClient? _client;

    public event EventHandler? Changed;

    public IReadOnlyList<Tunnel> Tunnels { get { lock (_gate) return _tunnels.ToList(); } }

    public void Initialize(IEnumerable<PortForwardRule> rules, string sessionName)
    {
        lock (_gate)
        {
            _tunnels.Clear();
            foreach (var r in rules) _tunnels.Add(new Tunnel(r.Clone(), sessionName));
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Attaches to a (re)connected client and starts tunnels that are marked auto-start or were running.</summary>
    public void Attach(SshClient client, bool startAuto)
    {
        List<Tunnel> toStart;
        lock (_gate)
        {
            _client = client;
            foreach (var t in _tunnels) { t.Port = null; t.State = TunnelState.Stopped; }
            toStart = _tunnels.Where(t => t.WantRunning || (startAuto && t.Rule.AutoStart)).ToList();
        }
        foreach (var t in toStart) Start(t);
    }

    public void Detach()
    {
        lock (_gate)
        {
            // WantRunning is kept so running tunnels come back after a reconnect.
            foreach (var t in _tunnels)
            {
                StopPort(t);
                if (t.State == TunnelState.Running) t.State = TunnelState.Stopped;
            }
            _client = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Tunnel Add(PortForwardRule rule, string sessionName)
    {
        var t = new Tunnel(rule, sessionName);
        lock (_gate) _tunnels.Add(t);
        Changed?.Invoke(this, EventArgs.Empty);
        return t;
    }

    public void Remove(Tunnel t)
    {
        Stop(t);
        lock (_gate) _tunnels.Remove(t);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Start(Tunnel t)
    {
        SshClient? client;
        lock (_gate) client = _client;
        if (client == null || !client.IsConnected)
        {
            t.State = TunnelState.Failed;
            t.Error = "The SSH connection is not active.";
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        try
        {
            StopPort(t);
            t.WantRunning = true;
            var r = t.Rule;
            ForwardedPort port = r.Kind switch
            {
                PortForwardKind.Local => new ForwardedPortLocal(NormalizeBind(r.BindHost), (uint)r.BindPort, r.TargetHost!, (uint)r.TargetPort),
                PortForwardKind.Remote => new ForwardedPortRemote(NormalizeBind(r.BindHost), (uint)r.BindPort, r.TargetHost!, (uint)r.TargetPort),
                _ => new ForwardedPortDynamic(NormalizeBind(r.BindHost), (uint)r.BindPort),
            };
            port.Exception += (_, e) =>
            {
                t.Error = e.Exception.Message;
                Changed?.Invoke(this, EventArgs.Empty);
            };
            port.RequestReceived += (_, _) =>
            {
                t.RequestCount++;
                Changed?.Invoke(this, EventArgs.Empty);
            };
            client.AddForwardedPort(port);
            port.Start();
            t.Port = port;
            t.ActiveBindPort = port switch
            {
                ForwardedPortLocal l => (int)l.BoundPort,
                ForwardedPortDynamic d => (int)d.BoundPort,
                ForwardedPortRemote rr => (int)rr.BoundPort,
                _ => r.BindPort,
            };
            t.State = TunnelState.Running;
            t.Error = null;
        }
        catch (Exception ex)
        {
            t.State = TunnelState.Failed;
            t.Error = ex is System.Net.Sockets.SocketException se && se.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse
                ? $"Port {t.Rule.BindPort} is already in use on this computer."
                : ex.Message;
            StopPort(t);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Stop(Tunnel t)
    {
        StopPort(t);
        t.WantRunning = false;
        t.State = TunnelState.Stopped;
        t.Error = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void StopAll()
    {
        foreach (var t in Tunnels) Stop(t);
    }

    private void StopPort(Tunnel t)
    {
        var port = t.Port;
        t.Port = null;
        t.ActiveBindPort = 0;
        if (port == null) return;
        try
        {
            if (port.IsStarted) port.Stop();
            _client?.RemoveForwardedPort(port);
            port.Dispose();
        }
        catch (Exception) { /* connection may already be gone */ }
    }

    private static string NormalizeBind(string host) => host is "" or "*" ? "0.0.0.0" : host == "localhost" ? "127.0.0.1" : host;
}
