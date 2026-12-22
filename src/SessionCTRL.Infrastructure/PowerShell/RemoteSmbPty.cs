using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using SessionCTRL.Infrastructure.Smb;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>The saved credential and target used to open an interactive console on a remote Windows computer.</summary>
public sealed record RemoteSmbTarget(string Host, string DisplayName, string UserName, string Domain, string Password);

/// <summary>
/// An interactive remote Windows PowerShell terminal that does not rely on WinRM. The SessionCTRL remote agent
/// (a tiny .NET Framework executable compiled locally) is copied to the remote computer over SMB and started as
/// a temporary LocalSystem service through the Service Control Manager RPC pipe (svcctl). The agent hosts
/// Windows PowerShell inside ConPTY on the remote computer and bridges its terminal stream over two SMB named
/// pipes (client → agent input, agent → client output). Only TCP 445 and administrator credentials are needed.
/// </summary>
public sealed class RemoteSmbPty : IPowerShellPty
{
    private const byte FrameData = 1;
    private const byte FrameControl = 2;
    private const int MaxFrame = 8 * 1024 * 1024;

    private readonly NamedPipeClientStream _inPipe;
    private readonly NamedPipeClientStream _outPipe;
    private readonly RemoteSmbTarget _target;
    private readonly string _serviceName;
    private readonly IDisposable _cShare;
    private readonly IDisposable _ipcShare;
    private readonly object _writeGate = new();
    private readonly object _finishGate = new();
    private readonly object _outputGate = new();
    private Action<byte[]>? _outputHandler;
    private List<byte[]>? _pendingOutput = new();
    private Action<int>? _exitHandler;
    private int? _exitCode;
    private volatile bool _disposed;
    private volatile bool _finished;
    private volatile bool _running = true;

    private RemoteSmbPty(RemoteSmbTarget target, string serviceName, NamedPipeClientStream inPipe, NamedPipeClientStream outPipe,
        IDisposable cShare, IDisposable ipcShare)
    {
        _target = target;
        _serviceName = serviceName;
        _inPipe = inPipe;
        _outPipe = outPipe;
        _cShare = cShare;
        _ipcShare = ipcShare;
        var reader = new Thread(ReadLoop) { IsBackground = true, Name = "SessionCTRL remote PowerShell reader" };
        reader.Start();
    }

    /// <summary>Terminal output. Chunks produced before the first subscriber attaches are buffered and replayed.</summary>
    public event Action<byte[]>? OutputReceived
    {
        add
        {
            if (value == null) return;
            List<byte[]>? flush;
            lock (_outputGate)
            {
                _outputHandler += value;
                flush = _pendingOutput;
                _pendingOutput = null;
            }
            if (flush != null)
                foreach (var chunk in flush)
                {
                    try { value(chunk); } catch (Exception) { }
                }
        }
        remove { lock (_outputGate) _outputHandler -= value; }
    }

    /// <summary>Raised once with the remote PowerShell exit code; replayed immediately if it already happened.</summary>
    public event Action<int>? Exited
    {
        add
        {
            if (value == null) return;
            int? code;
            lock (_finishGate)
            {
                code = _exitCode;
                if (code == null) _exitHandler += value;
            }
            if (code != null) { try { value(code.Value); } catch (Exception) { } }
        }
        remove { lock (_finishGate) _exitHandler -= value; }
    }

    public string ShellName => "Windows PowerShell (remote)";
    public int ProcessId => 0;
    public bool IsRunning => _running && !_disposed && !_finished;
    public string ServiceName => _serviceName;

    /// <summary>
    /// Connects to <paramref name="target"/> over SMB, uploads the agent, starts the temporary service, and returns a
    /// connected terminal. Throws with a clear message when SMB, the service manager, or the agent is unavailable.
    /// </summary>
    public static Task<RemoteSmbPty> ConnectAsync(RemoteSmbTarget target, uint cols, uint rows, CancellationToken ct, Action<string>? progress = null)
        => Task.Run(() => Connect(target, cols, rows, ct, progress), ct);

    private static RemoteSmbPty Connect(RemoteSmbTarget target, uint cols, uint rows, CancellationToken ct, Action<string>? progress)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Invoke("Preparing remote agent…");
        var agentExe = RemoteAgentCompiler.EnsureCompiled();
        var user = RemoteCredentialFile.FormatUserName(target.UserName, target.Domain);

