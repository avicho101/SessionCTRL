using System.Diagnostics;
using System.Text;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Tests;

public class RemoteWindowsTests
{
    [Fact]
    public void RemotePowerShellScriptsUseWinRmAndNeverEmbedSecrets()
    {
        var elevated = RemoteWindowsScripts.BuildRemotePowerShellScript("pc'01", "DC01", elevated: true, @"C:\temp\cred.bin");
        Assert.Contains("New-PSSession -ComputerName 'pc''01' -Credential $__scCred -ErrorAction Stop", elevated);
        Assert.Contains("ProtectedData]::Unprotect", elevated);
        Assert.Contains("Enter-PSSession -Session $global:__SessionCtrlRemote", elevated);
        Assert.Contains("NOT elevated", elevated);
        Assert.Contains("Enable-PSRemoting -Force", elevated);
        Assert.Contains("No remote session was opened", elevated);
        Assert.Contains("[Environment]::Exit(1)", elevated);

        var nonElevated = RemoteWindowsScripts.BuildRemotePowerShellScript("pc01", "PC01", elevated: false, null);
        Assert.Contains("New-PSSession -ComputerName 'pc01' -ErrorAction Stop", nonElevated);
        Assert.DoesNotContain("-Credential", nonElevated);
        Assert.DoesNotContain("ProtectedData", nonElevated);
        Assert.Contains("non-elevated (current Windows user)", nonElevated);
        Assert.Contains("Enter-PSSession -Session $global:__SessionCtrlRemote", nonElevated);
    }

    [Fact]
    public void CredentialScriptsLoadProtectedDataOnWindowsPowerShell51AndFallBackToSmb()
    {
        var list = RemoteWindowsScripts.BuildListServicesScript("10.0.0.5", @"C:\temp\cred.bin");
        var action = RemoteWindowsScripts.BuildServiceActionScript("10.0.0.5", @"C:\temp\cred.bin", "Spooler", "restart");
        var signOut = RemoteWindowsScripts.BuildSignOutScript("10.0.0.5", @"C:\temp\cred.bin", @"CORP\alice");
        var remoteConsole = RemoteWindowsScripts.BuildRemotePowerShellScript("10.0.0.5", "PC05", elevated: true, @"C:\temp\cred.bin");
        var ping = PingProxyScripts.BuildWinRmPingScript();
        foreach (var script in new[] { list, action, signOut, remoteConsole, ping })
        {
            Assert.Contains(RemoteWindowsScripts.ProtectedDataBootstrap, script);
            Assert.DoesNotContain("Add-Type -AssemblyName System.Security.Cryptography.ProtectedData -ErrorAction SilentlyContinue", script);
        }

        // A local PowerShell script-preparation failure (not a remote service error) should let Auto try the SMB agent.
        const string addTypeError = "Cannot add type. One or more required assemblies are missing.";
        Assert.True(ServiceTransport.IsWinRmConnectivityError(addTypeError));
        Assert.True(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, hasSavedCredential: true, addTypeError));

