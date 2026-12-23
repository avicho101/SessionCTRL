using SessionCTRL.Core.Networking;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class PingTaskRoutingTests
{
    [Fact]
    public void DefaultModePreservesCurrentProxyBehavior()
    {
        Assert.Equal(PingRouteMode.Proxy, PingTaskStateStore.DefaultMode(proxyConfigured: true));
        Assert.Equal(PingRouteMode.Direct, PingTaskStateStore.DefaultMode(proxyConfigured: false));
    }

    [Fact]
    public void TasksRoundTripWithPerTaskModesAndSanitizeInvalidEntries()
    {
        var json = PingTaskStateStore.Serialize(new[]
        {
            new PingTaskState("router.local", PingRouteMode.Proxy),
            new PingTaskState("8.8.8.8", PingRouteMode.Direct),
            new PingTaskState("ROUTER.LOCAL", PingRouteMode.Direct), // duplicate host
            new PingTaskState("bad/path", PingRouteMode.Proxy),      // invalid host
            new PingTaskState("[2001:4860:4860::8888]", PingRouteMode.Proxy),
        });

        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"mode\":\"Proxy\"", json);
        Assert.Contains("\"mode\":\"Direct\"", json);

        var tasks = PingTaskStateStore.Deserialize(json, proxyConfigured: false);
        Assert.Equal(new[]
        {
            new PingTaskState("router.local", PingRouteMode.Proxy),
            new PingTaskState("8.8.8.8", PingRouteMode.Direct),
            new PingTaskState("2001:4860:4860::8888", PingRouteMode.Proxy),
        }, tasks);
    }

    [Fact]
    public void MissingOrInvalidModeFallsBackToLegacyDefaultAndCorruptStateIsIgnored()
    {
        var missingMode = PingTaskStateStore.Deserialize(
            "{\"version\":1,\"tasks\":[{\"host\":\"proxy-target\"},{\"host\":\"typed-target\",\"mode\":\"Direct\"},{\"host\":\"bad-mode\",\"mode\":\"Sideways\"}]}",
            proxyConfigured: true);
        Assert.Equal(new[]
        {
            new PingTaskState("proxy-target", PingRouteMode.Proxy),
            new PingTaskState("typed-target", PingRouteMode.Direct),
            new PingTaskState("bad-mode", PingRouteMode.Proxy),
        }, missingMode);

        Assert.Empty(PingTaskStateStore.Deserialize(null, proxyConfigured: true));
        Assert.Empty(PingTaskStateStore.Deserialize("", proxyConfigured: true));
        Assert.Empty(PingTaskStateStore.Deserialize("not json", proxyConfigured: true));
        Assert.Empty(PingTaskStateStore.Deserialize("{\"version\":1,\"tasks\":null}", proxyConfigured: true));
    }

    [Fact]
    public void PerTaskRoutingPersistsAcrossRestartThroughAppState()
    {
        using var env = new TestEnv();
        var original = new[]
        {
            new PingTaskState("gateway.local", PingRouteMode.Proxy),
            new PingTaskState("127.0.0.1", PingRouteMode.Direct),
        };
        env.Store.SetState(PingTaskStateStore.StateKey, PingTaskStateStore.Serialize(original));

        var reopened = new DataStore(new Database(env.DbPath));
        reopened.Load();
        var restored = PingTaskStateStore.Deserialize(reopened.GetState(PingTaskStateStore.StateKey), proxyConfigured: false);
        Assert.Equal(original, restored);
    }
}
