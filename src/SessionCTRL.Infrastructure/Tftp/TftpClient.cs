using System.Net;
using System.Net.Sockets;

namespace SessionCTRL.Infrastructure.Tftp;

public sealed class TftpClientException : Exception
{
    public TftpErrorCode? ErrorCode { get; }
    public TftpClientException(string message, TftpErrorCode? code = null, Exception? inner = null) : base(message, inner) { ErrorCode = code; }
}

public sealed record TftpClientProgress(long Bytes, long? TotalBytes);

/// <summary>
/// Minimal RFC 1350 TFTP client (octet mode, 512-byte blocks, retransmission) used by the TFTP tab's
/// GET / PUT panel. Supports IPv4 servers, downloads to a temporary local file and renames it into place
/// when complete, and reports progress through <see cref="IProgress{T}"/>.
/// </summary>
public sealed class TftpClient
{
    private const int BlockSize = TftpPacket.DefaultBlockSize;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
    public int MaxRetries { get; init; } = 5;

    /// <summary>Resolves a host name or IP address to an IPv4 endpoint (TFTP here uses IPv4).</summary>
    public static async Task<IPEndPoint> ResolveAsync(string host, int port, CancellationToken ct = default)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0) throw new TftpClientException("Enter the TFTP server host name or IP address.");
        if (port is < 1 or > 65535) throw new TftpClientException("Enter a UDP port from 1 to 65535.");
        if (IPAddress.TryParse(host, out var literal))
        {
            if (literal.AddressFamily != AddressFamily.InterNetwork) throw new TftpClientException("TFTP requires an IPv4 server address.");
            return new IPEndPoint(literal, port);
        }
        IPAddress[] addresses;
        try { addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false); }
        catch (SocketException ex) { throw new TftpClientException($"Could not resolve the server name “{host}”: {ex.Message}", inner: ex); }
        var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (ipv4 == null) throw new TftpClientException($"No IPv4 address was found for “{host}”.");
        return new IPEndPoint(ipv4, port);
    }

    public async Task<long> DownloadAsync(IPEndPoint server, string remoteFile, string localPath, IProgress<TftpClientProgress>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(remoteFile)) throw new TftpClientException("Enter the file name on the server.");
        if (string.IsNullOrWhiteSpace(localPath)) throw new TftpClientException("Choose where to save the downloaded file.");
        var fullLocal = Path.GetFullPath(localPath);
        var dir = Path.GetDirectoryName(fullLocal);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = fullLocal + ".sessionctrl-part";
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var request = TftpPacket.Request(TftpOpcode.Rrq, remoteFile.Trim(), "octet");
            await udp.SendAsync(request, server, ct).ConfigureAwait(false);
            IPEndPoint? peer = null;
            ushort expected = 1;
            ushort lastAck = 0;
            var retries = 0;
            long total = 0;
            await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var received = await ReceiveAsync(udp, ct).ConfigureAwait(false);
                    if (received == null)
                    {
                        if (++retries > MaxRetries) throw new TftpClientException($"Timed out waiting for the server after {MaxRetries} retries.");
                        var target = peer ?? server;
                        await udp.SendAsync(lastAck > 0 ? TftpPacket.Ack(lastAck) : request, target, ct).ConfigureAwait(false);
                        continue;
                    }
                    var packet = received.Value.Buffer;
                    var remote = received.Value.RemoteEndPoint;
                    peer ??= remote;
                    if (!remote.Address.Equals(peer.Address)) continue;
                    var op = TftpPacket.OpcodeOf(packet);
                    if (op == TftpOpcode.Error) throw FromError(packet);
                    if (op != TftpOpcode.Data || packet.Length < 4) continue;
                    var block = TftpPacket.Block(packet);
                    var length = packet.Length - 4;
                    if (block == expected)
                    {
                        await fs.WriteAsync(packet.AsMemory(4, length), ct).ConfigureAwait(false);
                        total += length;
                        progress?.Report(new TftpClientProgress(total, null));
                        await udp.SendAsync(TftpPacket.Ack(block), remote, ct).ConfigureAwait(false);
                        lastAck = block;
                        expected = unchecked((ushort)(expected + 1));
                        retries = 0;
                        if (length < BlockSize) break;
                    }
                    else if (lastAck > 0 && block == lastAck)
                    {
                        // Duplicate DATA block (our ACK was lost): acknowledge it again.
                        await udp.SendAsync(TftpPacket.Ack(block), remote, ct).ConfigureAwait(false);
                    }
                }
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }
            if (File.Exists(fullLocal))
            {
                var attrs = File.GetAttributes(fullLocal);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(fullLocal, attrs & ~FileAttributes.ReadOnly);
            }
            File.Move(temp, fullLocal, overwrite: true);
            return total;
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            throw;
        }
        catch (Exception ex) when (ex is not TftpClientException)
        {
            TryDelete(temp);
            if (ex is SocketException or IOException or UnauthorizedAccessException)
                throw new TftpClientException("Download failed: " + ex.Message, inner: ex);
            throw;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public async Task<long> UploadAsync(IPEndPoint server, string remoteFile, string localPath, IProgress<TftpClientProgress>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(remoteFile)) throw new TftpClientException("Enter the file name to store on the server.");
        if (string.IsNullOrWhiteSpace(localPath)) throw new TftpClientException("Choose a local file to upload.");
        var info = new FileInfo(localPath);
        if (!info.Exists) throw new TftpClientException($"The local file “{localPath}” does not exist.");
        var totalSize = info.Length;
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var request = TftpPacket.Request(TftpOpcode.Wrq, remoteFile.Trim(), "octet");
        await udp.SendAsync(request, server, ct).ConfigureAwait(false);
        IPEndPoint? peer = null;
        var retries = 0;
        long sent = 0;

        try
        {
            // Wait for the ACK of block 0 (the server accepted the write request).
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var received = await ReceiveAsync(udp, ct).ConfigureAwait(false);
                if (received == null)
                {
                    if (++retries > MaxRetries) throw new TftpClientException($"Timed out waiting for the server after {MaxRetries} retries.");
                    await udp.SendAsync(request, peer ?? server, ct).ConfigureAwait(false);
                    continue;
                }
                var packet = received.Value.Buffer;
                var remote = received.Value.RemoteEndPoint;
                peer ??= remote;
                if (!remote.Address.Equals(peer.Address)) continue;
                var op = TftpPacket.OpcodeOf(packet);
                if (op == TftpOpcode.Error) throw FromError(packet);
                if (op == TftpOpcode.Ack && TftpPacket.Block(packet) == 0) break;
                if (op == TftpOpcode.Oack) break; // server answered options (none requested); proceed with block 1
            }

            await using var fs = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[BlockSize];
            ushort block = 1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = await fs.ReadAsync(buffer.AsMemory(0, BlockSize), ct).ConfigureAwait(false);
                var last = read < BlockSize;
                var data = TftpPacket.Data(block, buffer.AsSpan(0, read));
                var acked = false;
                retries = 0;
                while (!acked)
                {
                    await udp.SendAsync(data, peer!, ct).ConfigureAwait(false);
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        var received = await ReceiveAsync(udp, ct).ConfigureAwait(false);
                        if (received == null)
                        {
                            if (++retries > MaxRetries) throw new TftpClientException($"Timed out waiting for the server to acknowledge block {block} after {MaxRetries} retries.");
                            break; // resend the DATA block
                        }
                        if (!received.Value.RemoteEndPoint.Address.Equals(peer!.Address)) continue;
                        var packet = received.Value.Buffer;
                        var op = TftpPacket.OpcodeOf(packet);
                        if (op == TftpOpcode.Error) throw FromError(packet);
                        if (op != TftpOpcode.Ack) continue;
                        if (TftpPacket.Block(packet) == block) { acked = true; break; }
                        // ACK for an older block (duplicate): keep waiting.
                    }
                }
                sent += read;
                progress?.Report(new TftpClientProgress(sent, totalSize));
                if (last) break;
                block = unchecked((ushort)(block + 1));
            }
            return sent;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not TftpClientException)
        {
            if (ex is SocketException or IOException or UnauthorizedAccessException)
                throw new TftpClientException("Upload failed: " + ex.Message, inner: ex);
            throw;
        }
    }

    private async Task<UdpReceiveResult?> ReceiveAsync(UdpClient udp, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            return await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // timeout
        }
    }

    private static TftpClientException FromError(ReadOnlySpan<byte> packet)
    {
        var (code, message) = TftpPacket.ParseError(packet);
        var text = code switch
        {
            TftpErrorCode.FileNotFound => "File not found on the server",
            TftpErrorCode.AccessViolation => "Access denied by the server (uploads may be disabled or the file is read-only)",
            TftpErrorCode.DiskFull => "The server disk is full",
            TftpErrorCode.IllegalOperation => "The server refused the operation",
            TftpErrorCode.UnknownTransferId => "The server rejected the transfer (unknown transfer ID)",
            TftpErrorCode.FileExists => "The file already exists on the server",
            TftpErrorCode.NoSuchUser => "The server reported an unknown user",
            TftpErrorCode.OptionNegotiationFailed => "The server refused the transfer options",
            _ => "The server reported an error",
        };
        var detail = string.IsNullOrWhiteSpace(message) ? "" : $": {message}";
        return new TftpClientException($"{text} (TFTP error {code}){detail}", code);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
