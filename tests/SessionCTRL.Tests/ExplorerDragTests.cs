using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.Tests;

public class ExplorerDragTests
{
    [Fact]
    public void AutoScrollStepGrowsTowardEdgesAndStopsAtBounds()
    {
        // 500px viewport, 1000px scrollable content, currently at offset 200.
        Assert.Equal(0, ExplorerDragAutoScroll.Step(250, 500, 200, 1000));
        var nearBottom = ExplorerDragAutoScroll.Step(470, 500, 200, 1000);
        var atBottom = ExplorerDragAutoScroll.Step(500, 500, 200, 1000);
        Assert.True(nearBottom > 0);
        Assert.True(atBottom > nearBottom);
        Assert.InRange(atBottom, 2, 14);
        Assert.True(ExplorerDragAutoScroll.Step(520, 500, 200, 1000) > 0);
        Assert.Equal(0, ExplorerDragAutoScroll.Step(500, 500, 1000, 1000)); // already at the end

        var nearTop = ExplorerDragAutoScroll.Step(20, 500, 200, 1000);
        var aboveTop = ExplorerDragAutoScroll.Step(-15, 500, 200, 1000);
        Assert.True(nearTop < 0);
        Assert.True(aboveTop < nearTop);
        Assert.InRange(aboveTop, -14, -2);
        Assert.Equal(0, ExplorerDragAutoScroll.Step(20, 500, 0, 1000)); // already at the start
        Assert.Equal(0, ExplorerDragAutoScroll.Step(10, 500, 200, 0));  // nothing to scroll
        Assert.Equal(0, ExplorerDragAutoScroll.Step(double.NaN, 500, 200, 1000));
    }

    private static Session S(string name, int order, Guid? folder = null, string host = "") => new()
    {
        Name = name, Host = string.IsNullOrEmpty(host) ? name.ToLowerInvariant() + ".example" : host, SortOrder = order, FolderId = folder,
    };

    [Fact]
    public void PlaceDropInsertsBeforeAndAfterAnchorAndReassignsFolderAndOrder()
    {
        var dest = Guid.NewGuid(); var src = Guid.NewGuid();
        var a = S("Alpha", 0, dest); var b = S("Beta", 1, dest); var c = S("Gamma", 2, dest); var x = S("Xray", 5, src);

        var after = SessionOrdering.PlaceDrop(new[] { a, b, c }, new[] { x.Id }, new[] { x }, dest, b.Id, afterAnchor: true, SessionSortMode.Manual);
        Assert.Equal(new[] { "Alpha", "Beta", "Xray", "Gamma" }, after.Select(s => s.Name));
        Assert.Equal(new[] { 0, 1, 2, 3 }, after.Select(s => s.SortOrder));
        Assert.Equal(dest, after[2].FolderId);
        Assert.Equal(dest, a.FolderId);

        var before = SessionOrdering.PlaceDrop(new[] { a, b, c }, new[] { x.Id }, new[] { x }, dest, b.Id, afterAnchor: false, SessionSortMode.Manual);
        Assert.Equal(new[] { "Alpha", "Xray", "Beta", "Gamma" }, before.Select(s => s.Name));
        Assert.Equal(new[] { 0, 1, 2, 3 }, before.Select(s => s.SortOrder));
    }

    [Fact]
    public void PlaceDropPreservesCurrentSortOrderBeforeSwitchingToManual()
    {
        var dest = Guid.NewGuid();
        var beta = S("Beta", 7, dest); var alpha = S("Alpha", 8, dest); var gamma = S("Gamma", 9, dest); var delta = S("Delta", 1, Guid.NewGuid());
        // In Name sort the destination appears as Alpha, Beta, Gamma; dropping Delta after Beta must land between Beta and Gamma.
        var result = SessionOrdering.PlaceDrop(new[] { beta, alpha, gamma }, new[] { delta.Id }, new[] { delta }, dest, beta.Id, afterAnchor: true, SessionSortMode.Name);
        Assert.Equal(new[] { "Alpha", "Beta", "Delta", "Gamma" }, result.Select(s => s.Name));
        Assert.Equal(dest, delta.FolderId);

        // No anchor appends at the end.
        var appended = SessionOrdering.PlaceDrop(new[] { beta, alpha, gamma }, new[] { delta.Id }, new[] { delta }, dest, null, false, SessionSortMode.Name);
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma", "Delta" }, appended.Select(s => s.Name));

        // Missing anchor also appends safely.
        var missing = SessionOrdering.PlaceDrop(new[] { beta, alpha, gamma }, new[] { delta.Id }, new[] { delta }, dest, Guid.NewGuid(), false, SessionSortMode.Name);
        Assert.Equal("Delta", missing[^1].Name);
    }

    [Fact]
    public void SortModesMatchTheExplorerOrdering()
    {
        var a = S("A", 2, host: "10.0.0.9"); a.LastConnectedUtc = DateTimeOffset.UtcNow.AddDays(-3);
        var b = S("B", 0, host: "10.0.0.2"); b.LastConnectedUtc = DateTimeOffset.UtcNow;
        var c = S("C", 1, host: "10.0.0.5"); c.LastConnectedUtc = DateTimeOffset.UtcNow.AddDays(-1);
        var list = new[] { a, b, c };
        Assert.Equal(new[] { "B", "C", "A" }, SessionOrdering.Sort(list, SessionSortMode.Manual).Select(s => s.Name));
        Assert.Equal(new[] { "B", "C", "A" }, SessionOrdering.Sort(list, SessionSortMode.Host).Select(s => s.Name));
        Assert.Equal(new[] { "B", "C", "A" }, SessionOrdering.Sort(list, SessionSortMode.RecentlyUsed).Select(s => s.Name));
        Assert.Equal(new[] { "A", "B", "C" }, SessionOrdering.Sort(list, SessionSortMode.Name).Select(s => s.Name));
    }
}
