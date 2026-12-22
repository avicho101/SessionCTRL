using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Networking;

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
    private CancellationTokenSource? _cts;
    private string _lastAddress = "";
    private bool _disposed;

    public PingTargetViewModel(string host, Hub hub, PingViewModel owner)
    {
        Host = host;
        _hub = hub;
        _owner = owner;
        _detailText = "Pinging…";
    }

    public string Host { get; }
    public PingTargetTracker Tracker => _tracker;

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

    private async Task RunLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            using var ping = new Ping();
            var buffer = new byte[32];
            while (!ct.IsCancellationRequested)
            {
                var interval = _owner.IntervalMs;
                var timeout = Math.Max(500, interval);
                var started = Stopwatch.GetTimestamp();
                PingOutcome outcome;
                try
                {
                    var reply = await ping.SendPingAsync(Host, TimeSpan.FromMilliseconds(timeout), buffer, new PingOptions(64, false), ct).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success)
                        outcome = new PingOutcome(true, (int)Math.Max(0, reply.RoundtripTime), null, FormatAddress(reply.Address));
                    else
                        outcome = new PingOutcome(false, 0, DescribeStatus(reply.Status), FormatAddress(reply.Address));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (PingException ex)
                {
                    outcome = new PingOutcome(false, 0, DescribeException(ex), null);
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

    private static string FormatAddress(IPAddress? address)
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

    private static string DescribeException(PingException ex)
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
        UpdateSubtitle();
    }

    public override string IconKey => "Icon.Ping";
    public ObservableCollection<PingTargetViewModel> Targets { get; } = new();
    public IReadOnlyList<PingIntervalOption> Intervals { get; }
    public int IntervalMs => SelectedInterval?.Milliseconds ?? 1000;

    [ObservableProperty] private PingIntervalOption _selectedInterval;
    [ObservableProperty] private string _newHost = "";
    [ObservableProperty] private string? _inputError;
    [ObservableProperty] private bool _allPaused;

    public bool HasTargets => Targets.Count > 0;
    public bool IsEmpty => Targets.Count == 0;
    public bool CanClear => Targets.Count > 0;
    public string ToggleAllText => AllPaused ? "Resume all" : "Pause all";
    public string HeaderBadge => Targets.Count == 0
        ? "Idle"
        : $"{Targets.Count(t => t.State == PingTargetStatus.Online)} online · {Targets.Count(t => t.State == PingTargetStatus.Offline)} offline"
          + (Targets.Any(t => t.State == PingTargetStatus.Paused) ? $" · {Targets.Count(t => t.State == PingTargetStatus.Paused)} paused" : "")
          + (Targets.Any(t => t.State == PingTargetStatus.Pending) ? $" · {Targets.Count(t => t.State == PingTargetStatus.Pending)} waiting" : "");
    public string SummaryLine => Targets.Count == 0
        ? "No targets yet"
        : $"{Targets.Count} target{(Targets.Count == 1 ? "" : "s")} · ping every {SelectedInterval.Label} in parallel · alerts on drop and recovery";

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

    [RelayCommand]
    private void AddHost() => AddHosts(NewHost);

    /// <summary>Adds one or more hosts (comma/space/semicolon separated) to the monitor and starts pinging them.</summary>
    public int AddHosts(string? text, bool reportErrors = true)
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
            var target = new PingTargetViewModel(host, _hub, this);
            target.PropertyChanged += OnTargetPropertyChanged;
            _targetsByHost[host] = target;
            Targets.Add(target);
            target.Start();
            added++;
        }

        if (reportErrors && added == 0 && duplicates > 0)
            InputError = duplicates == 1 ? $"{hosts[0]} is already being monitored." : "Those hosts are already being monitored.";
        if (added > 0 && reportErrors) NewHost = "";
        RefreshSummary();
        return added;
    }

    [RelayCommand]
    private void RemoveTarget(PingTargetViewModel? target)
    {
        if (target == null) return;
        target.PropertyChanged -= OnTargetPropertyChanged;
        target.Dispose();
        Targets.Remove(target);
        _targetsByHost.Remove(target.Host);
        RefreshSummary();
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
        RefreshSummary();
    }

    private void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PingTargetViewModel.State) or nameof(PingTargetViewModel.IsMonitoring)) RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (_disposed) return;
        AllPaused = Targets.Count > 0 && Targets.All(t => !t.IsMonitoring);
        OnPropertyChanged(nameof(HasTargets));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(HeaderBadge));
        OnPropertyChanged(nameof(SummaryLine));
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        Subtitle = Targets.Count == 0
            ? "Continuous ping to multiple hosts"
            : $"{Targets.Count} target{(Targets.Count == 1 ? "" : "s")} · {Targets.Count(t => t.State == PingTargetStatus.Online)} online · {Targets.Count(t => t.State == PingTargetStatus.Offline)} offline";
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
