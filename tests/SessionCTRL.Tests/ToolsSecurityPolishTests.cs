using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DgNet.Keepass;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Networking;
using SessionCTRL.Core.Notifications;
using SessionCTRL.Core.Security;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Storage;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Networking;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Smb;
using SessionCTRL.Infrastructure.Tftp;

namespace SessionCTRL.Tests;

public class ToolsSecurityPolishTests
{
    // ---------------------------------------------------------------- password generator

    [Fact]
    public void PasswordGeneratorCreatesStrongVariedPasswords()
    {
        var a = PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = 24 });
        var b = PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = 24 });
        Assert.Equal(24, a.Length);
        Assert.Equal(24, b.Length);
        Assert.NotEqual(a, b);
        Assert.Contains(a, char.IsLower);
        Assert.Contains(a, char.IsUpper);
        Assert.Contains(a, char.IsDigit);
        Assert.Contains(a, c => "!@#$%^&*()-_=+[]{};:,.?/~".Contains(c));
        Assert.DoesNotContain(a, c => "Il1O0o".Contains(c));
        Assert.Equal("Very strong", PasswordGenerator.StrengthLabel(a));
        Assert.True(PasswordGenerator.EstimateEntropyBits(a) > 100);

        var letters = PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = 32, Symbols = false, Digits = false });
        Assert.Equal(32, letters.Length);
        Assert.All(letters, c => Assert.True(char.IsLetter(c)));
        Assert.Equal("Weak", PasswordGenerator.StrengthLabel("abc"));
        Assert.Equal("No password entered.", PasswordGenerator.Describe(""));
        Assert.Equal(8, PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = 2 }).Length); // clamped to minimum 8
    }

    // ---------------------------------------------------------------- accent presets

    [Theory]
    [InlineData(AppColorScheme.Standard)]
    [InlineData(AppColorScheme.MidnightBlue)]
    [InlineData(AppColorScheme.Arctic)]
    [InlineData(AppColorScheme.Mint)]
    [InlineData(AppColorScheme.DaySidebarDarkWorkspace)]
    [InlineData(AppColorScheme.Sunrise)]
    [InlineData(AppColorScheme.Rosewater)]
    [InlineData(AppColorScheme.Glacier)]
    [InlineData(AppColorScheme.Seafoam)]
    [InlineData(AppColorScheme.Buttercream)]
    [InlineData(AppColorScheme.Orchid)]
    [InlineData(AppColorScheme.Cloud)]
    [InlineData(AppColorScheme.Terracotta)]
    [InlineData(AppColorScheme.Monochrome)]
    [InlineData(AppColorScheme.Frost)]
    [InlineData(AppColorScheme.PureWhite)]
    public void AccentPresetsProvideCuratedSwatchesPerScheme(AppColorScheme scheme)
    {
        var presets = AccentPresets.For(scheme, dark: scheme is AppColorScheme.MidnightBlue);
        Assert.True(presets[0].IsSchemeDefault);
        Assert.Equal("", presets[0].Hex);
        var colors = presets.Where(p => !p.IsSchemeDefault).ToList();
        Assert.True(colors.Count >= 5);
        Assert.All(colors, c => Assert.Matches("^#[0-9A-Fa-f]{6}$", c.Hex));
        Assert.Equal(colors.Count, colors.Select(c => c.Hex).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotEqual(AccentPresets.For(AppColorScheme.Standard, dark: true).Last().Hex, AccentPresets.For(AppColorScheme.Standard, dark: false).Last().Hex);
    }

    // ---------------------------------------------------------------- recent paths

    [Fact]
    public void RecentPathsKeepNewestFirstAndPersist()
    {
        var list = RecentPaths.Add(Array.Empty<string>(), @"C:\one");
        list = RecentPaths.Add(list, @"C:\two");
        list = RecentPaths.Add(list, "  C:\\one  ");
        Assert.Equal(new[] { @"C:\one", @"C:\two" }, list);
        for (var i = 0; i < 20; i++) list = RecentPaths.Add(list, $@"\\pc\share\path{i}", max: 8);
        Assert.Equal(8, list.Count);
        Assert.Equal(@"\\pc\share\path19", list[0]);
        Assert.Equal(@"\\pc\share\path12", list[^1]);

        var json = RecentPaths.Serialize(list);
        var parsed = RecentPaths.Parse(json);
        Assert.Equal(list, parsed);
        Assert.Equal(list, RecentPaths.Parse(json + "  "));
        Assert.Empty(RecentPaths.Parse("not json"));
        Assert.Empty(RecentPaths.Parse(null));
        Assert.Equal(new[] { @"C:\a", @"C:\b" }, RecentPaths.Parse("[\"C:\\\\a\",\" C:\\\\b \",\"c:\\\\A\"]"));
    }

    // ---------------------------------------------------------------- notification rules

    [Fact]
    public void NotificationRulesDetectLongTransfersAndBackgroundSessions()
    {
        Assert.False(NotificationRules.IsLongTransfer(TimeSpan.FromSeconds(14.9)));
        Assert.True(NotificationRules.IsLongTransfer(TimeSpan.FromSeconds(15)));
        Assert.True(NotificationRules.IsLongTransfer(TimeSpan.FromMinutes(3)));
        Assert.False(NotificationRules.IsBackground(isSelectedTab: true, isActiveDetachedTab: false));
        Assert.False(NotificationRules.IsBackground(isSelectedTab: false, isActiveDetachedTab: true));
        Assert.True(NotificationRules.IsBackground(isSelectedTab: false, isActiveDetachedTab: false));
        Assert.Equal("1s", NotificationRules.FormatDuration(TimeSpan.FromSeconds(0.2)));
        Assert.Equal("2m 5s", NotificationRules.FormatDuration(TimeSpan.FromSeconds(125)));
        Assert.Equal("1h 2m", NotificationRules.FormatDuration(TimeSpan.FromMinutes(62)));
        Assert.True(new AppSettings().NotificationSounds);
    }

    // ---------------------------------------------------------------- KeePass import

    [Fact]
    public void KeePassReaderReadsDatabaseAndImportsCredentialsAndSessions()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.Dir.Path, "vault.kdbx");
        using (var db = Database.Create("master-pass"))
        {
            var prod = new Group { Name = "Prod" };
            db.RootGroup.AddGroup(prod);
            prod.AddEntry(new Entry { Title = "web", UserName = "admin", Password = "s3cret!", Url = "ssh://admin@web.example.com:2222", Notes = "nginx box" });
            db.RootGroup.AddEntry(new Entry { Title = "desk", UserName = "Administrator", Password = "pw2", Url = "rdp://10.0.0.20" });
            db.RootGroup.AddEntry(new Entry { Title = "wifi", UserName = "", Password = "wifipass", Url = "https://router.local", Notes = "guest wifi" });
            db.SaveAs(path);
        }

        var entries = KeePassReader.Read(path, "master-pass");
        Assert.Equal(3, entries.Count);
        var web = Assert.Single(entries, e => e.Title == "web");
        Assert.Equal("Prod", web.GroupPath);
        Assert.Equal("s3cret!", web.Password);
        Assert.Equal("ssh://admin@web.example.com:2222", web.Url);
        Assert.Equal("nginx box", web.Notes);
        Assert.Equal("", Assert.Single(entries, e => e.Title == "desk").GroupPath);
        Assert.ThrowsAny<Exception>(() => KeePassReader.Read(path, "wrong-password"));

        var svc = env.CreateImportExport();
        var report = svc.ImportKeePassEntries(entries, null, createSessions: true);
        Assert.Equal(3, report.Credentials);
        Assert.Equal(2, report.Sessions);
        Assert.Empty(report.Warnings);

        var webCred = Assert.Single(env.Store.Credentials, c => c.Name == "web");
        Assert.Equal(CredentialKind.Password, webCred.Kind);
        Assert.Equal("admin", webCred.Username);
        Assert.Equal("s3cret!", env.Credentials.GetPassword(webCred));
        Assert.Contains("URL: ssh://admin@web.example.com:2222", webCred.Notes);
        Assert.Contains("KeePass group: Prod", webCred.Notes);
        Assert.Contains("nginx box", webCred.Notes);

        var webSession = Assert.Single(env.Store.Sessions, s => s.Name == "web");
        Assert.Equal(ConnectionProtocol.Ssh, webSession.Protocol);
        Assert.Equal("web.example.com", webSession.Host);
        Assert.Equal(2222, webSession.Port);
        Assert.Equal("admin", webSession.Settings.Username);
        Assert.Equal(webCred.Id, webSession.Settings.CredentialId);
        var deskSession = Assert.Single(env.Store.Sessions, s => s.Name == "desk");
        Assert.Equal(ConnectionProtocol.Rdp, deskSession.Protocol);
        Assert.Equal("10.0.0.20", deskSession.Host);
        Assert.Null(deskSession.Port);
        Assert.DoesNotContain(env.Store.Sessions, s => s.Name == "wifi");

        // Second import skips duplicates instead of overwriting.
        var again = svc.ImportKeePassEntries(entries, null, createSessions: false);
        Assert.Equal(0, again.Credentials);
        Assert.Equal(0, again.Sessions);
        Assert.Contains(again.Warnings, w => w.Contains("3 KeePass entries were skipped", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, env.Store.Credentials.Count);
    }

    [Fact]
    public void KeePassReaderSupportsKeyFiles()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.Dir.Path, "keyed.kdbx");
        var keyPath = Path.Combine(env.Dir.Path, "keyed.keyx");
        KeyFile.Generate(keyPath);
        using (var db = Database.Create("pass", keyPath, null))
        {
            db.RootGroup.AddEntry(new Entry { Title = "router", UserName = "root", Password = "toor", Url = "sftp://192.168.1.1" });
            db.SaveAs(path);
        }
        var entries = KeePassReader.Read(path, "pass", keyPath);
        var entry = Assert.Single(entries);
        Assert.Equal("router", entry.Title);
        Assert.Equal("toor", entry.Password);
        Assert.ThrowsAny<Exception>(() => KeePassReader.Read(path, "pass"));
    }

    // ---------------------------------------------------------------- TFTP client

    private sealed class TftpFixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "rh-tftp-client-" + Guid.NewGuid().ToString("N"));
        private TftpServer? _server;
        public TftpFixture() { Directory.CreateDirectory(Root); }

        public async Task<IPEndPoint> StartAsync(bool uploads = true, bool overwrite = true)
        {
            _server = new TftpServer(new TftpServerOptions
            {
                RootFolder = Root, BindAddress = IPAddress.Loopback, Port = 0, AllowUploads = uploads, AllowOverwrite = overwrite,
                DefaultTimeout = TimeSpan.FromMilliseconds(400), MaxRetries = 3,
            });
            _server.Start();
            return await Task.FromResult(_server.LocalEndPoint!);
        }

        public async ValueTask DisposeAsync()
        {
            if (_server != null) await _server.DisposeAsync();
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task TftpClientDownloadsAndUploadsWithProgress()
    {
        await using var fx = new TftpFixture();
        var server = await fx.StartAsync(uploads: true, overwrite: true);
        var payload = RandomNumberGenerator.GetBytes(1500);
        await File.WriteAllBytesAsync(Path.Combine(fx.Root, "hello.bin"), payload);
        await File.WriteAllBytesAsync(Path.Combine(fx.Root, "empty.bin"), Array.Empty<byte>());
        var client = new TftpClient { Timeout = TimeSpan.FromMilliseconds(800), MaxRetries = 3 };
        var local = Path.Combine(fx.Root, "out", "downloaded.bin");
        var reports = new List<TftpClientProgress>();
        var got = await client.DownloadAsync(server, "hello.bin", local, new SyncProgress<TftpClientProgress>(reports.Add));
        Assert.Equal(1500, got);
        Assert.Equal(payload, await File.ReadAllBytesAsync(local));
        Assert.False(File.Exists(local + ".sessionctrl-part"));
        Assert.NotEmpty(reports);
        Assert.Equal(1500, reports[^1].Bytes);

        var emptyLocal = Path.Combine(fx.Root, "out", "empty.bin");
        var emptyProgress = new List<TftpClientProgress>();
        var emptyGot = await client.DownloadAsync(server, "empty.bin", emptyLocal, new SyncProgress<TftpClientProgress>(emptyProgress.Add));
        Assert.Equal(0, emptyGot);
        Assert.Equal(Array.Empty<byte>(), await File.ReadAllBytesAsync(emptyLocal));
        Assert.Single(emptyProgress);

        var uploadBytes = RandomNumberGenerator.GetBytes(1300);
        var uploadFile = Path.Combine(fx.Root, "to-upload.bin");
        await File.WriteAllBytesAsync(uploadFile, uploadBytes);
        var sentReports = new List<TftpClientProgress>();
        var sent = await client.UploadAsync(server, "uploaded.bin", uploadFile, new SyncProgress<TftpClientProgress>(sentReports.Add));
        Assert.Equal(1300, sent);
        Assert.Equal(uploadBytes, await File.ReadAllBytesAsync(Path.Combine(fx.Root, "uploaded.bin")));
        Assert.Contains(sentReports, r => r.Bytes == 1300 && r.TotalBytes == 1300);

        // Zero-length upload still needs a final empty DATA block.
        var zeroFile = Path.Combine(fx.Root, "zero.bin");
        await File.WriteAllBytesAsync(zeroFile, Array.Empty<byte>());
        Assert.Equal(0, await client.UploadAsync(server, "zero-up.bin", zeroFile));
        Assert.Equal(Array.Empty<byte>(), await File.ReadAllBytesAsync(Path.Combine(fx.Root, "zero-up.bin")));

        var resolve = await TftpClient.ResolveAsync("localhost", 69);
        Assert.Equal(IPAddress.Loopback, resolve.Address);
        Assert.Equal(69, resolve.Port);
    }

    [Fact]
    public async Task TftpClientReportsServerErrors()
    {
        await using var fx = new TftpFixture();
        var readOnly = await fx.StartAsync(uploads: false, overwrite: false);
        await File.WriteAllBytesAsync(Path.Combine(fx.Root, "there.bin"), new byte[] { 1, 2, 3 });
        var client = new TftpClient { Timeout = TimeSpan.FromMilliseconds(500), MaxRetries = 2 };
        var missing = await Assert.ThrowsAsync<TftpClientException>(() => client.DownloadAsync(readOnly, "missing.bin", Path.Combine(fx.Root, "missing-out.bin")));
        Assert.Equal(TftpErrorCode.FileNotFound, missing.ErrorCode);
        Assert.False(File.Exists(Path.Combine(fx.Root, "missing-out.bin")));
        Assert.False(File.Exists(Path.Combine(fx.Root, "missing-out.bin.sessionctrl-part")));

        var local = Path.Combine(fx.Root, "upload.bin");
        await File.WriteAllBytesAsync(local, new byte[] { 9, 9, 9 });
        var denied = await Assert.ThrowsAsync<TftpClientException>(() => client.UploadAsync(readOnly, "denied.bin", local));
        Assert.Equal(TftpErrorCode.AccessViolation, denied.ErrorCode);
        Assert.False(File.Exists(Path.Combine(fx.Root, "denied.bin")));
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) { _action = action; }
        public void Report(T value) => _action(value);
    }

    // ---------------------------------------------------------------- network diagnostics

    [Fact]
    public async Task NetworkDiagnosticsCheckPortsDnsAndLoopback()
    {
        var service = new NetworkDiagnosticsService();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var open = await service.CheckTcpPortAsync("127.0.0.1", port, 2000);
            Assert.True(open.Open, open.Error);
            Assert.True(open.ElapsedMs >= 0);
            var closed = await service.CheckTcpPortAsync("127.0.0.1", GetFreeTcpPort(), 1500);
            Assert.False(closed.Open);
            Assert.False(string.IsNullOrWhiteSpace(closed.Error));
        }
        finally { listener.Stop(); }
        var invalid = await service.CheckTcpPortAsync("127.0.0.1", 70000);
        Assert.False(invalid.Open);

        var dns = await service.DnsLookupAsync("localhost");
        Assert.Null(dns.Error);
        Assert.Contains(dns.Addresses, a => a == "127.0.0.1" || a == "::1");
        var reverse = await service.DnsLookupAsync("127.0.0.1");
        Assert.True(reverse.Reverse);
        Assert.Null(reverse.Error);
        Assert.False(string.IsNullOrWhiteSpace(reverse.HostName));
        var bad = await service.DnsLookupAsync("no-such-host.invalid");
        Assert.NotNull(bad.Error);

        var pings = await service.PingAsync("127.0.0.1", 2, 2000);
        Assert.Equal(2, pings.Count);
        Assert.All(pings, p => Assert.True(p.Success, p.Status + " " + p.Error));
        Assert.NotNull(pings[0].Address);
        Assert.NotNull(pings[0].Ttl);

        var trace = await service.TracerouteAsync("127.0.0.1", 5, 1500);
        Assert.NotEmpty(trace.Hops);
        Assert.True(trace.Hops[0].Reached);
        Assert.Equal("127.0.0.1", trace.ResolvedAddress);
    }

    private static int GetFreeTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // ---------------------------------------------------------------- SMB copy enhancements

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rh-smb-enh-" + Guid.NewGuid().ToString("N"));
        public TempRoot() { Directory.CreateDirectory(Path); }
        public void Dispose()
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(f);
                    if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, attrs & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(Path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task SmbCopyVerifiesSyncsAndDeletesExtras()
    {
        using var tmp = new TempRoot();
        var src = System.IO.Path.Combine(tmp.Path, "src");
        var dst = System.IO.Path.Combine(tmp.Path, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(System.IO.Path.Combine(src, "sub"));
        Directory.CreateDirectory(dst);
        File.WriteAllText(System.IO.Path.Combine(src, "same.txt"), "unchanged");
        var sameTime = new DateTime(2026, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(System.IO.Path.Combine(src, "same.txt"), sameTime);
        File.WriteAllText(System.IO.Path.Combine(dst, "same.txt"), "unchanged");
        File.SetLastWriteTimeUtc(System.IO.Path.Combine(dst, "same.txt"), sameTime.AddSeconds(1));
        File.WriteAllText(System.IO.Path.Combine(src, "changed.txt"), "new content here");
        File.WriteAllText(System.IO.Path.Combine(dst, "changed.txt"), "old");
        File.WriteAllText(System.IO.Path.Combine(src, "new.txt"), "brand new");
        File.WriteAllText(System.IO.Path.Combine(src, "sub", "deep.txt"), "deep");
        File.WriteAllText(System.IO.Path.Combine(dst, "extra.txt"), "remove me");
        Directory.CreateDirectory(System.IO.Path.Combine(dst, "extradir", "nested"));
        File.WriteAllText(System.IO.Path.Combine(dst, "extradir", "nested", "junk.txt"), "junk");

        var engine = new SmbCopyEngine();
        var askCalls = 0;
        Task<TransferConflictResponse> Ask(TransferConflictRequest r, CancellationToken ct) { askCalls++; return Task.FromResult(new TransferConflictResponse(ConflictDecision.Skip, false)); }

        // Sync without delete extras: skips identical, overwrites changed without asking, keeps extras.
        var syncRequest = new SmbCopyRequest
        {
            Source = src, Destination = dst, ConflictPolicy = ConflictPolicy.Ask, PreserveTimestamps = true,
            BufferSize = 64 * 1024, Sync = true, VerifyAfterCopy = true,
        };
        var first = await engine.CopyAsync(syncRequest, null, Ask);
        Assert.Equal(0, askCalls);
        Assert.Equal(0, first.FailedCount);
        Assert.Equal("Up to date", first.Items.Single(i => i.RelativePath == "same.txt").Note);
        Assert.Equal(SmbCopyItemState.Skipped, first.Items.Single(i => i.RelativePath == "same.txt").State);
        Assert.Equal(SmbCopyItemState.Completed, first.Items.Single(i => i.RelativePath == "changed.txt").State);
        Assert.Equal("new content here", File.ReadAllText(System.IO.Path.Combine(dst, "changed.txt")));
        Assert.Equal("brand new", File.ReadAllText(System.IO.Path.Combine(dst, "new.txt")));
        Assert.Equal("deep", File.ReadAllText(System.IO.Path.Combine(dst, "sub", "deep.txt")));
        Assert.All(first.Items.Where(i => i.State == SmbCopyItemState.Completed), i => Assert.True(i.Verified));
        Assert.Contains("verified (SHA-256)", first.Items.Single(i => i.RelativePath == "changed.txt").Note);
        Assert.Equal(3, first.VerifiedCount);
        Assert.True(File.Exists(System.IO.Path.Combine(dst, "extra.txt")));
        Assert.Equal(0, first.DeletedCount);

        // Sync + DeleteExtras mirrors the destination.
        var mirrorRequest = new SmbCopyRequest { Source = src, Destination = dst, PreserveTimestamps = true, BufferSize = 64 * 1024, Sync = true, DeleteExtras = true };
        var second = await engine.CopyAsync(mirrorRequest, null, Ask);
        Assert.Equal(0, second.FailedCount);
        Assert.False(File.Exists(System.IO.Path.Combine(dst, "extra.txt")));
        Assert.False(Directory.Exists(System.IO.Path.Combine(dst, "extradir")));
        Assert.True(File.Exists(System.IO.Path.Combine(dst, "new.txt")));
        Assert.True(Directory.Exists(System.IO.Path.Combine(dst, "sub")));
        Assert.Equal(2, second.DeletedCount); // top-most extradir once + extra.txt
        Assert.Equal(4, second.SkippedCount);

        var third = await engine.CopyAsync(mirrorRequest, null, Ask);
        Assert.Equal(0, third.DeletedCount);
        Assert.Equal(4, third.SkippedCount);
        Assert.Equal(0, third.CompletedCount);

        // Safety: the destination cannot contain the source when Delete extras is on.
        var unsafeRequest = new SmbCopyRequest { Source = src, Destination = tmp.Path, Sync = true, DeleteExtras = true };
        await Assert.ThrowsAsync<SmbCopyException>(() => engine.CopyAsync(unsafeRequest));
    }

    [Fact]
    public async Task SmbCopyRetriesOnlyFailedFiles()
    {
        using var tmp = new TempRoot();
        var src = System.IO.Path.Combine(tmp.Path, "src");
        var dst = System.IO.Path.Combine(tmp.Path, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        File.WriteAllText(System.IO.Path.Combine(src, "a.txt"), "alpha");
        File.WriteAllText(System.IO.Path.Combine(src, "b.txt"), "bravo");
        // Blocking directory at the temp name makes b.txt fail while a.txt succeeds.
        var blocker = System.IO.Path.Combine(dst, "b.txt.sessionctrl-part");
        Directory.CreateDirectory(blocker);

        var engine = new SmbCopyEngine();
        var request = new SmbCopyRequest { Source = src, Destination = dst, ConflictPolicy = ConflictPolicy.Overwrite, BufferSize = 64 * 1024, VerifyAfterCopy = true };
        var first = await engine.CopyAsync(request);
        Assert.Equal(1, first.CompletedCount);
        Assert.Equal(1, first.FailedCount);
        Assert.Equal(SmbCopyItemState.Failed, first.Items.Single(i => i.RelativePath == "b.txt").State);
        Assert.False(File.Exists(System.IO.Path.Combine(dst, "b.txt")));

        Directory.Delete(blocker);
        var retried = await engine.RetryFailedAsync(request, first);
        Assert.Equal(0, retried.FailedCount);
        Assert.Equal(2, retried.CompletedCount);
        Assert.Equal("alpha", File.ReadAllText(System.IO.Path.Combine(dst, "a.txt")));
        Assert.Equal("bravo", File.ReadAllText(System.IO.Path.Combine(dst, "b.txt")));
        Assert.All(retried.Items, i => Assert.True(i.Verified));
        Assert.Same(first.Plan.Items, retried.Plan.Items);
        var again = await engine.RetryFailedAsync(request, retried);
        Assert.Same(retried, again);
    }
}
