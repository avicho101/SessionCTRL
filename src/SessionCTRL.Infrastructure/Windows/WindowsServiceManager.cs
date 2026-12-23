using System.Diagnostics;
using System.Text;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Lists and controls Windows services on the local PC or on a remote PC through PowerShell remoting (WinRM), the
/// temporary SMB remote agent (TCP 445 + saved administrator credentials, no WinRM required), or automatically WinRM
/// first with an SMB agent fallback when WinRM is unavailable and the session has a saved password.
/// </summary>
public sealed class WindowsServiceManager
{
    private readonly string _tempDir;

    public WindowsServiceManager(AppPaths paths)
    {
        _tempDir = Path.Combine(paths.DataRoot, "temp");
    }

    public string TempFolder => _tempDir;

    /// <summary>Backwards-compatible wrapper: automatic transport, WinRM first with SMB agent fallback.</summary>
    public async Task<(IReadOnlyList<WindowsServiceInfo> Services, string? Error)> ListAsync(string? host, string? userName, string? password, CancellationToken ct = default)
    {
        var result = await ListWithTransportAsync(host, userName, password, ServiceTransportPreference.Auto, ct).ConfigureAwait(false);
        return (result.Services, result.Error);
    }

    /// <summary>Backwards-compatible wrapper: automatic transport, WinRM first with SMB agent fallback.</summary>
    public async Task<(bool Ok, string? Status, string? Error)> ChangeStateAsync(string? host, string? userName, string? password, string serviceName, string action, CancellationToken ct = default)
    {
        var result = await ChangeStateWithTransportAsync(host, userName, password, serviceName, action, ServiceTransportPreference.Auto, ct).ConfigureAwait(false);
        return (result.Ok, result.Status, result.Error);
    }

    /// <summary>Lists services and reports which transport served the request.</summary>
    public async Task<ServiceListResult> ListWithTransportAsync(string? host, string? userName, string? password,
        ServiceTransportPreference preference = ServiceTransportPreference.Auto, CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            return await ListViaWinRmAsync(null, userName, password, ServiceTransportUsed.Local, ct).ConfigureAwait(false);

        var remote = host.Trim();
        var hasCredential = !string.IsNullOrWhiteSpace(userName) && !string.IsNullOrEmpty(password);
        if (preference == ServiceTransportPreference.SmbAgent)
        {
            if (!hasCredential) return MissingSmbCredentialError();
            return await ListViaSmbAsync(remote, userName!, password!, progress, ct).ConfigureAwait(false);
        }

        var winrm = await ListViaWinRmAsync(remote, userName, password, ServiceTransportUsed.WinRm, ct).ConfigureAwait(false);
        if (winrm.Ok) return winrm;
        if (ServiceTransport.ShouldFallbackToSmbAgent(preference, hasCredential, winrm.Error))
        {
            var smb = await ListViaSmbAsync(remote, userName!, password!, progress, ct).ConfigureAwait(false);
            if (smb.Ok) return smb;
            return new ServiceListResult(Array.Empty<WindowsServiceInfo>(), ServiceTransport.CombineFallbackErrors(winrm.Error!, smb.Error!), ServiceTransportUsed.SmbAgent);
        }
        return new ServiceListResult(winrm.Services, AppendFallbackNote(winrm.Error, preference, hasCredential), winrm.Transport);
    }

    /// <summary>Starts, stops or restarts a service and reports which transport served the request.</summary>
    public async Task<ServiceChangeResult> ChangeStateWithTransportAsync(string? host, string? userName, string? password, string serviceName, string action,
        ServiceTransportPreference preference = ServiceTransportPreference.Auto, CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            return await ChangeViaWinRmAsync(null, userName, password, serviceName, action, ServiceTransportUsed.Local, ct).ConfigureAwait(false);

        var remote = host.Trim();
        var hasCredential = !string.IsNullOrWhiteSpace(userName) && !string.IsNullOrEmpty(password);
        if (preference == ServiceTransportPreference.SmbAgent)
        {
            if (!hasCredential) return MissingSmbCredentialErrorChange();
            return await ChangeViaSmbAsync(remote, userName!, password!, serviceName, action, progress, ct).ConfigureAwait(false);
        }

        var winrm = await ChangeViaWinRmAsync(remote, userName, password, serviceName, action, ServiceTransportUsed.WinRm, ct).ConfigureAwait(false);
        if (winrm.Ok) return winrm;
        if (ServiceTransport.ShouldFallbackToSmbAgent(preference, hasCredential, winrm.Error))
        {
            var smb = await ChangeViaSmbAsync(remote, userName!, password!, serviceName, action, progress, ct).ConfigureAwait(false);
            if (smb.Ok) return smb;
            return new ServiceChangeResult(false, null, ServiceTransport.CombineFallbackErrors(winrm.Error!, smb.Error!), ServiceTransportUsed.SmbAgent);
        }
        return new ServiceChangeResult(false, null, AppendFallbackNote(winrm.Error, preference, hasCredential), winrm.Transport);
    }

