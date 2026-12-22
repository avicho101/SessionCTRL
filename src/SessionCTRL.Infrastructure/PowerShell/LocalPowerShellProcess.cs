using System.Diagnostics;
using System.Text;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>
/// A persistent local PowerShell child process with redirected stdin/stdout, used by the in-app PowerShell section.
/// Commands keep variables, functions and the current directory between calls. A private sentinel line after each
/// command tells the caller when the command finished.
/// </summary>
public sealed class LocalPowerShellProcess : IDisposable
{
    private readonly Process _process;
    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _commandDone;
    private string? _sentinel;
    private bool _disposed;

    public LocalPowerShellProcess(string? workingDirectory = null)
    {
        WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ShellPath = FindShell(out var isPwsh);
        ShellName = isPwsh ? "PowerShell 7" : "Windows PowerShell";
        var psi = new ProcessStartInfo
        {
            FileName = ShellPath,
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        // -Command - reads commands from redirected stdin without printing prompts, and -NoExit keeps the process alive.
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-NoExit");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("-");
        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data != null) Emit(e.Data); };
        _process.Exited += (_, _) => OnProcessExited();
        _process.Start();
        ProcessId = _process.Id;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        // Make the session quiet and fully UTF-8 so output survives redirected pipes.
        WriteRaw("$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [Console]::OutputEncoding;");
    }

    public string ShellPath { get; }
    public string ShellName { get; }
    public string WorkingDirectory { get; private set; }
    public int ProcessId { get; }
    public bool IsRunning { get { try { return !_disposed && !_process.HasExited; } catch (InvalidOperationException) { return false; } } }

    /// <summary>Raised on a background thread for every complete output line (without the line ending).</summary>
    public event Action<string>? OutputReceived;
    public event Action? Exited;

    /// <summary>Command completion (true) or process exit/cancel (false).</summary>
    public event Action<bool>? CommandCompleted;

    public static string FindShell(out bool isPwsh)
    {
        // Prefer PowerShell 7 when it is installed; fall back to the inbox Windows PowerShell 5.1.
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), "pwsh.exe");
                if (File.Exists(candidate)) { isPwsh = true; return candidate; }
            }
            catch (ArgumentException) { }
        }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pwsh = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        if (File.Exists(pwsh)) { isPwsh = true; return pwsh; }
        isPwsh = false;
        return "powershell.exe";
    }

    private void WriteRaw(string line)
    {
        try
        {
            _process.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void OnLine(string line)
    {
        lock (_gate)
        {
            if (_sentinel != null && string.Equals(line.Trim(), _sentinel, StringComparison.Ordinal))
            {
                _sentinel = null;
                var done = _commandDone;
                _commandDone = null;
                done?.TrySetResult(true);
                return;
            }
        }
        Emit(line);
    }

    private void Emit(string line) => OutputReceived?.Invoke(line);

    private void OnProcessExited()
    {
        lock (_gate)
        {
            var done = _commandDone;
            _commandDone = null;
            _sentinel = null;
            done?.TrySetResult(false);
        }
        Exited?.Invoke();
    }

    /// <summary>
    /// Sends a script to the running PowerShell process and waits until it has finished (or the process ended or
    /// <paramref name="ct"/> is cancelled). Output arrives through <see cref="OutputReceived"/>.
    /// </summary>
    public async Task<bool> RunAsync(string script, CancellationToken ct = default)
    {
        if (!IsRunning) return false;
        var sentinel = "__SC_DONE_" + Guid.NewGuid().ToString("N") + "__";
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) { _sentinel = sentinel; _commandDone = tcs; }
        try
        {
            var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var line in lines) WriteRaw(line);
            WriteRaw("Write-Output '" + sentinel + "'");
            using var reg = ct.Register(() => { try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (Exception) { } });
            var completed = await tcs.Task.ConfigureAwait(false);
            CommandCompleted?.Invoke(completed);
            return completed;
        }
        catch (IOException) { return false; }
    }

    /// <summary>Stops the underlying process (the session must be restarted to run more commands).</summary>
    public void Stop()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    /// <summary>Opens a separate elevated PowerShell window for commands that need administrator rights.</summary>
    public static void OpenElevated(string? workingDirectory)
    {
        var cwd = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var escaped = cwd.Replace("'", "''");
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoExit -Command \"Set-Location -LiteralPath '{escaped}'\"",
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = cwd,
        };
        Process.Start(psi);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _process.Dispose(); } catch (Exception) { }
    }
}
