using SessionCTRL.Core.Settings;

namespace SessionCTRL.Core.Models;

/// <summary>Ordering helpers for dragging sessions in the explorer: view sorting and drop placement.</summary>
public static class SessionOrdering
{
    /// <summary>Same ordering the explorer applies for a folder's sessions under the given sort mode.</summary>
    public static IOrderedEnumerable<Session> Sort(IEnumerable<Session> sessions, SessionSortMode mode) => mode switch
    {
        SessionSortMode.Manual => sessions.OrderBy(s => s.SortOrder).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
        SessionSortMode.Host => sessions.OrderBy(s => s.Host, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
        SessionSortMode.RecentlyUsed => sessions.OrderByDescending(s => s.LastConnectedUtc ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => sessions.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
    };

    /// <summary>
    /// Builds the new destination folder order after dropping <paramref name="draggedSessions"/> before or after
    /// <paramref name="anchorSessionId"/> (or at the end when there is no anchor). The rest of the destination
    /// keeps its current visible order for <paramref name="mode"/>; dragged sessions receive the destination folder
    /// and every returned session gets sequential SortOrder values starting at 0.
    /// </summary>
    public static List<Session> PlaceDrop(
        IEnumerable<Session> destinationSessions,
        IReadOnlyCollection<Guid> draggedIds,
        IEnumerable<Session> draggedSessions,
        Guid? destinationFolderId,
        Guid? anchorSessionId,
        bool afterAnchor,
        SessionSortMode mode)
    {
        var dragged = draggedIds.Count == 0 ? new HashSet<Guid>() : draggedIds.ToHashSet();
        var others = Sort(destinationSessions.Where(s => !dragged.Contains(s.Id)), mode).ToList();
        var pulled = Sort(draggedSessions.Where(s => dragged.Contains(s.Id)), mode).ToList();
        int index;
        if (anchorSessionId is { } anchor)
        {
            index = others.FindIndex(s => s.Id == anchor);
            if (index < 0) index = others.Count;
            else if (afterAnchor) index++;
        }
        else index = others.Count;
        others.InsertRange(Math.Clamp(index, 0, others.Count), pulled);
        for (var i = 0; i < others.Count; i++)
        {
            var session = others[i];
            session.SortOrder = i;
            if (dragged.Contains(session.Id)) session.FolderId = destinationFolderId;
        }
        return others;
    }
}

/// <summary>Computes the per-tick scroll step while dragging a row near the top or bottom edge of a list.</summary>
public static class ExplorerDragAutoScroll
{
    public const double Edge = 40;
    private const double MinStep = 2;
    private const double ExtraStep = 12;

    public static double Step(double pointerY, double viewportHeight, double verticalOffset, double scrollableHeight, double edge = Edge)
    {
        if (viewportHeight <= 0 || edge <= 0 || scrollableHeight <= 0.5 || double.IsNaN(pointerY) || double.IsNaN(viewportHeight)) return 0;
        if (pointerY < edge && verticalOffset > 0.5)
            return -(MinStep + ExtraStep * Math.Clamp((edge - pointerY) / edge, 0, 1));
        if (pointerY > viewportHeight - edge && verticalOffset < scrollableHeight - 0.5)
            return MinStep + ExtraStep * Math.Clamp((pointerY - (viewportHeight - edge)) / edge, 0, 1);
        return 0;
    }
}
