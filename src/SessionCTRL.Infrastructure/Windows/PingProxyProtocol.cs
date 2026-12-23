using System.Text.Json;
using SessionCTRL.Core.Networking;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>Raised when a ping proxy transport cannot connect or loses its connection (distinct from a target that simply does not reply).</summary>
public sealed class PingProxyException : Exception
{
    public uint? ErrorCode { get; }
    public PingProxyException(string message, uint? errorCode = null, Exception? inner = null) : base(message, inner) { ErrorCode = errorCode; }
}

/// <summary>One parsed reply from the remote ping proxy (SMB agent or WinRM helper).</summary>
public sealed record PingProxyResponse(bool Ok, bool Success, int LatencyMs, string? Address, string? Status, string? Error, uint? ErrorCode);

/// <summary>First line emitted by the WinRM ping proxy PowerShell process.</summary>
public sealed record PingProxyReady(bool Ready, string? Error);

/// <summary>
/// JSON protocol shared by the ping proxy transports and the SMB remote agent's <c>op:"ping"</c> request.
/// Request: <c>{"id":1,"op":"ping","host":"8.8.8.8","timeoutMs":1000}</c>.
/// Reply: <c>{"id":1,"ok":true,"success":true,"latencyMs":12,"address":"8.8.8.8","status":"Success","error":null}</c>.
/// </summary>
public static class PingProxyProtocol
{
    public static string BuildRequest(long id, string host, int timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("A ping target is required.", nameof(host));
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["op"] = "ping",
            ["host"] = host.Trim(),
            ["timeoutMs"] = Math.Clamp(timeoutMs, 1, 60000),
        });
    }

    public static PingProxyResponse ParseResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new PingProxyException("The ping proxy returned an empty response.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("ok", out var ok)
                || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new PingProxyException("The ping proxy returned an unreadable response.");
            var r = doc.RootElement;
            bool success = r.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            int latency = r.TryGetProperty("latencyMs", out var l) && l.TryGetInt32(out var ms) ? Math.Max(0, ms) : 0;
            string? address = r.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            string? status = r.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null;
            string? error = r.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null;
            uint? code = r.TryGetProperty("code", out var c) && c.TryGetUInt32(out var uc) ? uc : null;
            return new PingProxyResponse(ok.GetBoolean(), success, latency, address, status, error, code);
        }
        catch (JsonException ex)
        {
            throw new PingProxyException("The ping proxy returned invalid JSON: " + ex.Message, null, ex);
        }
    }

    public static PingProxyReady ParseReady(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new PingProxyException("The WinRM ping proxy returned no startup message.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("ready", out var ready)
                || ready.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new PingProxyException("The WinRM ping proxy returned an unreadable startup message.");
            string? error = doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            return new PingProxyReady(ready.GetBoolean(), error);
        }
        catch (JsonException ex)
        {
            throw new PingProxyException("The WinRM ping proxy returned invalid JSON: " + ex.Message, null, ex);
        }
    }

    /// <summary>Turns a remote <see cref="System.Net.NetworkInformation.IPStatus"/> name or exception text into a readable ping failure reason.</summary>
    public static string DescribeFailure(string? status, string? error)
    {
        if (!string.IsNullOrWhiteSpace(error)) return error.Trim();
        return (status ?? "").Trim() switch
        {
            "TimedOut" => "Request timed out",
            "DestinationHostUnreachable" => "Destination host unreachable",
            "DestinationNetworkUnreachable" => "Destination network unreachable",
            "DestinationPortUnreachable" => "Destination port unreachable",
            "DestinationUnreachable" => "Destination unreachable",
            "TtlExpired" => "TTL expired",
            "TimeExceeded" => "Time exceeded",
            "PacketTooBig" => "Packet too big",
            "BadDestination" => "Bad destination",
            "BadRoute" => "Bad route",
            "SourceQuench" => "Source quench",
            "Error" => "Ping failed on the proxy",
            "" => "No reply",
            var s => s,
        };
    }
}
