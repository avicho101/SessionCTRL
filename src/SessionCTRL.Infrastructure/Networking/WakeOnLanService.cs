using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SessionCTRL.Core.Networking;

namespace SessionCTRL.Infrastructure.Networking;

/// <summary>
/// Sends Wake-on-LAN magic packets. Packets go to the limited broadcast address and to the directed subnet
/// broadcast of every active IPv4 interface, on UDP port 9 (discard) and 7 (echo), which covers network cards
/// that only listen on one of the two ports.
/// </summary>
public sealed class WakeOnLanService
{
    public static readonly int[] Ports = { 9, 7 };

    public async Task<int> SendAsync(string mac, CancellationToken ct = default)
    {
        if (!WakeOnLan.TryParseMac(mac, out var bytes)) throw new FormatException("That is not a valid MAC address.");
        var packet = WakeOnLan.MagicPacket(bytes);
        var sent = 0;
        foreach (var address in GetBroadcastTargets())
        {
            foreach (var port in Ports)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
                    await udp.SendAsync(packet, packet.Length, new IPEndPoint(address, port)).ConfigureAwait(false);
                    sent++;
                }
                catch (Exception ex) when (ex is SocketException or InvalidOperationException)
                {
                    // Try the next broadcast target/port; a firewall or missing route can block one of them.
                }
            }
        }
        return sent;
    }

    /// <summary>255.255.255.255 plus the subnet broadcast address of each up, non-loopback IPv4 interface.</summary>
    public static IReadOnlyList<IPAddress> GetBroadcastTargets()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | (mask[i] ^ 255));
                    var addr = new IPAddress(broadcast);
                    if (!list.Contains(addr)) list.Add(addr);
                }
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }
}
