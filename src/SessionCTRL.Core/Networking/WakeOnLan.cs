namespace SessionCTRL.Core.Networking;

/// <summary>Wake-on-LAN helpers: MAC address parsing/formatting and magic packet construction (AMD/Intel WoL spec).</summary>
public static class WakeOnLan
{
    public const int MagicPacketLength = 102;

    /// <summary>
    /// Parses a MAC address written as <c>AA:BB:CC:DD:EE:FF</c>, <c>AA-BB-CC-DD-EE-FF</c>, <c>AABB.CCDD.EEFF</c>,
    /// space-separated pairs or 12 plain hex digits. Rejects the all-zero and broadcast addresses.
    /// </summary>
    public static bool TryParseMac(string? input, out byte[] mac)
    {
        mac = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(input)) return false;
        var hex = new char[12];
        var n = 0;
        foreach (var ch in input)
        {
            if (Uri.IsHexDigit(ch))
            {
                if (n >= 12) return false;
                hex[n++] = ch;
            }
            else if (ch is not (':' or '-' or '.' or ' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }
        if (n != 12) return false;
        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            var hi = HexValue(hex[i * 2]);
            var lo = HexValue(hex[i * 2 + 1]);
            bytes[i] = (byte)((hi << 4) | lo);
        }
        // All-zero and all-FF are not usable unicast MAC addresses.
        if (bytes.All(b => b == 0) || bytes.All(b => b == 0xFF)) return false;
        mac = bytes;
        return true;
    }

    private static int HexValue(char c)
        => c <= '9' ? c - '0' : (c <= 'F' ? c - 'A' + 10 : c - 'a' + 10);

    /// <summary>Canonical form: <c>AA:BB:CC:DD:EE:FF</c>.</summary>
    public static string FormatMac(ReadOnlySpan<byte> mac)
        => mac.Length == 6 ? string.Join(':', mac.ToArray().Select(b => b.ToString("X2"))) : "";

    /// <summary>102-byte magic packet: six 0xFF bytes followed by the MAC address repeated 16 times.</summary>
    public static byte[] MagicPacket(ReadOnlySpan<byte> mac)
    {
        if (mac.Length != 6) throw new ArgumentException("A MAC address is 6 bytes.", nameof(mac));
        var packet = new byte[MagicPacketLength];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 1; i <= 16; i++) mac.CopyTo(packet.AsSpan(i * 6, 6));
        return packet;
    }
}
