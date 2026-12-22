using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SessionCTRL.Infrastructure.Networking;

public sealed record PingProbeResult(bool Success, string? Address, int LatencyMs, int? Ttl, string Status, string? Error = null);

public sealed record TraceHopResult(int Ttl, bool Reached, string? Address, int? LatencyMs, string Status);

public sealed record TracerouteResult(string Target, string ResolvedAddress, IReadOnlyList<TraceHopResult> Hops);

public sealed record TcpPortResult(bool Open, string Host, int Port, int ElapsedMs, string? Error = null);

public sealed record DnsLookupResult(string Query, bool Reverse, string? HostName, IReadOnlyList<string> Addresses, IReadOnlyList<string> Aliases, string? Error = null);

/// <summary>Local network diagnostics: ping, traceroute (ICMP with increasing TTL), TCP port check and DNS lookup.</summary>
public sealed class NetworkDiagnosticsService
{
    public async Task<IReadOnlyList<PingProbeResult>> PingAsync(string host, int count = 4, int timeoutMs = 2000, IProgress<PingProbeResult>? progress = null, CancellationToken ct = default)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0) throw new ArgumentException("Enter a host name or IP address.");
        count = Math.Clamp(count, 1, 20);
        timeoutMs = Math.Clamp(timeoutMs, 250, 30000);
        var results = new List<PingProbeResult>();
        byte[] buffer = new byte[32];
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            PingProbeResult probe;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(host, timeoutMs, buffer, new PingOptions(128, true)).WaitAsync(ct).ConfigureAwait(false);
                probe = MapReply(reply);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is PingException or SocketException or ArgumentException or InvalidOperationException)
            {
                probe = new PingProbeResult(false, null, 0, null, "Error", Describe(ex));
            }
            results.Add(probe);
            progress?.Report(probe);
            if (probe.Status == "Error") break;
        }
        return results;
    }

    private static PingProbeResult MapReply(PingReply reply)
    {
        switch (reply.Status)
        {
            case IPStatus.Success:
                return new PingProbeResult(true, reply.Address?.ToString(), (int)reply.RoundtripTime, reply.Options?.Ttl, "Success");
            case IPStatus.TimedOut:
                return new PingProbeResult(false, null, 0, null, "Timed out");
            default:
                return new PingProbeResult(false, reply.Address?.ToString(), 0, null, reply.Status.ToString());
        }
    }

    /// <summary>Sends ICMP echo requests with increasing TTL (1..maxHops) and reports each hop until the target answers.</summary>
    public async Task<TracerouteResult> TracerouteAsync(string target, int maxHops = 30, int timeoutMs = 1500, IProgress<TraceHopResult>? progress = null, CancellationToken ct = default)
    {
        target = (target ?? "").Trim();
        if (target.Length == 0) throw new ArgumentException("Enter a host name or IP address.");
        maxHops = Math.Clamp(maxHops, 1, 64);
        timeoutMs = Math.Clamp(timeoutMs, 250, 10000);

        IPAddress address;
        if (IPAddress.TryParse(target, out var literal)) address = literal;
        else
        {
            IPAddress[] list;
            try { list = await Dns.GetHostAddressesAsync(target, ct).ConfigureAwait(false); }
            catch (SocketException ex) { throw new InvalidOperationException($"Could not resolve “{target}”: {ex.Message}", ex); }
            address = list.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? list.FirstOrDefault()
                ?? throw new InvalidOperationException($"No address was found for “{target}”.");
        }

        var hops = new List<TraceHopResult>();
        byte[] buffer = new byte[32];
        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            TraceHopResult hop;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(address, timeoutMs, buffer, new PingOptions(ttl, true)).WaitAsync(ct).ConfigureAwait(false);
                switch (reply.Status)
                {
                    case IPStatus.Success:
                        hop = new TraceHopResult(ttl, true, reply.Address?.ToString(), (int)reply.RoundtripTime, "Destination reached");
                        break;
                    case IPStatus.TtlExpired:
                        hop = new TraceHopResult(ttl, false, reply.Address?.ToString(), (int)reply.RoundtripTime, "Hop");
                        break;
                    case IPStatus.TimedOut:
                        hop = new TraceHopResult(ttl, false, null, null, "Request timed out");
                        break;
                    default:
                        hop = new TraceHopResult(ttl, false, reply.Address is { } ra && !ra.Equals(IPAddress.Any) ? ra.ToString() : null, null, reply.Status.ToString());
                        break;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException or ArgumentException)
            {
                hop = new TraceHopResult(ttl, false, null, null, "Error: " + Describe(ex));
            }
            hops.Add(hop);
            progress?.Report(hop);
            if (hop.Reached || hop.Status.StartsWith("Error:", StringComparison.Ordinal)) break;
        }
        return new TracerouteResult(target, address.ToString(), hops);
    }

    public async Task<TcpPortResult> CheckTcpPortAsync(string host, int port, int timeoutMs = 3000, CancellationToken ct = default)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0) return new TcpPortResult(false, host, port, 0, "Enter a host name or IP address.");
        if (port is < 1 or > 65535) return new TcpPortResult(false, host, port, 0, "Port must be between 1 and 65535.");
        var sw = Stopwatch.StartNew();
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Math.Clamp(timeoutMs, 100, 60000));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            sw.Stop();
            return new TcpPortResult(true, host, port, (int)sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new TcpPortResult(false, host, port, (int)sw.ElapsedMilliseconds, $"Timed out after {sw.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException) { throw; }
        catch (SocketException ex)
        {
            sw.Stop();
            var reason = ex.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "Connection refused (nothing is listening on that port, or a firewall rejected it)",
                SocketError.HostNotFound => "Host not found",
                SocketError.HostUnreachable => "Host unreachable",
                SocketError.NetworkUnreachable => "Network unreachable",
                SocketError.TimedOut => "Connection timed out",
                SocketError.AccessDenied => "Connection blocked by a firewall or security policy",
                _ => ex.Message,
            };
            return new TcpPortResult(false, host, port, (int)sw.ElapsedMilliseconds, reason);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            sw.Stop();
            return new TcpPortResult(false, host, port, (int)sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<DnsLookupResult> DnsLookupAsync(string query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new DnsLookupResult(query, false, null, Array.Empty<string>(), Array.Empty<string>(), "Enter a host name or IP address.");
        if (IPAddress.TryParse(query, out var ip))
        {
            try
            {
                var entry = await Dns.GetHostEntryAsync(ip).WaitAsync(ct).ConfigureAwait(false);
                var addresses = entry.AddressList.Select(a => a.ToString()).Distinct().ToList();
                return new DnsLookupResult(query, true, entry.HostName, addresses.Count > 0 ? addresses : new List<string> { ip.ToString() }, entry.Aliases.ToList());
            }
            catch (OperationCanceledException) { throw; }
            catch (SocketException ex) { return new DnsLookupResult(query, true, null, Array.Empty<string>(), Array.Empty<string>(), "Reverse lookup failed: " + DescribeDns(ex)); }
            catch (ArgumentException ex) { return new DnsLookupResult(query, true, null, Array.Empty<string>(), Array.Empty<string>(), ex.Message); }
        }
        try
        {
            var entry = await Dns.GetHostEntryAsync(query).WaitAsync(ct).ConfigureAwait(false);
            var addresses = entry.AddressList.Select(a => a.ToString()).Distinct().ToList();
            return new DnsLookupResult(query, false, entry.HostName, addresses, entry.Aliases.ToList());
        }
        catch (OperationCanceledException) { throw; }
        catch (SocketException ex) { return new DnsLookupResult(query, false, null, Array.Empty<string>(), Array.Empty<string>(), "Lookup failed: " + DescribeDns(ex)); }
        catch (ArgumentException ex) { return new DnsLookupResult(query, false, null, Array.Empty<string>(), Array.Empty<string>(), ex.Message); }
    }

    private static string DescribeDns(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.HostNotFound => "host not found (DNS has no record for that name).",
        SocketError.NoData => "no address records were found for that name.",
        SocketError.TryAgain => "the DNS server did not answer (temporary failure).",
        SocketError.TimedOut => "the DNS lookup timed out.",
        _ => ex.Message,
    };

    private static string Describe(Exception ex)
    {
        var e = ex;
        while (e is PingException && e.InnerException != null) e = e.InnerException;
        return e.Message;
    }
}
