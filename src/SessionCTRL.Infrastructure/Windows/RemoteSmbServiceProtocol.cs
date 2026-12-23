using System.Buffers.Binary;
using System.Text.Json;
using SessionCTRL.Core.Windows;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>An error returned by the remote services agent or its named-pipe transport.</summary>
public sealed class RemoteSmbServiceException : Exception
{
    public uint? ErrorCode { get; }
    public RemoteSmbServiceException(string message, uint? errorCode = null, Exception? inner = null) : base(message, inner) { ErrorCode = errorCode; }
}

public sealed record RemoteServiceResponse(bool Ok, IReadOnlyList<WindowsServiceInfo>? Services, string? Status, string? Error, uint? ErrorCode);

/// <summary>
/// Framed JSON protocol spoken with the remote agent's services mode (<c>--mode services</c>).
/// Frames are [1 byte type][4 byte little-endian length][payload]; type 1 carries UTF-8 JSON, type 3 is close.
/// Requests: {"id":1,"op":"list"} or {"id":2,"op":"start|stop|restart","name":"Spooler"}.
/// Responses: {"id":1,"ok":true,"services":[...]} / {"id":2,"ok":true,"status":"Running"} / {"id":N,"ok":false,"error":"...","code":5}.
/// </summary>
public static class RemoteSmbServiceProtocol
{
    public const byte FrameJson = 1;
    public const byte FrameExit = 2;
    public const byte FrameClose = 3;
    public const int MaxFrame = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class AgentResponse
    {
        public long Id { get; set; }
        public bool Ok { get; set; }
        public List<WindowsServiceInfo>? Services { get; set; }
        public string? Status { get; set; }
        public string? Error { get; set; }
        public uint? Code { get; set; }
    }

    public static string BuildRequest(long id, string operation, string? serviceName = null, string? userName = null)
    {
        var payload = new Dictionary<string, object?> { ["id"] = id, ["op"] = operation };
        if (serviceName != null) payload["name"] = serviceName;
        if (userName != null) payload["user"] = userName;
        return JsonSerializer.Serialize(payload);
    }

    public static RemoteServiceResponse ParseResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new RemoteSmbServiceException("The remote services agent returned an empty response.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("ok", out var okElement)
                || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new RemoteSmbServiceException("The remote services agent returned an unreadable response.");
            var response = doc.RootElement.Deserialize<AgentResponse>(JsonOptions)
                ?? throw new RemoteSmbServiceException("The remote services agent returned an unreadable response.");
            return new RemoteServiceResponse(response.Ok, response.Services, response.Status, response.Error, response.Code);
        }
        catch (JsonException ex)
        {
            throw new RemoteSmbServiceException("The remote services agent returned an invalid JSON response: " + ex.Message, null, ex);
        }
    }

    public static string DescribeError(uint? code, string? message)
    {
        var text = (message ?? "").Trim();
        if (text.Length == 0)
            text = code is { } c ? $"The remote service agent failed with Windows error {c}." : "The remote service agent reported an error.";
        if (code == 5 && !text.Contains("administrator", StringComparison.OrdinalIgnoreCase) && !text.Contains("permission", StringComparison.OrdinalIgnoreCase))
            text += " The remote agent runs as LocalSystem; check that the service name is correct and that it accepts control requests.";
        return text;
    }

    public static async Task WriteFrameAsync(Stream stream, byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (payload.Length > MaxFrame) throw new RemoteSmbServiceException("The request is too large for the remote services agent.");
        var header = new byte[5];
        header[0] = type;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), payload.Length);
        await stream.WriteAsync(header.AsMemory(), ct).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<(byte Type, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[5];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false)) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (length < 0 || length > MaxFrame) throw new RemoteSmbServiceException("The remote services agent sent a malformed frame.");
        var payload = new byte[length];
        if (length > 0 && !await ReadExactAsync(stream, payload, ct).ConfigureAwait(false)) return null;
        return (header[0], payload);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct).ConfigureAwait(false);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}
