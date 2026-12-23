using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Networking;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App.ViewModels;

public enum PingTargetStatus { Pending, Online, Offline, Paused }

public sealed record PingIntervalOption(int Milliseconds, string Label);

/// <summary>
/// One target of the Ping monitor: runs a continuous (-t style) ping loop against <see cref="Host"/>, keeps
/// live statistics via <see cref="PingTargetTracker"/> and raises drop/recovery alerts through the owner tab.
/// </summary>
public sealed partial class PingTargetViewModel : ObservableObject, IDisposable
{
    private readonly Hub _hub;
    private readonly PingViewModel _owner;
    private readonly PingTargetTracker _tracker = new();
    private readonly object _routeGate = new();
    private CancellationTokenSource? _cts;
    private PingRouteMode _routeMode;
    private PingProxyEndpoint? _proxyEndpoint;
    private PingProxyClient? _proxyClient;
    private string _lastAddress = "";
    private bool _disposed;

    public PingTargetViewModel(string host, Hub hub, PingViewModel owner, PingRouteMode routeMode = PingRouteMode.Direct, PingProxyEndpoint? proxyEndpoint = null)
    {
        Host = host;
        _hub = hub;
        _owner = owner;
        _routeMode = Enum.IsDefined(typeof(PingRouteMode), routeMode) ? routeMode : PingRouteMode.Direct;
        _proxyEndpoint = _routeMode == PingRouteMode.Proxy ? proxyEndpoint : null;
        _proxyClient = CreateProxyClient(_proxyEndpoint);
        _detailText = "Pinging…";
    }

    public string Host { get; }
    public PingTargetTracker Tracker => _tracker;
    public PingRouteMode RouteMode { get { lock (_routeGate) return _routeMode; } }
    public bool IsProxyRoute => RouteMode == PingRouteMode.Proxy;
    public bool IsDirectRoute => RouteMode == PingRouteMode.Direct;
    public string RouteBadgeText
    {
        get
        {
            PingRouteMode mode;
            string? host;
            lock (_routeGate) { mode = _routeMode; host = _proxyEndpoint?.Host; }
            if (mode != PingRouteMode.Proxy) return "Direct · this PC";
            return string.IsNullOrWhiteSpace(host) ? "Proxy · not configured" : $"Proxy · via {host}";
        }
    }
    public string RouteTooltip
    {
        get
        {
            PingRouteMode mode;
            string? host;
            lock (_routeGate) { mode = _routeMode; host = _proxyEndpoint?.Host; }
            if (mode != PingRouteMode.Proxy)
                return "This target pings directly from this PC with local ICMP. Click the route badge to switch it to the proxy PC.";
            return string.IsNullOrWhiteSpace(host)
                ? "This target is set to use the proxy PC, but no proxy PC is configured. Click to switch to Direct, or configure Proxy PC in the header."
                : $"This target pings through the proxy PC {host}. Click the route badge to switch it to Direct.";
        }
    }
    public string RouteAutomationName => $"{Host} route: {RouteBadgeText}. Click to switch to {(IsProxyRoute ? "Direct" : "Proxy")}.";

    [ObservableProperty] private PingTargetStatus _state = PingTargetStatus.Pending;
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _averageText = "avg —";
    [ObservableProperty] private string _minMaxText = "min — · max —";
    [ObservableProperty] private string _lossText = "0.0%";
    [ObservableProperty] private string _countsText = "0 received · 0 lost";
    [ObservableProperty] private string _streakText = "waiting for first reply";
    [ObservableProperty] private string _detailText;
    [ObservableProperty] private IReadOnlyList<PingSample> _history = Array.Empty<PingSample>();
    [ObservableProperty] private bool _isMonitoring;
    [ObservableProperty] private string? _routeError;

    public string StatusText => State switch
    {
        PingTargetStatus.Online => "Online",
        PingTargetStatus.Offline => "Offline",
        PingTargetStatus.Paused => "Paused",
        _ => "Waiting",
    };
    public bool IsOnline => State == PingTargetStatus.Online;
    public bool IsOffline => State == PingTargetStatus.Offline;
    public bool IsPaused => State == PingTargetStatus.Paused;
    public bool IsPending => State == PingTargetStatus.Pending;
    public string LocationText => string.IsNullOrWhiteSpace(AddressText) ? "" : AddressText;

