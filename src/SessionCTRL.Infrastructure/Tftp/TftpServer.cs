using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace SessionCTRL.Infrastructure.Tftp;

public sealed class TftpServerOptions
{
    public string RootFolder { get; init; } = "";
    public IPAddress BindAddress { get; init; } = IPAddress.Any;
    public int Port { get; init; } = 69;
    public bool AllowUploads { get; init; }
    public bool AllowOverwrite { get; init; }
    public int MaxConcurrentTransfers { get; init; } = 32;
    /// <summary>Retransmission timeout when the client does not request one.</summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public int MaxRetries { get; init; } = 5;
    /// <summary>Largest RFC 7440 window offered for downloads (1 disables windowing).</summary>
    public int MaxWindowSize { get; init; } = 16;
    /// <summary>netascii files are converted in memory; larger ones must use octet mode.</summary>
    public long MaxNetAsciiBytes { get; init; } = 32L * 1024 * 1024;
}

public enum TftpDirection { Download, Upload }
public enum TftpTransferState { Running, Completed, Failed }

/// <summary>One transfer, updated by the server while it runs. Reads from other threads see a recent snapshot.</summary>
public sealed class TftpTransfer
{
    public Guid Id { get; } = Guid.NewGuid();
    public required IPEndPoint Client { get; init; }
    public required string FileName { get; init; }
    public required TftpDirection Direction { get; init; }
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public DateTime? EndedUtc { get; internal set; }
    public long Bytes { get; internal set; }
    public long? TotalBytes { get; internal set; }
    public int BlockSize { get; internal set; } = TftpPacket.DefaultBlockSize;
    public int WindowSize { get; internal set; } = 1;
    public TftpTransferState State { get; internal set; } = TftpTransferState.Running;
    public string? Error { get; internal set; }

    public double BytesPerSecond
    {
        get
        {
            var secs = Math.Max(((EndedUtc ?? DateTime.UtcNow) - StartedUtc).TotalSeconds, 0.001);
            return Bytes / secs;
        }
    }

    /// <summary>Updates progress for client-initiated transfers (bytes transferred so far).</summary>
    public void ReportProgress(long bytes, long? totalBytes = null)
    {
        Bytes = bytes;
        if (totalBytes is { } total) TotalBytes = total;
    }

    public void MarkCompleted()
    {
        EndedUtc = DateTime.UtcNow;
        State = TftpTransferState.Completed;
    }

    public void MarkFailed(string error)
    {
        Error = error;
        EndedUtc = DateTime.UtcNow;
        State = TftpTransferState.Failed;
    }
}

/// <summary>Thrown when the listening socket cannot be opened (port in use, no permission, bad address).</summary>
public sealed class TftpStartException : Exception
{
    public TftpStartException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// A small TFTP server (RFC 1350) with option negotiation (blksize, timeout, tsize, windowsize). Every transfer
/// runs on its own socket and task; nothing blocks the caller. Files are served only from <see cref="TftpServerOptions.RootFolder"/>;
/// uploads are off unless enabled, never overwrite unless allowed, and are written to a temporary file first.
/// </summary>
public sealed class TftpServer : IAsyncDisposable
{
    private readonly TftpServerOptions _o;
    private readonly ConcurrentDictionary<Guid, TftpTransfer> _active = new();
    private UdpClient? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public TftpServer(TftpServerOptions options) { _o = options; }

    public event EventHandler<TftpTransfer>? TransferStarted;
    public event EventHandler<TftpTransfer>? TransferEnded;
    /// <summary>Human-readable log lines (no file contents).</summary>
    public event EventHandler<string>? Log;

    public bool IsRunning => _loop is { IsCompleted: false };
    public IPEndPoint? LocalEndPoint { get; private set; }
    public IReadOnlyCollection<TftpTransfer> ActiveTransfers => _active.Values.ToList();
    public TftpServerOptions Options => _o;

