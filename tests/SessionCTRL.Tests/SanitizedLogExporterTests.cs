using SessionCTRL.Core.Security;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.Tests;

public class SanitizedLogExporterTests
{
    [Fact]
    public void ExportsMultipleFilesWithConsistentPlaceholdersAndNoOriginals()
    {
        using var dir = new TempDir("sanexport");
        var day1 = Path.Combine(dir.Path, "sessionctrl-20261223.log");
        var day2 = Path.Combine(dir.Path, "sessionctrl-20261224.log");
        File.WriteAllLines(day1, new[]
        {
            "2026-12-23 09:00:00.000 [INFO] rdp: Lab RDP server connected to 10.1.2.3 as CORP\\alice",
            "2026-12-23 09:00:02.000 [WARN] services: WinRM to 10.1.2.3:5985 failed",
        });
        File.WriteAllLines(day2, new[]
        {
            "2026-12-24 10:00:00.000 [WARN] services: Connecting to remote server 10.1.2.3 failed from HJB834-ZBXG11",
            "2026-12-24 10:00:01.000 [INFO] smb: copied to \\\\fileserver\\share\\private.txt",
        });
        var input = new SanitizedLogExportInput(new[] { day1, day2 }, false, "", Array.Empty<string>(), new LogSanitizationOptions(), new KnownLogTerms
        {
            HostNames = new[] { "HJB834-ZBXG11", "fileserver" },
            Names = new[] { "Lab RDP server" },
            UserNames = new[] { "alice" },
            Domains = new[] { "CORP" },
        });
        var result = SanitizedLogExporter.Build(input, new DateTime(2026, 12, 24, 10, 5, 0));
        Assert.True(result.Ok);
        var text = result.Text;
        foreach (var secret in new[] { "Lab RDP server", "10.1.2.3", "CORP", "alice", "HJB834-ZBXG11", "fileserver", "private.txt" })
            Assert.DoesNotContain(secret, text);
        Assert.Contains("[NAME-1]", text);
        Assert.Contains("Connecting to remote server [IP-1] failed", text);
        Assert.Contains("WinRM to [IP-1]:5985 failed", text);
        Assert.Contains("[DOMAIN-1]\\[USER-1]", text);
        Assert.Contains("[HOST-1]", text);
        Assert.Contains("[PATH-1]", text);
        Assert.Contains("# ==== sessionctrl-20261223.log ====", text);
        Assert.Contains("# ==== sessionctrl-20261224.log ====", text);
        Assert.Contains("4 lines from 2 files", result.Summary);
        Assert.Contains("IP addresses", result.Summary);
    }

    [Fact]
    public void VisibleOnlyExportUsesOnlyProvidedLinesAndCustomTerms()
    {
        var input = new SanitizedLogExportInput(Array.Empty<string>(), true, "sessionctrl-20261224.log",
            new[] { "2026-12-24 10:00:00.000 [WARN] services: Project Falcon failed on 192.0.2.9", "2026-12-24 10:00:01.000 [WARN] services: second visible line" },
            new LogSanitizationOptions { CustomTerms = new[] { "Falcon" } }, new KnownLogTerms());
        var result = SanitizedLogExporter.Build(input, new DateTime(2026, 12, 24, 10, 5, 0));
        Assert.True(result.Ok);
        Assert.DoesNotContain("Falcon", result.Text);
        Assert.DoesNotContain("192.0.2.9", result.Text);
        Assert.Contains("[TERM-1]", result.Text);
        Assert.Contains("[IP-1]", result.Text);
        Assert.Contains("second visible line", result.Text);
        Assert.Contains("visible filtered lines", result.Text);
        Assert.Contains("2 lines from 1 file", result.Summary);
    }

    [Fact]
    public void MissingOrEmptyFilesReturnQuietFailureResult()
    {
        using var dir = new TempDir("sanexport");
        var missing = Path.Combine(dir.Path, "sessionctrl-missing.log");
        var result = SanitizedLogExporter.Build(new SanitizedLogExportInput(new[] { missing }, false, "", Array.Empty<string>(), new LogSanitizationOptions(), new KnownLogTerms()));
        Assert.False(result.Ok);
        Assert.Contains("None of the selected log files", result.Summary);

        var empty = Path.Combine(dir.Path, "sessionctrl-empty.log");
        File.WriteAllText(empty, "");
        var emptyResult = SanitizedLogExporter.Build(new SanitizedLogExportInput(new[] { empty }, false, "", Array.Empty<string>(), new LogSanitizationOptions(), new KnownLogTerms()));
        Assert.False(emptyResult.Ok);
        Assert.Contains("no lines", emptyResult.Summary);
    }
}