    partial void OnStateChanged(PingTargetStatus value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsPending));
    }

    partial void OnAddressTextChanged(string value) => OnPropertyChanged(nameof(LocationText));

    public void Start()
    {
        if (_disposed || _cts != null) return;
        var cts = new CancellationTokenSource();
        _cts = cts;
        IsMonitoring = true;
        if (State == PingTargetStatus.Paused)
        {
            State = !_tracker.HasResult ? PingTargetStatus.Pending : (_tracker.IsOnline ? PingTargetStatus.Online : PingTargetStatus.Offline);
            DetailText = State switch
            {
                PingTargetStatus.Online => string.IsNullOrEmpty(AddressText) ? "Reply received" : $"Reply from {AddressText}",
                PingTargetStatus.Offline => "Monitoring resumed",
                _ => "Pinging…",
            };
            RefreshTexts();
            History = _tracker.History;
        }
        _ = Task.Run(() => RunLoopAsync(cts));
    }

    public void Pause()
    {
        if (_disposed || _cts == null) return;
        var cts = _cts;
        _cts = null;
        IsMonitoring = false;
        try { cts.Cancel(); } catch (Exception) { }
        State = PingTargetStatus.Paused;
        StreakText = "paused";
        DetailText = "Monitoring paused. Press Resume all to continue.";
    }

    /// <summary>Restarts the loop without touching statistics (used when the interval changes).</summary>
    public void Restart()
    {
        if (_disposed) return;
        var old = _cts;
        _cts = null;
        try { old?.Cancel(); } catch (Exception) { }
        if (IsMonitoring) Start();
    }

    /// <summary>
    /// Changes this target's route (direct or through the proxy PC). Every target owns its own proxy client,
    /// so changing one task never alters the routing or live session of another task.
    /// </summary>
    public void SetRoute(PingRouteMode mode, PingProxyEndpoint? proxyEndpoint, bool restart = true)
    {
        if (_disposed) return;
        PingProxyClient? old;
        lock (_routeGate)
        {
            old = _proxyClient;
            _routeMode = Enum.IsDefined(typeof(PingRouteMode), mode) ? mode : PingRouteMode.Direct;
            _proxyEndpoint = _routeMode == PingRouteMode.Proxy ? proxyEndpoint : null;
            _proxyClient = CreateProxyClient(_proxyEndpoint);
        }
        try { old?.Dispose(); } catch (Exception) { }
        RouteError = null;
        OnPropertyChanged(nameof(RouteMode));
        OnPropertyChanged(nameof(IsProxyRoute));
        OnPropertyChanged(nameof(IsDirectRoute));
        OnPropertyChanged(nameof(RouteBadgeText));
        OnPropertyChanged(nameof(RouteTooltip));
        OnPropertyChanged(nameof(RouteAutomationName));
        if (restart && IsMonitoring) Restart();
    }

    /// <summary>Updates the proxy endpoint for a proxy-routed task; direct tasks ignore proxy profile changes.</summary>
    public void UpdateProxyEndpoint(PingProxyEndpoint? proxyEndpoint)
    {
        if (_disposed) return;
        bool proxy;
        lock (_routeGate) proxy = _routeMode == PingRouteMode.Proxy;
        if (!proxy) return;
        SetRoute(PingRouteMode.Proxy, proxyEndpoint);
    }

    private static PingProxyClient? CreateProxyClient(PingProxyEndpoint? endpoint)
    {
        if (endpoint == null) return null;
        try { return new PingProxyClient(endpoint.Host, endpoint.UserName, endpoint.Password, endpoint.Transport, endpoint.TempDir); }
        catch (ArgumentException) { return null; }
    }

    internal async Task<PingOutcome> PingOnceAsync(int timeoutMs, CancellationToken ct)
    {
        PingRouteMode mode;
        PingProxyClient? client;
        PingProxyEndpoint? endpoint;
        lock (_routeGate)
        {
            mode = _routeMode;
            client = _proxyClient;
            endpoint = _proxyEndpoint;
        }
        if (mode != PingRouteMode.Proxy)
            return await PingViewModel.LocalPingAsync(Host, timeoutMs, ct).ConfigureAwait(false);

        if (client == null)
        {
            var message = endpoint == null
                ? "No proxy PC is configured. Open 'Proxy PC' in the header, or switch this target to Direct."
                : $"The ping proxy {endpoint.Host} is not ready. Open 'Proxy PC' in the header and check the settings.";
            ReportProxyResult(null, message);
            return new PingOutcome(false, 0, "Proxy: " + message, null);
        }
        try
        {
            var outcome = await client.PingAsync(Host, timeoutMs, ct).ConfigureAwait(false);
            ReportProxyResult(client, null);
            return outcome;
        }
        catch (OperationCanceledException) { throw; }
        catch (PingProxyException ex)
        {
            ReportProxyResult(client, ex.Message);
            return new PingOutcome(false, 0, "Proxy: " + ex.Message, null);
        }
        catch (Exception ex)
        {
            ReportProxyResult(client, ex.Message);
            return new PingOutcome(false, 0, "Proxy: " + ex.Message, null);
        }
    }

    private void ReportProxyResult(PingProxyClient? client, string? error)
    {
        Hub.OnUi(() =>
        {
            if (_disposed) return;
            bool current;
            lock (_routeGate)
                current = client == null
                    ? _routeMode == PingRouteMode.Proxy && _proxyClient == null
                    : ReferenceEquals(_proxyClient, client);
            if (!current) return;
            RouteError = error;
            _owner.ReportProxyResult(client, error);
        });
    }

    private async Task RunLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var interval = _owner.IntervalMs;
                var timeout = Math.Max(500, interval);
                var started = Stopwatch.GetTimestamp();
                PingOutcome outcome;
                try
                {
                    outcome = await PingOnceAsync(timeout, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    outcome = new PingOutcome(false, 0, ex.Message, null);
                }
                if (ct.IsCancellationRequested) break;

                Hub.OnUi(() =>
                {
                    if (_disposed || !ReferenceEquals(_cts, cts) || ct.IsCancellationRequested) return;
                    ApplyOutcome(outcome);
                });

                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var wait = Math.Max(50, interval - elapsed);
                try { await Task.Delay((int)Math.Min(int.MaxValue, wait), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        catch (Exception ex)
        {
            try { _hub.Log.Warn("ping", $"Ping loop for {Host} stopped: {ex.Message}"); } catch (Exception) { }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
        }
    }

    private void ApplyOutcome(PingOutcome outcome)
    {
        if (_disposed) return;
        var alert = _tracker.Record(outcome, DateTimeOffset.Now);
        if (!string.IsNullOrEmpty(outcome.Address)) _lastAddress = outcome.Address!;
        AddressText = _lastAddress;
        State = outcome.Success ? PingTargetStatus.Online : PingTargetStatus.Offline;
        RefreshTexts(outcome);
        History = _tracker.History;
        if (alert is { } kind) _owner.HandleAlert(this, kind);
    }

    private void RefreshTexts(PingOutcome? outcome = null)
    {
        var t = _tracker;
        if (State == PingTargetStatus.Paused) return;
        if (!t.HasResult)
        {
            LatencyText = "—";
            AverageText = "avg —";
            MinMaxText = "min — · max —";
            LossText = "0.0%";
            CountsText = "0 received · 0 lost";
            StreakText = "waiting for first reply";
            return;
        }
        LatencyText = t.IsOnline ? $"{t.LastLatencyMs} ms" : "—";
        AverageText = t.Received > 0 ? $"avg {t.AverageLatencyMs:0} ms" : "avg —";
        MinMaxText = t.Received > 0 ? $"min {t.MinLatencyMs} · max {t.MaxLatencyMs} ms" : "min — · max —";
        LossText = $"{t.LossPercent:0.0}%";
        CountsText = $"{t.Received} received · {t.Lost} lost";
        StreakText = t.IsOnline
            ? (t.ConsecutiveSuccesses == 1 ? "1 reply in a row" : $"{t.ConsecutiveSuccesses} replies in a row")
            : (t.ConsecutiveFailures == 1 ? "1 failed ping in a row" : $"{t.ConsecutiveFailures} failed pings in a row");
        if (outcome != null)
            DetailText = outcome.Success
                ? (string.IsNullOrEmpty(outcome.Address) ? "Reply received" : $"Reply from {outcome.Address}")
                : (string.IsNullOrWhiteSpace(outcome.Error) ? "No reply" : outcome.Error!);
    }

    internal static string FormatAddress(IPAddress? address)
    {
        if (address == null) return "";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.ToString();
    }

    public static string DescribeStatus(IPStatus status) => status switch
    {
        IPStatus.TimedOut => "Request timed out",
        IPStatus.DestinationHostUnreachable => "Destination host unreachable",
        IPStatus.DestinationNetworkUnreachable => "Destination network unreachable",
        IPStatus.DestinationPortUnreachable => "Destination port unreachable",
        IPStatus.DestinationUnreachable => "Destination unreachable",
        IPStatus.TtlExpired => "TTL expired",
        IPStatus.TimeExceeded => "Time exceeded",
        IPStatus.PacketTooBig => "Packet too big",
        IPStatus.BadDestination => "Bad destination",
        IPStatus.BadRoute => "Bad route",
        IPStatus.SourceQuench => "Source quench",
        _ => status.ToString(),
    };

    internal static string DescribeException(PingException ex)
    {
        if (ex.InnerException is SocketException se)
        {
            return se.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData => "Unknown host",
                SocketError.NetworkUnreachable or SocketError.HostUnreachable => "Network or host unreachable",
                _ => se.Message,
            };
        }
        return ex.InnerException?.Message ?? ex.Message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var cts = _cts;
        _cts = null;
        IsMonitoring = false;
        try { cts?.Cancel(); } catch (Exception) { }
        PingProxyClient? client;
        lock (_routeGate) { client = _proxyClient; _proxyClient = null; }
        try { client?.Dispose(); } catch (Exception) { }
    }
}

