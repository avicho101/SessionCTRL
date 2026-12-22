using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SessionCTRL.Infrastructure.Tftp;

namespace SessionCTRL.Tests;

/// <summary>Live tests against the TFTP server on loopback, using a small client written to the RFCs.</summary>
public sealed class TftpServerTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rh-tftp-" + Guid.NewGuid().ToString("N"));
    private TftpServer? _server;

    public Task InitializeAsync() { Directory.CreateDirectory(_root); return Task.CompletedTask; }

    public async Task DisposeAsync()
    {
        if (_server != null) await _server.DisposeAsync();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private IPEndPoint Start(bool uploads = false, bool overwrite = false)
    {
        _server = new TftpServer(new TftpServerOptions
        {
            RootFolder = _root, BindAddress = IPAddress.Loopback, Port = 0, AllowUploads = uploads, AllowOverwrite = overwrite,
            DefaultTimeout = TimeSpan.FromMilliseconds(500), MaxRetries = 3,
        });
        _server.Start();
        return _server.LocalEndPoint!;
    }

    private static byte[] RandomBytes(int n) => RandomNumberGenerator.GetBytes(n);

    // ------------------------------------------------------------------ minimal client

    private sealed record Result(byte[]? Data, TftpErrorCode? Error, string? Message, Dictionary<string, string>? Oack);

    private static async Task<Result> GetAsync(IPEndPoint server, string file, Dictionary<string, string>? options = null, string mode = "octet")
    {
        using var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await c.SendAsync(TftpPacket.Request(TftpOpcode.Rrq, file, mode, options), server);
        var blockSize = 512;
        var window = 1;
        Dictionary<string, string>? oack = null;
        var output = new MemoryStream();
        long expected = 1;
        var inWindow = 0;
        while (true)
        {
            var r = await ReceiveAsync(c);
            var op = TftpPacket.OpcodeOf(r.Buffer);
            if (op == TftpOpcode.Error) { var (code, msg) = TftpPacket.ParseError(r.Buffer); return new(null, code, msg, oack); }
            if (op == TftpOpcode.Oack)
            {
                oack = TftpPacket.ParseOack(r.Buffer);
                if (oack.TryGetValue("blksize", out var b)) blockSize = int.Parse(b);
                if (oack.TryGetValue("windowsize", out var w)) window = int.Parse(w);
                await c.SendAsync(TftpPacket.Ack(0), r.RemoteEndPoint);
                continue;
            }
            if (op != TftpOpcode.Data) continue;
            var block = TftpPacket.Block(r.Buffer);
            if (block != (ushort)expected) continue;
            output.Write(r.Buffer, 4, r.Buffer.Length - 4);
            var last = r.Buffer.Length - 4 < blockSize;
            if (++inWindow >= window || last) { await c.SendAsync(TftpPacket.Ack(block), r.RemoteEndPoint); inWindow = 0; }
            expected++;
            if (last) return new(output.ToArray(), null, null, oack);
        }
    }

    private static async Task<Result> PutAsync(IPEndPoint server, string file, byte[] data, Dictionary<string, string>? options = null)
    {
        using var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await c.SendAsync(TftpPacket.Request(TftpOpcode.Wrq, file, "octet", options), server);
        var blockSize = 512;
        var first = await ReceiveAsync(c);
        var peer = first.RemoteEndPoint;
        var op = TftpPacket.OpcodeOf(first.Buffer);
        if (op == TftpOpcode.Error) { var (code, msg) = TftpPacket.ParseError(first.Buffer); return new(null, code, msg, null); }
        Dictionary<string, string>? oack = null;
        if (op == TftpOpcode.Oack) { oack = TftpPacket.ParseOack(first.Buffer); if (oack.TryGetValue("blksize", out var b)) blockSize = int.Parse(b); }
        long block = 1;
        for (var offset = 0; ; offset += blockSize, block++)
        {
            var n = Math.Min(blockSize, data.Length - offset);
            await c.SendAsync(TftpPacket.Data((ushort)block, data.AsSpan(offset, Math.Max(0, n))), peer);
            var r = await ReceiveAsync(c);
            if (TftpPacket.OpcodeOf(r.Buffer) == TftpOpcode.Error) { var (code, msg) = TftpPacket.ParseError(r.Buffer); return new(null, code, msg, oack); }
            Assert.Equal(TftpOpcode.Ack, TftpPacket.OpcodeOf(r.Buffer));
            Assert.Equal((ushort)block, TftpPacket.Block(r.Buffer));
            if (n < blockSize) return new(data, null, null, oack);
        }
    }

    private static async Task<UdpReceiveResult> ReceiveAsync(UdpClient c)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await c.ReceiveAsync(cts.Token);
    }

    // ------------------------------------------------------------------ tests

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(5000)]
    public async Task Download_returns_exact_bytes(int size)
    {
        var data = RandomBytes(size);
        File.WriteAllBytes(Path.Combine(_root, "image.bin"), data);
        var r = await GetAsync(Start(), "image.bin");
        Assert.Null(r.Error);
        Assert.Equal(data, r.Data);
    }

    [Fact]
    public async Task Download_negotiates_blksize_tsize_and_window()
    {
        var data = RandomBytes(300_000);
        File.WriteAllBytes(Path.Combine(_root, "fw.img"), data);
        var r = await GetAsync(Start(), "/fw.img", new() { ["blksize"] = "1428", ["tsize"] = "0", ["windowsize"] = "8" });
        Assert.Null(r.Error);
        Assert.Equal(data, r.Data);
        Assert.Equal("1428", r.Oack!["blksize"]);
        Assert.Equal("300000", r.Oack["tsize"]);
        Assert.Equal("8", r.Oack["windowsize"]);
    }

    [Fact]
    public async Task Download_handles_block_number_rollover()
    {
        // 8-byte blocks: 70,000 blocks wraps the 16-bit block number.
        var data = RandomBytes(8 * 70_000 + 3);
        File.WriteAllBytes(Path.Combine(_root, "big.bin"), data);
        var r = await GetAsync(Start(), "big.bin", new() { ["blksize"] = "8", ["windowsize"] = "16" });
        Assert.Null(r.Error);
        Assert.Equal(data, r.Data);
    }

    [Fact]
    public async Task Subfolders_use_either_slash()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cfg", "sw1"));
        File.WriteAllText(Path.Combine(_root, "cfg", "sw1", "startup.txt"), "hostname sw1");
        var ep = Start();
        Assert.Equal("hostname sw1", System.Text.Encoding.ASCII.GetString((await GetAsync(ep, "cfg/sw1/startup.txt")).Data!));
        Assert.Equal("hostname sw1", System.Text.Encoding.ASCII.GetString((await GetAsync(ep, "cfg\\sw1\\startup.txt")).Data!));
    }

    [Fact]
    public async Task Netascii_converts_line_endings()
    {
        File.WriteAllBytes(Path.Combine(_root, "unix.txt"), "a\nb\r\nc\rd"u8.ToArray());
        var r = await GetAsync(Start(), "unix.txt", mode: "netascii");
        Assert.Equal("a\r\nb\r\nc\r\0d"u8.ToArray(), r.Data);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("..\\secret.txt")]
    [InlineData("sub/../../secret.txt")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("file.txt:stream")]
    [InlineData("NUL")]
    [InlineData("con.txt")]
    public async Task Paths_outside_the_folder_are_refused(string name)
    {
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_root)!, "secret.txt"), "nope");
        var r = await GetAsync(Start(), name);
        Assert.Null(r.Data);
        Assert.Equal(TftpErrorCode.AccessViolation, r.Error);
    }

    [Fact]
    public async Task Leading_slashes_stay_inside_the_folder()
    {
        Directory.CreateDirectory(Path.Combine(_root, "server", "share"));
        File.WriteAllText(Path.Combine(_root, "server", "share", "x"), "inside");
        var r = await GetAsync(Start(), "\\\\server\\share\\x");
        Assert.Equal("inside", System.Text.Encoding.ASCII.GetString(r.Data!));
    }

    [Fact]
    public async Task Missing_file_is_reported()
    {
        var r = await GetAsync(Start(), "missing.bin");
        Assert.Equal(TftpErrorCode.FileNotFound, r.Error);
    }

    [Fact]
    public async Task Uploads_are_refused_by_default()
    {
        var r = await PutAsync(Start(), "new.bin", RandomBytes(100));
        Assert.Equal(TftpErrorCode.AccessViolation, r.Error);
        Assert.False(File.Exists(Path.Combine(_root, "new.bin")));
    }

    [Fact]
    public async Task Upload_writes_the_file_and_leaves_no_temp_files()
    {
        var data = RandomBytes(10_000);
        var r = await PutAsync(Start(uploads: true), "backups/sw1.cfg", data, new() { ["blksize"] = "1024", ["tsize"] = "10000" });
        Assert.Null(r.Error);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_root, "backups", "sw1.cfg")));
        await Task.Delay(100);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "backups"), "*.rhtftp", new EnumerationOptions { AttributesToSkip = 0 }));
    }

    [Fact]
    public async Task Upload_does_not_overwrite_unless_allowed()
    {
        File.WriteAllText(Path.Combine(_root, "keep.cfg"), "original");
        var r = await PutAsync(Start(uploads: true), "keep.cfg", RandomBytes(50));
        Assert.Equal(TftpErrorCode.FileExists, r.Error);
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "keep.cfg")));
    }

    [Fact]
    public async Task Upload_overwrites_when_allowed()
    {
        File.WriteAllText(Path.Combine(_root, "replace.cfg"), "original");
        var data = RandomBytes(700);
        var r = await PutAsync(Start(uploads: true, overwrite: true), "replace.cfg", data);
        Assert.Null(r.Error);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_root, "replace.cfg")));
    }

    [Fact]
    public void Start_fails_clearly_when_the_port_is_taken()
    {
        using var blocker = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)blocker.Client.LocalEndPoint!).Port;
        var server = new TftpServer(new TftpServerOptions { RootFolder = _root, BindAddress = IPAddress.Loopback, Port = port });
        var ex = Assert.Throws<TftpStartException>(server.Start);
        Assert.Contains("already in use", ex.Message);
    }

    [Fact]
    public void Malformed_requests_are_rejected()
    {
        Assert.Null(TftpPacket.ParseRequest(new byte[] { 0, 1, (byte)'a' }, out var e1));
        Assert.NotNull(e1);
        Assert.Null(TftpPacket.ParseRequest(TftpPacket.Request(TftpOpcode.Rrq, "a", "mail"), out _));
        Assert.Null(TftpPacket.ParseRequest(new byte[] { 0, 9, 0 }, out _));
        var ok = TftpPacket.ParseRequest(TftpPacket.Request(TftpOpcode.Rrq, "a.bin", "OCTET", new Dictionary<string, string> { ["BLKSIZE"] = "1024" }), out _);
        Assert.Equal("octet", ok!.Mode);
        Assert.Equal("1024", ok.Options["blksize"]);
    }
}
