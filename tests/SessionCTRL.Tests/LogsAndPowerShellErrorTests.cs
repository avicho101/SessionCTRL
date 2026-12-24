using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Tests;

public class PowerShellErrorTextTests
{
    [Fact]
    public void KeepsPlainErrorAndDropsClixmlProgressRecord()
    {
        const string stderr = "#< CLIXML\r\nCannot find path 'C:\\NoSuch' because it does not exist.\r\n" +
            "<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\" RefId=\"0\"><MS><PR N=\"Record\"><AV>Preparing modules for first use.</AV></PR></MS></Obj></Objs>";
        var error = PowerShellErrorText.Clean(stderr, "", 1);
        Assert.Equal("Cannot find path 'C:\\NoSuch' because it does not exist.", error);
        Assert.DoesNotContain("CLIXML", error);
        Assert.DoesNotContain("Preparing modules", error);
    }

    [Fact]
    public void DecodesClixmlErrorRecordsAndEscapedCharacters()
    {
        const string stderr = "#< CLIXML\r\n<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\">" +
            "<S S=\"Error\">Connecting to remote server 10.0.0.5 failed with the following error message : The WinRM client cannot process the request._x000D__x000A_Check _x0027_TrustedHosts_x0027_.</S>" +
            "<Obj S=\"progress\"><MS><PR N=\"Record\"><AV>Preparing modules</AV></PR></MS></Obj></Objs>";
        var error = PowerShellErrorText.Clean(stderr, "", 1);
        Assert.Contains("Connecting to remote server 10.0.0.5 failed", error);
        Assert.Contains("The WinRM client cannot process the request.", error);
        Assert.Contains("Check 'TrustedHosts'", error);
        Assert.DoesNotContain("CLIXML", error);
        Assert.DoesNotContain("_x000D_", error);
        Assert.DoesNotContain("Preparing modules", error);
    }

    [Fact]
    public void CleanedClixmlConnectivityErrorTriggersSmbAgentFallback()
    {
        const string stderr = "#< CLIXML\r\n<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\">" +
            "<S S=\"Error\">Connecting to remote server 10.0.0.5 failed with the following error message : The WinRM client cannot process the request. Default authentication may be used with an IP address under the following conditions.</S></Objs>";
        Assert.False(ServiceTransport.IsWinRmConnectivityError("#< CLIXML"));
        var cleaned = PowerShellErrorText.Clean(stderr, "", 1);
        Assert.True(ServiceTransport.IsWinRmConnectivityError(cleaned));
        Assert.True(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, hasSavedCredential: true, cleaned));
    }

    [Fact]
    public void FallsBackToExitCodeWhenOnlyClixmlProgressIsPresent()
    {
        const string stderr = "#< CLIXML\r\n<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\"><MS><PR N=\"Record\"><AV>Preparing modules</AV></PR></MS></Obj></Objs>";
        Assert.Equal("PowerShell exited with code 42.", PowerShellErrorText.Clean(stderr, "", 42));
        Assert.Equal("PowerShell exited with code 1.", PowerShellErrorText.Clean("", "   ", 1));
    }

    [Fact]
    public void RemoteServiceScriptsSuppressProgressRecordsAndStillEscapeNames()
    {
        var list = RemoteWindowsScripts.BuildListServicesScript("10.0.0.5", @"C:\temp\c.bin");
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", list);
        Assert.Contains("$ErrorActionPreference = 'Stop'", list);
        var action = RemoteWindowsScripts.BuildServiceActionScript("10.0.0.5", null, "Spooler", "restart");
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", action);
        var signOut = RemoteWindowsScripts.BuildSignOutScript("10.0.0.5", null, "CORP\\alice");
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", signOut);
        var console = RemoteWindowsScripts.BuildRemotePowerShellScript("10.0.0.5", "PC05", elevated: false, null);
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", console);
    }
}

public class AppLogTextTests
{
    [Fact]
    public void FormatsAndParsesLogLinesRoundTrip()
    {
        var line = new LogLine(DateTimeOffset.Now, LogLevelSetting.Warning, "services", "Could not load services: WinRM failed");
        var text = AppLogText.Format(line);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[WARN\] services: Could not load services: WinRM failed$", text);
        Assert.True(AppLogText.TryParseLine(text, out var parsed));
        Assert.Equal(LogLevelSetting.Warning, parsed.Level);
        Assert.Equal("services", parsed.Category);
        Assert.Equal("Could not load services: WinRM failed", parsed.Message);
        Assert.False(AppLogText.TryParseLine("not a log line", out _));
    }

    [Fact]
    public void ReadsOnlyTheTailWhileCountingAllLines()
    {
        using var dir = new TempDir("applog-read");
        var path = Path.Combine(dir.Path, "sessionctrl-20261224.log");
        var lines = Enumerable.Range(1, 25).Select(i =>
            AppLogText.Format(new LogLine(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero).AddSeconds(i), LogLevelSetting.Information, "app", $"line {i}"))).ToList();
        File.WriteAllLines(path, lines);
        var tail = AppLogText.ReadTail(path, 10, out var total);
        Assert.Equal(25, total);
        Assert.Equal(10, tail.Count);
        Assert.Equal("line 16", tail[0].Message);
        Assert.Equal("line 25", tail[^1].Message);
    }

    [Fact]
    public void AppLogWritesRedactedLinesAndTheViewerCanReadThemBackLive()
    {
        using var dir = new TempDir("applog-write");
        using var log = new AppLog(dir.Path);
        log.Info("app", "starting with password=hunter2");
        log.Warn("services", "Could not load services from PC01 via WinRM: WinRM failed");
        log.Error("rdp", "Sign out failed", new InvalidOperationException("token=abc123"));
        log.Dispose();
        var lines = AppLogText.ReadTail(log.CurrentFile, 100, out var total);
        Assert.Equal(3, total);
        Assert.Equal(3, lines.Count);
        Assert.DoesNotContain("hunter2", string.Join("\n", lines.Select(l => l.Message)));
        Assert.DoesNotContain("abc123", string.Join("\n", lines.Select(l => l.Message)));
        Assert.Contains("WinRM failed", lines[1].Message);
        Assert.Equal(LogLevelSetting.Error, lines[2].Level);
        Assert.Equal("services", lines[1].Category);
    }
}
