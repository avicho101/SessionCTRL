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
    public void RemoteAgentSourceCompilesWithTheInBoxFrameworkCompiler()
    {
        var exe = RemoteAgentCompiler.EnsureCompiled();
        Assert.True(File.Exists(exe), "The remote agent executable was not produced.");
        Assert.True(new FileInfo(exe).Length > 4096, "The remote agent executable is unexpectedly small.");
        Assert.Equal(exe, RemoteAgentCompiler.EnsureCompiled());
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
