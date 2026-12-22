using SessionCTRL.Core;
using SessionCTRL.Core.Sync;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Infrastructure.Sync;

public sealed record SyncProgress(int Completed, int Total, string Current);

public sealed class SyncRunResult
{
    public int CopiedFiles { get; set; }
    public int CreatedFolders { get; set; }
    public int Deleted { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; } = new();

    public string Summary
    {
        get
        {
            var text = $"Copied {CopiedFiles} file{(CopiedFiles == 1 ? "" : "s")}, created {CreatedFolders} folder{(CreatedFolders == 1 ? "" : "s")}, deleted {Deleted} item{(Deleted == 1 ? "" : "s")}";
            return Failed > 0 ? text + $" · {Failed} failed" : text;
        }
    }
}

/// <summary>
/// Builds source/destination snapshots for a saved folder sync job, produces a preview with
/// <see cref="FolderSyncPlanner"/> and executes the planned deletions, folder creations and file copies over
/// SFTP/SCP using atomic writes and optional SHA-256 verification.
/// </summary>
public static class FolderSyncRunner
{
    public static async Task<List<SyncEntry>> SnapshotLocalAsync(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"The local folder \"{root}\" does not exist.");
        var list = new List<SyncEntry>();
        var stack = new Stack<(string Full, string Rel)>();
        stack.Push((root, ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, relDir) = stack.Pop();
            DirectoryInfo info;
            try { info = new DirectoryInfo(dir); if (!info.Exists) continue; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (relDir.Length == 0) throw; continue; }
            try
            {
                foreach (var d in info.EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue; // never follow junctions/symlinks
                    var rel = CombineRel(relDir, d.Name);
                    list.Add(new SyncEntry(rel, true, 0, d.LastWriteTimeUtc));
                    stack.Push((d.FullName, rel));
                }
                foreach (var f in info.EnumerateFiles())
                {
                    if (f.Name.EndsWith(TransferQueue.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    list.Add(new SyncEntry(CombineRel(relDir, f.Name), false, f.Length, f.LastWriteTimeUtc));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (relDir.Length == 0) throw; }
        }
        await Task.CompletedTask.ConfigureAwait(false);
        return list;
    }

    public static async Task<List<SyncEntry>> SnapshotRemoteAsync(IRemoteFileSystem fs, string root, CancellationToken ct)
    {
        var list = new List<SyncEntry>();
        var stack = new Stack<(string Path, string Rel)>();
        stack.Push((root, ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, relDir) = stack.Pop();
            IReadOnlyList<RemoteEntry> entries;
            try { entries = await fs.ListAsync(dir, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException && relDir.Length > 0) { continue; }
            foreach (var e in entries)
            {
                if (e.Name is "." or "..") continue;
                if (e.IsSymlink && e.IsDirectory) continue; // avoid loops
                if (e.Name.EndsWith(TransferQueue.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (SafeNames.ToLocalFileName(e.Name) == null) continue; // names that cannot be mirrored safely
                var rel = CombineRel(relDir, e.Name);
                if (e.IsDirectory) stack.Push((e.FullPath, rel));
                else list.Add(new SyncEntry(rel, false, e.Size, e.ModifiedUtc));
                if (e.IsDirectory) list.Add(new SyncEntry(rel, true, 0, e.ModifiedUtc));
            }
        }
        return list;
    }

    public static async Task<SyncPlan> PreviewAsync(SyncJob job, IRemoteFileSystem fs, CancellationToken ct)
    {
        var local = await SnapshotLocalAsync(job.LocalFolder, ct).ConfigureAwait(false);
        var remote = await SnapshotRemoteAsync(fs, job.RemoteFolder, ct).ConfigureAwait(false);
        return job.Direction == SyncDirection.LocalToRemote
            ? FolderSyncPlanner.BuildPlan(local, remote, job.DeleteExtras)
            : FolderSyncPlanner.BuildPlan(remote, local, job.DeleteExtras);
    }

    public static async Task<SyncRunResult> RunAsync(SyncJob job, SyncPlan plan, IRemoteFileSystem fs, bool verifyChecksum,
        IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var result = new SyncRunResult();
        var total = plan.Changes.Count;
        var done = 0;
        foreach (var change in plan.Changes)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new SyncProgress(done, total, (change.Kind == SyncChangeKind.Delete ? "Delete " : "Copy ") + change.RelativePath));
            try
            {
                if (change.Kind == SyncChangeKind.Delete) await DeleteAsync(job, change, fs, ct).ConfigureAwait(false);
                else await CopyAsync(job, change, fs, verifyChecksum, ct).ConfigureAwait(false);
                if (change.Kind == SyncChangeKind.Delete) result.Deleted++;
                else if (change.IsDirectory) result.CreatedFolders++;
                else result.CopiedFiles++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{change.RelativePath}: {ex.Message}");
            }
            done++;
            progress?.Report(new SyncProgress(done, total, ""));
        }
        return result;
    }

    private static async Task DeleteAsync(SyncJob job, SyncChange change, IRemoteFileSystem fs, CancellationToken ct)
    {
        var rel = change.RelativePath;
        if (job.Direction == SyncDirection.LocalToRemote)
        {
            var remote = RemotePath(job, rel);
            if (change.IsDirectory) await fs.DeleteDirectoryAsync(remote, ct).ConfigureAwait(false);
            else await fs.DeleteFileAsync(remote, ct).ConfigureAwait(false);
        }
        else
        {
            var local = LocalPath(job, rel);
            if (Directory.Exists(local)) Directory.Delete(local, recursive: true);
            else if (File.Exists(local)) File.Delete(local);
        }
    }

    private static async Task CopyAsync(SyncJob job, SyncChange change, IRemoteFileSystem fs, bool verifyChecksum, CancellationToken ct)
    {
        var rel = change.RelativePath;
        if (job.Direction == SyncDirection.LocalToRemote)
        {
            var local = LocalPath(job, rel);
            var remote = RemotePath(job, rel);
            if (change.IsDirectory)
            {
                var existing = await fs.StatAsync(remote, ct).ConfigureAwait(false);
                if (existing == null) await fs.CreateDirectoryAsync(remote, ct).ConfigureAwait(false);
                else if (!existing.IsDirectory) throw new IOException("The destination exists and is not a folder.");
            }
            else await RemoteFileOperations.UploadFileAtomicAsync(fs, local, remote, verifyChecksum, ct).ConfigureAwait(false);
        }
        else
        {
            var local = LocalPath(job, rel);
            var remote = RemotePath(job, rel);
            if (change.IsDirectory) Directory.CreateDirectory(local);
            else await RemoteFileOperations.DownloadFileAtomicAsync(fs, remote, local, verifyChecksum, ct).ConfigureAwait(false);
        }
    }

    private static string RemotePath(SyncJob job, string rel)
        => SafeNames.CombineRemote(job.RemoteFolder.Replace('\\', '/'), rel.Replace('\\', '/').TrimStart('/'));

    private static string LocalPath(SyncJob job, string rel)
    {
        var root = Path.GetFullPath(job.LocalFolder);
        var path = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!SafeNames.IsInside(root, path)) throw new IOException("Refusing to write outside the local sync folder.");
        return path;
    }

    private static string CombineRel(string dir, string name) => dir.Length == 0 ? name : dir + "/" + name;
}