        // Windows PowerShell 5.1 has no System.Security.Cryptography.ProtectedData assembly; the bootstrap must load
        // the type from System.Security and decrypt a real RemoteCredentialFile blob on PS 5.1.
        var windowsPowerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        Assert.True(File.Exists(windowsPowerShell), "Inbox Windows PowerShell 5.1 is expected on Windows.");
        using var dir = new TempDir("ps51-protecteddata");
        var blob = RemoteCredentialFile.Write(dir.Path, @"CORP\alice", "p@ss'word");
        var probe = "$ErrorActionPreference = 'Stop'\n" + RemoteWindowsScripts.ProtectedDataBootstrap + "\n" +
            $"$b = [IO.File]::ReadAllBytes('{blob.Replace("'", "''")}')\n" +
            $"$j = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($b, [byte[]]({string.Join(",", RemoteWindowsScripts.CredentialEntropy)}), [Security.Cryptography.DataProtectionScope]::CurrentUser)) | ConvertFrom-Json\n" +
            "[Console]::Out.WriteLine([string]$j.u + '|' + [string]$j.p)\n";
        var psi = new ProcessStartInfo
        {
            FileName = windowsPowerShell,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(probe)) })
            psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(15000), "Windows PowerShell 5.1 bootstrap probe timed out.");
        Assert.True(proc.ExitCode == 0, "Windows PowerShell 5.1 bootstrap failed: " + stderr);
        Assert.Equal(@"CORP\alice|p@ss'word", stdout.Trim());
    }

    [Fact]
    public void RemoteAgentSourceCompilesWithTheInBoxFrameworkCompiler()
    {
        var exe = RemoteAgentCompiler.EnsureCompiled();
        Assert.True(File.Exists(exe), "The remote agent executable was not produced.");
        Assert.True(new FileInfo(exe).Length > 4096, "The remote agent executable is unexpectedly small.");
        Assert.Equal(exe, RemoteAgentCompiler.EnsureCompiled());
    }

    [Fact]
    public void RemoteAgentCompilesEvenWhenWorkingDirectoryHasDotNetFacades()
    {
        // Reproduces a published/installed SessionCTRL folder containing .NET 8 facade assemblies named
        // System.dll / System.Core.dll / System.ServiceProcess.dll. Relative /r: references used to bind those
        // facades from the working directory and fail with CS1070 (ServiceBase, NamedPipeServerStream, ...).
        using var dir = new TempDir("agent-cwd");
        foreach (var name in new[] { "System.dll", "System.Core.dll", "System.ServiceProcess.dll" })
            File.WriteAllText(dir.Combine(name), "this is not a .NET Framework assembly");
        var exe = dir.Combine("compiled-agent.exe");
        var result = RemoteAgentCompiler.CompileAgent(RemoteAgentCompiler.ReadSource(), exe, dir.Path);
        Assert.Equal(exe, result);
        Assert.True(File.Exists(result));
        Assert.True(new FileInfo(result).Length > 4096);
        using (var fs = File.OpenRead(result))
        {
            Assert.Equal((byte)'M', fs.ReadByte());
            Assert.Equal((byte)'Z', fs.ReadByte());
        }
        // The temporary source is removed after compiling.
        Assert.Empty(Directory.GetFiles(dir.Path, "remote-agent-*.cs"));
    }

    [Fact]
    public void ServiceListScriptsTargetLocalOrRemotePowerShell()
    {
        var local = RemoteWindowsScripts.BuildListServicesScript(null, null);
        Assert.Contains("Get-CimInstance Win32_Service", local);
        Assert.DoesNotContain("New-PSSession", local);
        Assert.Contains("ConvertTo-Json -Compress", local);

        var remote = RemoteWindowsScripts.BuildListServicesScript("10.0.0.5", @"C:\temp\c.bin");
        Assert.Contains("New-PSSession -ComputerName '10.0.0.5' -Credential $__scCred -ErrorAction Stop", remote);
        Assert.Contains("Invoke-Command -Session $__scRemote", remote);
        Assert.Contains("Remove-PSSession", remote);
        Assert.Contains("Get-CimInstance Win32_Service", remote);
    }

    [Fact]
    public void ServiceActionScriptsEscapeNamesAndValidateActions()
    {
        var local = RemoteWindowsScripts.BuildServiceActionScript(null, null, "My'Service", "restart");
        Assert.Contains("Restart-Service -Name $__scName -Force -ErrorAction Stop", local);
        Assert.Contains("$__scName = 'My''Service'", local);
        Assert.Contains("$__scAction = 'restart'", local);

        var remote = RemoteWindowsScripts.BuildServiceActionScript("srv01", null, "Spooler", "stop");
        Assert.Contains("Stop-Service -Name $__scName -Force -ErrorAction Stop", remote);
        Assert.Contains("Invoke-Command -Session $__scRemote -ArgumentList 'Spooler','stop'", remote);
        Assert.Throws<ArgumentException>(() => RemoteWindowsScripts.BuildServiceActionScript(null, null, "Spooler", "delete"));
    }

    [Fact]
    public void ParsesServiceJsonArrayAndSingleObject()
    {
        var array = "[{\"Name\":\"Spooler\",\"DisplayName\":\"Print Spooler\",\"State\":\"Running\",\"StartMode\":\"Auto\",\"ProcessId\":1234,\"Description\":\"Print jobs\",\"AcceptStop\":true}," +
                    "{\"Name\":\"wuauserv\",\"DisplayName\":\"Windows Update\",\"State\":\"Stopped\",\"StartMode\":\"Manual\",\"ProcessId\":0,\"Description\":null,\"AcceptStop\":false}]";
        Assert.True(RemoteWindowsScripts.TryParseServices("warning noise\r\n" + array, out var list, out var error));
        Assert.Null(error);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].IsRunning);
        Assert.True(list[0].AcceptStop);
        Assert.Equal(1234, list[0].ProcessId);
        Assert.True(list[1].IsStopped);
        Assert.Equal("Manual", list[1].StartMode);

        var single = "{\"Name\":\"Dnscache\",\"DisplayName\":\"DNS Client\",\"State\":\"Running\",\"StartMode\":\"Auto\",\"ProcessId\":444,\"AcceptStop\":false}";
        Assert.True(RemoteWindowsScripts.TryParseServices(single, out var one, out _));
        Assert.Single(one);
        Assert.Equal("Dnscache", one[0].Name);

        Assert.False(RemoteWindowsScripts.TryParseServices("", out _, out var emptyError));
        Assert.NotNull(emptyError);
        Assert.False(RemoteWindowsScripts.TryParseServices("not json", out _, out _));
    }

    [Fact]
    public void FormatsWinRmUserNames()
    {
        Assert.Equal(@"CONTOSO\alice", RemoteCredentialFile.FormatUserName("alice", "CONTOSO"));
        Assert.Equal(@"PC01\Administrator", RemoteCredentialFile.FormatUserName("Administrator", "PC01"));
        Assert.Equal(@"alice@contoso.com", RemoteCredentialFile.FormatUserName("alice@contoso.com", "CONTOSO"));
        Assert.Equal(@"DOM\bob", RemoteCredentialFile.FormatUserName(@"DOM\bob", "OTHER"));
        Assert.Equal("carol", RemoteCredentialFile.FormatUserName("carol", ""));
    }
}
