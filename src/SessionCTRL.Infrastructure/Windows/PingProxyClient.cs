using System.Diagnostics;
using System.Text;
using SessionCTRL.Core.Networking;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>One live socket/session to a ping proxy, able to run single ICMP echo requests on that proxy.</summary>
internal interface IPingProxySession : IDisposable
{
    ServiceTransportUsed Transport { get; }
    Task<PingOutcome> PingAsync(string host, int timeoutMs, CancellationToken ct);
}

/// <summary>
/// Persistent local PowerShell helper that holds one WinRM PowerShell session to the proxy PC and runs
/// <see cref="System.Net.NetworkInformation.Ping"/> on that remote computer for each JSON request line.
/// </summary>
internal sealed class WinRmPingProxySession : IPingProxySession
{
    private readonly string _host;
    private readonly Process _process;
    private readonly StreamWriter _stdin;
    private readonly StreamReader _stdout;
    private readonly string _scriptPath;
    private readonly string? _blobPath;
    private readonly StringBuilder _stderr = new();
    private readonly object _stderrGate = new();
    private long _nextId;
    private int _disposed;

    private WinRmPingProxySession(string host, Process process, StreamWriter stdin, StreamReader stdout, string scriptPath, string? blobPath)
    {
        _host = host;
        _process = process;
        _stdin = stdin;
        _stdout = stdout;
        _scriptPath = scriptPath;
        _blobPath = blobPath;
    }

    public ServiceTransportUsed Transport => ServiceTransportUsed.WinRm;