/// <summary>
/// Ping monitor section: continuously pings several hosts in parallel (like several <c>ping -t</c> windows in
/// one view), showing live latency, packet loss and a latency history strip per target, and posts a notification
/// when a host that was replying stops responding (and when it recovers).
/// </summary>
public sealed partial class PingViewModel : TabViewModel, IDisposable
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly Dictionary<string, PingTargetViewModel> _targetsByHost = new(StringComparer.OrdinalIgnoreCase);
    private const string ProxyStateKey = "ping.proxy";
    private string _proxyHost = "";
    private string _proxyUserName = "";
    private string _proxyPassword = "";
    private ServiceTransportPreference _proxyTransport = ServiceTransportPreference.Auto;
    private bool _proxyRemember = true;
    private bool _disposed;

    public PingViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Intervals = new[]
        {
            new PingIntervalOption(1000, "1 second"),
            new PingIntervalOption(2000, "2 seconds"),
            new PingIntervalOption(5000, "5 seconds"),
        };
        _selectedInterval = Intervals[0];
        Title = "Ping monitor";
        LoadProxyPrefs();
        LoadTasks();
        UpdateSubtitle();
        UpdateProxyLabels();
    }

    public override string IconKey => "Icon.Ping";
    public ObservableCollection<PingTargetViewModel> Targets { get; } = new();
    public IReadOnlyList<PingIntervalOption> Intervals { get; }
    public int IntervalMs => SelectedInterval?.Milliseconds ?? 1000;

    [ObservableProperty] private PingIntervalOption _selectedInterval;
    [ObservableProperty] private string _newHost = "";
    [ObservableProperty] private string? _inputError;
    [ObservableProperty] private bool _allPaused;
    [ObservableProperty] private string? _proxyError;
    [ObservableProperty] private bool _proxyConnecting;
    [ObservableProperty] private ServiceTransportUsed? _proxyUsedTransport;

    public bool ProxyEnabled => !string.IsNullOrWhiteSpace(_proxyHost);
    public string ProxyButtonText => !ProxyEnabled ? "Proxy PC: not set"
        : ProxyConnecting ? $"Proxy PC: {_proxyHost} (connecting…)" : $"Proxy PC: {_proxyHost}";
    public string ProxyBadgeText
    {
        get
        {
            if (!ProxyEnabled) return "";
            if (ProxyConnecting) return $"via {_proxyHost} · connecting…";
            return ProxyUsedTransport is { } used ? $"via {_proxyHost} · {ServiceTransport.Label(used)}" : $"via {_proxyHost}";
        }
    }
    public string ProxyTooltip => !ProxyEnabled
        ? "Configure a proxy Windows computer for ping tasks set to Proxy. Each target card chooses Direct or Proxy independently."
        : $"Proxy tasks run from {_proxyHost} ({( _proxyTransport == ServiceTransportPreference.Auto ? "Auto: WinRM, SMB agent fallback" : _proxyTransport == ServiceTransportPreference.WinRm ? "WinRM only" : "SMB agent only")}). Each task card shows and chooses its own route (Direct or Proxy). Click to change the proxy PC settings.";

    public bool HasTargets => Targets.Count > 0;
    public bool IsEmpty => Targets.Count == 0;
    public bool CanClear => Targets.Count > 0;
    public string ToggleAllText => AllPaused ? "Resume all" : "Pause all";
    public int ProxyTaskCount => Targets.Count(t => t.RouteMode == PingRouteMode.Proxy);
    public int DirectTaskCount => Targets.Count(t => t.RouteMode == PingRouteMode.Direct);
    public string HeaderBadge => Targets.Count == 0
        ? "Idle"
        : $"{Targets.Count(t => t.State == PingTargetStatus.Online)} online · {Targets.Count(t => t.State == PingTargetStatus.Offline)} offline"
          + (Targets.Any(t => t.State == PingTargetStatus.Paused) ? $" · {Targets.Count(t => t.State == PingTargetStatus.Paused)} paused" : "")
          + (Targets.Any(t => t.State == PingTargetStatus.Pending) ? $" · {Targets.Count(t => t.State == PingTargetStatus.Pending)} waiting" : "");
    public string SummaryLine => (Targets.Count == 0
        ? "No targets yet"
        : $"{Targets.Count} target{(Targets.Count == 1 ? "" : "s")} · ping every {SelectedInterval.Label} in parallel · alerts on drop and recovery")
        + (Targets.Count == 0 ? "" : $" · {ProxyTaskCount} proxy · {DirectTaskCount} direct");

    partial void OnSelectedIntervalChanged(PingIntervalOption value)
    {
        if (value == null) return;
        OnPropertyChanged(nameof(SummaryLine));
        foreach (var t in Targets.ToList()) t.Restart();
    }

    partial void OnNewHostChanged(string value)
    {
        if (!string.IsNullOrEmpty(InputError)) InputError = null;
    }

    partial void OnAllPausedChanged(bool value) => OnPropertyChanged(nameof(ToggleAllText));
    partial void OnProxyConnectingChanged(bool value)
    {
        OnPropertyChanged(nameof(ProxyButtonText));
        OnPropertyChanged(nameof(ProxyBadgeText));
    }
    partial void OnProxyUsedTransportChanged(ServiceTransportUsed? value)
    {
        OnPropertyChanged(nameof(ProxyBadgeText));
        OnPropertyChanged(nameof(ProxyTooltip));
    }

    [RelayCommand]
    private void AddHost() => AddHosts(NewHost);

    /// <summary>
    /// Adds one or more hosts (comma/space/semicolon separated) to the monitor and starts pinging them.
    /// New tasks default to Proxy when a proxy PC is configured (the previous global behavior) and Direct otherwise.
    /// </summary>
    public int AddHosts(string? text, bool reportErrors = true)
        => AddHosts(text, reportErrors, forcedRoute: null);

    private int AddHosts(string? text, bool reportErrors, PingRouteMode? forcedRoute)
    {
        if (_disposed) return 0;
        if (reportErrors) InputError = null;
        var hosts = PingAddressParser.Parse(text);
        if (hosts.Count == 0)
        {
            if (reportErrors && !string.IsNullOrWhiteSpace(text))
                InputError = "Enter a hostname or IP address (for example 8.8.8.8 or router.local). Separate several with commas or spaces.";
            return 0;
        }

        var added = 0;
        var duplicates = 0;
        foreach (var host in hosts)
        {
            if (_targetsByHost.ContainsKey(host)) { duplicates++; continue; }
            var mode = forcedRoute is { } m && Enum.IsDefined(typeof(PingRouteMode), m)
                ? m
                : PingTaskStateStore.DefaultMode(ProxyEnabled);
            CreateTarget(host, mode).Start();
            added++;
        }

        if (reportErrors && added == 0 && duplicates > 0)
            InputError = duplicates == 1 ? $"{hosts[0]} is already being monitored." : "Those hosts are already being monitored.";
        if (added > 0 && reportErrors) NewHost = "";
        if (added > 0) SaveTasks();
        RefreshSummary();
        return added;
    }

    private PingTargetViewModel CreateTarget(string host, PingRouteMode mode)
    {
        var target = new PingTargetViewModel(host, _hub, this, mode, mode == PingRouteMode.Proxy ? CurrentProxyEndpoint() : null);
        target.PropertyChanged += OnTargetPropertyChanged;
        _targetsByHost[host] = target;
        Targets.Add(target);
        return target;
    }

    private void LoadTasks()
    {
        IReadOnlyList<PingTaskState> saved;
        try { saved = PingTaskStateStore.Deserialize(_hub.Store.GetState(PingTaskStateStore.StateKey), ProxyEnabled); }
        catch (Exception) { return; }
        foreach (var task in saved)
        {
            if (_targetsByHost.ContainsKey(task.Host)) continue;
            CreateTarget(task.Host, task.Mode).Start();
        }
    }

    private void SaveTasks()
    {
        try
        {
            var state = Targets.Select(t => new PingTaskState(t.Host, t.RouteMode)).ToList();
            _hub.Store.SetState(PingTaskStateStore.StateKey, PingTaskStateStore.Serialize(state));
        }
        catch (Exception) { /* non-fatal task persistence */ }
    }

    [RelayCommand]
    private void RemoveTarget(PingTargetViewModel? target)
    {
        if (target == null) return;
        target.PropertyChanged -= OnTargetPropertyChanged;
        target.Dispose();
        Targets.Remove(target);
        _targetsByHost.Remove(target.Host);
        SaveTasks();
        RefreshSummary();
    }

    [RelayCommand]
    private async Task ToggleTargetRouteAsync(PingTargetViewModel? target)
    {
        if (target == null || _disposed) return;
        if (target.RouteMode == PingRouteMode.Proxy)
        {
            SetTargetRoute(target, PingRouteMode.Direct);
            return;
        }
        if (!ProxyEnabled)
        {
            var request = await _hub.Dialogs.ShowAsync(new PingProxyDialog(CurrentProxyRequest()));
            if (request == null) return;
            if (!request.UseProxy)
            {
                _hub.Notify.Info("Proxy PC not set", "Enter a proxy computer to route this target through it. The target stays direct.");
                return;
            }
            await ApplyProxyAsync(request);
        }
        SetTargetRoute(target, PingRouteMode.Proxy);
    }

    private void SetTargetRoute(PingTargetViewModel target, PingRouteMode mode)
    {
        if (_disposed || target.RouteMode == mode) return;
        target.SetRoute(mode, mode == PingRouteMode.Proxy ? CurrentProxyEndpoint() : null);
        SaveTasks();
        RefreshSummary();
        RefreshProxyError();
    }

    [RelayCommand]
    private void ToggleAll()
    {
        if (Targets.Count == 0) return;
        var pause = !AllPaused;
        foreach (var t in Targets)
        {
            if (pause) { if (t.IsMonitoring) t.Pause(); }
            else { if (!t.IsMonitoring) t.Start(); }
        }
        RefreshSummary();
    }

    [RelayCommand]
    private void ClearAll()
    {
        foreach (var t in Targets.ToList())
        {
            t.PropertyChanged -= OnTargetPropertyChanged;
            t.Dispose();
        }
        Targets.Clear();
        _targetsByHost.Clear();
        InputError = null;
        SaveTasks();
        RefreshSummary();
    }

    private void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PingTargetViewModel.State) or nameof(PingTargetViewModel.IsMonitoring)) RefreshSummary();
        else if (e.PropertyName is nameof(PingTargetViewModel.RouteMode) or nameof(PingTargetViewModel.RouteError)) RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (_disposed) return;
        AllPaused = Targets.Count > 0 && Targets.All(t => !t.IsMonitoring);
        OnPropertyChanged(nameof(ProxyTaskCount));
        OnPropertyChanged(nameof(DirectTaskCount));
        OnPropertyChanged(nameof(HasTargets));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(HeaderBadge));
        OnPropertyChanged(nameof(SummaryLine));
        RefreshProxyError();
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        var routes = Targets.Count == 0 ? "" : $" · {ProxyTaskCount} proxy · {DirectTaskCount} direct";
        Subtitle = (Targets.Count == 0
            ? "Continuous ping to multiple hosts"
            : $"{Targets.Count} target{(Targets.Count == 1 ? "" : "s")} · {Targets.Count(t => t.State == PingTargetStatus.Online)} online · {Targets.Count(t => t.State == PingTargetStatus.Offline)} offline") + routes;
    }

    /// <summary>Runs one ping attempt directly from this PC with local ICMP.</summary>
    internal static async Task<PingOutcome> LocalPingAsync(string host, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var buffer = new byte[32];
            var reply = await ping.SendPingAsync(host, TimeSpan.FromMilliseconds(timeoutMs), buffer, new PingOptions(64, false), ct).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
                return new PingOutcome(true, (int)Math.Max(0, reply.RoundtripTime), null, PingTargetViewModel.FormatAddress(reply.Address));
            return new PingOutcome(false, 0, PingTargetViewModel.DescribeStatus(reply.Status), PingTargetViewModel.FormatAddress(reply.Address));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (PingException ex) { return new PingOutcome(false, 0, PingTargetViewModel.DescribeException(ex), null); }
        catch (Exception ex) { return new PingOutcome(false, 0, ex.Message, null); }
    }

    internal void ReportProxyResult(PingProxyClient? client, string? error)
    {
        if (_disposed) return;
        if (client?.UsedTransport is { } used) ProxyUsedTransport = used;
        ProxyConnecting = false;
        RefreshProxyError();
    }

    private void RefreshProxyError()
    {
        if (_disposed) return;
        var message = Targets
            .Where(t => t.RouteMode == PingRouteMode.Proxy && !string.IsNullOrWhiteSpace(t.RouteError))
            .Select(t => t.RouteError!)
            .FirstOrDefault();
        if (!string.Equals(ProxyError, message, StringComparison.Ordinal)) ProxyError = message;
        if (ProxyConnecting && Targets.All(t => t.RouteMode != PingRouteMode.Proxy || !t.IsMonitoring)) ProxyConnecting = false;
    }

    private PingProxyEndpoint? CurrentProxyEndpoint()
    {
        if (!ProxyEnabled) return null;
        return new PingProxyEndpoint(
            _proxyHost,
            string.IsNullOrWhiteSpace(_proxyUserName) ? null : _proxyUserName,
            string.IsNullOrEmpty(_proxyUserName) ? "" : _proxyPassword,
            _proxyTransport,
            Path.Combine(_hub.Paths.DataRoot, "temp"));
    }

    [RelayCommand]
    private async Task ChangeProxyAsync()
    {
        var request = await _hub.Dialogs.ShowAsync(new PingProxyDialog(CurrentProxyRequest()));
        if (request != null) await ApplyProxyAsync(request);
    }

    public PingProxyRequest CurrentProxyRequest()
        => new(ProxyEnabled, _proxyHost, string.IsNullOrWhiteSpace(_proxyUserName) ? null : _proxyUserName,
            string.IsNullOrWhiteSpace(_proxyUserName) || string.IsNullOrEmpty(_proxyPassword) ? null : _proxyPassword,
            _proxyTransport, _proxyRemember);

    private sealed class PingProxyPrefs
    {
        public string Host { get; set; } = "";
        public string? UserName { get; set; }
        public ServiceTransportPreference Transport { get; set; }
        public bool Remember { get; set; } = true;
    }

    private void LoadProxyPrefs()
    {
        var json = _hub.Store.GetState(ProxyStateKey);
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var prefs = JsonSerializer.Deserialize<PingProxyPrefs>(json);
            if (prefs == null || !PingAddressParser.IsValidHost(prefs.Host)) return;
            _proxyHost = prefs.Host.Trim();
            _proxyUserName = (prefs.UserName ?? "").Trim();
            _proxyTransport = Enum.IsDefined(typeof(ServiceTransportPreference), prefs.Transport) ? prefs.Transport : ServiceTransportPreference.Auto;
            _proxyRemember = prefs.Remember;
            // A remembered user name needs its password again after a restart; proxy tasks ask for it in the banner.
        }
        catch (JsonException) { /* ignore corrupt preference */ }
    }

    private void SaveProxyPrefs()
    {
        try
        {
            if (!ProxyEnabled || !_proxyRemember)
            {
                _hub.Store.SetState(ProxyStateKey, "");
                return;
            }
            var prefs = new PingProxyPrefs { Host = _proxyHost, UserName = string.IsNullOrWhiteSpace(_proxyUserName) ? null : _proxyUserName, Transport = _proxyTransport, Remember = true };
            _hub.Store.SetState(ProxyStateKey, JsonSerializer.Serialize(prefs));
        }
        catch (Exception) { /* non-fatal preference save */ }
    }

    private Task ApplyProxyAsync(PingProxyRequest request)
    {
        if (request.UseProxy)
        {
            _proxyHost = request.Host.Trim();
            _proxyUserName = (request.UserName ?? "").Trim();
            _proxyPassword = _proxyUserName.Length > 0 ? (request.Password ?? "") : "";
        }
        else
        {
            _proxyHost = "";
            _proxyUserName = "";
            _proxyPassword = "";
        }
        _proxyTransport = request.Transport;
        _proxyRemember = request.Remember;
        SaveProxyPrefs();
        var endpoint = CurrentProxyEndpoint();
        ProxyError = null;
        ProxyUsedTransport = null;
        var proxyTargets = Targets.Where(t => t.RouteMode == PingRouteMode.Proxy).ToList();
        ProxyConnecting = ProxyEnabled && proxyTargets.Any(t => t.IsMonitoring);
        UpdateProxyLabels();
        // Only tasks that actually use the proxy are updated/restarted; direct tasks keep their live loops untouched.
        foreach (var t in proxyTargets) t.UpdateProxyEndpoint(endpoint);
        if (!ProxyEnabled)
        {
            _hub.Notify.Info("Proxy PC cleared", proxyTargets.Count > 0
                ? "Tasks set to Proxy need a proxy PC again, or switch them to Direct. Direct tasks are unchanged."
                : "New ping targets will run directly unless you configure a proxy PC.");
            return Task.CompletedTask;
        }
        _hub.Notify.Info("Proxy PC saved", proxyTargets.Count > 0
            ? $"Proxy tasks now run from {_proxyHost}. Direct tasks are unchanged."
            : $"New ping targets will use {_proxyHost} by default. Click a task's route badge to switch it to Proxy or Direct.");
        return Task.CompletedTask;
    }

    private void UpdateProxyLabels()
    {
        OnPropertyChanged(nameof(ProxyEnabled));
        OnPropertyChanged(nameof(ProxyButtonText));
        OnPropertyChanged(nameof(ProxyBadgeText));
        OnPropertyChanged(nameof(ProxyTooltip));
        OnPropertyChanged(nameof(SummaryLine));
        UpdateSubtitle();
    }

    /// <summary>Called on the UI thread after a target records a drop or recovery alert.</summary>
    public void HandleAlert(PingTargetViewModel target, PingAlertKind kind)
    {
        if (_disposed) return;
        var t = target.Tracker;
        var address = string.IsNullOrWhiteSpace(target.AddressText) ? "" : $" ({target.AddressText})";
        if (kind == PingAlertKind.Drop)
        {
            var replies = $"{t.Received} successful {(t.Received == 1 ? "reply" : "replies")}";
            var avg = t.Received > 0 ? $" Average reply time was {t.AverageLatencyMs:0} ms." : "";
            var detail = string.IsNullOrWhiteSpace(target.DetailText) ? "" : $" {target.DetailText}.";
            var message = $"{target.Host}{address} stopped responding after {replies}.{avg}{detail}";
            _hub.Notify.Warning($"Ping drop: {target.Host}", message, "Open monitor", () => _main.OpenPing());
            _hub.Tray.Notify("SessionCTRL ping alert", $"{target.Host}{address} is not responding.");
            _hub.Log.Warn("ping", $"Drop: {message}");
        }
        else if (kind == PingAlertKind.Recovery)
        {
            var down = FormatDuration(t.LastDowntime);
            var message = $"{target.Host}{address} is replying again after {down} down. Reply time {t.LastLatencyMs} ms.";
            _hub.Notify.Success($"Ping restored: {target.Host}", message, "Open monitor", () => _main.OpenPing());
            _hub.Tray.Notify("SessionCTRL ping alert", $"{target.Host} is back online.");
            _hub.Log.Info("ping", $"Recovered: {message}");
        }
    }

    private static string FormatDuration(TimeSpan d)
    {
        if (d.TotalSeconds < 1) return "less than a second";
        if (d.TotalSeconds < 60) return $"{d.TotalSeconds:0} second{((int)Math.Round(d.TotalSeconds) == 1 ? "" : "s")}";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}m {d.Seconds}s";
        return $"{(int)d.TotalHours}h {d.Minutes}m";
    }

    public override Task<bool> CloseAsync()
    {
        Dispose();
        return Task.FromResult(true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var t in Targets)
        {
            t.PropertyChanged -= OnTargetPropertyChanged;
            t.Dispose();
        }
        Targets.Clear();
        _targetsByHost.Clear();
    }
}

