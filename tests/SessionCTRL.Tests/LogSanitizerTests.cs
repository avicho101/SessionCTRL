using SessionCTRL.Core.Security;

namespace SessionCTRL.Tests;

public class LogSanitizerTests
{
    private static LogSanitizer Make(Action<LogSanitizationOptions>? configure = null, KnownLogTerms? known = null)
    {
        var options = new LogSanitizationOptions();
        configure?.Invoke(options);
        return new LogSanitizer(options, known);
    }

    [Fact]
    public void HidesIpAddressesConsistentlyWithoutTouchingProductVersion()
    {
        var s = Make();
        var text = s.SanitizeText("SessionCTRL 0.110.0.0 starting\r\nconnect 10.0.0.5 and 2001:db8::1 or [fe80::1]:3389; retry 10.0.0.5");
        Assert.Contains("SessionCTRL 0.110.0.0", text);
        Assert.DoesNotContain("10.0.0.5", text);
        Assert.DoesNotContain("2001:db8::1", text);
        Assert.DoesNotContain("fe80::1", text);
        Assert.Contains("[IP-1]", text);
        Assert.Contains("[IP-2]", text);
        Assert.Contains("[IP-3]", text);
        Assert.Contains("[IP-2]:3389", text);
        Assert.Equal(2, text.Split("[IP-1]").Length - 1);
        Assert.Contains("IP addresses", s.Report.Summary);
        Assert.Equal(4, s.Report.Occurrences[LogSanitizer.CatIp]);
    }

    [Fact]
    public void HidesKnownHostsUsersDomainsNamesAndEmails()
    {
        var known = new KnownLogTerms
        {
            HostNames = new[] { "HJB834-ZBXG11", "fileserver" },
            UserNames = new[] { "hjb834", "alice" },
            Domains = new[] { "CORP" },
            Names = new[] { "Lab RDP server" },
        };
        var s = Make(known: known);
        var text = s.SanitizeLine("Could not load services from Lab RDP server (remote) via WinRM: user alice@corp.example and CORP\\alice on HJB834-ZBXG11; hjb834 opened \\\\fileserver\\share\\secret.txt");
        Assert.DoesNotContain("Lab RDP server", text);
        Assert.DoesNotContain("alice@corp.example", text);
        Assert.DoesNotContain(@"CORP\alice", text);
        Assert.DoesNotContain("HJB834-ZBXG11", text);
        Assert.DoesNotContain("fileserver", text);
        Assert.Contains("[NAME-1]", text);
        Assert.Contains("[EMAIL-1]", text);
        Assert.Contains("[DOMAIN-1]\\[USER-1]", text);
        Assert.Contains("[HOST-1]", text);
        Assert.Contains("[PATH-1]", text);
        Assert.Equal(1, s.Report.Occurrences[LogSanitizer.CatName]);
        Assert.True(s.Report.Occurrences[LogSanitizer.CatHost] >= 1);
    }

    [Fact]
    public void HidesUrlsPathsMacAddressesAndHostPatternsButKeepsOrdinaryFileNames()
    {
        var s = Make();
        var text = s.SanitizeLine("open https://portal.example.com/a?token=secret123, \\\\fs01\\share\\folder\\x.txt, C:\\Users\\alice\\private.txt, adapter 00:1A:2B:3C:4D:5E, host web01:5985, Connecting to remote server dc01.corp.local failed; logs in sessionctrl-20261224.log and winrm.cmd");
        Assert.DoesNotContain("portal.example.com", text);
        Assert.DoesNotContain("secret123", text);
        Assert.DoesNotContain("fs01", text);
        Assert.DoesNotContain("alice", text);
        Assert.DoesNotContain("00:1A:2B:3C:4D:5E", text);
        Assert.DoesNotContain("web01", text);
        Assert.DoesNotContain("dc01.corp.local", text);
        Assert.Contains("[URL-1]", text);
        Assert.Contains("[PATH-1]", text);
        Assert.Contains("[PATH-2]", text);
        Assert.Contains("[MAC-1]", text);
        Assert.Contains("[HOST-1]:5985", text);
        Assert.Contains("sessionctrl-20261224.log", text);
        Assert.Contains("winrm.cmd", text);
        Assert.Contains("URL", s.Report.Summary);
        Assert.Contains("MAC address", s.Report.Summary);
    }

    [Fact]
    public void CustomTermsAndStandardSecretRedactionApply()
    {
        var s = Make(o => o.CustomTerms = new[] { "Falcon", "Project X" });
        var text = s.SanitizeLine("Project X / Falcon uses password=hunter2 and token=abc123");
        Assert.DoesNotContain("Project X", text);
        Assert.DoesNotContain("Falcon", text);
        Assert.DoesNotContain("hunter2", text);
        Assert.DoesNotContain("abc123", text);
        Assert.Contains("[TERM-1]", text);
        Assert.Contains("[TERM-2]", text);
        Assert.Contains("[REDACTED]", text);
        Assert.Equal(2, s.Report.Occurrences[LogSanitizer.CatTerm]);
    }

    [Fact]
    public void CategoriesCanBeTurnedOffIndividually()
    {
        var s = Make(o =>
        {
            o.IpAddresses = false;
            o.HostNames = false;
            o.PathsAndUrls = false;
            o.MacAddresses = false;
            o.UserNames = false;
        });
        var text = s.SanitizeLine("host 10.0.0.5 user CORP\\alice path C:\\Users\\alice\\x.txt https://x.example.com");
        Assert.Contains("10.0.0.5", text);
        Assert.Contains(@"CORP\alice", text);
        Assert.Contains("C:\\Users\\alice\\x.txt", text);
        Assert.Contains("https://x.example.com", text);
        Assert.False(s.Report.HasRedactions);
        Assert.Equal("No sensitive values matched.", s.Report.Summary);
    }

    [Fact]
    public void RealisticServicesWarningLosesAllIdentifiersButStaysReadable()
    {
        var known = new KnownLogTerms { Names = new[] { "Lab RDP server" } };
        var s = Make(known: known);
        var lines = new[]
        {
            "2026-12-24 10:17:01.468 [WARN] services: Could not load services from Lab RDP server (remote) via WinRM: Connecting to remote server 192.0.2.250 failed with the following error message : The WinRM client cannot process the request. Check WinRM on 192.0.2.250: run 'Enable-PSRemoting -Force' in an elevated PowerShell there, ensure TCP 5985 is reachable, and verify the credential.",
            "2026-12-24 10:17:03.100 [INFO] rdp: Lab RDP server: Remote Desktop connected to 192.0.2.250 as CORP\\alice",
        };
        var output = s.SanitizeText(string.Join("\r\n", lines));
        Assert.DoesNotContain("Lab RDP server", output);
        Assert.DoesNotContain("192.0.2.250", output);
        Assert.DoesNotContain("CORP", output);
        Assert.DoesNotContain("alice", output);
        Assert.Contains("[NAME-1]", output);
        Assert.Contains("Connecting to remote server [IP-1] failed", output);
        Assert.Contains("Check WinRM on [IP-1]", output);
        Assert.Contains("[DOMAIN-1]\\[USER-1]", output);
        Assert.Contains("WARN", output);
        Assert.Contains("services:", output);
        Assert.True(s.Report.HasRedactions);
    }
}
