using System.IO;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Tests;

public class PingProxyTests
{
    [Fact]
    public void ProtocolBuildsRequestAndParsesSuccessFailureAndTransportErrors()
    {
        var request = PingProxyProtocol.BuildRequest(7, " router.example ", 1500);
        Assert.Contains("\"id\":7", request);
        Assert.Contains("\"op\":\"ping\"", request);
        Assert.Contains("\"host\":\"router.example\"", request);
        Assert.Contains("\"timeoutMs\":1500", request);
        Assert.Throws<ArgumentException>(() => PingProxyProtocol.BuildRequest(1, " ", 1000));

        var ok = PingProxyProtocol.ParseResponse("{\"id\":7,\"ok\":true,\"success\":true,\"latencyMs\":12,\"address\":\"192.0.2.1\",\"status\":\"Success\",\"error\":null}");
        Assert.True(ok.Ok);
        Assert.True(ok.Success);
        Assert.Equal(12, ok.LatencyMs);
        Assert.Equal("192.0.2.1", ok.Address);
        Assert.Equal("Success", ok.Status);

        var timeout = PingProxyProtocol.ParseResponse("{\"ok\":true,\"success\":false,\"latencyMs\":0,\"status\":\"TimedOut\",\"error\":null}");
        Assert.True(timeout.Ok);
        Assert.False(timeout.Success);
        Assert.Equal("Request timed out", PingProxyProtocol.DescribeFailure(timeout.Status, timeout.Error));
        Assert.Equal("Destination host unreachable", PingProxyProtocol.DescribeFailure("DestinationHostUnreachable", null));
        Assert.Equal("boo", PingProxyProtocol.DescribeFailure("TimedOut", "boo"));

        var agentError = PingProxyProtocol.ParseResponse("{\"ok\":false,\"error\":\"Invalid host name or IP address.\",\"code\":87}");
        Assert.False(agentError.Ok);
        Assert.Equal("Invalid host name or IP address.", agentError.Error);
        Assert.Equal(87u, agentError.ErrorCode);

        Assert.True(PingProxyProtocol.ParseReady("{\"ready\":true}").Ready);
        Assert.False(PingProxyProtocol.ParseReady("{\"ready\":false,\"error\":\"Access is denied\"}").Ready);
        Assert.Equal("Access is denied", PingProxyProtocol.ParseReady("{\"ready\":false,\"error\":\"Access is denied\"}").Error);
        Assert.Throws<PingProxyException>(() => PingProxyProtocol.ParseResponse(""));
        Assert.Throws<PingProxyException>(() => PingProxyProtocol.ParseResponse("{\"ok\":\"yes\"}"));
        Assert.Throws<PingProxyException>(() => PingProxyProtocol.ParseResponse("not json"));
        Assert.Throws<PingProxyException>(() => PingProxyProtocol.ParseReady("{}"));
    }

    [Fact]
    public void WinRmHelperScriptUsesRemoteSessionWithoutEmbeddedSecrets()
    {
        var script = PingProxyScripts.BuildWinRmPingScript();
        Assert.Contains("New-PSSession", script);
        Assert.Contains("Invoke-Command", script);
        Assert.Contains("System.Net.NetworkInformation.Ping", script);
        Assert.Contains("ready = $true", script);
        Assert.Contains("ProtectedData]::Unprotect", script);
        Assert.Contains("Remove-PSSession", script);
        Assert.DoesNotContain("__ENTROPY__", script);
        Assert.DoesNotContain("my-secret", script);
        Assert.Contains(string.Join(",", SessionCTRL.Core.Windows.RemoteWindowsScripts.CredentialEntropy), script);

        using var dir = new TempDir();
        var path = PingProxyScripts.WriteWinRmPingScript(dir.Path);
        try
        {
            Assert.True(File.Exists(path));
            Assert.Equal(script, File.ReadAllText(path));
            Assert.StartsWith(dir.Path, path, StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SmbAgentProxyRequiresAdministratorCredentialsBeforeConnecting()
    {
        using var dir = new TempDir();
        using var client = new PingProxyClient("proxy.example", null, null, ServiceTransportPreference.SmbAgent, dir.Path);
        var ex = await Assert.ThrowsAsync<PingProxyException>(() => client.ConnectAsync());
        Assert.Contains("needs a user name and password", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WinRM is not used", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(client.UsedTransport);
        Assert.Throws<ArgumentException>(() => new PingProxyClient("bad host/path", null, null, ServiceTransportPreference.Auto, dir.Path));
    }

    [Fact]
    public async Task WinRmProxyRequiresPasswordWhenAUserNameIsEntered()
    {
        using var dir = new TempDir();
        using var client = new PingProxyClient("proxy.example", "CONTOSO\\admin", null, ServiceTransportPreference.WinRm, dir.Path);
        var ex = await Assert.ThrowsAsync<PingProxyException>(() => client.ConnectAsync());
        Assert.Contains("password", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("current Windows user", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
