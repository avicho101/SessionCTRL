using System.Diagnostics;
using System.Text;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Lists and controls Windows services on the local PC or on a remote PC through PowerShell remoting (WinRM).
/// Remote calls use the saved credential when one is supplied (passed to the PowerShell script only as a
/// DPAPI-encrypted blob), otherwise they use the current Windows user through integrated authentication.
/// </summary>
public sealed class WindowsServiceManager
{
    private readonly string _tempDir;

    public WindowsServiceManager(AppPaths paths)
    {
        _tempDir = Path.Combine(paths.DataRoot, "temp");
    }

    public string TempFolder => _tempDir;

    public async Task<(IReadOnlyList<WindowsServiceInfo> Services, string? Error)> ListAsync(string? host, string? userName, string? password, CancellationToken ct = default)
    {
        string? blob = null;
        try
        {
            var remote = !string.IsNullOrWhiteSpace(host);
            if (remote && !string.IsNullOrEmpty(password) && !string.IsNullOrWhiteSpace(userName))
                blob = RemoteCredentialFile.Write(_tempDir, userName!, password!);
            var script = RemoteWindowsScripts.BuildListServicesScript(remote ? host!.Trim() : null, blob);
            var (code, stdout, stderr) = await RunScriptAsync(script, TimeSpan.FromSeconds(remote ? 60 : 30), ct).ConfigureAwait(false);
            if (code != 0)
                return (Array.Empty<WindowsServiceInfo>(), DescribeError(stderr, stdout, code, host));
            if (!RemoteWindowsScripts.TryParseServices(stdout, out var list, out var error))
                return (Array.Empty<WindowsServiceInfo>(), error ?? "Could not read the service list.");
            return (list, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return (Array.Empty<WindowsServiceInfo>(), ex.Message);
        }
        finally { if (blob != null) TryDelete(blob); }
    }

    public async Task<(bool Ok, string? Status, string? Error)> ChangeStateAsync(string? host, string? userName, string? password, string serviceName, string action, CancellationToken ct = default)
    {
        string? blob = null;
        try
        {
            var remote = !string.IsNullOrWhiteSpace(host);
            if (remote && !string.IsNullOrEmpty(password) && !string.IsNullOrWhiteSpace(userName))
                blob = RemoteCredentialFile.Write(_tempDir, userName!, password!);
            var script = RemoteWindowsScripts.BuildServiceActionScript(remote ? host!.Trim() : null, blob, serviceName, action);
            var (code, stdout, stderr) = await RunScriptAsync(script, TimeSpan.FromSeconds(remote ? 60 : 30), ct).ConfigureAwait(false);
            if (code != 0)
            {
                var error = DescribeError(stderr, stdout, code, host);
                if (!remote && IsAccessDenied(error))
                    error += " Start SessionCTRL as administrator to start, stop or restart local services.";
                return (false, null, error);
            }
            var status = stdout.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
            return (true, status, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return (false, null, ex.Message);
        }
        finally { if (blob != null) TryDelete(blob); }
    }

    private static bool IsAccessDenied(string error)
        => error.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
           || error.Contains("Cannot open", StringComparison.OrdinalIgnoreCase)
           || error.Contains("requires elevation", StringComparison.OrdinalIgnoreCase)
           || error.Contains("not have sufficient", StringComparison.OrdinalIgnoreCase)
           || error.Contains("privilege", StringComparison.OrdinalIgnoreCase);

    private static string DescribeError(string stderr, string stdout, int exitCode, string? host)
    {
        var text = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
        if (text.Length == 0) text = $"PowerShell exited with code {exitCode}.";
        var first = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? text;
        if (first.Length > 700) first = first[..700] + "…";
        if (!string.IsNullOrWhiteSpace(host))
        {
            var remote = host.Trim();
            if (first.Contains("WinRM", StringComparison.OrdinalIgnoreCase) || first.Contains("cannot find the computer", StringComparison.OrdinalIgnoreCase)
                || first.Contains("cannot process the request", StringComparison.OrdinalIgnoreCase) || first.Contains("connecting to remote server", StringComparison.OrdinalIgnoreCase)
                || first.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || first.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || first.Contains("WS-Management", StringComparison.OrdinalIgnoreCase) || first.Contains("The WinRM client", StringComparison.OrdinalIgnoreCase))
                first += $" Check WinRM on {remote}: run 'Enable-PSRemoting -Force' in an elevated PowerShell there, ensure TCP 5985 is reachable, and verify the credential.";
        }
        return first;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunScriptAsync(string script, TimeSpan timeout, CancellationToken ct)
    {
        var shell = LocalPowerShellProcess.FindShell(out _);
        var psi = new ProcessStartInfo
        {
            FileName = shell,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
            psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start PowerShell.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
            return (-1, "", $"Timed out after {timeout.TotalSeconds:0} seconds waiting for PowerShell.");
        }
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (proc.ExitCode, stdout, stderr);
    }
}
