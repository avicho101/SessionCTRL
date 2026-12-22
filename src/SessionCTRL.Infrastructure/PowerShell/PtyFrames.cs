using System.Buffers.Binary;
using System.IO;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>Framing protocol between SessionCTRL and its elevated PTY helper process (--elevated-pty).</summary>
internal static class PtyFrames
{
    public const byte Input = (byte)'I';
    public const byte Resize = (byte)'R';
    public const byte Output = (byte)'O';
    public const byte Exit = (byte)'X';

    private const int MaxFrame = 4 * 1024 * 1024;

    public static void Write(Stream stream, byte type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[5];
        header[0] = type;
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], payload.Length);
        stream.Write(header);
        if (payload.Length > 0) stream.Write(payload);
        stream.Flush();
    }

    /// <summary>Reads one frame; returns null on a clean end of stream.</summary>
    public static async Task<(byte Type, byte[] Payload)?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[5];
        var got = await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 5) throw new EndOfStreamException();
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (length < 0 || length > MaxFrame) throw new InvalidDataException("Invalid frame length.");
        var payload = new byte[length];
        if (length > 0)
        {
            var n = await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
            if (n < length) throw new EndOfStreamException();
        }
        return (header[0], payload);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}
