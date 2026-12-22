namespace SessionCTRL.Core.Sync;

/// <summary>Direction of a one-way folder sync / mirror job.</summary>
public enum SyncDirection
{
    /// <summary>Copy from the local folder to the remote folder (uploads).</summary>
    LocalToRemote = 0,
    /// <summary>Copy from the remote folder to the local folder (downloads).</summary>
    RemoteToLocal = 1,
}

/// <summary>A saved, repeatable folder sync / mirror job.</summary>
public sealed class SyncJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public Guid SessionId { get; set; }
    public string SessionName { get; set; } = "";
    public SyncDirection Direction { get; set; }
    public string LocalFolder { get; set; } = "";
    public string RemoteFolder { get; set; } = "";
    /// <summary>When true, files and folders that exist only at the destination are deleted (mirror).</summary>
    public bool DeleteExtras { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastRunUtc { get; set; }
    public string? LastResult { get; set; }

    public string DirectionLabel => Direction == SyncDirection.LocalToRemote ? "Local → Remote" : "Remote → Local";
    public string ModeLabel => DeleteExtras ? "Mirror (delete extras)" : "Sync (copy new and changed only)";
    public string Summary => $"{DirectionLabel} · {LocalFolder} ↔ {RemoteFolder}{(DeleteExtras ? " · mirror" : "")}";
    public SyncJob Clone() => (SyncJob)MemberwiseClone();
}

/// <summary>One file or folder in a sync snapshot, relative to the sync root (forward slashes).</summary>
public sealed record SyncEntry(string RelativePath, bool IsDirectory, long Size, DateTimeOffset? ModifiedUtc);

public enum SyncChangeKind { Copy, Delete }

/// <summary>One planned change in a sync preview.</summary>
public sealed record SyncChange(SyncChangeKind Kind, string RelativePath, bool IsDirectory, long Size, DateTimeOffset? ModifiedUtc, string Reason);

/// <summary>Result of comparing the source and destination snapshots before running a sync.</summary>
public sealed class SyncPlan
{
    public IReadOnlyList<SyncChange> Changes { get; init; } = Array.Empty<SyncChange>();
    public int NewFiles { get; init; }
    public int NewFolders { get; init; }
    public int ChangedFiles { get; init; }
    public int Deletions { get; init; }
    public int Unchanged { get; init; }

    public int CopyCount => Changes.Count(c => c.Kind == SyncChangeKind.Copy);
    public int DeleteCount => Changes.Count(c => c.Kind == SyncChangeKind.Delete);
    public bool HasChanges => Changes.Count > 0;

    public string Summary
    {
        get
        {
            if (Changes.Count == 0) return $"Already in sync — {Unchanged} item{(Unchanged == 1 ? "" : "s")} unchanged.";
            var parts = new List<string>();
            if (NewFiles > 0) parts.Add($"{NewFiles} new file{(NewFiles == 1 ? "" : "s")}");
            if (NewFolders > 0) parts.Add($"{NewFolders} new folder{(NewFolders == 1 ? "" : "s")}");
            if (ChangedFiles > 0) parts.Add($"{ChangedFiles} changed file{(ChangedFiles == 1 ? "" : "s")}");
            if (Deletions > 0) parts.Add($"{Deletions} deletion{(Deletions == 1 ? "" : "s")}");
            return string.Join(", ", parts) + $" · {Unchanged} unchanged";
        }
    }
}

/// <summary>
/// Pure comparison of two folder snapshots for a one-way sync. Files are copied when missing at the
/// destination, when their size differs, or when both modification times are known and differ by more than
/// two seconds. With <paramref name="deleteExtras"/> the destination entries that do not exist in the source
/// are deleted (top-most extra folders are listed once; nested deletions happen recursively).
/// </summary>
public static class FolderSyncPlanner
{
    public static readonly TimeSpan ModifiedTolerance = TimeSpan.FromSeconds(2);

