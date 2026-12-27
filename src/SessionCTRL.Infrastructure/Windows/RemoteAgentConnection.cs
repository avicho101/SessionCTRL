using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Smb;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Shared SMB transport for the SessionCTRL remote agent. The agent is installed permanently on the remote
/// computer at C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe and registered as the automatic
/// LocalSystem service <see cref="PermanentServiceName"/> (it stays installed and running). The client opens
/// a session through the agent's control pipe, then connects to the session's two framed named pipes. The
/// same connection is used by interactive remote PowerShell, remote Services, RDP sign-out and the Ping
/// Monitor proxy; closing a client session only disconnects the pipes and leaves the permanent service in place.
/// </summary>
public sealed class RemoteAgentConnection : IDisposable
{
    public const string PermanentServiceName = "SessionCTRLRemoteAgent";
    public const string PermanentServiceDisplayName = "SessionCTRL Remote Agent";
    public const string InstallFolder = @"C:\ProgramData\SessionCTRL\Agent";
    public const string InstalledExeName = "SessionCTRL.Agent.exe";
    public const string InstalledExePath = InstallFolder + @"\" + InstalledExeName;
    public const string ControlPipeName = "SessionCTRL-Agent-ctl";

    private const uint ServiceAlreadyRunning = 1056;

    private readonly NamedPipeClientStream _input;
    private readonly NamedPipeClientStream _output;
    private readonly IDisposable _cShare;
    private readonly IDisposable _ipcShare;
    private int _pipesDisposed;
    private int _cleaned;

    private RemoteAgentConnection(RemoteSmbTarget target, string pipeBase, NamedPipeClientStream input,
        NamedPipeClientStream output, IDisposable cShare, IDisposable ipcShare)
    {
        Target = target;
        PipeBase = pipeBase;
        _input = input;
        _output = output;
        _cShare = cShare;
        _ipcShare = ipcShare;
    }

    public RemoteSmbTarget Target { get; }
    public string ServiceName => PermanentServiceName;
    public string PipeBase { get; }
    public NamedPipeClientStream Input => _input;
    public NamedPipeClientStream Output => _output;

    /// <summary>
    /// Connects to <paramref name="target"/> over SMB, ensures the permanent agent service is installed and
    /// running, opens a new isolated session (terminal or services mode) and connects both agent pipes.
    /// </summary>
    public static RemoteAgentConnection Connect(RemoteSmbTarget target, string mode, int cols, int rows,
        CancellationToken ct, Action<string>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Invoke("Preparing remote agent.");
        var agentExe = RemoteAgentCompiler.EnsureCompiled();
        var user = RemoteCredentialFile.FormatUserName(target.UserName, target.Domain);
        var pipeBase = "SessionCTRL-" + Guid.NewGuid().ToString("N");
        var stage = $"Connecting over SMB to {target.DisplayName} ({target.Host})";
        IDisposable? cShare = null;
        IDisposable? ipcShare = null;
        NamedPipeClientStream? input = null, output = null;
        try
        {
            progress?.Invoke("Connecting to " + target.DisplayName + ".");
            cShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\C$", user, target.Password);
            ipcShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\IPC$", user, target.Password);

            stage = $"Installing the permanent remote agent on {target.DisplayName}";
            progress?.Invoke("Installing permanent remote agent.");
            EnsurePermanentAgent(target.Host, agentExe, ct);

            stage = $"Starting the permanent remote agent service on {target.DisplayName}";
            progress?.Invoke("Starting remote agent service.");
            EnsureServiceRunning(target.Host);

            stage = $"Opening a remote agent session on {target.DisplayName}";
            progress?.Invoke("Opening remote agent session.");
            RequestSession(target.Host, pipeBase, mode, cols, rows, ct);

            stage = $"Connecting to the remote agent on {target.DisplayName}";
            progress?.Invoke("Connecting to remote agent.");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var inPipe = new NamedPipeClientStream(target.Host, pipeBase + "-in", PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                    inPipe.Connect(700);
                    var outPipe = new NamedPipeClientStream(target.Host, pipeBase + "-out", PipeDirection.In, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                    try { outPipe.Connect(5000); }
                    catch { inPipe.Dispose(); throw; }
                    input = inPipe;
                    output = outPipe;
                    break;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    last = ex;
                    Thread.Sleep(200);
                }
            }
            if (input == null || output == null)
                throw new InvalidOperationException("The remote agent session started but did not accept the connection"
                    + (last?.Message is { Length: > 0 } m ? " (" + m + ")" : "") + ".");

            var connection = new RemoteAgentConnection(target, pipeBase, input, output, cShare, ipcShare!);
            cShare = null;
            ipcShare = null;
            return connection;
        }
        catch (Exception ex)
        {
            try { input?.Dispose(); } catch (Exception) { }
            try { output?.Dispose(); } catch (Exception) { }
            try { ipcShare?.Dispose(); } catch (Exception) { }
            try { cShare?.Dispose(); } catch (Exception) { }
            if (ex is OperationCanceledException) throw;
            throw new InvalidOperationException(WrapConnectError(stage, ex, target), ex);
        }
    }

    private static string WrapConnectError(string stage, Exception ex, RemoteSmbTarget target)
    {
        if (ex is ScmException scm)
            return $"{stage}: {scm.Message} The SMB agent is installed permanently as a LocalSystem service, so the saved credential must be a local administrator on {target.DisplayName} ({target.Host}) and TCP 445 (SMB) must be reachable. WinRM is not required.";
        if (ex is Win32Exception win32)
            return $"{stage}: {win32.Message} (Windows error {win32.NativeErrorCode}). Check that TCP 445 (SMB / File and Printer Sharing) is reachable on {target.Host}, that the saved credential is a local administrator, and that the password is correct. WinRM is not required.";
        var message = ex.Message;
        if (ex is InvalidOperationException && message.StartsWith(stage, StringComparison.Ordinal)) return message;
        return $"{stage}: {message}";
    }