    public void Start()
    {
        if (IsRunning) return;
        if (string.IsNullOrWhiteSpace(_o.RootFolder) || !Directory.Exists(_o.RootFolder))
            throw new TftpStartException($"The server folder “{_o.RootFolder}” does not exist.");
        UdpClient listener;
        try
        {
            listener = new UdpClient(_o.BindAddress.AddressFamily);
            listener.Client.ExclusiveAddressUse = true;
            listener.Client.Bind(new IPEndPoint(_o.BindAddress, _o.Port));
        }
        catch (SocketException ex)
        {
            throw new TftpStartException(ex.SocketErrorCode switch
            {
                SocketError.AddressAlreadyInUse => $"UDP port {_o.Port} is already in use by another program (perhaps another TFTP server).",
                SocketError.AccessDenied => $"Windows did not allow SessionCTRL to use UDP port {_o.Port}.",
                SocketError.AddressNotAvailable => $"The address {_o.BindAddress} does not belong to this PC.",
                _ => $"Could not open UDP port {_o.Port}: {ex.Message}",
            }, ex);
        }
        IgnoreConnReset(listener);
        _listener = listener;
        LocalEndPoint = (IPEndPoint)listener.Client.LocalEndPoint!;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ListenAsync(_cts.Token));
        Say($"Listening on {Describe(LocalEndPoint)}, serving {_o.RootFolder}{(_o.AllowUploads ? " (uploads allowed)" : " (read-only)")}");
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        _listener?.Dispose();
        try { if (_loop != null) await _loop.ConfigureAwait(false); } catch (Exception) { }
        // Give running transfers a moment to notice cancellation and clean up their temp files.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!_active.IsEmpty && DateTime.UtcNow < deadline) await Task.Delay(50).ConfigureAwait(false);
        _cts.Dispose();
        _cts = null;
        _listener = null;
        _loop = null;
        Say("Stopped");
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void Say(string message) => Log?.Invoke(this, message);

    private static string Describe(IPEndPoint ep) => ep.Address.Equals(IPAddress.Any) ? $"all IPv4 addresses, port {ep.Port}" : $"{ep.Address}:{ep.Port}";

    /// <summary>Windows reports ICMP "port unreachable" as a receive error on UDP sockets; ignore it.</summary>
    private static void IgnoreConnReset(UdpClient c)
    {
        try { c.Client.IOControl(unchecked((int)0x9800000C) /* SIO_UDP_CONNRESET */, new byte[4], null); }
        catch (Exception) { }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        var listener = _listener!;
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await listener.ReceiveAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize) { continue; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

            var req = TftpPacket.ParseRequest(r.Buffer, out var parseError);
            if (req == null)
            {
                if (TftpPacket.OpcodeOf(r.Buffer) is TftpOpcode.Rrq or TftpOpcode.Wrq || r.Buffer.Length >= 2)
                    await SendQuietly(listener, TftpPacket.Error(TftpErrorCode.IllegalOperation, parseError ?? "Illegal operation."), r.RemoteEndPoint).ConfigureAwait(false);
                continue;
            }
            if (_active.Count >= _o.MaxConcurrentTransfers)
            {
                await SendQuietly(listener, TftpPacket.Error(TftpErrorCode.NotDefined, "Server busy, try again shortly."), r.RemoteEndPoint).ConfigureAwait(false);
                continue;
            }
            _ = Task.Run(() => HandleAsync(req, r.RemoteEndPoint, ct), CancellationToken.None);
        }
    }

    private static async Task SendQuietly(UdpClient c, byte[] packet, IPEndPoint to)
    {
        try { await c.SendAsync(packet, to).ConfigureAwait(false); } catch (Exception) { }
    }

