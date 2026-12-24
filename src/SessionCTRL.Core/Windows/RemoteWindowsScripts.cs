using System.Text;
using System.Text.Json;

namespace SessionCTRL.Core.Windows;

/// <summary>Information about one Windows service, returned by local or remote WinRM queries.</summary>
public sealed class WindowsServiceInfo
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string State { get; set; } = "";
    public string StartMode { get; set; } = "";
    public int ProcessId { get; set; }
    public string? Description { get; set; }
    public bool AcceptStop { get; set; }

    public bool IsRunning => string.Equals(State, "Running", StringComparison.OrdinalIgnoreCase);
    public bool IsStopped => string.Equals(State, "Stopped", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Builds the PowerShell scripts used for remote PowerShell (WinRM) and the Services feature. Secrets are never
/// embedded in a script: when a saved credential is needed, the app writes a DPAPI-encrypted blob and the script
/// decrypts it in memory.
/// </summary>
public static class RemoteWindowsScripts
{
    public const string DefaultWinRmPort = "5985";
    public static readonly byte[] CredentialEntropy = Encoding.UTF8.GetBytes("SessionCTRL.RemoteWindows.Credential.v1");

    /// <summary>
    /// Loads the DPAPI ProtectedData type on both Windows PowerShell 5.1 and PowerShell 7. Windows PowerShell 5.1
    /// has no assembly named System.Security.Cryptography.ProtectedData (the type lives in System.Security), and a
    /// failing Add-Type aborts the script even under -ErrorAction SilentlyContinue when $ErrorActionPreference is Stop.
    /// </summary>
    public const string ProtectedDataBootstrap =
        "if ($null -eq ('System.Security.Cryptography.ProtectedData' -as [type])) { try { Add-Type -AssemblyName System.Security -ErrorAction Stop } catch { Add-Type -AssemblyName System.Security.Cryptography.ProtectedData -ErrorAction Stop } }";

    public static string PsQuote(string? value) => "'" + (value ?? "").Replace("'", "''") + "'";

    private static string DoubleQuoteText(string? value) => (value ?? "").Replace("`", "``").Replace("\"", "`\"").Replace("$", "`$");

    private static string EntropyLiteral() => "[byte[]](" + string.Join(",", CredentialEntropy) + ")";

    private static void AppendCredentialBootstrap(StringBuilder sb, string blobPath, string sessionVariable, string host)
    {
        sb.AppendLine(ProtectedDataBootstrap);
        sb.AppendLine($"$__scBlob = [IO.File]::ReadAllBytes({PsQuote(blobPath)})");
        sb.AppendLine($"$__scJson = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($__scBlob, {EntropyLiteral()}, [Security.Cryptography.DataProtectionScope]::CurrentUser)) | ConvertFrom-Json");
        sb.AppendLine("$__scSec = ConvertTo-SecureString ([string]$__scJson.p) -AsPlainText -Force");
        sb.AppendLine("$__scCred = [PSCredential]::new([string]$__scJson.u, $__scSec)");
        sb.AppendLine("$__scJson.p = $null");
        sb.AppendLine($"${sessionVariable} = New-PSSession -ComputerName {PsQuote(host)} -Credential $__scCred -ErrorAction Stop");
    }

    private static string WinRmHint(string host, string displayName)
        => $"Check that WinRM / PowerShell Remoting is enabled on {displayName} ({host}) — run 'Enable-PSRemoting -Force' in an elevated PowerShell there — that TCP 5985 is reachable, and that the credentials are valid.";

    /// <summary>
    /// Script dot-sourced in a local PowerShell session to open an interactive remote PowerShell on <paramref name="host"/>.
    /// <paramref name="elevated"/> uses the saved credential (expected administrator); non-elevated uses the current
    /// Windows user (integrated authentication). Both connect over WinRM and Enter-PSSession; the prompt then shows
    /// the remote computer name.
    /// </summary>
    public static string BuildRemotePowerShellScript(string host, string displayName, bool elevated, string? credentialBlobPath)
    {
        var label = elevated ? "elevated (saved credential)" : "non-elevated (current Windows user)";
        var sb = new StringBuilder();
        sb.AppendLine($"Write-Host {PsQuote($"[SessionCTRL] Remote PowerShell → {displayName} ({host}) · {label}")} -ForegroundColor Cyan");
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("try {");
        if (elevated && credentialBlobPath != null) AppendCredentialBootstrap(sb, credentialBlobPath, "__scRemote", host);
        else sb.AppendLine($"$__scRemote = New-PSSession -ComputerName {PsQuote(host)} -ErrorAction Stop");
        sb.AppendLine("$__scAdmin = Invoke-Command -Session $__scRemote -ScriptBlock { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } -ErrorAction SilentlyContinue");
        if (elevated)
        {
            sb.AppendLine("if ($__scAdmin) { Write-Host '[SessionCTRL] Remote session is elevated (administrator token).' -ForegroundColor Green }");
            sb.AppendLine("else { Write-Host '[SessionCTRL] Warning: the remote session is NOT elevated. The saved credential connected with a filtered/non-administrator token. Use an administrator credential, the built-in Administrator account, or enable LocalAccountTokenFilterPolicy on the target.' -ForegroundColor Yellow }");
        }
        else
        {
            sb.AppendLine("if ($__scAdmin) { Write-Host '[SessionCTRL] Remote session is elevated (administrator token).' -ForegroundColor Green }");
            sb.AppendLine("else { Write-Host '[SessionCTRL] Remote session is non-elevated (current Windows user token).' -ForegroundColor DarkGray }");
        }
        sb.AppendLine("$global:__SessionCtrlRemote = $__scRemote");
        sb.AppendLine("Enter-PSSession -Session $global:__SessionCtrlRemote");
        sb.AppendLine("} catch {");
        sb.AppendLine("Write-Host ('[SessionCTRL] Remote PowerShell connection failed: ' + $_.Exception.Message) -ForegroundColor Red");
        sb.AppendLine($"Write-Host {PsQuote(WinRmHint(host, displayName))} -ForegroundColor Yellow");
        sb.AppendLine("Write-Host '[SessionCTRL] No remote session was opened; closing this local shell so commands are not run on this computer by mistake.' -ForegroundColor Yellow");
        sb.AppendLine("Start-Sleep -Milliseconds 800");
        // A dot-sourced script's 'exit' only leaves the script; Environment.Exit closes the local PowerShell host
        // so the tab can never fall back to a local prompt under a REMOTE PC badge.
        sb.AppendLine("[Environment]::Exit(1)");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string BuildListServicesScript(string? host, string? credentialBlobPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("try {");
        if (string.IsNullOrWhiteSpace(host))
        {
            sb.AppendLine("Get-CimInstance Win32_Service | Select-Object Name,DisplayName,State,StartMode,ProcessId,Description,AcceptStop | ConvertTo-Json -Compress -Depth 3");
        }
        else
        {
            sb.AppendLine("$__scRemote = $null");
            if (!string.IsNullOrWhiteSpace(credentialBlobPath)) AppendCredentialBootstrap(sb, credentialBlobPath!, "__scRemote", host);
            else sb.AppendLine($"$__scRemote = New-PSSession -ComputerName {PsQuote(host)} -ErrorAction Stop");
            sb.AppendLine("try {");
            sb.AppendLine("$__scOut = Invoke-Command -Session $__scRemote -ScriptBlock { Get-CimInstance Win32_Service | Select-Object Name,DisplayName,State,StartMode,ProcessId,Description,AcceptStop | ConvertTo-Json -Compress -Depth 3 } -ErrorAction Stop");
            sb.AppendLine("Write-Output $__scOut");
            sb.AppendLine("} finally { Remove-PSSession -Session $__scRemote -ErrorAction SilentlyContinue }");
        }
        sb.AppendLine("} catch {");
        sb.AppendLine("[Console]::Error.WriteLine($_.Exception.Message)");
        sb.AppendLine("exit 1");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string BuildServiceActionScript(string? host, string? credentialBlobPath, string serviceName, string action)
    {
        if (action is not ("start" or "stop" or "restart")) throw new ArgumentException("Unknown service action.", nameof(action));
        var service = PsQuote(serviceName);
        var act = PsQuote(action);
        string ActionBody() =>
            "if ($__scAction -eq 'start') { $null = Start-Service -Name $__scName -ErrorAction Stop } " +
            "elseif ($__scAction -eq 'stop') { $null = Stop-Service -Name $__scName -Force -ErrorAction Stop } " +
            "else { $null = Restart-Service -Name $__scName -Force -ErrorAction Stop }; " +
            "(Get-Service -Name $__scName -ErrorAction Stop).Status.ToString()";
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("try {");
        if (string.IsNullOrWhiteSpace(host))
        {
            sb.AppendLine($"$__scName = {service}; $__scAction = {act}");
            sb.AppendLine(ActionBody());
        }
        else
        {
            sb.AppendLine("$__scRemote = $null");
            if (!string.IsNullOrWhiteSpace(credentialBlobPath)) AppendCredentialBootstrap(sb, credentialBlobPath!, "__scRemote", host);
            else sb.AppendLine($"$__scRemote = New-PSSession -ComputerName {PsQuote(host)} -ErrorAction Stop");
            sb.AppendLine("try {");
            sb.AppendLine($"$__scResult = Invoke-Command -Session $__scRemote -ArgumentList {service},{act} -ScriptBlock {{ param($__scName, $__scAction) {ActionBody()} }} -ErrorAction Stop");
            sb.AppendLine("Write-Output $__scResult");
            sb.AppendLine("} finally { Remove-PSSession -Session $__scRemote -ErrorAction SilentlyContinue }");
        }
        sb.AppendLine("} catch {");
        sb.AppendLine("[Console]::Error.WriteLine($_.Exception.Message)");
        sb.AppendLine("exit 1");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Script that signs the Remote Desktop user out of <paramref name="host"/> over WinRM: it enumerates the remote
    /// computer's Windows sessions and logs off the matching RDP session (never a console session). Credentials are
    /// passed through the same DPAPI blob as the Services scripts, never embedded in the script.
    /// </summary>
    public static string BuildSignOutScript(string host, string? credentialBlobPath, string targetUser)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("A host is required.", nameof(host));
        if (string.IsNullOrWhiteSpace(targetUser)) throw new ArgumentException("A target user is required.", nameof(targetUser));
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("try {");
        sb.AppendLine("$__scRemote = $null");
        if (!string.IsNullOrWhiteSpace(credentialBlobPath)) AppendCredentialBootstrap(sb, credentialBlobPath!, "__scRemote", host);
        else sb.AppendLine($"$__scRemote = New-PSSession -ComputerName {PsQuote(host)} -ErrorAction Stop");
        sb.AppendLine("try {");
        sb.AppendLine($"$__scOut = Invoke-Command -Session $__scRemote -ArgumentList {PsQuote(targetUser)} -ScriptBlock {{");
        sb.AppendLine("param($__scTarget)");
        sb.AppendLine("Add-Type -TypeDefinition @'");
        sb.AppendLine(RdpLogoffType);
        sb.AppendLine("'@");
        sb.AppendLine("[ScWtsLogoff]::SignOutRdpUser([string]$__scTarget)");
        sb.AppendLine("} -ErrorAction Stop");
        sb.AppendLine("$__scText = [string]($__scOut)");
        sb.AppendLine("if ($__scText.StartsWith('ERROR:')) { [Console]::Error.WriteLine($__scText.Substring(6)); exit 1 }");
        sb.AppendLine("Write-Output $__scText");
        sb.AppendLine("} finally { Remove-PSSession -Session $__scRemote -ErrorAction SilentlyContinue }");
        sb.AppendLine("} catch {");
        sb.AppendLine("[Console]::Error.WriteLine($_.Exception.Message)");
        sb.AppendLine("exit 1");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private const string RdpLogoffType = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;

        public static class ScWtsLogoff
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
                IntPtr buffer;
                int bytes;
                if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out buffer, out bytes) || buffer == IntPtr.Zero) return "";
                try { return Marshal.PtrToStringUni(buffer) ?? ""; }
                finally { WTSFreeMemory(buffer); }
            }

            private static bool DomainsMatch(string target, string actual)
            {
                target = (target ?? "").Trim();
                actual = (actual ?? "").Trim();
                if (target.Length == 0 || target == "." || actual.Length == 0) return true;
                if (string.Equals(target, actual, StringComparison.OrdinalIgnoreCase)) return true;
                string targetShort = target.Split('.')[0];
                string actualShort = actual.Split('.')[0];
                return string.Equals(target, actualShort, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetShort, actual, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetShort, actualShort, StringComparison.OrdinalIgnoreCase);
            }

            public static string SignOutRdpUser(string target)
            {
                string text = (target ?? "").Trim();
                if (text.Length == 0) return "ERROR:No user name was specified for sign out.";
                string targetUser = text;
                string targetDomain = "";
                int slash = text.IndexOf('\\');
                if (slash >= 0) { targetDomain = text.Substring(0, slash).Trim(); targetUser = text.Substring(slash + 1).Trim(); }
                else { int at = text.IndexOf('@'); if (at > 0) { targetUser = text.Substring(0, at).Trim(); targetDomain = text.Substring(at + 1).Trim(); } }
                IntPtr info = IntPtr.Zero;
                int count = 0;
                try
                {
                    if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out info, out count))
                        return "ERROR:Windows could not enumerate sessions on the remote computer (" + Marshal.GetLastWin32Error() + ").";
                    int size = Marshal.SizeOf(typeof(WTS_SESSION_INFO));
                    var signedOut = new List<string>();
                    for (int i = 0; i < count; i++)
                    {
                        WTS_SESSION_INFO s = (WTS_SESSION_INFO)Marshal.PtrToStructure(new IntPtr(info.ToInt64() + (long)i * size), typeof(WTS_SESSION_INFO));
                        if (s.State != 0 && s.State != 1 && s.State != 4) continue;
                        string station = QueryString(s.SessionId, 6);
                        if (station.Length == 0 && s.pWinStationName != IntPtr.Zero) station = Marshal.PtrToStringUni(s.pWinStationName) ?? "";
                        if (!station.StartsWith("RDP", StringComparison.OrdinalIgnoreCase)) continue;
                        string user = QueryString(s.SessionId, 5);
                        if (!string.Equals(user, targetUser, StringComparison.OrdinalIgnoreCase)) continue;
                        string domain = QueryString(s.SessionId, 7);
                        if (!DomainsMatch(targetDomain, domain)) continue;
                        if (!WTSLogoffSession(IntPtr.Zero, s.SessionId, false))
                        {
                            int err = Marshal.GetLastWin32Error();
                            return "ERROR:Windows could not sign out session " + s.SessionId + " (" + user + ") on the remote computer (error " + err + ").";
                        }
                        signedOut.Add(user + " on " + station + " (session " + s.SessionId + ")");
                    }
                    if (signedOut.Count == 0)
                        return "ERROR:No signed-in Remote Desktop session for user \"" + text + "\" was found on the remote computer. It may already be signed out, or the account name is different there.";
                    return "Signed out " + signedOut.Count + " Remote Desktop session" + (signedOut.Count == 1 ? "" : "s") + " (" + string.Join(", ", signedOut.ToArray()) + ").";
                }
                finally
                {
                    if (info != IntPtr.Zero) WTSFreeMemory(info);
                }
            }
        }
        """;

    /// <summary>Parses the JSON produced by Get-CimInstance Win32_Service (single object or array).</summary>
    public static bool TryParseServices(string? output, out List<WindowsServiceInfo> services, out string? error)
    {
        services = new List<WindowsServiceInfo>();
        error = null;
        if (string.IsNullOrWhiteSpace(output)) { error = "No service data was returned."; return false; }
        var text = output.Trim();
        var start = text.IndexOfAny(new[] { '[', '{' });
        if (start < 0) { error = "Unexpected service data: " + (text.Length > 200 ? text[..200] : text); return false; }
        text = text[start..];
        if (text.StartsWith('{')) text = "[" + text + "]";
        try
        {
            var list = JsonSerializer.Deserialize<List<WindowsServiceInfo>>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (list == null) { error = "No service data was returned."; return false; }
            services = list.Where(s => !string.IsNullOrWhiteSpace(s.Name)).ToList();
            return true;
        }
        catch (JsonException ex)
        {
            error = "Could not read the service list: " + ex.Message;
            return false;
        }
    }
}