    public static async Task<IPingProxySession> ConnectAsync(string host, string? userName, string? password, string tempDir, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(userName) && string.IsNullOrEmpty(password))
            throw new PingProxyException($"Enter the password for proxy user {userName}, or clear the user name to use your current Windows user (WinRM only).");
        string? scriptPath = null, blobPath = null;
        Process? proc = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(userName))
                blobPath = RemoteCredentialFile.Write(tempDir, RemoteCredentialFile.FormatUserName(userName, null), password!);
            scriptPath = PingProxyScripts.WriteWinRmPingScript(tempDir);
            var shell = LocalPowerShellProcess.FindShell(out _);
            var psi = new ProcessStartInfo
            {
                FileName = shell, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, host, blobPath ?? "" })
                psi.ArgumentList.Add(arg);
            proc = new Process { StartInfo = psi };
            if (!proc.Start()) throw new PingProxyException("Could not start PowerShell for the WinRM ping proxy.");
            var session = new WinRmPingProxySession(host, proc, proc.StandardInput, proc.StandardOutput, scriptPath, blobPath);
            session.StartStderrPump();
            proc = null; scriptPath = null; blobPath = null;
            try
            {
                await session.WaitReadyAsync(ct).ConfigureAwait(false);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not PingProxyException and not OperationCanceledException)
        {
            throw new PingProxyException("Could not start the WinRM ping proxy: " + ex.Message, null, ex);
        }
        finally
        {
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (Exception) { }
                try { proc.Dispose(); } catch (Exception) { }
            }
            TryDelete(scriptPath);
            TryDelete(blobPath);
        }
    }

    private void StartStderrPump()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    lock (_stderrGate)
                    {
                        if (_stderr.Length > 4000) _stderr.Remove(0, _stderr.Length - 2000);
                        _stderr.AppendLine(line);
                    }
                }
            }
            catch (Exception) { }
        });
    }

    private async Task WaitReadyAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        string? line;
        try
        {
            line = await _stdout.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PingProxyException($"Timed out after 35 seconds starting the WinRM ping proxy on {_host}.{Hint(StderrTail())}");
        }
        if (line == null)
        {
            await Task.Delay(120).ConfigureAwait(false);
            throw new PingProxyException((string.IsNullOrWhiteSpace(StderrTail()) ? "The WinRM ping proxy stopped before it was ready." : StderrTail()) + Hint(StderrTail()));
        }
        PingProxyReady ready;
        try { ready = PingProxyProtocol.ParseReady(line); }
        catch (PingProxyException ex) { throw new PingProxyException(FormatStartError((line + " " + StderrTail()).Trim()), null, ex); }
        if (!ready.Ready) throw new PingProxyException(FormatStartError(ready.Error));
    }

    private string FormatStartError(string? detail)
    {
        var text = string.IsNullOrWhiteSpace(detail) ? "The WinRM ping proxy did not start." : detail.Trim();
        if (text.Length > 700) text = text[..700] + ".";
        return text + Hint(text);
    }

    private string Hint(string? existing)
        => existing != null && existing.Contains("Enable-PSRemoting", StringComparison.OrdinalIgnoreCase)
            ? ""
            : $" Check WinRM / PowerShell Remoting on {_host}: run 'Enable-PSRemoting -Force' in an elevated PowerShell there, ensure TCP 5985 is reachable, and verify the user name and password.";

    private string StderrTail()
    {
        lock (_stderrGate)
        {
            var text = _stderr.ToString().Trim();
            return text.Length > 900 ? text[^900..] : text;
        }
    }

    public async Task<PingOutcome> PingAsync(string host, int timeoutMs, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new PingProxyException("The WinRM ping proxy has stopped.");
        var id = Interlocked.Increment(ref _nextId);
        var line = PingProxyProtocol.BuildRequest(id, host, timeoutMs);
        try
        {
            await _stdin.WriteAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _stdin.WriteAsync("\n".AsMemory(), ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new PingProxyException("Lost the WinRM ping proxy process: " + ex.Message, null, ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs + 8000);
        string? reply;
        try
        {
            reply = await _stdout.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PingProxyException($"Timed out waiting for the WinRM ping proxy on {_host} to answer.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new PingProxyException("Lost the WinRM ping proxy: " + ex.Message, null, ex);
        }
        if (reply == null)
        {
            var tail = StderrTail();
            throw new PingProxyException("The WinRM ping proxy closed the connection." + (tail.Length > 0 ? " " + tail : ""));
        }
        var response = PingProxyProtocol.ParseResponse(reply);
        if (!response.Ok) throw new PingProxyException(string.IsNullOrWhiteSpace(response.Error) ? "The WinRM ping proxy failed." : response.Error.Trim(), response.ErrorCode);
        return new PingOutcome(response.Success, response.LatencyMs, response.Success ? null : PingProxyProtocol.DescribeFailure(response.Status, response.Error), response.Address);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _stdin.WriteLine("exit"); _stdin.Flush(); } catch (Exception) { }
        try { _stdin.Dispose(); } catch (Exception) { }
        try { if (!_process.WaitForExit(1200)) _process.Kill(entireProcessTree: true); } catch (Exception) { }
        try { _stdout.Dispose(); } catch (Exception) { }
        try { _process.Dispose(); } catch (Exception) { }
        TryDelete(_scriptPath);
        TryDelete(_blobPath);
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }
}

/// <summary>Persistent SMB agent session for remote pings: one temporary LocalSystem service serves all ping requests, then cleans up on dispose.</summary>
internal sealed class RemoteSmbPingProxySession : IPingProxySession
{
    private readonly RemoteAgentConnection _connection;
    private long _nextId;

    private RemoteSmbPingProxySession(RemoteAgentConnection connection) => _connection = connection;

    public ServiceTransportUsed Transport => ServiceTransportUsed.SmbAgent;

    public static async Task<IPingProxySession> ConnectAsync(RemoteSmbTarget target, string tempDir, CancellationToken ct)
    {
        try
        {
            var connection = await Task.Run(() => RemoteAgentConnection.Connect(target, "--mode services", "SessionCTRL Ping Proxy (temporary)", ct), ct).ConfigureAwait(false);
            return new RemoteSmbPingProxySession(connection);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not PingProxyException)
        {
            throw new PingProxyException(WindowsServiceManager.DescribeSmbError(ex, target.Host), null, ex);
        }
    }

    public async Task<PingOutcome> PingAsync(string host, int timeoutMs, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        try
        {
            var payload = Encoding.UTF8.GetBytes(PingProxyProtocol.BuildRequest(id, host, timeoutMs));
            await RemoteSmbServiceProtocol.WriteFrameAsync(_connection.Input, RemoteSmbServiceProtocol.FrameJson, payload, ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs + 6000);
            while (true)
            {
                var frame = await RemoteSmbServiceProtocol.ReadFrameAsync(_connection.Output, timeout.Token).ConfigureAwait(false);
                if (frame is not { } received) throw new PingProxyException("The remote ping agent closed the connection before replying.");
                if (received.Type == RemoteSmbServiceProtocol.FrameJson)
                {
                    var response = PingProxyProtocol.ParseResponse(Encoding.UTF8.GetString(received.Payload));
                    if (!response.Ok) throw new PingProxyException(string.IsNullOrWhiteSpace(response.Error) ? "The remote ping agent failed." : response.Error.Trim(), response.ErrorCode);
                    return new PingOutcome(response.Success, response.LatencyMs, response.Success ? null : PingProxyProtocol.DescribeFailure(response.Status, response.Error), response.Address);
                }
                if (received.Type == RemoteSmbServiceProtocol.FrameClose) throw new PingProxyException("The remote ping agent closed the connection before replying.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PingProxyException($"Timed out after {timeoutMs + 6000} ms waiting for the remote ping agent to reply.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            throw new PingProxyException("Lost the connection to the remote ping agent: " + ex.Message, null, ex);
        }
        catch (PingProxyException) { throw; }
    }

    public void Dispose()
    {
        try { _connection.Dispose(); } catch (Exception) { }
    }
}

/// <summary>
/// A configured remote ping origin. The first ping (or <see cref="ConnectAsync"/>) opens a persistent WinRM session,
/// the SMB agent, or WinRM with automatic SMB fallback; every subsequent ping travels through that live session and
/// returns the remote reply time and status to this PC. Tracks one retry backoff when the proxy cannot be reached.
/// </summary>
public sealed class PingProxyClient : IDisposable
{
    private readonly string _host;
    private readonly string _userName;
    private readonly string _password;
    private readonly string _tempDir;
    private readonly ServiceTransportPreference _preference;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPingProxySession? _session;
    private bool _disposed;
    private DateTimeOffset _retryAfter;
    private string? _lastConnectError;

    public PingProxyClient(string host, string? userName, string? password, ServiceTransportPreference preference, string tempDir)
    {
        _host = (host ?? "").Trim();
        if (!PingAddressParser.IsValidHost(_host)) throw new ArgumentException("Enter a valid proxy computer name or IP address.", nameof(host));
        _userName = (userName ?? "").Trim();
        _password = password ?? "";
        _preference = preference;
        _tempDir = tempDir;
    }

    public string ProxyHost => _host;
    public ServiceTransportUsed? UsedTransport { get; private set; }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_disposed) throw new PingProxyException("The ping proxy is no longer active.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new PingProxyException("The ping proxy is no longer active.");
            await EnsureSessionAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<PingOutcome> PingAsync(string host, int timeoutMs, CancellationToken ct = default)
    {
        if (_disposed) throw new PingProxyException("The ping proxy is no longer active.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new PingProxyException("The ping proxy is no longer active.");
            var session = await EnsureSessionAsync(ct).ConfigureAwait(false);
            try
            {
                return await session.PingAsync(host, timeoutMs, ct).ConfigureAwait(false);
            }
            catch (PingProxyException) when (!ct.IsCancellationRequested && !_disposed)
            {
                ResetSession();
                _retryAfter = DateTimeOffset.MinValue;
                session = await EnsureSessionAsync(ct).ConfigureAwait(false);
                return await session.PingAsync(host, timeoutMs, ct).ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<IPingProxySession> EnsureSessionAsync(CancellationToken ct)
    {
        if (_session != null) return _session;
        if (_retryAfter > DateTimeOffset.UtcNow)
            throw new PingProxyException(_lastConnectError ?? $"The ping proxy {_host} is unavailable; retrying shortly.");
        var hasCredential = !string.IsNullOrWhiteSpace(_userName) && !string.IsNullOrEmpty(_password);
        if (_preference == ServiceTransportPreference.SmbAgent)
        {
            if (!hasCredential)
            {
                var message = "The SMB agent ping proxy needs a user name and password for a local administrator on the proxy computer. WinRM is not used by this transport.";
                RememberFailure(message);
                throw new PingProxyException(message);
            }
            return await ConnectSmbAsync(ct).ConfigureAwait(false);
        }

        string? winRmError = null;
        try
        {
            var session = await WinRmPingProxySession.ConnectAsync(_host, _userName, _password, _tempDir, ct).ConfigureAwait(false);
            _session = session;
            UsedTransport = ServiceTransportUsed.WinRm;
            ClearFailure();
            return session;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { winRmError = ex.Message; }

        if (_preference == ServiceTransportPreference.WinRm || !ServiceTransport.ShouldFallbackToSmbAgent(_preference, hasCredential, winRmError))
        {
            var message = winRmError ?? "The WinRM ping proxy failed.";
            if (_preference == ServiceTransportPreference.Auto && !hasCredential && ServiceTransport.IsWinRmConnectivityError(winRmError))
                message += " The automatic SMB agent fallback needs a user name and password for a local administrator on the proxy computer; enter them and try again.";
            RememberFailure(message);
            throw new PingProxyException(message);
        }

        try
        {
            return await ConnectSmbAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (PingProxyException ex)
        {
            var message = ServiceTransport.CombineFallbackErrors(winRmError ?? "WinRM failed.", ex.Message);
            RememberFailure(message);
            throw new PingProxyException(message, null, ex);
        }
    }

    private async Task<IPingProxySession> ConnectSmbAsync(CancellationToken ct)
    {
        try
        {
            var target = new RemoteSmbTarget(_host, _host, RemoteCredentialFile.FormatUserName(_userName, null), "", _password);
            var session = await RemoteSmbPingProxySession.ConnectAsync(target, _tempDir, ct).ConfigureAwait(false);
            _session = session;
            UsedTransport = ServiceTransportUsed.SmbAgent;
            ClearFailure();
            return session;
        }
        catch (PingProxyException ex)
        {
            RememberFailure(ex.Message);
            throw;
        }
    }

    private void RememberFailure(string message)
    {
        _lastConnectError = message;
        _retryAfter = DateTimeOffset.UtcNow.AddSeconds(6);
    }

    private void ClearFailure()
    {
        _lastConnectError = null;
        _retryAfter = DateTimeOffset.MinValue;
    }

    private void ResetSession()
    {
        try { _session?.Dispose(); } catch (Exception) { }
        _session = null;
        UsedTransport = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_gate.Wait(1500))
        {
            try { ResetSession(); }
            finally { _gate.Release(); }
        }
        else
        {
            try { _session?.Dispose(); } catch (Exception) { }
            _session = null;
        }
    }
}