    private async Task HandleAsync(TftpRequest req, IPEndPoint client, CancellationToken ct)
    {
        var t = new TftpTransfer
        {
            Client = client,
            FileName = req.FileName,
            Direction = req.Opcode == TftpOpcode.Rrq ? TftpDirection.Download : TftpDirection.Upload,
        };
        using var sock = new UdpClient(new IPEndPoint(_o.BindAddress, 0));
        IgnoreConnReset(sock);
        _active[t.Id] = t;
        TransferStarted?.Invoke(this, t);
        try
        {
            var path = TftpPaths.Resolve(_o.RootFolder, req.FileName, out var pathError);
            if (path == null) throw new TftpFailure(TftpErrorCode.AccessViolation, pathError ?? "Access denied.");
            if (req.Opcode == TftpOpcode.Rrq) await ServeReadAsync(sock, client, req, path, t, ct).ConfigureAwait(false);
            else await ServeWriteAsync(sock, client, req, path, t, ct).ConfigureAwait(false);
            t.State = TftpTransferState.Completed;
            Say($"{client.Address} {(t.Direction == TftpDirection.Download ? "downloaded" : "uploaded")} {req.FileName} ({t.Bytes:N0} bytes, {t.BytesPerSecond / 1024:N0} KB/s)");
        }
        catch (TftpFailure f)
        {
            t.State = TftpTransferState.Failed;
            t.Error = f.Message;
            if (f.SendToClient) await SendQuietly(sock, TftpPacket.Error(f.Code, f.Message), client).ConfigureAwait(false);
            Say($"{client.Address} {(t.Direction == TftpDirection.Download ? "read" : "write")} {req.FileName} failed: {f.Message}");
        }
        catch (OperationCanceledException)
        {
            t.State = TftpTransferState.Failed;
            t.Error = "Server stopped.";
            await SendQuietly(sock, TftpPacket.Error(TftpErrorCode.NotDefined, "Server stopped."), client).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
        {
            t.State = TftpTransferState.Failed;
            t.Error = ex is UnauthorizedAccessException ? "Access denied by Windows." : ex.Message;
            await SendQuietly(sock, TftpPacket.Error(ex is UnauthorizedAccessException ? TftpErrorCode.AccessViolation : TftpErrorCode.NotDefined, t.Error), client).ConfigureAwait(false);
            Say($"{client.Address} {req.FileName} failed: {t.Error}");
        }
        finally
        {
            t.EndedUtc ??= DateTime.UtcNow;
            _active.TryRemove(t.Id, out _);
            TransferEnded?.Invoke(this, t);
        }
    }

    private sealed class TftpFailure : Exception
    {
        public TftpFailure(TftpErrorCode code, string message, bool sendToClient = true) : base(message) { Code = code; SendToClient = sendToClient; }
        public TftpErrorCode Code { get; }
        public bool SendToClient { get; }
    }

    // ------------------------------------------------------------------ options

    private (int BlockSize, TimeSpan Timeout, int Window, Dictionary<string, string> Accepted) Negotiate(TftpRequest req, long? tsize)
    {
        var accepted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var block = TftpPacket.DefaultBlockSize;
        var timeout = _o.DefaultTimeout;
        var window = 1;
        if (req.Options.TryGetValue("blksize", out var bs) && int.TryParse(bs, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b >= TftpPacket.MinBlockSize)
        {
            block = Math.Min(b, TftpPacket.MaxBlockSize);
            accepted["blksize"] = block.ToString(CultureInfo.InvariantCulture);
        }
        if (req.Options.TryGetValue("timeout", out var to) && int.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out var secs) && secs is >= 1 and <= 255)
        {
            timeout = TimeSpan.FromSeconds(secs);
            accepted["timeout"] = secs.ToString(CultureInfo.InvariantCulture);
        }
        if (req.Options.ContainsKey("tsize") && tsize is { } size) accepted["tsize"] = size.ToString(CultureInfo.InvariantCulture);
        if (req.Opcode == TftpOpcode.Rrq && _o.MaxWindowSize > 1 && req.Options.TryGetValue("windowsize", out var ws)
            && int.TryParse(ws, NumberStyles.None, CultureInfo.InvariantCulture, out var w) && w >= 1)
        {
            window = Math.Min(w, _o.MaxWindowSize);
            accepted["windowsize"] = window.ToString(CultureInfo.InvariantCulture);
        }
        return (block, timeout, window, accepted);
    }

    /// <summary>Waits for a packet from the client; packets from anyone else get "unknown transfer ID". Null on timeout.</summary>
    private static async Task<byte[]?> ReceiveFromAsync(UdpClient sock, IPEndPoint client, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(left);
            UdpReceiveResult r;
            try { r = await sock.ReceiveAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
            if (!r.RemoteEndPoint.Equals(client))
            {
                await SendQuietly(sock, TftpPacket.Error(TftpErrorCode.UnknownTransferId, "Unknown transfer ID."), r.RemoteEndPoint).ConfigureAwait(false);
                continue;
            }
            if (TftpPacket.OpcodeOf(r.Buffer) == TftpOpcode.Error)
            {
                var (_, msg) = TftpPacket.ParseError(r.Buffer);
                throw new TftpFailure(TftpErrorCode.NotDefined, string.IsNullOrEmpty(msg) ? "The client cancelled the transfer." : $"The client cancelled: {msg}", sendToClient: false);
            }
            return r.Buffer;
        }
    }

    // ------------------------------------------------------------------ read (client downloads)

    private async Task ServeReadAsync(UdpClient sock, IPEndPoint client, TftpRequest req, string path, TftpTransfer t, CancellationToken ct)
    {
        if (Directory.Exists(path)) throw new TftpFailure(TftpErrorCode.FileNotFound, "That is a folder, not a file.");
        if (!File.Exists(path)) throw new TftpFailure(TftpErrorCode.FileNotFound, "File not found.");

        Stream source;
        if (req.Mode == "netascii")
        {
            var len = new FileInfo(path).Length;
            if (len > _o.MaxNetAsciiBytes) throw new TftpFailure(TftpErrorCode.NotDefined, "File too large for netascii mode; use octet (binary) mode.");
            source = new MemoryStream(TftpPacket.ToNetAscii(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)));
        }
        else
        {
            source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, useAsync: true);
        }
        await using var _ = source.ConfigureAwait(false);
        t.TotalBytes = source.Length;

