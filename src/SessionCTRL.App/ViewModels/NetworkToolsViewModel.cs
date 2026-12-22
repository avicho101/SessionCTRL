using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Networking;
using SessionCTRL.Infrastructure.Networking;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public sealed record SavedHostOption(string Label, string Host, string? MacAddress = null)
{
    public override string ToString() => Label;
}

/// <summary>
/// Local network tools tab: ping, traceroute, TCP port check, DNS lookup and Wake-on-LAN in one diagnostics page
/// to test reachability before connecting.
/// </summary>
public sealed partial class NetworkToolsViewModel : TabViewModel
{
    private readonly Hub _hub;
    private readonly NetworkDiagnosticsService _service = new();
    private CancellationTokenSource? _cts;

    public NetworkToolsViewModel(Hub hub)
    {
        _hub = hub;
        Title = "Network tools";
        LoadSavedHosts();
        hub.Store.Changed += (_, e) => { if (e.Kind is DataKind.Sessions) Hub.OnUi(LoadSavedHosts); };
    }

    public override string IconKey => "Icon.Globe";
    public ObservableCollection<SavedHostOption> SavedHosts { get; } = new();
    public ObservableCollection<SavedHostOption> SavedMacHosts { get; } = new();
    public ObservableCollection<string> PingLines { get; } = new();
    public ObservableCollection<string> TraceLines { get; } = new();
    public ObservableCollection<string> DnsLines { get; } = new();

    [ObservableProperty] private string _host = "";
    [ObservableProperty] private SavedHostOption? _selectedSavedHost;
    [ObservableProperty] private string _pingCountText = "4";
    [ObservableProperty] private string _traceMaxHopsText = "30";
    [ObservableProperty] private string _portText = "443";
    [ObservableProperty] private string _macAddress = "";
    [ObservableProperty] private SavedHostOption? _selectedMacHost;
    [ObservableProperty] private string? _tcpResult;
    [ObservableProperty] private bool _isTcpOpen;
    [ObservableProperty] private string? _wolStatus;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _busyText;
    [ObservableProperty] private bool _isBusy;

