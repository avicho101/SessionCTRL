using System.Buffers.Binary;
using System.Text;

namespace SessionCTRL.Infrastructure.Tftp;

public enum TftpOpcode : ushort { Rrq = 1, Wrq = 2, Data = 3, Ack = 4, Error = 5, Oack = 6 }

/// <summary>TFTP error codes (RFC 1350, RFC 2347).</summary>
public enum TftpErrorCode : ushort
{
    NotDefined = 0,
    FileNotFound = 1,
    AccessViolation = 2,
    DiskFull = 3,
    IllegalOperation = 4,
    UnknownTransferId = 5,
    FileExists = 6,
    NoSuchUser = 7,
    OptionNegotiationFailed = 8,
}

/// <summary>A parsed read or write request.</summary>
public sealed record TftpRequest(TftpOpcode Opcode, string FileName, string Mode, IReadOnlyDictionary<string, string> Options);

/// <summary>Packet encoding and decoding for TFTP (RFC 1350) with options (RFC 2347/2348/2349, RFC 7440).</summary>
public static class TftpPacket
{
    public const int DefaultBlockSize = 512;
    public const int MinBlockSize = 8;
    public const int MaxBlockSize = 65464;
    private static readonly Encoding Ascii = Encoding.ASCII;

    public static TftpOpcode? OpcodeOf(ReadOnlySpan<byte> packet)
        => packet.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(packet) is var op && op is >= 1 and <= 6 ? (TftpOpcode)op : null;

    /// <summary>Parses an RRQ/WRQ. Returns null with a reason for malformed requests (treated as untrusted input).</summary>
    public static TftpRequest? ParseRequest(ReadOnlySpan<byte> packet, out string? error)
    {
        error = null;
        var op = OpcodeOf(packet);
        if (op is not (TftpOpcode.Rrq or TftpOpcode.Wrq)) { error = "Not a read or write request."; return null; }
        if (packet.Length > 2048) { error = "Request too long."; return null; }
        var fields = new List<string>();
        var rest = packet[2..];
        while (rest.Length > 0)
        {
            var end = rest.IndexOf((byte)0);
            if (end < 0) { error = "Request is not terminated."; return null; }
            var text = Ascii.GetString(rest[..end]);
            if (text.Any(char.IsControl)) { error = "Request contains control characters."; return null; }
            fields.Add(text);
            rest = rest[(end + 1)..];
        }
        if (fields.Count < 2 || fields[0].Length == 0) { error = "Request has no file name or mode."; return null; }
        var mode = fields[1].ToLowerInvariant();
        if (mode is not ("octet" or "netascii")) { error = mode == "mail" ? "Mail mode is not supported." : $"Unknown transfer mode \"{fields[1]}\"."; return null; }
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 2; i + 1 < fields.Count; i += 2)
            if (fields[i].Length > 0) options[fields[i]] = fields[i + 1];
        return new TftpRequest(op.Value, fields[0], mode, options);
    }

    public static byte[] Request(TftpOpcode op, string file, string mode, IReadOnlyDictionary<string, string>? options = null)
    {
        var ms = new MemoryStream();
        Span<byte> head = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(head, (ushort)op);
        ms.Write(head);
        void Str(string s) { ms.Write(Ascii.GetBytes(s)); ms.WriteByte(0); }
        Str(file);
        Str(mode);
        if (options != null) foreach (var (k, v) in options) { Str(k); Str(v); }
        return ms.ToArray();
    }

    public static byte[] Data(ushort block, ReadOnlySpan<byte> payload)
    {
        var p = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(p, (ushort)TftpOpcode.Data);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), block);
        payload.CopyTo(p.AsSpan(4));
        return p;
    }

    public static byte[] Ack(ushort block)
    {
        var p = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(p, (ushort)TftpOpcode.Ack);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), block);
        return p;
    }

    public static byte[] Error(TftpErrorCode code, string message)
    {
        // The wire format is ASCII: fold typographic quotes so clients do not show "?".
        message = message.Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u2019', '\'');
        var text = Ascii.GetBytes(message.Length > 200 ? message[..200] : message);
        var p = new byte[5 + text.Length];
        BinaryPrimitives.WriteUInt16BigEndian(p, (ushort)TftpOpcode.Error);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)code);
        text.CopyTo(p.AsSpan(4));
        return p;
    }

    public static byte[] Oack(IReadOnlyDictionary<string, string> options)
    {
        var ms = new MemoryStream();
        ms.WriteByte(0);
        ms.WriteByte((byte)TftpOpcode.Oack);
        foreach (var (k, v) in options) { ms.Write(Ascii.GetBytes(k)); ms.WriteByte(0); ms.Write(Ascii.GetBytes(v)); ms.WriteByte(0); }
        return ms.ToArray();
    }

    /// <summary>Block number of a DATA or ACK packet.</summary>
    public static ushort Block(ReadOnlySpan<byte> packet) => packet.Length >= 4 ? BinaryPrimitives.ReadUInt16BigEndian(packet[2..]) : (ushort)0;

    public static (TftpErrorCode Code, string Message) ParseError(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 4) return (TftpErrorCode.NotDefined, "");
        var code = (TftpErrorCode)BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        var text = packet[4..];
        var end = text.IndexOf((byte)0);
        var msg = Ascii.GetString(end >= 0 ? text[..end] : text);
        return (code, new string(msg.Where(c => !char.IsControl(c)).Take(200).ToArray()));
    }

    public static Dictionary<string, string> ParseOack(ReadOnlySpan<byte> packet)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parts = Ascii.GetString(packet[2..]).Split('\0');
        for (var i = 0; i + 1 < parts.Length; i += 2) if (parts[i].Length > 0) d[parts[i]] = parts[i + 1];
        return d;
    }

    /// <summary>Converts native Windows text to netascii: CRLF stays, bare LF becomes CRLF, bare CR becomes CR NUL.</summary>
    public static byte[] ToNetAscii(ReadOnlySpan<byte> data)
    {
        var o = new MemoryStream(data.Length + data.Length / 16);
        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            if (b == (byte)'\r')
            {
                if (i + 1 < data.Length && data[i + 1] == (byte)'\n') { o.WriteByte(13); o.WriteByte(10); i++; }
                else { o.WriteByte(13); o.WriteByte(0); }
            }
            else if (b == (byte)'\n') { o.WriteByte(13); o.WriteByte(10); }
            else o.WriteByte(b);
        }
        return o.ToArray();
    }
}

