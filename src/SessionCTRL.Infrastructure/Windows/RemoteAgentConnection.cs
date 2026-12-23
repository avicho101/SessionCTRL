using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Smb;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Shared SMB transport for the SessionCTRL remote agent: uploads the compiled agent to the remote computer's
/// C:\Windows\Temp over SMB, creates and starts a temporary LocalSystem service through the Service Control Manager
/// RPC pipe (svcctl), and connects to the agent's two framed named pipes. The same connection is used by the
/// interactive remote PowerShell terminal and by the Services agent mode. On failure, cancellation or disposal the
/// temporary service is stopped and deleted, the uploaded agent file is removed and the SMB shares are closed.
/// </summary>
public sealed class RemoteAgentConnection : IDisposable
{
    private readonly NamedPipeClientStream _input;
    private readonly NamedPipeClientStream _output;
    private readonly IDisposable _cShare;
    private readonly IDisposable _ipcShare;
    private readonly string _agentFileName;
    private int _pipesDisposed;
    private int _cleaned;

    private RemoteAgentConnection(RemoteSmbTarget target, string serviceName, string agentFileName, NamedPipeClientStream input,
        NamedPipeClientStream output, IDisposable cShare, IDisposable ipcShare)
    {
        Target = target;
        ServiceName = serviceName;
        _agentFileName = agentFileName;
        _input = input;
        _output = output;
        _cShare = cShare;
        _ipcShare = ipcShare;
    }

    public RemoteSmbTarget Target { get; }
    public string ServiceName { get; }
    public NamedPipeClientStream Input => _input;
    public NamedPipeClientStream Output => _output;