    public bool IsIdle => !IsBusy;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasTcpResult => !string.IsNullOrEmpty(TcpResult);
    public bool HasWolStatus => !string.IsNullOrEmpty(WolStatus);

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsIdle));
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnTcpResultChanged(string? value) => OnPropertyChanged(nameof(HasTcpResult));
    partial void OnWolStatusChanged(string? value) => OnPropertyChanged(nameof(HasWolStatus));

    partial void OnSelectedSavedHostChanged(SavedHostOption? value)
    {
        if (value != null) Host = value.Host;
    }

    partial void OnSelectedMacHostChanged(SavedHostOption? value)
    {
        if (value?.MacAddress is { Length: > 0 } mac) MacAddress = mac;
    }

    private void LoadSavedHosts()
    {
        var previousHost = SelectedSavedHost;
        var previousMac = SelectedMacHost;
        SavedHosts.Clear();
        SavedMacHosts.Clear();
        foreach (var s in _hub.Store.Sessions.Where(s => !s.IsTemplate && !string.IsNullOrWhiteSpace(s.Host))
                     .OrderByDescending(s => s.LastConnectedUtc ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            SavedHosts.Add(new SavedHostOption($"{s.Name} — {s.Host}", s.Host));
            if (WakeOnLan.TryParseMac(s.MacAddress, out var bytes))
                SavedMacHosts.Add(new SavedHostOption($"{s.Name} — {WakeOnLan.FormatMac(bytes)}", s.Host, WakeOnLan.FormatMac(bytes)));
        }
        SelectedSavedHost = previousHost != null ? SavedHosts.FirstOrDefault(h => h.Host == previousHost.Host) : null;
        SelectedMacHost = previousMac != null ? SavedMacHosts.FirstOrDefault(h => h.MacAddress == previousMac.MacAddress) : null;
        OnPropertyChanged(nameof(SavedHosts));
        OnPropertyChanged(nameof(SavedMacHosts));
    }

    private async Task RunAsync(string busy, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        Error = null;
        IsBusy = true;
        BusyText = busy;
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            BusyText = "Cancelled.";
        }
        catch (Exception ex)
        {
            Error = Core.Security.Redactor.Redact(ex.Message);
            BusyText = null;
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private bool RequireHost(out string host)
    {
        host = (Host ?? "").Trim();
        if (host.Length > 0) return true;
        Error = "Enter a host name or IP address first (or pick a saved session).";
        return false;
    }

    [RelayCommand]
    private void Ping()
    {
        if (IsBusy || !RequireHost(out var host)) return;
        var count = int.TryParse(PingCountText, out var c) ? Math.Clamp(c, 1, 20) : 4;
        PingCountText = count.ToString();
        _hub.Fire(() => RunAsync($"Pinging {host}…", async ct =>
        {
            PingLines.Clear();
            PingLines.Add($"Pinging {host} with 32 bytes of data:");
            var progress = new Progress<PingProbeResult>(r => PingLines.Add(FormatProbe(r)));
            var results = await _service.PingAsync(host, count, 2000, progress, ct);
            if (results.Count == 0) return;
            var received = results.Count(r => r.Success);
            var lost = results.Count - received;
            var summary = $"Packets: Sent = {results.Count}, Received = {received}, Lost = {lost} ({lost * 100.0 / results.Count:0}% loss)";
            if (received > 0)
            {
                var times = results.Where(r => r.Success).Select(r => r.LatencyMs).ToList();
                summary += $"; Minimum = {times.Min()} ms, Maximum = {times.Max()} ms, Average = {times.Average():0} ms";
            }
            PingLines.Add(summary);
            BusyText = received == results.Count ? $"{host} replied to all {results.Count} probes." : $"{host}: {received} of {results.Count} probes answered.";
        }));
    }

    [RelayCommand]
    private void Trace()
    {
        if (IsBusy || !RequireHost(out var host)) return;
        var maxHops = int.TryParse(TraceMaxHopsText, out var m) ? Math.Clamp(m, 1, 30) : 30;
        TraceMaxHopsText = maxHops.ToString();
        _hub.Fire(() => RunAsync($"Tracing route to {host}…", async ct =>
        {
            TraceLines.Clear();
            TraceLines.Add($"Tracing route to {host} over a maximum of {maxHops} hops:");
            var progress = new Progress<TraceHopResult>(h => TraceLines.Add(FormatHop(h)));
            var result = await _service.TracerouteAsync(host, maxHops, 1500, progress, ct);
            if (!string.Equals(result.ResolvedAddress, host, StringComparison.OrdinalIgnoreCase))
                TraceLines.Add($"Target address: {result.ResolvedAddress}");
            var reached = result.Hops.LastOrDefault()?.Reached == true;
            TraceLines.Add(reached ? "Trace complete." : $"Trace stopped after {result.Hops.Count} hop(s) without a reply from the destination.");
            BusyText = reached ? $"Route to {host} found in {result.Hops.Count} hop(s)." : "Trace finished: the destination did not answer.";
        }));
    }

    [RelayCommand]
    private void CheckPort()
    {
        if (IsBusy || !RequireHost(out var host)) return;
        if (!int.TryParse((PortText ?? "").Trim(), out var port) || port is < 1 or > 65535)
        {
            Error = "Enter a TCP port between 1 and 65535 (for example 22, 80, 443, 3389).";
            return;
        }
        _hub.Fire(() => RunAsync($"Checking TCP {host}:{port}…", async ct =>
        {
            var result = await _service.CheckTcpPortAsync(host, port, 3000, ct);
            IsTcpOpen = result.Open;
            TcpResult = result.Open
                ? $"OPEN — {host}:{port} accepted a TCP connection in {result.ElapsedMs} ms."
                : $"CLOSED or blocked — {host}:{port}: {result.Error} ({result.ElapsedMs} ms).";
            BusyText = result.Open ? $"Port {port} is open on {host}." : $"Port {port} did not accept a connection on {host}.";
        }));
    }

    [RelayCommand]
    private void Dns()
    {
        if (IsBusy || !RequireHost(out var host)) return;
        _hub.Fire(() => RunAsync($"Looking up {host}…", async ct =>
        {
            DnsLines.Clear();
            var result = await _service.DnsLookupAsync(host, ct);
            DnsLines.Add(result.Reverse ? $"Reverse lookup (PTR) for {host}" : $"DNS lookup for {host}");
            if (result.Error != null)
            {
                DnsLines.Add(result.Error);
                BusyText = "DNS lookup failed.";
                return;
            }
            DnsLines.Add($"Host name: {result.HostName}");
            if (result.Addresses.Count == 0) DnsLines.Add("Addresses: (none)");
            else
            {
                DnsLines.Add("Addresses:");
                foreach (var address in result.Addresses) DnsLines.Add("  " + address);
            }
            if (result.Aliases.Count > 0)
            {
                DnsLines.Add("Aliases:");
                foreach (var alias in result.Aliases) DnsLines.Add("  " + alias);
            }
            BusyText = $"{host}: {result.Addresses.Count} address(es) found.";
        }));
    }

    [RelayCommand]
    private void SendWol()
    {
        if (IsBusy) return;
        if (!WakeOnLan.TryParseMac(MacAddress, out var mac))
        {
            Error = "Enter a valid MAC address such as AA:BB:CC:DD:EE:FF (or pick a saved PC).";
            return;
        }
        _hub.Fire(() => RunAsync("Sending Wake-on-LAN magic packet…", async ct =>
        {
            var canonical = WakeOnLan.FormatMac(mac);
            var sent = await _hub.WakeOnLan.SendAsync(canonical, ct);
            if (sent > 0)
            {
                _hub.Audit.Record(AuditKind.WakeOnLan, $"Sent Wake-on-LAN magic packet to {canonical} from Network tools");
                WolStatus = $"Magic packet sent to {canonical} from {sent} broadcast target(s). The PC usually starts within a few seconds; use Ping or TCP port check to see when it is up.";
                _hub.Notify.Info("Wake-on-LAN packet sent", $"{canonical} — {sent} broadcast target(s).");
            }
            else
            {
                WolStatus = "Windows did not accept a broadcast magic packet. Check that a network adapter is connected.";
            }
            BusyText = sent > 0 ? $"Wake-on-LAN packet sent to {canonical}." : "Wake-on-LAN packet was not sent.";
        }));
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Clear()
    {
        PingLines.Clear();
        TraceLines.Clear();
        DnsLines.Clear();
        TcpResult = null;
        WolStatus = null;
        IsTcpOpen = false;
        Error = null;
        BusyText = null;
    }

    private static string FormatProbe(PingProbeResult r)
    {
        if (r.Success) return $"Reply from {r.Address}: bytes=32 time={r.LatencyMs}ms TTL={(r.Ttl is { } ttl ? ttl.ToString() : "?")}";
        if (r.Status == "Timed out") return "Request timed out.";
        if (r.Status == "Error") return "Error: " + (r.Error ?? "The ping could not be sent.");
        return $"Reply: {r.Status}";
    }

    private static string FormatHop(TraceHopResult h)
    {
        if (h.Address != null && h.LatencyMs is { } ms)
            return $"{h.Ttl,2}  {ms,4} ms  {h.Address}{(h.Reached ? "  (destination reached)" : "")}";
        return $"{h.Ttl,2}  {h.Status}";
    }
}