        progress?.Invoke("Connecting to " + target.DisplayName + "…");
        var cShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\C$", user, target.Password);
        IDisposable? ipcShare = null;
        ScmClient? scm = null;
        byte[]? scmHandle = null, serviceHandle = null;
        NamedPipeClientStream? inPipe = null, outPipe = null;
        var serviceName = "SCTRL" + Guid.NewGuid().ToString("N")[..12];
        var pipeBase = "SessionCTRL-" + Guid.NewGuid().ToString("N");
        var serviceCreated = false;
        try
        {
            ipcShare = WindowsSmbConnector.Instance.Connect($@"\\{target.Host}\IPC$", user, target.Password);

            progress?.Invoke("Copying remote agent…");
            var agentName = UploadAgent(target.Host, agentExe);
            var binaryPath = $@"""C:\Windows\Temp\{agentName}"" --pipe {pipeBase} --service {serviceName} --cols {cols} --rows {rows}";

            progress?.Invoke("Starting remote agent service…");
            scm = new ScmClient(target.Host);
            scm.Bind();
            scmHandle = scm.OpenScManager();
            serviceHandle = scm.CreateService(scmHandle, serviceName, "SessionCTRL Remote PowerShell (temporary)", binaryPath);
            serviceCreated = true;
            scm.StartService(serviceHandle);
            scm.CloseHandle(serviceHandle);
            serviceHandle = null;
            scm.CloseHandle(scmHandle);
            scmHandle = null;
            scm.Dispose();
            scm = null;

            progress?.Invoke("Connecting to remote console…");
            var deadline = DateTime.UtcNow.AddSeconds(20);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var input = new NamedPipeClientStream(target.Host, pipeBase + "-in", PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                    input.Connect(700);
                    var output = new NamedPipeClientStream(target.Host, pipeBase + "-out", PipeDirection.In, PipeOptions.None, TokenImpersonationLevel.Impersonation);
                    try { output.Connect(5000); }
                    catch { input.Dispose(); throw; }
                    inPipe = input;
                    outPipe = output;
                    break;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    last = ex;
                    Thread.Sleep(200);
                }
            }
            if (inPipe == null || outPipe == null)
                throw new InvalidOperationException("The remote agent started but did not accept the console connection"
                    + (last?.Message is { Length: > 0 } m ? " (" + m + ")" : "") + ".");

            var pty = new RemoteSmbPty(target, serviceName, inPipe, outPipe, cShare, ipcShare!);
            cShare = null!;
            ipcShare = null;
            return pty;
        }
        catch
        {
            try { inPipe?.Dispose(); } catch (Exception) { }
            try { outPipe?.Dispose(); } catch (Exception) { }
            if (serviceCreated)
            {
                try
                {
                    if (scm == null || scmHandle == null)
                    {
                        scm?.Dispose();
                        scm = new ScmClient(target.Host);
                        scm.Bind();
                        scmHandle = scm.OpenScManager();
                    }
                    var handle = scm!.OpenService(scmHandle!, serviceName, ScmClient.ServiceStop | ScmClient.Delete);
                    if (handle != null)
                    {
                        try { scm.ControlService(handle, ScmClient.ServiceControlStop); } catch (Exception) { }
                        try { scm.DeleteService(handle); } catch (Exception) { }
                        scm.CloseHandle(handle);
                    }
                }
                catch (Exception) { }
            }
            try { scm?.CloseHandle(serviceHandle); } catch (Exception) { }
            try { scm?.CloseHandle(scmHandle); } catch (Exception) { }
            try { scm?.Dispose(); } catch (Exception) { }
            try { ipcShare?.Dispose(); } catch (Exception) { }
            try { cShare.Dispose(); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>Copies the compiled agent to C:\Windows\Temp under a content-hash name and returns the file name.</summary>
    private static string UploadAgent(string host, string localExe)
    {
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(localExe)))[..8].ToLowerInvariant();
        var name = $"SessionCtrlRemoteAgent-{hash}.exe";
        var remote = $@"\\{host}\C$\Windows\Temp\{name}";
        var localLength = new FileInfo(localExe).Length;
        try
        {
            var info = new FileInfo(remote);
            if (info.Exists && info.Length == localLength) return name;
        }
        catch (Exception) { }

        try
        {
            File.Copy(localExe, remote, true);
            return name;
        }
        catch (IOException)
        {
            // Another agent process may be holding the file open; use a unique copy instead.
            var unique = $"SessionCtrlRemoteAgent-{hash}-{Guid.NewGuid():N}.exe";
            File.Copy(localExe, $@"\\{host}\C$\Windows\Temp\{unique}", true);
            return unique;
        }
    }

    public void Write(byte[] data)
    {
        if (_disposed || _finished || data.Length == 0) return;
        const int chunk = 16 * 1024;
        for (var offset = 0; offset < data.Length; offset += chunk)
        {
            var length = Math.Min(chunk, data.Length - offset);
            var payload = new byte[length];
            Buffer.BlockCopy(data, offset, payload, 0, length);
            if (!SendFrame(FrameData, payload)) break;
        }
    }

    public void Resize(uint cols, uint rows)
    {
        if (_disposed || _finished) return;
        var payload = new byte[4];
        payload[0] = (byte)cols; payload[1] = (byte)(cols >> 8);
        payload[2] = (byte)rows; payload[3] = (byte)(rows >> 8);
        SendFrame(FrameControl, payload);
    }

    private bool SendFrame(byte type, byte[] payload)
    {
        lock (_writeGate)
        {
            if (_disposed) return false;
            try
            {
                var header = new byte[5];
                header[0] = type;
                header[1] = (byte)payload.Length; header[2] = (byte)(payload.Length >> 8);
                header[3] = (byte)(payload.Length >> 16); header[4] = (byte)(payload.Length >> 24);
                _inPipe.Write(header, 0, 5);
                if (payload.Length > 0) _inPipe.Write(payload, 0, payload.Length);
                _inPipe.Flush();
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                Finish(-1);
                return false;
            }
        }
    }

    private void ReadLoop()
    {
        var header = new byte[5];
        try
        {
            while (true)
            {
                if (!ReadExact(_outPipe, header, 5)) break;
                var type = header[0];
                var length = header[1] | (header[2] << 8) | (header[3] << 16) | (header[4] << 24);
                if (length < 0 || length > MaxFrame) break;
                var payload = new byte[length];
                if (length > 0 && !ReadExact(_outPipe, payload, length)) break;
                if (type == FrameData)
                {
                    if (length > 0)
                    {
                        Action<byte[]>? handler;
                        lock (_outputGate)
                        {
                            if (_pendingOutput != null) { _pendingOutput.Add(payload); continue; }
                            handler = _outputHandler;
                        }
                        try { handler?.Invoke(payload); } catch (Exception) { }
                    }
                }
                else if (type == FrameControl)
                {
                    var code = length >= 4 ? BitConverter.ToInt32(payload, 0) : 0;
                    Finish(code);
                    break;
                }
            }
            if (!_finished) Finish(-1);
        }
        catch (Exception)
        {
            Finish(-1);
        }
    }

    private static bool ReadExact(Stream stream, byte[] buffer, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private void Finish(int code)
    {
        Action<int>? handler;
        lock (_finishGate)
        {
            if (_finished) return;
            _finished = true;
            _running = false;
            _exitCode = code;
            handler = _exitHandler;
            _exitHandler = null;
        }
        if (_disposed) return;
        try { handler?.Invoke(code); } catch (Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _inPipe.Dispose(); } catch (Exception) { }
        try { _outPipe.Dispose(); } catch (Exception) { }
        var target = _target;
        var serviceName = _serviceName;
        _ = Task.Run(() => CleanupRemote(target, serviceName));
    }

    /// <summary>Stops and deletes the temporary service (the agent also self-deletes when its pipes close), then
    /// closes the temporary SMB connections.</summary>
    private void CleanupRemote(RemoteSmbTarget target, string serviceName)
    {
        try
        {
            using var scm = new ScmClient(target.Host, connectTimeoutMs: 4000);
            scm.Bind();
            var scmHandle = scm.OpenScManager();
            var handle = scm.OpenService(scmHandle, serviceName, ScmClient.ServiceStop | ScmClient.Delete);
            if (handle != null)
            {
                try { scm.ControlService(handle, ScmClient.ServiceControlStop); } catch (Exception) { }
                Thread.Sleep(150);
                try { scm.DeleteService(handle); } catch (Exception) { }
                scm.CloseHandle(handle);
            }
            scm.CloseHandle(scmHandle);
        }
        catch (Exception) { /* the agent removes itself when it sees the closed pipes */ }
        try { _ipcShare.Dispose(); } catch (Exception) { }
        try { _cShare.Dispose(); } catch (Exception) { }
    }
}
