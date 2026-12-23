using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Windows;

public sealed record RemoteSignOutResult(bool Ok, string? Status, string? Error, ServiceTransportUsed Transport);

/// <summary>
/// Ends a remote Windows user's Remote Desktop session (logs the user off). Uses the local WTS API when the host
/// is this computer, otherwise WinRM (PowerShell Remoting) with the connection's credentials and automatic
/// fallback to the SessionCTRL SMB agent (temporary LocalSystem service over TCP 445). Only RDP sessions
/// (window station "RDP-…") matching the target user are logged off; console sessions are never touched.
/// </summary>
public sealed class RemoteSignOutService
{
    private readonly string _tempDir;

    public RemoteSignOutService(AppPaths paths)
    {
        _tempDir = Path.Combine(paths.DataRoot, "temp");
    }

    public async Task<RemoteSignOutResult> SignOutAsync(string host, string? userName, string? password, string? domain, string? targetAccount = null,
        ServiceTransportPreference preference = ServiceTransportPreference.Auto, CancellationToken ct = default)
    {
        var remote = (host ?? "").Trim();
        if (remote.Length == 0) return new RemoteSignOutResult(false, null, "No host name was specified for sign out.", ServiceTransportUsed.Local);
        var formattedCredential = RdpSessionAccount.Format(userName, domain);
        var target = string.IsNullOrWhiteSpace(targetAccount) ? formattedCredential : targetAccount.Trim();
        if (string.IsNullOrWhiteSpace(target))
            return new RemoteSignOutResult(false, null, "No user name was specified for sign out.", ServiceTransportUsed.Local);
        var hasCredential = password != null && formattedCredential.Length > 0;

        if (IsLocalHost(remote))
        {
            try
            {
                var status = await Task.Run(() => WtsSessionLogoff.SignOutRdpUser(target), ct).ConfigureAwait(false);
                return new RemoteSignOutResult(true, status, null, ServiceTransportUsed.Local);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                return new RemoteSignOutResult(false, null, ex.Message, ServiceTransportUsed.Local);
            }
        }

        var winrm = await SignOutViaWinRmAsync(remote, hasCredential ? formattedCredential : null, password, target, ct).ConfigureAwait(false);
        if (winrm.Ok) return winrm;
        if (ServiceTransport.ShouldFallbackToSmbAgent(preference, hasCredential, winrm.Error))
        {
            var smb = await SignOutViaSmbAsync(remote, formattedCredential, password!, target, ct).ConfigureAwait(false);
            if (smb.Ok) return smb;
            return new RemoteSignOutResult(false, null, ServiceTransport.CombineFallbackErrors(winrm.Error ?? "WinRM sign out failed.", smb.Error ?? "SMB agent sign out failed."), ServiceTransportUsed.SmbAgent);
        }
        var error = string.IsNullOrWhiteSpace(winrm.Error) ? "Sign out failed." : winrm.Error!;
        if (preference == ServiceTransportPreference.Auto && !hasCredential && ServiceTransport.IsWinRmConnectivityError(error))
            error = error.Trim() + " Sign out uses PowerShell Remoting (WinRM) with the connection's credentials, or the SMB agent when a saved administrator password is available on the session.";
        return new RemoteSignOutResult(false, null, error, winrm.Transport);
    }

    public static bool IsLocalHost(string host)
    {
        var h = (host ?? "").Trim().Trim('[', ']');
        if (h.Length == 0) return false;
        if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || h == "." || h == "127.0.0.1" || h == "::1") return true;
        try
        {
            if (h.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || h.Equals(Dns.GetHostName(), StringComparison.OrdinalIgnoreCase)) return true;
            if (IPAddress.TryParse(h, out var ip)) return IPAddress.IsLoopback(ip) || IsLocalAddress(ip);
            foreach (var address in Dns.GetHostAddresses(h))
                if (IsLocalAddress(address)) return true;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { }
        return false;
    }