/// <summary>
/// Maps a client-supplied TFTP file name onto the server's root folder. Client names are untrusted: absolute
/// paths, drive letters, "..", alternate data streams, device names, links and anything that would leave the
/// root are refused.
/// </summary>
public static class TftpPaths
{
    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string? Resolve(string root, string requested, out string? error)
    {
        error = null;
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var name = requested.Replace('/', '\\').TrimStart('\\');
        if (name.Length == 0 || name.Length > 240) { error = "Invalid file name."; return null; }
        if (name.Contains(':') || name.StartsWith("\\\\", StringComparison.Ordinal) || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || name.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0)
        { error = "Invalid file name."; return null; }
        var parts = name.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var trimmed = part.TrimEnd('.', ' ');
            if (part is "." or ".." || trimmed.Length == 0) { error = "Path segments \".\" and \"..\" are not allowed."; return null; }
            var stem = trimmed.Split('.')[0];
            if (DeviceNames.Contains(stem)) { error = "Device names are not allowed."; return null; }
        }
        var full = Path.GetFullPath(Path.Combine(fullRoot, string.Join('\\', parts)));
        if (!full.StartsWith(fullRoot + "\\", StringComparison.OrdinalIgnoreCase)) { error = "The path is outside the server folder."; return null; }
        // Refuse links anywhere below the root so a junction or symlink cannot point outside it.
        var cur = fullRoot;
        foreach (var part in parts)
        {
            cur = Path.Combine(cur, part);
            FileSystemInfo info = Directory.Exists(cur) ? new DirectoryInfo(cur) : new FileInfo(cur);
            if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) { error = "Links are not served."; return null; }
        }
        return full;
    }
}