    public static SyncPlan BuildPlan(IEnumerable<SyncEntry> sourceEntries, IEnumerable<SyncEntry> destinationEntries, bool deleteExtras)
    {
        var source = new Dictionary<string, SyncEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in sourceEntries) source[Normalize(e.RelativePath)] = e with { RelativePath = Normalize(e.RelativePath) };
        var dest = new Dictionary<string, SyncEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in destinationEntries) dest[Normalize(e.RelativePath)] = e with { RelativePath = Normalize(e.RelativePath) };

        var changes = new List<SyncChange>();
        var deletions = new List<SyncChange>();
        var deletedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int newFiles = 0, newFolders = 0, changedFiles = 0, deletionsCount = 0, unchanged = 0;

        foreach (var s in source.Values.OrderBy(s => s.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            if (!dest.TryGetValue(s.RelativePath, out var d))
            {
                if (s.IsDirectory) { newFolders++; changes.Add(new(SyncChangeKind.Copy, s.RelativePath, true, 0, s.ModifiedUtc, "new folder")); }
                else { newFiles++; changes.Add(new(SyncChangeKind.Copy, s.RelativePath, false, s.Size, s.ModifiedUtc, "new file")); }
                continue;
            }
            if (s.IsDirectory != d.IsDirectory)
            {
                deletions.Add(new(SyncChangeKind.Delete, d.RelativePath, d.IsDirectory, d.Size, d.ModifiedUtc, d.IsDirectory ? "extra folder replaced by a file" : "file replaced by a folder"));
                deletedPaths.Add(d.RelativePath);
                if (d.IsDirectory) removedRoots.Add(d.RelativePath);
                deletionsCount++;
                if (s.IsDirectory) { newFolders++; changes.Add(new(SyncChangeKind.Copy, s.RelativePath, true, 0, s.ModifiedUtc, "replaces a file")); }
                else { newFiles++; changes.Add(new(SyncChangeKind.Copy, s.RelativePath, false, s.Size, s.ModifiedUtc, "replaces a folder")); }
                continue;
            }
            if (s.IsDirectory) { unchanged++; continue; }
            if (IsChanged(s, d))
            {
                changedFiles++;
                changes.Add(new(SyncChangeKind.Copy, s.RelativePath, false, s.Size, s.ModifiedUtc, DescribeChange(s, d)));
            }
            else unchanged++;
        }

        if (deleteExtras)
        {
            var extra = dest.Values.Where(d => !source.ContainsKey(d.RelativePath) && !deletedPaths.Contains(d.RelativePath))
                .OrderBy(d => Depth(d.RelativePath)).ThenBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (var d in extra)
            {
                if (HasRemovedAncestor(d.RelativePath, removedRoots)) continue;
                deletions.Add(new(SyncChangeKind.Delete, d.RelativePath, d.IsDirectory, d.Size, d.ModifiedUtc, d.IsDirectory ? "extra folder at destination" : "extra file at destination"));
                deletionsCount++;
                if (d.IsDirectory) removedRoots.Add(d.RelativePath);
            }
        }

        // Execute deletions first (deepest paths first), then create folders/copy files shallow first.
        var ordered = deletions.OrderByDescending(d => Depth(d.RelativePath)).ThenBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Concat(changes.OrderBy(c => Depth(c.RelativePath)).ThenBy(c => c.IsDirectory ? 0 : 1).ThenBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase))
            .ToList();

        return new SyncPlan
        {
            Changes = ordered, NewFiles = newFiles, NewFolders = newFolders, ChangedFiles = changedFiles,
            Deletions = deletionsCount, Unchanged = unchanged,
        };
    }

    public static bool IsChanged(SyncEntry source, SyncEntry destination)
    {
        if (source.IsDirectory || destination.IsDirectory) return false;
        if (source.Size != destination.Size) return true;
        if (source.ModifiedUtc is { } sm && destination.ModifiedUtc is { } dm)
            return (sm - dm).Duration() > ModifiedTolerance;
        return false;
    }

    private static string DescribeChange(SyncEntry s, SyncEntry d)
    {
        if (s.Size != d.Size) return "size changed";
        if (s.ModifiedUtc is { } sm && d.ModifiedUtc is { } dm) return sm > dm ? "newer than destination" : "older or different timestamp";
        return "changed";
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/').Trim('/');

    public static int Depth(string relativePath)
    {
        var p = Normalize(relativePath);
        if (p.Length == 0) return 0;
        var depth = 1;
        foreach (var c in p) if (c == '/') depth++;
        return depth;
    }

    private static bool HasRemovedAncestor(string relativePath, HashSet<string> removedRoots)
    {
        var p = Normalize(relativePath);
        var idx = p.LastIndexOf('/');
        while (idx > 0)
        {
            p = p[..idx];
            if (removedRoots.Contains(p)) return true;
            idx = p.LastIndexOf('/');
        }
        return false;
    }
}