    /// <summary>Connects to <paramref name="target"/> over SMB, starts the temporary service and connects both agent pipes.</summary>
    public static RemoteAgentConnection Connect(RemoteSmbTarget target, string extraArguments, string serviceDisplayName,
        CancellationToken ct, Action<string>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Invoke("Preparing remote agent.");
        var agentExe = RemoteAgentCompiler.EnsureCompiled();
        var user = RemoteCredentialFile.FormatUserName(target.UserName, target.Domain);
        var serviceName = "SCTRL" + Guid.NewGuid().ToString("N")[..12];
        var pipeName = "SessionCTRL-" + Guid.NewGuid().ToString("N");
        var stage = $"Connecting over SMB to {target.DisplayName} ({target.Host})";
        IDisposable? cShare = null;
        IDisposable? ipcShare = null;
        ScmClient? scm = null;
        byte[]? scmHandle = null, serviceHandle = null;
        NamedPipeClientStream? input = null, output = null;
        string? agentFileName = null;
        var serviceCreated = false;
        try
        {
            progress?.Invoke("Connecting to " + target.DisplayName + ".");
            cShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\C$", user, target.Password);
            ipcShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\IPC$", user, target.Password);

            stage = $"Copying the remote agent to {target.DisplayName}";
            progress?.Invoke("Copying remote agent.");
            agentFileName = UploadAgent(target.Host, agentExe);
            var args = string.IsNullOrWhiteSpace(extraArguments) ? "" : " " + extraArguments.Trim();
            var binaryPath = $@"""C:\Windows\Temp\{agentFileName}"" --pipe {pipeName} --service {serviceName}{args}";

            stage = $"Creating the temporary remote agent service on {target.DisplayName}";
            progress?.Invoke("Starting remote agent service.");
            scm = new ScmClient(target.Host);
            scm.Bind();
            scmHandle = scm.OpenScManager();
            serviceHandle = scm.CreateService(scmHandle, serviceName, serviceDisplayName, binaryPath);
            serviceCreated = true;
            stage = $"Starting the temporary remote agent service on {target.DisplayName}";
            scm.StartService(serviceHandle);
            scm.CloseHandle(serviceHandle);
            serviceHandle = null;
            scm.CloseHandle(scmHandle);
            scmHandle = null;
            scm.Dispose();
            scm = null;

            stage = $"Connecting to the remote agent on {target.DisplayName}";
            progress?.Invoke("Connecting to remote agent.");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var inPipe = new NamedPipeClientStream(target.Host, pipeName + "-in", PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                    inPipe.Connect(700);
                    var outPipe = new NamedPipeClientStream(target.Host, pipeName + "-out", PipeDirection.In, PipeOptions.None, TokenImpersonationLevel.Impersonation);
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
                throw new InvalidOperationException("The remote agent started but did not accept the connection"
                    + (last?.Message is { Length: > 0 } m ? " (" + m + ")" : "") + ".");

            var connection = new RemoteAgentConnection(target, serviceName, agentFileName, input, output, cShare, ipcShare!);
            cShare = null;
            ipcShare = null;
            return connection;
        }
        catch (Exception ex)
        {
            try { input?.Dispose(); } catch (Exception) { }
            try { output?.Dispose(); } catch (Exception) { }
            if (serviceCreated) CleanupService(target.Host, serviceName);
            if (agentFileName != null) DeleteAgentFile(target.Host, agentFileName);
            try { scm?.CloseHandle(serviceHandle); } catch (Exception) { }
            try { scm?.CloseHandle(scmHandle); } catch (Exception) { }
            try { scm?.Dispose(); } catch (Exception) { }
            try { ipcShare?.Dispose(); } catch (Exception) { }
            try { cShare?.Dispose(); } catch (Exception) { }
            if (ex is OperationCanceledException) throw;
            throw new InvalidOperationException(WrapConnectError(stage, ex, target), ex);
        }
    }

    private static string WrapConnectError(string stage, Exception ex, RemoteSmbTarget target)
    {
        if (ex is ScmException scm)
            return $"{stage}: {scm.Message} The SMB agent starts a temporary LocalSystem service, so the saved credential must be a local administrator on {target.DisplayName} ({target.Host}) and TCP 445 (SMB) must be reachable. WinRM is not required.";
        if (ex is Win32Exception win32)
            return $"{stage}: {win32.Message} (Windows error {win32.NativeErrorCode}). Check that TCP 445 (SMB / File and Printer Sharing) is reachable on {target.Host}, that the saved credential is a local administrator, and that the password is correct. WinRM is not required.";
        var message = ex.Message;
        if (ex is InvalidOperationException && message.StartsWith(stage, StringComparison.Ordinal)) return message;
        return $"{stage}: {message}";
    }

    /// <summary>Copies the compiled agent under a unique temporary name and returns the file name.</summary>
    private static string UploadAgent(string host, string localExe)
    {
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(localExe)))[..8].ToLowerInvariant();
        var name = $"SessionCtrlRemoteAgent-{hash}-{Guid.NewGuid().ToString("N")[..12]}.exe";
        File.Copy(localExe, $@"\\{host}\C$\Windows\Temp\{name}", overwrite: false);
        return name;
    }

    /// <summary>Stops and deletes the temporary service, retrying briefly so mark-for-deletion can complete.</summary>
    private static void CleanupService(string host, string serviceName)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var scm = new ScmClient(host, connectTimeoutMs: 2500);
                scm.Bind();
                var scmHandle = scm.OpenScManager();
                try
                {
                    var handle = scm.OpenService(scmHandle, serviceName, ScmClient.ServiceStop | ScmClient.Delete);
                    if (handle != null)
                    {
                        try { scm.ControlService(handle, ScmClient.ServiceControlStop); } catch (Exception) { }
                        Thread.Sleep(120);
                        try { scm.DeleteService(handle); } catch (Exception) { }
                        scm.CloseHandle(handle);
                    }
                    return;
                }
                finally { scm.CloseHandle(scmHandle); }
            }
            catch (Exception)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static void DeleteAgentFile(string host, string agentFileName)
    {
        var path = $@"\\{host}\C$\Windows\Temp\{agentFileName}";
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(150);
            }
        }
    }

    /// <summary>Closes the two named pipes; safe to call more than once.</summary>
    public void DisposePipes()
    {
        if (Interlocked.Exchange(ref _pipesDisposed, 1) != 0) return;
        try { _input.Dispose(); } catch (Exception) { }
        try { _output.Dispose(); } catch (Exception) { }
    }

    /// <summary>
    /// Stops and deletes the temporary service, removes the uploaded agent file and closes the SMB connections.
    /// Safe to call from a background thread and more than once. Never throws.
    /// </summary>
    public void CleanupRemote()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) != 0) return;
        RunCleanupSteps(
            () => CleanupService(Target.Host, ServiceName),
            () => DeleteAgentFile(Target.Host, _agentFileName),
            () => { try { _ipcShare.Dispose(); } finally { _cShare.Dispose(); } });
    }

    /// <summary>Runs the three cleanup steps in order, continuing when one fails (testable sequencing helper).</summary>
    internal static void RunCleanupSteps(Action stopService, Action deleteAgentFile, Action disposeShares)
    {
        try { stopService(); } catch (Exception) { }
        try { deleteAgentFile(); } catch (Exception) { }
        try { disposeShares(); } catch (Exception) { }
    }

    public void Dispose()
    {
        DisposePipes();
        CleanupRemote();
    }
}