/// <summary>Immutable snapshot of the ping proxy PC profile captured by one proxy-routed ping task (kept in memory only).</summary>
public sealed record PingProxyEndpoint(string Host, string? UserName, string Password, ServiceTransportPreference Transport, string TempDir);

public sealed record PingProxyTransportOption(ServiceTransportPreference Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record PingProxyRequest(bool UseProxy, string Host, string? UserName, string? Password, ServiceTransportPreference Transport, bool Remember);

/// <summary>Dialog for configuring the proxy Windows computer used by ping tasks whose route is set to Proxy.</summary>
public sealed partial class PingProxyDialog : DialogBase<PingProxyRequest>
{
    public PingProxyDialog(PingProxyRequest? current = null)
    {
        Title = "Ping proxy PC";
        Width = 600;
        TransportOptions = new[]
        {
            new PingProxyTransportOption(ServiceTransportPreference.Auto, "Auto: WinRM first, fall back to SMB agent"),
            new PingProxyTransportOption(ServiceTransportPreference.WinRm, "WinRM only (PowerShell remoting)"),
            new PingProxyTransportOption(ServiceTransportPreference.SmbAgent, "SMB agent only (TCP 445 + administrator credentials)"),
        };
        _transport = TransportOptions.FirstOrDefault(o => o.Value == (current?.Transport ?? ServiceTransportPreference.Auto)) ?? TransportOptions[0];
        _useProxy = current == null || (current.UseProxy || string.IsNullOrWhiteSpace(current.Host));
        _proxyHost = current?.Host ?? "";
        _proxyUserName = current?.UserName ?? "";
        InitialPassword = current?.Password ?? "";
        _remember = current?.Remember ?? true;
    }

    public IReadOnlyList<PingProxyTransportOption> TransportOptions { get; }
    public string InitialPassword { get; }

    [ObservableProperty] private bool _useProxy;
    [ObservableProperty] private string _proxyHost;
    [ObservableProperty] private string _proxyUserName;
    [ObservableProperty] private PingProxyTransportOption _transport;
    [ObservableProperty] private bool _remember;
    [ObservableProperty] private string? _error;

    public bool UseDirect
    {
        get => !UseProxy;
        set { if (value) UseProxy = false; }
    }

    partial void OnUseProxyChanged(bool value)
    {
        OnPropertyChanged(nameof(UseDirect));
        Error = null;
    }

    partial void OnProxyHostChanged(string value) => Error = null;

    internal void Accept(string password)
    {
        Error = null;
        if (!UseProxy)
        {
            Complete(new PingProxyRequest(false, "", null, null, Transport?.Value ?? ServiceTransportPreference.Auto, Remember));
            return;
        }
        var host = (ProxyHost ?? "").Trim().Trim('"');
        if (host.Length == 0 || !PingAddressParser.IsValidHost(host))
        {
            Error = "Enter a valid proxy computer name or IP address (no spaces, scheme or path), for example 10.0.0.25 or PROXY-PC.";
            return;
        }
        var user = (ProxyUserName ?? "").Trim();
        if (user.Length > 0 && string.IsNullOrEmpty(password))
        {
            Error = "Enter the password for the proxy user, or clear the user name to use your current Windows user (WinRM only).";
            return;
        }
        if (user.Length == 0 && string.IsNullOrEmpty(password))
        {
            // Current Windows user over WinRM. The SMB agent needs explicit credentials.
            if ((Transport?.Value ?? ServiceTransportPreference.Auto) == ServiceTransportPreference.SmbAgent)
            {
                Error = "The SMB agent proxy needs a user name and password for a local administrator on the proxy computer. WinRM can use your current Windows user.";
                return;
            }
            Complete(new PingProxyRequest(true, host, null, null, Transport?.Value ?? ServiceTransportPreference.Auto, Remember));
            return;
        }
        Complete(new PingProxyRequest(true, host, user.Length > 0 ? user : null, user.Length > 0 ? password : null, Transport?.Value ?? ServiceTransportPreference.Auto, Remember));
    }
}