    private static bool IsLocalAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        try
        {
            var locals = Dns.GetHostAddresses(Dns.GetHostName());
            foreach (var local in locals) if (local.Equals(address)) return true;
        }
        catch (Exception ex) when (ex is SocketException) { }
        return false;
    }

    // ------------------------------------------------------------------ WinRM path

    private async Task<RemoteSignOutResult> SignOutViaWinRmAsync(string host, string? credentialUser, string? password, string target, CancellationToken ct)
    {
        string? blob = null;
        try
        {
            if (credentialUser != null && password != null)
                blob = RemoteCredentialFile.Write(_tempDir, credentialUser, password);
            var script = RemoteWindowsScripts.BuildSignOutScript(host, blob, target);
            var (code, stdout, stderr) = await RunScriptAsync(script, TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
            if (code != 0)
                return new RemoteSignOutResult(false, null, DescribeWinRmError(stderr, stdout, code, host), ServiceTransportUsed.WinRm);
            var status = stdout.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            return new RemoteSignOutResult(true, string.IsNullOrWhiteSpace(status) ? "Signed out." : status, null, ServiceTransportUsed.WinRm);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            return new RemoteSignOutResult(false, null, ex.Message, ServiceTransportUsed.WinRm);
        }
        finally { if (blob != null) TryDelete(blob); }
    }

    private static string DescribeWinRmError(string stderr, string stdout, int exitCode, string host)
    {
        var text = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
        if (text.Length == 0) text = $"PowerShell exited with code {exitCode}.";
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = lines.FirstOrDefault() ?? text;
        if (first.Length > 700) first = first[..700] + ".";
        if (first.StartsWith("No signed-in Remote Desktop session", StringComparison.OrdinalIgnoreCase)) return first;
        if (first.Contains("WinRM", StringComparison.OrdinalIgnoreCase) || first.Contains("cannot find the computer", StringComparison.OrdinalIgnoreCase)
            || first.Contains("cannot process the request", StringComparison.OrdinalIgnoreCase) || first.Contains("connecting to remote server", StringComparison.OrdinalIgnoreCase)
            || first.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || first.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || first.Contains("WS-Management", StringComparison.OrdinalIgnoreCase) || first.Contains("The WinRM client", StringComparison.OrdinalIgnoreCase))
            first += $" Check WinRM on {host}: run 'Enable-PSRemoting -Force' in an elevated PowerShell there, ensure TCP 5985 is reachable, and verify the credentials.";
        return first;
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

    // ------------------------------------------------------------------ SMB agent path

    private async Task<RemoteSignOutResult> SignOutViaSmbAsync(string host, string userName, string password, string target, CancellationToken ct)
    {
        try
        {
            var smbTarget = new RemoteSmbTarget(host, host, userName, "", password);
            var status = await RemoteSmbServiceClient.SignOutAsync(smbTarget, target, ct).ConfigureAwait(false);
            return new RemoteSignOutResult(true, status, null, ServiceTransportUsed.SmbAgent);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsSmbTransportError(ex))
        {
            return new RemoteSignOutResult(false, null, WindowsServiceManager.DescribeSmbError(ex, host), ServiceTransportUsed.SmbAgent);
        }
    }

    private static bool IsSmbTransportError(Exception ex)
        => ex is RemoteSmbServiceException or InvalidOperationException or IOException or UnauthorizedAccessException
            or Win32Exception or System.Security.SecurityException or TimeoutException;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Local Windows Terminal Services logoff (used when the RDP host is this computer).</summary>
internal static class WtsSessionLogoff
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO { public int SessionId; public IntPtr pWinStationName; public int State; }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int Reserved, int Version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out int pBytes);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSLogoffSession(IntPtr hServer, int sessionId, bool bWait);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    private static string QueryString(int sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out var buffer, out _) || buffer == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUni(buffer) ?? ""; }
        finally { WTSFreeMemory(buffer); }
    }

    public static string SignOutRdpUser(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new InvalidOperationException("No user name was specified for sign out.");
        IntPtr info = IntPtr.Zero;
        int count = 0;
        try
        {
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out info, out count))
                throw new InvalidOperationException($"Windows could not enumerate sessions ({Marshal.GetLastWin32Error()}).");
            int size = Marshal.SizeOf<WTS_SESSION_INFO>();
            var signedOut = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var s = Marshal.PtrToStructure<WTS_SESSION_INFO>(new IntPtr(info.ToInt64() + (long)i * size));
                if (s.State is not (0 or 1 or 4)) continue;
                var station = QueryString(s.SessionId, 6);
                if (station.Length == 0 && s.pWinStationName != IntPtr.Zero) station = Marshal.PtrToStringUni(s.pWinStationName) ?? "";
                if (!RdpSessionAccount.IsRemoteDesktopStation(station)) continue;
                var user = QueryString(s.SessionId, 5);
                var domain = QueryString(s.SessionId, 7);
                if (!RdpSessionAccount.Matches(target, user, domain)) continue;
                if (!WTSLogoffSession(IntPtr.Zero, s.SessionId, false))
                {
                    var err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"Windows could not sign out session {s.SessionId} ({user}) (error {err}).");
                }
                signedOut.Add($"{user} on {station} (session {s.SessionId})");
            }
            if (signedOut.Count == 0)
                throw new InvalidOperationException($"No signed-in Remote Desktop session for user \"{target}\" was found on this computer. It may already be signed out, or the account name is different there.");
            return $"Signed out {signedOut.Count} Remote Desktop session{(signedOut.Count == 1 ? "" : "s")} ({string.Join(", ", signedOut)}).";
        }
        finally
        {
            if (info != IntPtr.Zero) WTSFreeMemory(info);
        }
    }
}
