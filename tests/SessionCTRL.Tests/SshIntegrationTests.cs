using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Tests;

/// <summary>
/// Runs a private Windows OpenSSH server (as the current, non-admin user) on a free loopback port with a
/// throw-away host key and an authorized user key. The process is killed and the directory removed on dispose.
/// </summary>
public sealed class SshServerFixture : IDisposable
{
    private readonly Process? _sshd;

    public SshServerFixture()
    {
        if (!OpenSshTools.HasSshd) return;
        Dir = new TempDir("rhsshd");
        try
        {
            HostKeyPath = Dir.Combine("hk");
            UserKeyPath = Dir.Combine("uk");
            OpenSshTools.RunKeyGen("-q", "-t", "ed25519", "-N", "", "-C", "rh-test-host", "-f", HostKeyPath);
            OpenSshTools.RunKeyGen("-q", "-t", "ed25519", "-N", "", "-C", "rh-test-user", "-f", UserKeyPath);
            File.Copy(UserKeyPath + ".pub", Dir.Combine("authorized_keys"));
            HostKeyFingerprint = SshKeyTools.Fingerprint(SshKeyTools.ParsePublicLine(File.ReadAllText(HostKeyPath + ".pub"))!.Value.Blob);

            var d = Dir.ForwardSlashPath;
            Port = OpenSshTools.FreeTcpPort();
            LogPath = Dir.Combine("sshd.log");
            File.WriteAllText(Dir.Combine("sshd_config"), string.Join("\n",
                $"Port {Port}",
                "ListenAddress 127.0.0.1",
                $"HostKey {d}/hk",
                $"PidFile {d}/sshd.pid",
                $"AuthorizedKeysFile {d}/authorized_keys",
                "StrictModes no",
                "PasswordAuthentication no",
                "PubkeyAuthentication yes",
                "AllowTcpForwarding yes",
                "Subsystem sftp sftp-server.exe",
                ""));

            var psi = new ProcessStartInfo(OpenSshTools.Sshd) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-f", $"{d}/sshd_config", "-D", "-E", $"{d}/sshd.log" }) psi.ArgumentList.Add(a);
            _sshd = Process.Start(psi) ?? throw new InvalidOperationException("sshd did not start");

            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (true)
            {
                if (_sshd.HasExited) throw new InvalidOperationException($"sshd exited with {_sshd.ExitCode}: {ReadLog()}");
                try
                {
                    using var probe = new TcpClient();
                    if (probe.ConnectAsync("127.0.0.1", Port).Wait(500) && probe.Connected) break;
                }
                catch (AggregateException) { }
                catch (SocketException) { }
                if (DateTime.UtcNow > deadline) throw new TimeoutException("sshd did not accept connections: " + ReadLog());
                Thread.Sleep(100);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public TempDir? Dir { get; }
    public int Port { get; }
    public string HostKeyPath { get; } = "";
    public string UserKeyPath { get; } = "";
    public string HostKeyFingerprint { get; } = "";
    public string LogPath { get; } = "";

    /// <summary>The fixture directory as an SFTP path on Win32-OpenSSH (/C:/Users/...).</summary>
    public string RemoteDir => "/" + Dir!.ForwardSlashPath;

    public string ReadLog()
    {
        try
        {
            using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(fs).ReadToEnd();
        }
        catch (IOException) { return "(no log)"; }
    }

    public void Dispose()
    {
        if (_sshd != null)
        {
            try
            {
                if (!_sshd.HasExited)
                {
                    _sshd.Kill(entireProcessTree: true);
                    _sshd.WaitForExit(10_000);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            _sshd.Dispose();
        }
        Dir?.Dispose();
    }
}

/// <summary>The real client stack (storage, vault, settings, host keys, connector) pointed at the fixture's sshd.</summary>
public sealed class SshStack : IDisposable
{
    public SshStack(SshServerFixture server)
    {
        Env = new TestEnv();
        Log = new AppLog(Env.Dir.Combine("logs"));
        Prompts = new FakePrompts();
        HostKeys = new HostKeyService(Env.Store);
        Connector = new SshConnector(Env.Store, Env.Settings, Env.Credentials, HostKeys, Prompts, Log, Env.Audit);
        Key = Env.Credentials.ImportKey("fixture user key", File.ReadAllBytes(server.UserKeyPath), null, null);
        Credential = Env.Credentials.Save(new CredentialProfile { Name = "local user", Kind = CredentialKind.PrivateKey, Username = Environment.UserName, KeyId = Key.Id }, null);
        Session = new Session { Name = "local sshd", Protocol = ConnectionProtocol.Ssh, Host = "127.0.0.1", Port = server.Port };
        Session.Settings.CredentialId = Credential.Id;
        Session.Settings.ConnectTimeoutSeconds = 15;
        Session.Settings.AutoReconnect = false;
        Env.Store.SaveSession(Session);
    }

    public TestEnv Env { get; }
    public AppLog Log { get; }
    public FakePrompts Prompts { get; }
    public HostKeyService HostKeys { get; }
    public SshConnector Connector { get; }
    public SshKeyEntry Key { get; }
    public CredentialProfile Credential { get; }
    public Session Session { get; }

    public void Dispose()
    {
        Log.Dispose();
        Env.Dispose();
    }
}

public sealed class SshIntegrationTests : IClassFixture<SshServerFixture>
{
    private readonly SshServerFixture _server;

    public SshIntegrationTests(SshServerFixture server) { _server = server; }

    private static CancellationToken Timeout(int seconds = 60) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

    [SshdFact]
    public async Task FirstConnectPromptsForHostKeyOnceThenTrustsIt()
    {
        using var stack = new SshStack(_server);

        using (var link = await stack.Connector.ConnectSshAsync(stack.Session, Timeout()))
        {
            Assert.True(link.Client.IsConnected);
            Assert.Equal("127.0.0.1:" + _server.Port, link.Route);
            Assert.Equal(Environment.UserName, link.Client.ConnectionInfo.Username);
            using var cmd = link.Client.CreateCommand("echo hello-from-sshd");
            cmd.CommandTimeout = TimeSpan.FromSeconds(20);
            Assert.Contains("hello-from-sshd", cmd.Execute());
        }
        Assert.Equal(1, stack.Prompts.HostKeyCalls);
        var check = Assert.Single(stack.Prompts.HostKeyChecks);
        Assert.Equal(HostKeyVerdict.Unknown, check.Verdict);
        Assert.Equal("127.0.0.1", check.Presented.Host);
        Assert.Equal(_server.Port, check.Presented.Port);
        Assert.Equal("ssh-ed25519", check.Presented.Algorithm);
        Assert.Equal(_server.HostKeyFingerprint, check.Presented.FingerprintSha256);
        var known = Assert.Single(stack.Env.Store.KnownHosts);
        Assert.Equal(_server.HostKeyFingerprint, known.FingerprintSha256);

        using (var again = await stack.Connector.ConnectSshAsync(stack.Session, Timeout()))
            Assert.True(again.Client.IsConnected);
        Assert.Equal(1, stack.Prompts.HostKeyCalls);
    }

    [SshdFact]
    public async Task WindowsOpenSshServerIsCachedAsWindowsDevice()
    {
        using var stack = new SshStack(_server);
        using (var link = await stack.Connector.ConnectSshAsync(stack.Session, Timeout()))
        {
            Assert.True(link.Client.IsConnected);
            Assert.StartsWith("SSH-", link.Client.ConnectionInfo.ServerVersion);
        }
        var cached = stack.Env.Store.GetSession(stack.Session.Id)!;
        Assert.Equal(SessionDeviceKind.Auto, cached.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Windows, cached.DetectedDevice);
        Assert.Equal(DeviceBadgeKind.Windows, DeviceIdentification.Resolve(cached.DeviceKind, cached.DetectedDevice, cached.Protocol));
    }

    [SshdFact]
    public async Task ChangedHostKeyIsBlocked()
    {
        using var stack = new SshStack(_server);
        var (_, impostor) = SshKeyTools.Generate(KeyAlgorithmChoice.Ed25519, "");
        var impostorBlob = SshKeyTools.ParsePublicLine(impostor.PublicKeyLine)!.Value.Blob;
        stack.Env.Store.SaveKnownHost(new KnownHost
        {
            Host = "127.0.0.1", Port = _server.Port, Algorithm = "ssh-ed25519",
            FingerprintSha256 = impostor.FingerprintSha256, KeyBase64 = Convert.ToBase64String(impostorBlob),
        });
        stack.Prompts.HostKeyDecision = c => c.Verdict == HostKeyVerdict.Changed ? HostKeyDecision.Reject : HostKeyDecision.AcceptAndSave;

        var ex = await Assert.ThrowsAsync<ConnectionFailedException>(() => stack.Connector.ConnectSshAsync(stack.Session, Timeout()));
        Assert.Equal(FailureKind.HostKeyChanged, ex.Kind);

        var check = Assert.Single(stack.Prompts.HostKeyChecks);
        Assert.Equal(HostKeyVerdict.Changed, check.Verdict);
        Assert.Equal(impostor.FingerprintSha256, check.PreviousFingerprint);
        Assert.Equal(_server.HostKeyFingerprint, check.Presented.FingerprintSha256);
        // The stored key was not replaced.
        Assert.Equal(impostor.FingerprintSha256, Assert.Single(stack.Env.Store.KnownHosts).FingerprintSha256);
    }

    [SshdFact]
    public async Task StrictPolicyRejectsUnknownHostWithoutPrompting()
    {
        using var stack = new SshStack(_server);
        stack.Env.Settings.Update(s => s.HostKeyPolicy = HostKeyPolicy.StrictKnownOnly);
        var ex = await Assert.ThrowsAsync<ConnectionFailedException>(() => stack.Connector.ConnectSshAsync(stack.Session, Timeout()));
        Assert.Equal(FailureKind.HostKeyRejected, ex.Kind);
        Assert.Equal(0, stack.Prompts.HostKeyCalls);
        Assert.Empty(stack.Env.Store.KnownHosts);
    }

    [SshdFact]
    public async Task UnauthorizedKeyFailsWithAuthenticationError()
    {
        using var stack = new SshStack(_server);
        var other = stack.Env.Credentials.GenerateKey("not authorized", KeyAlgorithmChoice.Ed25519);
        var cred = stack.Env.Credentials.Save(new CredentialProfile { Name = "wrong", Kind = CredentialKind.PrivateKey, Username = Environment.UserName, KeyId = other.Id }, null);
        var session = stack.Session.Clone();
        session.Settings.CredentialId = cred.Id;

        var ex = await Assert.ThrowsAsync<ConnectionFailedException>(() => stack.Connector.ConnectSshAsync(session, Timeout()));
        Assert.Equal(FailureKind.Authentication, ex.Kind);
        Assert.Equal(0, stack.Prompts.SecretCalls); // key credentials never fall back to password prompts
    }

    [SshdFact]
    public async Task TerminalSessionEchoesCommandOutput()
    {
        using var stack = new SshStack(_server);
        var output = new StringBuilder();
        await using var term = new SshTerminalSession(stack.Session, stack.Connector, stack.Env.Settings, stack.Env.Audit, stack.Log, stack.Env.Dir.Combine("session-logs"));
        term.Output += bytes => { lock (output) output.Append(Encoding.UTF8.GetString(bytes)); };
        string Text() { lock (output) return output.ToString(); }

        await term.ConnectAsync(120, 32, Timeout());
        Assert.Equal(ConnectionState.Connected, term.Status.State);
        Assert.NotNull(term.Client);
        Assert.Contains(term.Details, d => d.Key == "Host key" && d.Value.Contains("ed25519"));

        term.Send("echo marker123\r");
        await Wait.UntilAsync(() => Text().Contains("marker123"), "terminal output containing marker123", 20_000);

        await term.DisconnectAsync();
        Assert.Equal(ConnectionState.Disconnected, term.Status.State);
        Assert.Null(term.Client);
    }

    [SshdFact]
    public async Task SftpFileOperationsAndQueuedTransfers()
    {
        using var stack = new SshStack(_server);
        var factory = new SessionFileSystemFactory(stack.Env.Store, stack.Env.Settings, stack.Connector);
        using var fs = await factory.OpenAsync(stack.Session, Timeout());
        Assert.Equal("SFTP", fs.ProtocolName);
        Assert.True(fs.IsConnected);
        Assert.True(fs.SupportsResume);

        var home = await fs.GetHomeDirectoryAsync(Timeout());
        Assert.StartsWith("/", home);
        Assert.True((await fs.StatAsync(home, Timeout()))!.IsDirectory);

        var work = _server.RemoteDir + "/sftp-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Null(await fs.StatAsync(work, Timeout()));
        await fs.CreateDirectoryAsync(work, Timeout());
        Assert.True((await fs.StatAsync(work, Timeout()))!.IsDirectory);

        var data = new byte[300_000];
        new Random(5).NextBytes(data);
        var local = stack.Env.Dir.Combine("payload.bin");
        File.WriteAllBytes(local, data);
        var downloads = stack.Env.Dir.Combine("downloads");

        using (var queue = new TransferQueue(factory, stack.Prompts, () => new TransferQueueOptions { Concurrency = 2, RetryDelay = TimeSpan.FromMilliseconds(100) }))
        {
            var upBatch = queue.EnqueueUploads(stack.Session, new[] { local }, work);
            var up = queue.Jobs.Single(j => j.BatchId == upBatch);
            await Wait.UntilAsync(() => up.IsFinished, "upload to finish", 60_000);
            Assert.True(up.State == TransferState.Completed, $"upload {up.State}: {up.Error}");

            var listing = await fs.ListAsync(work, Timeout());
            var entry = Assert.Single(listing);
            Assert.Equal("payload.bin", entry.Name);
            Assert.Equal(data.Length, entry.Size);
            Assert.False(entry.IsDirectory);

            var downBatch = queue.EnqueueDownloads(stack.Session, new[] { entry }, downloads);
            var down = queue.Jobs.Single(j => j.BatchId == downBatch);
            await Wait.UntilAsync(() => down.IsFinished, "download to finish", 60_000);
            Assert.True(down.State == TransferState.Completed, $"download {down.State}: {down.Error}");
        }
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(downloads, "payload.bin")));
        Assert.Equal(1, stack.Prompts.HostKeyCalls); // the queue's own connection reused the trusted key

        await fs.RenameAsync(work + "/payload.bin", work + "/renamed.bin", overwrite: false, Timeout());
        Assert.Null(await fs.StatAsync(work + "/payload.bin", Timeout()));
        Assert.Equal(data.Length, (await fs.StatAsync(work + "/renamed.bin", Timeout()))!.Size);

        await fs.DeleteFileAsync(work + "/renamed.bin", Timeout());
        Assert.Null(await fs.StatAsync(work + "/renamed.bin", Timeout()));

        await fs.CreateDirectoryAsync(work + "/nested", Timeout());
        await fs.DeleteDirectoryAsync(work, Timeout());
        Assert.Null(await fs.StatAsync(work, Timeout()));
    }

    [SshdFact]
    public async Task LocalPortForwardReachesTheSshServer()
    {
        using var stack = new SshStack(_server);
        using var link = await stack.Connector.ConnectSshAsync(stack.Session, Timeout());
        var tunnels = new TunnelManager();
        var tunnel = tunnels.Add(new PortForwardRule { Kind = PortForwardKind.Local, BindHost = "127.0.0.1", BindPort = 0, TargetHost = "127.0.0.1", TargetPort = _server.Port }, stack.Session.Name);
        tunnels.Attach(link.Client, startAuto: true);
        Assert.Equal(TunnelState.Stopped, tunnel.State); // not marked auto-start

        tunnels.Start(tunnel);
        Assert.True(tunnel.State == TunnelState.Running, tunnel.Error);
        Assert.True(tunnel.ActiveBindPort > 0);

        using (var tcp = new TcpClient())
        {
            var ct = Timeout(20);
            await tcp.ConnectAsync("127.0.0.1", tunnel.ActiveBindPort, ct);
            var stream = tcp.GetStream();
            var received = new StringBuilder();
            var buffer = new byte[256];
            while (!received.ToString().Contains("SSH-2.0"))
            {
                var n = await stream.ReadAsync(buffer, ct);
                if (n == 0) break;
                received.Append(Encoding.ASCII.GetString(buffer, 0, n));
            }
            Assert.StartsWith("SSH-2.0", received.ToString());
        }
        await Wait.UntilAsync(() => tunnel.RequestCount >= 1, "tunnel request to be counted");

        tunnels.Stop(tunnel);
        Assert.Equal(TunnelState.Stopped, tunnel.State);
        Assert.Equal(0, tunnel.ActiveBindPort);
        tunnels.Detach();
    }

    [Fact]
    public async Task ConnectionRefusedIsANetworkFailure()
    {
        using var env = new TestEnv();
        using var log = new AppLog(env.Dir.Combine("logs"));
        var connector = new SshConnector(env.Store, env.Settings, env.Credentials, new HostKeyService(env.Store), new FakePrompts(), log, env.Audit);
        var session = new Session { Name = "nothing", Host = "127.0.0.1", Port = OpenSshTools.FreeTcpPort() };
        session.Settings.Username = "nobody";
        session.Settings.ConnectTimeoutSeconds = 5;
        var ex = await Assert.ThrowsAsync<ConnectionFailedException>(() => connector.ConnectSshAsync(session, Timeout(30)));
        Assert.Equal(FailureKind.Network, ex.Kind);
        Assert.True(ReconnectPolicy.IsRetryable(ex.Kind));

        var bad = new Session { Name = "bad", Host = "bad host!" };
        Assert.Equal(FailureKind.Configuration, (await Assert.ThrowsAsync<ConnectionFailedException>(() => connector.ConnectSshAsync(bad, Timeout(10)))).Kind);
    }
}
