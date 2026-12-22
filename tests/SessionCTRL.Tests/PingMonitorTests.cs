using SessionCTRL.Core.Networking;

namespace SessionCTRL.Tests;

public class PingMonitorTests
{
    [Fact]
    public void AddressParserSplitsTrimsDeduplicatesAndRejectsInvalidTokens()
    {
        var parsed = PingAddressParser.Parse(" 8.8.8.8, 1.1.1.1; router.local\n8.8.8.8 | [2001:4860:4860::8888] bad/path ,, \t ");
        Assert.Equal(new[] { "8.8.8.8", "1.1.1.1", "router.local", "2001:4860:4860::8888" }, parsed);
        Assert.Empty(PingAddressParser.Parse("   , ;  "));
        Assert.Empty(PingAddressParser.Parse(null));
        Assert.True(PingAddressParser.IsValidHost("server-01.example.com"));
        Assert.False(PingAddressParser.IsValidHost("http://example.com"));
        Assert.False(PingAddressParser.IsValidHost("two words"));
    }

    [Fact]
    public void TrackerDoesNotAlertWhenHostIsDownFromTheStart()
    {
        var tracker = new PingTargetTracker();
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Null(tracker.Record(new PingOutcome(false, 0, "Request timed out"), now));
        Assert.Null(tracker.Record(new PingOutcome(false, 0, "Request timed out"), now.AddSeconds(1)));
        Assert.False(tracker.HasEverSucceeded);
        Assert.True(tracker.HasResult);
        Assert.False(tracker.IsOnline);
        Assert.Equal(2, tracker.Sent);
        Assert.Equal(0, tracker.Received);
        Assert.Equal(2, tracker.Lost);
        Assert.Equal(100, tracker.LossPercent, 3);
        Assert.Equal(2, tracker.ConsecutiveFailures);
    }

    [Fact]
    public void TrackerAlertsOnceOnDropAfterSuccessAndOnceOnRecovery()
    {
        var tracker = new PingTargetTracker();
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.Null(tracker.Record(new PingOutcome(true, 20, null, "10.0.0.1"), t0));
        Assert.Null(tracker.Record(new PingOutcome(true, 40, null, "10.0.0.1"), t0.AddSeconds(1)));
        Assert.True(tracker.IsOnline);
        Assert.Equal(30, tracker.AverageLatencyMs, 3);
        Assert.Equal(20, tracker.MinLatencyMs);
        Assert.Equal(40, tracker.MaxLatencyMs);

        Assert.Equal(PingAlertKind.Drop, tracker.Record(new PingOutcome(false, 0, "Request timed out"), t0.AddSeconds(2)));
        Assert.Null(tracker.Record(new PingOutcome(false, 0, "Request timed out"), t0.AddSeconds(3)));
        Assert.Null(tracker.Record(new PingOutcome(false, 0, "Request timed out"), t0.AddSeconds(4)));
        Assert.False(tracker.IsOnline);
        Assert.Equal(3, tracker.ConsecutiveFailures);

        Assert.Equal(PingAlertKind.Recovery, tracker.Record(new PingOutcome(true, 25), t0.AddSeconds(5)));
        Assert.Null(tracker.Record(new PingOutcome(true, 35), t0.AddSeconds(6)));
        Assert.Equal(TimeSpan.FromSeconds(3), tracker.LastDowntime);
        Assert.Equal(7, tracker.Sent);
        Assert.Equal(4, tracker.Received);
        Assert.Equal(3, tracker.Lost);
        Assert.Equal(3 * 100.0 / 7, tracker.LossPercent, 3);
        Assert.Equal(30, tracker.AverageLatencyMs, 3);
        Assert.Equal(2, tracker.ConsecutiveSuccesses);
        Assert.Equal(0, tracker.ConsecutiveFailures);
        Assert.Equal(7, tracker.History.Count);
        Assert.True(tracker.History[^1].Success);
        Assert.Equal(35, tracker.History[^1].LatencyMs);
    }

    [Fact]
    public void TrackerRespectsDropThresholdAndHistoryLimit()
    {
        var tracker = new PingTargetTracker();
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        tracker.Record(new PingOutcome(true, 10), t0);
        Assert.Null(tracker.Record(new PingOutcome(false, 0), t0.AddSeconds(1), dropThreshold: 2));
        Assert.Equal(PingAlertKind.Drop, tracker.Record(new PingOutcome(false, 0), t0.AddSeconds(2), dropThreshold: 2));

        for (var i = 0; i < 70; i++)
            tracker.Record(new PingOutcome(i % 2 == 0, i % 2 == 0 ? 15 + i : 0), t0.AddSeconds(10 + i));

        var history = tracker.History;
        Assert.Equal(PingTargetTracker.HistoryLimit, history.Count);
        Assert.Equal(73, tracker.Sent);
        Assert.Equal(36, tracker.Received); // initial success plus the 35 even (successful) samples in the loop
        Assert.False(history[^1].Success);
        Assert.Equal(-1, history[^1].LatencyMs);
        // 73 samples total, the window keeps the newest 60: the first kept one is loop sample i = 10 (latency 15 + 10).
        Assert.True(history[0].Success);
        Assert.Equal(25, history[0].LatencyMs);
    }
}