        var (blockSize, timeout, window, accepted) = Negotiate(req, source.Length);
        t.BlockSize = blockSize;
        t.WindowSize = window;

        if (accepted.Count > 0)
        {
            var oack = TftpPacket.Oack(accepted);
            for (var attempt = 0; ; attempt++)
            {
                if (attempt > _o.MaxRetries) throw new TftpFailure(TftpErrorCode.NotDefined, "The client did not acknowledge the options.", sendToClient: false);
                await sock.SendAsync(oack, client, ct).ConfigureAwait(false);
                var p = await ReceiveFromAsync(sock, client, timeout, ct).ConfigureAwait(false);
                if (p != null && TftpPacket.OpcodeOf(p) == TftpOpcode.Ack && TftpPacket.Block(p) == 0) break;
            }
        }

        // Sliding window: up to `window` DATA packets in flight; the client ACKs the last one it received in order.
        var buffered = new List<(long Abs, byte[] Packet, int Length)>();
        long nextAbs = 1;      // next block number to read from the file
        long ackedAbs = 0;     // highest block acknowledged
        var finished = false;  // the final (short) block has been read
        var retries = 0;
        while (true)
        {
            while (!finished && buffered.Count < window)
            {
                var payload = new byte[blockSize];
                var n = await ReadFullyAsync(source, payload, ct).ConfigureAwait(false);
                buffered.Add((nextAbs, TftpPacket.Data((ushort)nextAbs, payload.AsSpan(0, n)), n));
                nextAbs++;
                if (n < blockSize) finished = true;
            }
            foreach (var b in buffered) await sock.SendAsync(b.Packet, client, ct).ConfigureAwait(false);

            var progressed = false;
            while (true)
            {
                var p = await ReceiveFromAsync(sock, client, timeout, ct).ConfigureAwait(false);
                if (p == null) break; // timeout: resend the window
                if (TftpPacket.OpcodeOf(p) != TftpOpcode.Ack) continue;
                var ack = TftpPacket.Block(p);
                var idx = buffered.FindIndex(b => (ushort)b.Abs == ack);
                if (idx < 0) continue; // duplicate or stale ACK: never resend on those (sorcerer's apprentice)
                for (var i = 0; i <= idx; i++) { ackedAbs = buffered[i].Abs; t.Bytes += buffered[i].Length; }
                buffered.RemoveRange(0, idx + 1);
                progressed = true;
                break;
            }
            if (finished && buffered.Count == 0) return;
            if (progressed) { retries = 0; continue; }
            if (++retries > _o.MaxRetries) throw new TftpFailure(TftpErrorCode.NotDefined, $"The client stopped responding after block {ackedAbs}.", sendToClient: false);
        }
    }

    private static async Task<int> ReadFullyAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    // ------------------------------------------------------------------ write (client uploads)

    private async Task ServeWriteAsync(UdpClient sock, IPEndPoint client, TftpRequest req, string path, TftpTransfer t, CancellationToken ct)
    {
        if (!_o.AllowUploads) throw new TftpFailure(TftpErrorCode.AccessViolation, "Uploads are turned off on this server.");
        if (Directory.Exists(path)) throw new TftpFailure(TftpErrorCode.AccessViolation, "A folder with that name exists.");
        if (File.Exists(path) && !_o.AllowOverwrite) throw new TftpFailure(TftpErrorCode.FileExists, "File already exists.");

        long? announced = req.Options.TryGetValue("tsize", out var ts) && long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null;
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        if (announced is { } need)
        {
            try
            {
                var free = new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace;
                if (need > free) throw new TftpFailure(TftpErrorCode.DiskFull, "Not enough free disk space.");
            }
            catch (ArgumentException) { }
        }
        var (blockSize, timeout, _, accepted) = Negotiate(req, announced);
        t.BlockSize = blockSize;
        t.TotalBytes = announced;

        var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.rhtftp");
        var completed = false;
        long expected = 1;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                File.SetAttributes(temp, FileAttributes.Hidden);
                var netascii = req.Mode == "netascii";
                var pendingCr = false;
                byte[] lastReply = accepted.Count > 0 ? TftpPacket.Oack(accepted) : TftpPacket.Ack(0);
                var retries = 0;
                await sock.SendAsync(lastReply, client, ct).ConfigureAwait(false);
                while (true)
                {
                    var p = await ReceiveFromAsync(sock, client, timeout, ct).ConfigureAwait(false);
                    if (p == null)
                    {
                        if (++retries > _o.MaxRetries) throw new TftpFailure(TftpErrorCode.NotDefined, $"The client stopped sending after block {expected - 1}.", sendToClient: false);
                        await sock.SendAsync(lastReply, client, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (TftpPacket.OpcodeOf(p) != TftpOpcode.Data) continue;
                    var block = TftpPacket.Block(p);
                    if (block == (ushort)(expected - 1)) { await sock.SendAsync(lastReply, client, ct).ConfigureAwait(false); continue; } // duplicate
                    if (block != (ushort)expected) continue;
                    retries = 0;
                    var data = p.AsMemory(4);
                    if (data.Length > blockSize) throw new TftpFailure(TftpErrorCode.IllegalOperation, "Block larger than negotiated.");
                    if (netascii) data = FromNetAscii(data.Span, ref pendingCr);
                    await output.WriteAsync(data, ct).ConfigureAwait(false);
                    t.Bytes += p.Length - 4;
                    var last = p.Length - 4 < blockSize;
                    if (last)
                    {
                        if (pendingCr) output.WriteByte(13);
                        await output.FlushAsync(ct).ConfigureAwait(false);
                    }
                    lastReply = TftpPacket.Ack(block);
                    if (last) break;
                    await sock.SendAsync(lastReply, client, ct).ConfigureAwait(false);
                    expected++;
                }
            }
            // Commit before acknowledging the final block, so the client only sees success once the file is in place.
            File.SetAttributes(temp, FileAttributes.Normal);
            if (File.Exists(path) && !_o.AllowOverwrite) throw new TftpFailure(TftpErrorCode.FileExists, "File already exists.");
            File.Move(temp, path, overwrite: _o.AllowOverwrite);
            completed = true;
            t.EndedUtc = DateTime.UtcNow; // the file is in place; the dally below is not transfer time
            t.State = TftpTransferState.Completed;
            var finalAck = TftpPacket.Ack((ushort)expected);
            await sock.SendAsync(finalAck, client, ct).ConfigureAwait(false);
            // Dally: if our last ACK was lost the client resends the final block; acknowledge it again.
            var dallyUntil = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < dallyUntil)
            {
                byte[]? again;
                try { again = await ReceiveFromAsync(sock, client, dallyUntil - DateTime.UtcNow, ct).ConfigureAwait(false); }
                catch (TftpFailure) { break; }
                if (again == null) break;
                if (TftpPacket.OpcodeOf(again) == TftpOpcode.Data && TftpPacket.Block(again) == (ushort)expected)
                    await sock.SendAsync(finalAck, client, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!completed) { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }
        }
    }

    private static Memory<byte> FromNetAscii(ReadOnlySpan<byte> data, ref bool pendingCr)
    {
        var o = new MemoryStream(data.Length + 1);
        foreach (var b in data)
        {
            if (pendingCr)
            {
                pendingCr = false;
                if (b == 0) { o.WriteByte(13); continue; }   // CR NUL → CR
                o.WriteByte(13);                              // CR LF (or anything else) stays as is
            }
            if (b == 13) { pendingCr = true; continue; }
            o.WriteByte(b);
        }
        return o.ToArray();
    }
}