    // ------------------------------------------------------------------ permanent installation

    /// <summary>Uploads the agent to the permanent install path when missing or changed (safe to call every time).</summary>
    private static void EnsurePermanentAgent(string host, string localExe, CancellationToken ct)
    {
        var uncDir = $@"\\{host}\C$\ProgramData\SessionCTRL\Agent";
        var remoteExe = $@"{uncDir}\{InstalledExeName}";
        var localHash = SHA256.HashData(File.ReadAllBytes(localExe));
        if (File.Exists(remoteExe))
        {
            try
            {
                if (SHA256.HashData(File.ReadAllBytes(remoteExe)).AsSpan().SequenceEqual(localHash)) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* retry with a fresh copy */ }
        }

        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(uncDir);
        try
        {
            File.Copy(localExe, remoteExe, overwrite: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The old permanent service may still be running from this file. Stop it, replace the agent and restart later.
            StopService(host);
        }

        Exception? last = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                File.Copy(localExe, remoteExe, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(250);
            }
        }
        throw new IOException($"Could not replace the installed remote agent at {InstalledExePath}: {last?.Message}", last);
    }

    private static void StopService(string host)
    {
        try
        {
            using var scm = new ScmClient(host, connectTimeoutMs: 3000);
            scm.Bind();
            var scmHandle = scm.OpenScManager();
            try
            {
                var svc = scm.OpenService(scmHandle, PermanentServiceName, ScmClient.ServiceStop | ScmClient.ServiceQueryStatus);
                if (svc == null) return;
                try { scm.ControlService(svc, ScmClient.ServiceControlStop); }
                catch (ScmException) { /* already stopped or stopping */ }
                finally { scm.CloseHandle(svc); }
            }
            finally { scm.CloseHandle(scmHandle); }
        }
        catch (Exception) { /* best effort: the copy retry reports a clear error if it still fails */ }
    }

    private static void EnsureServiceRunning(string host)
    {
        using var scm = new ScmClient(host);
        scm.Bind();
        var scmHandle = scm.OpenScManager();
        try
        {
            var svc = scm.OpenService(scmHandle, PermanentServiceName,
                ScmClient.ServiceStart | ScmClient.ServiceStop | ScmClient.ServiceQueryStatus);
            if (svc == null)
                svc = scm.CreateService(scmHandle, PermanentServiceName, PermanentServiceDisplayName,
                    "\"" + InstalledExePath + "\"", ScmClient.ServiceAutoStart);
            try
            {
                try { scm.StartService(svc); }
                catch (ScmException ex) when (ex.ErrorCode == ServiceAlreadyRunning) { }
            }
            finally { scm.CloseHandle(svc); }
        }
        finally { scm.CloseHandle(scmHandle); }
    }

    private static void RequestSession(string host, string pipeBase, string mode, int cols, int rows, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        Exception? last = null;
        var json = "{\"op\":\"open\",\"pipe\":" + JsonSerializer.Serialize(pipeBase) +
                   ",\"mode\":" + JsonSerializer.Serialize(mode) +
                   ",\"cols\":" + cols.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                   ",\"rows\":" + rows.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var control = new NamedPipeClientStream(host, ControlPipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                control.Connect(800);
                control.Write(bytes, 0, bytes.Length);
                control.Flush();
                var reply = ReadLine(control);
                if (reply.Contains("\"ok\":true", StringComparison.Ordinal)) return;
                throw new InvalidOperationException("The remote agent refused the session: " + DescribeControlReply(reply));
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(150);
            }
        }
        throw new InvalidOperationException("Could not reach the permanent remote agent control pipe on " + host
            + (last?.Message is { Length: > 0 } m ? " (" + m + ")" : "") + ".");
    }

    private static string ReadLine(Stream stream)
    {
        var bytes = new List<byte>();
        while (bytes.Count < 8192)
        {
            var b = stream.ReadByte();
            if (b < 0) break;
            if (b == '\n') break;
            if (b != '\r') bytes.Add((byte)b);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string DescribeControlReply(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return "no reply";
        try
        {
            using var doc = JsonDocument.Parse(reply);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                return error.GetString() ?? reply;
        }
        catch (JsonException) { }
        return reply.Trim();
    }

    // ------------------------------------------------------------------ cleanup

    /// <summary>Closes the two named pipes; safe to call more than once.</summary>
    public void DisposePipes()
    {
        if (Interlocked.Exchange(ref _pipesDisposed, 1) != 0) return;
        try { _input.Dispose(); } catch (Exception) { }
        try { _output.Dispose(); } catch (Exception) { }
    }

    /// <summary>
    /// Disconnects this client session (closes the pipes and the SMB shares). The permanent agent service,
    /// its installed executable and its future availability are left untouched. Safe to call more than once.
    /// </summary>
    public void CleanupRemote()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) != 0) return;
        RunCleanupSteps(DisposePipes, () => { try { _ipcShare.Dispose(); } finally { _cShare.Dispose(); } });
    }

    /// <summary>Runs the disconnect steps in order, continuing when one fails (testable sequencing helper).</summary>
    internal static void RunCleanupSteps(Action disposePipes, Action disposeShares)
    {
        try { disposePipes(); } catch (Exception) { }
        try { disposeShares(); } catch (Exception) { }
    }

    public void Dispose()
    {
        DisposePipes();
        CleanupRemote();
    }
}