    private static ServiceListResult MissingSmbCredentialError()
        => new(Array.Empty<WindowsServiceInfo>(),
            "The SMB agent transport needs a saved administrator password. Edit the session, choose a saved Password credential that has a password (an administrator account on the remote PC), and try again. WinRM is not used by this transport.",
            ServiceTransportUsed.SmbAgent);

    private static ServiceChangeResult MissingSmbCredentialErrorChange()
        => new(false, null,
            "The SMB agent transport needs a saved administrator password. Edit the session, choose a saved Password credential that has a password (an administrator account on the remote PC), and try again. WinRM is not used by this transport.",
            ServiceTransportUsed.SmbAgent);

    private static string? AppendFallbackNote(string? error, ServiceTransportPreference preference, bool hasCredential)
    {
        if (string.IsNullOrEmpty(error) || preference != ServiceTransportPreference.Auto || hasCredential) return error;
        if (!ServiceTransport.IsWinRmConnectivityError(error)) return error;
        return error.Trim() + " The automatic SMB agent fallback needs a saved administrator password on this session; edit the session and pick a saved Password credential to enable it.";
    }

    // ------------------------------------------------------------------ WinRM / local PowerShell path

    private async Task<ServiceListResult> ListViaWinRmAsync(string? host, string? userName, string? password, ServiceTransportUsed transport, CancellationToken ct)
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
                return new ServiceListResult(Array.Empty<WindowsServiceInfo>(), DescribeError(stderr, stdout, code, host), transport);
            if (!RemoteWindowsScripts.TryParseServices(stdout, out var list, out var error))
                return new ServiceListResult(Array.Empty<WindowsServiceInfo>(), error ?? "Could not read the service list.", transport);
            return new ServiceListResult(list, null, transport);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return new ServiceListResult(Array.Empty<WindowsServiceInfo>(), ex.Message, transport);
        }
        finally { if (blob != null) TryDelete(blob); }
    }

    private async Task<ServiceChangeResult> ChangeViaWinRmAsync(string? host, string? userName, string? password, string serviceName, string action, ServiceTransportUsed transport, CancellationToken ct)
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
                return new ServiceChangeResult(false, null, error, transport);
            }
            var status = stdout.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
            return new ServiceChangeResult(true, status, null, transport);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return new ServiceChangeResult(false, null, ex.Message, transport);
        }
        finally { if (blob != null) TryDelete(blob); }
    }

    // ------------------------------------------------------------------ SMB agent path

    private async Task<ServiceListResult> ListViaSmbAsync(string host, string userName, string password, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            var target = BuildSmbTarget(host, userName, password);
            var services = await RemoteSmbServiceClient.ListAsync(target, ct).ConfigureAwait(false);
            return new ServiceListResult(services, null, ServiceTransportUsed.SmbAgent);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsSmbTransportError(ex))
        {
            return new ServiceListResult(Array.Empty<WindowsServiceInfo>(), DescribeSmbError(ex, host), ServiceTransportUsed.SmbAgent);
        }
    }

    private async Task<ServiceChangeResult> ChangeViaSmbAsync(string host, string userName, string password, string serviceName, string action, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            var target = BuildSmbTarget(host, userName, password);
            var status = await RemoteSmbServiceClient.ChangeStateAsync(target, serviceName, action, ct).ConfigureAwait(false);
            return new ServiceChangeResult(true, status, null, ServiceTransportUsed.SmbAgent);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsSmbTransportError(ex))
        {
            return new ServiceChangeResult(false, null, DescribeSmbError(ex, host), ServiceTransportUsed.SmbAgent);
        }
    }

    private static RemoteSmbTarget BuildSmbTarget(string host, string userName, string password)
        => new(host.Trim(), host.Trim(), RemoteCredentialFile.FormatUserName(userName, null), "", password);

    private static bool IsSmbTransportError(Exception ex)
        => ex is RemoteSmbServiceException or InvalidOperationException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException or TimeoutException;

    /// <summary>Turns an SMB agent failure into an actionable message (also used by tests).</summary>
    internal static string DescribeSmbError(Exception ex, string host)
    {
        var message = ex.Message.Trim();
        if (ex is RemoteSmbServiceException) return message;
        if (message.Contains("SMB agent", StringComparison.OrdinalIgnoreCase) || message.Contains("TCP 445", StringComparison.OrdinalIgnoreCase)) return message;
        return $"SMB agent transport to {host} failed: {message} Check that TCP 445 (SMB / File and Printer Sharing) is reachable on {host} and that the saved credential is a local administrator with the correct password. WinRM is not required.";
    }

    // ------------------------------------------------------------------ shared helpers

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
        if (first.Length > 700) first = first[..700] + ".";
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
