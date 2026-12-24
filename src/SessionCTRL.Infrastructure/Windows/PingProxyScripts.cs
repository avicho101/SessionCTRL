using System.Text;
using SessionCTRL.Core.Windows;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Builds the local PowerShell helper that opens one WinRM session to the proxy PC and serves ping requests over
/// stdin/stdout as JSON lines. The script never embeds a password: credentials travel in a short-lived
/// DPAPI-encrypted blob written by <see cref="RemoteCredentialFile"/> and deleted after the process exits.
/// </summary>
public static class PingProxyScripts
{
    public static string BuildWinRmPingScript()
    {
        var entropy = string.Join(",", RemoteWindowsScripts.CredentialEntropy);
        return Script.Replace("__ENTROPY__", entropy, StringComparison.Ordinal)
                     .Replace("__PROTECTED_DATA__", RemoteWindowsScripts.ProtectedDataBootstrap, StringComparison.Ordinal);
    }

    public static string WriteWinRmPingScript(string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, $"ping-proxy-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, BuildWinRmPingScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $__scHost = [string]$args[0]
        $__scBlob = if ($args.Count -gt 1) { [string]$args[1] } else { '' }
        function __ScWriteJson($value) {
          [Console]::Out.WriteLine(($value | ConvertTo-Json -Compress -Depth 4))
          [Console]::Out.Flush()
        }
        try {
          $__scSession = $null
          if ($__scBlob -ne '') {
            __PROTECTED_DATA__
            $__scBlobBytes = [IO.File]::ReadAllBytes($__scBlob)
            $__scEntropy = [byte[]]@(__ENTROPY__)
            $__scJson = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($__scBlobBytes, $__scEntropy, [Security.Cryptography.DataProtectionScope]::CurrentUser)) | ConvertFrom-Json
            $__scSec = ConvertTo-SecureString ([string]$__scJson.p) -AsPlainText -Force
            $__scCred = [PSCredential]::new([string]$__scJson.u, $__scSec)
            $__scJson.p = $null
            $__scSession = New-PSSession -ComputerName $__scHost -Credential $__scCred -ErrorAction Stop
          } else {
            $__scSession = New-PSSession -ComputerName $__scHost -ErrorAction Stop
          }
          __ScWriteJson @{ ready = $true }
          while ($true) {
            $__line = [Console]::In.ReadLine()
            if ($null -eq $__line -or $__line -eq 'exit') { break }
            if ([string]::IsNullOrWhiteSpace($__line)) { continue }
            try {
              $__req = $__line | ConvertFrom-Json
              $__t = [int]$__req.timeoutMs
              if ($__t -le 0) { $__t = 2000 }
              $__res = Invoke-Command -Session $__scSession -ArgumentList ([string]$__req.host), $__t -ErrorAction Stop -ScriptBlock {
                param($__h, $__timeout)
                $__ping = New-Object System.Net.NetworkInformation.Ping
                try {
                  $__buf = New-Object byte[] 32
                  $__opt = New-Object System.Net.NetworkInformation.PingOptions 64, $false
                  $__reply = $__ping.Send($__h, $__timeout, $__buf, $__opt)
                  $__addr = $null
                  if ($__reply.Address -ne $null) { $__addr = $__reply.Address.ToString() }
                  $__success = ($__reply.Status -eq [System.Net.NetworkInformation.IPStatus]::Success)
                  $__latency = 0
                  if ($__success) { $__latency = [int]$__reply.RoundtripTime }
                  [pscustomobject]@{ ok = $true; success = $__success; latencyMs = $__latency; address = $__addr; status = $__reply.Status.ToString(); error = $null }
                } catch {
                  [pscustomobject]@{ ok = $true; success = $false; latencyMs = 0; address = $null; status = 'Error'; error = $_.Exception.Message }
                } finally {
                  $__ping.Dispose()
                }
              }
              __ScWriteJson $__res
            } catch {
              __ScWriteJson @{ ok = $false; success = $false; latencyMs = 0; address = $null; status = 'Error'; error = $_.Exception.Message }
            }
          }
          if ($__scSession -ne $null) { Remove-PSSession -Session $__scSession -ErrorAction SilentlyContinue }
        } catch {
          __ScWriteJson @{ ready = $false; error = $_.Exception.Message }
          exit 1
        }
        """;
}
