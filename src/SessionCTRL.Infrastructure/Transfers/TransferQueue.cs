using System.Collections.Concurrent;
using System.Diagnostics;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Transfers;

public sealed class TransferQueueOptions
{
    public int Concurrency { get; set; } = 3;
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.Ask;
    public int Retries { get; set; } = 2;
    public bool Resume { get; set; } = true;
    public long BandwidthBytesPerSecond { get; set; }
    public bool PreserveTimestamps { get; set; } = true;
    /// <summary>Compare SHA-256 of source and destination after every upload/download and fail on mismatch.</summary>
    public bool VerifyChecksum { get; set; }
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    public static TransferQueueOptions From(AppSettings s) => new()
    {
        Concurrency = Math.Clamp(s.TransferConcurrency, 1, 8),
        ConflictPolicy = s.ConflictPolicy,
        Retries = Math.Clamp(s.TransferRetries, 0, 10),
        Resume = s.ResumeTransfers,
        BandwidthBytesPerSecond = Math.Max(0, (long)s.BandwidthLimitKBps * 1024),
        PreserveTimestamps = s.PreserveTimestamps,
        VerifyChecksum = s.VerifyTransferChecksum,
    };
}

/// <summary>
/// Persistent transfer queue with bounded concurrency, pause/resume, cancel, retry, conflict handling,
/// bandwidth limiting and atomic completion (data is written to a temporary name and renamed when done).
/// </summary>
public sealed class TransferQueue : IDisposable
{
    public const string TempSuffix = ".rhpart";

    private readonly IRemoteFileSystemFactory _factory;
    private readonly IUserPrompts _prompts;
    private readonly Func<TransferQueueOptions> _options;
    private readonly Database? _db;
    private readonly AuditService? _audit;
    private readonly AppLog? _log;
    private readonly object _gate = new();
    private readonly List<TransferJob> _jobs = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _running = new();
    private readonly HashSet<Guid> _pauseRequested = new();
    private readonly HashSet<Guid> _resumeAfterExit = new();
    private readonly ConcurrentDictionary<Guid, ConflictDecision> _applyToAll = new();
    private readonly ConcurrentDictionary<Guid, Lazy<Task<IRemoteFileSystem>>> _connections = new();
    private readonly SemaphoreSlim _promptLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _scheduler;

    public TransferQueue(IRemoteFileSystemFactory factory, IUserPrompts prompts, Func<TransferQueueOptions> options, Database? db = null, AuditService? audit = null, AppLog? log = null)
    {
        _factory = factory;
        _prompts = prompts;
        _options = options;
        _db = db;
        _audit = audit;
        _log = log;
        _scheduler = Task.Run(SchedulerLoopAsync);
    }

    public event EventHandler<TransferJob>? JobAdded;
    public event EventHandler<TransferJob>? JobRemoved;
    public event EventHandler<TransferJob>? JobFinished;

    public IReadOnlyList<TransferJob> Jobs { get { lock (_gate) return _jobs.ToList(); } }

    public int ActiveCount { get { lock (_gate) return _jobs.Count(j => j.IsActive); } }

    // ------------------------------------------------------------------ enqueue

    public Guid EnqueueUploads(Session session, IEnumerable<string> localPaths, string remoteDirectory, ConflictPolicy? policy = null)
    {
        var batch = Guid.NewGuid();
        foreach (var path in localPaths)
        {
            var isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            Add(new TransferJob
            {
                BatchId = batch, SessionId = session.Id, SessionName = session.Name, Direction = TransferDirection.Upload,
                IsDirectory = isDir, LocalPath = Path.GetFullPath(path), RemotePath = SafeNames.CombineRemote(remoteDirectory, name),
                Size = isDir ? 0 : new FileInfo(path).Length, ConflictOverride = policy,
            });
        }
        return batch;
    }

    public Guid EnqueueDownloads(Session session, IEnumerable<RemoteEntry> entries, string localDirectory, ConflictPolicy? policy = null)
    {
        var batch = Guid.NewGuid();
        foreach (var e in entries)
        {
            var localName = SafeNames.ToLocalFileName(e.Name);
            if (localName == null) continue;
            var local = Path.Combine(localDirectory, localName);
            if (!SafeNames.IsInside(localDirectory, local)) continue;
            Add(new TransferJob
            {
                BatchId = batch, SessionId = session.Id, SessionName = session.Name, Direction = TransferDirection.Download,
                IsDirectory = e.IsDirectory, LocalPath = local, RemotePath = e.FullPath, Size = e.IsDirectory ? 0 : e.Size,
                ConflictOverride = policy,
            });
        }
        return batch;
    }

    private void Add(TransferJob job)
    {
        lock (_gate) _jobs.Add(job);
        Persist(job);
        JobAdded?.Invoke(this, job);
        _signal.Release();
    }

    // ------------------------------------------------------------------ control

    public void Pause(TransferJob job)
    {
        lock (_gate)
        {
            if (job.State == TransferState.Queued) { job.State = TransferState.Paused; job.Error = null; }
            else if (job.State == TransferState.Running && _running.TryGetValue(job.Id, out var cts)) { _pauseRequested.Add(job.Id); cts.Cancel(); }
        }
        Persist(job);
    }

    public void Resume(TransferJob job)
    {
        lock (_gate)
        {
            // The previous worker is still finishing (cleanup); requeue once it has exited.
            if (_running.ContainsKey(job.Id))
            {
                if (job.State is not (TransferState.Paused or TransferState.Failed or TransferState.Cancelled)) return;
                _resumeAfterExit.Add(job.Id);
                job.Error = null;
                job.Attempts = 0;
                job.State = TransferState.Queued;
                return;
            }
        }
        if (job.State is TransferState.Paused or TransferState.Failed or TransferState.Cancelled)
        {
            job.Error = null;
            job.Attempts = 0;
            job.State = TransferState.Queued;
            Persist(job);
            _signal.Release();
        }
    }

    public void Retry(TransferJob job) => Resume(job);

    public void Cancel(TransferJob job)
    {
        lock (_gate)
        {
            _resumeAfterExit.Remove(job.Id);
            if (job.State == TransferState.Running && _running.TryGetValue(job.Id, out var cts)) { _pauseRequested.Remove(job.Id); cts.Cancel(); return; }
            if (job.State is TransferState.Queued or TransferState.Paused)
            {
                job.State = TransferState.Cancelled;
                job.CompletedUtc = DateTimeOffset.UtcNow;
            }
        }
        DeleteLocalTemp(job);
        Persist(job);
    }

    public void PauseAll() { foreach (var j in Jobs.Where(j => j.IsActive)) Pause(j); }
    public void ResumeAll() { foreach (var j in Jobs.Where(j => j.State == TransferState.Paused)) Resume(j); }
    public void CancelAll() { foreach (var j in Jobs.Where(j => j.IsActive || j.State == TransferState.Paused)) Cancel(j); }

    public void ClearFinished()
    {
        List<TransferJob> removed;
        lock (_gate)
        {
            removed = _jobs.Where(j => j.IsFinished).ToList();
            foreach (var j in removed) _jobs.Remove(j);
        }
        foreach (var j in removed) JobRemoved?.Invoke(this, j);
    }

    /// <summary>Releases pooled connections for a session (e.g. after its credentials changed).</summary>
    public void ResetConnection(Guid sessionId)
    {
        if (_connections.TryRemove(sessionId, out var lazy) && lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
            lazy.Value.Result.Dispose();
    }

    // ------------------------------------------------------------------ scheduling

    private async Task SchedulerLoopAsync()
    {
        var token = _shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            try { await _signal.WaitAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            while (true)
            {
                TransferJob? next;
                lock (_gate)
                {
                    if (_running.Count >= Math.Max(1, _options().Concurrency)) break;
                    next = _jobs.FirstOrDefault(j => j.State == TransferState.Queued && !_running.ContainsKey(j.Id));
                    if (next == null) break;
                    next.State = TransferState.Running;
                    var runCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _running[next.Id] = runCts;
                    var job = next;
                    _ = Task.Run(() => RunJobAsync(job, runCts), token);
                }
            }
        }
    }

    private async Task RunJobAsync(TransferJob job, CancellationTokenSource cts)
    {
        var options = _options();
        try
        {
            while (true)
            {
                job.Attempts++;
                try
                {
                    var fs = await GetConnectionAsync(job.SessionId, cts.Token).ConfigureAwait(false);
                    if (job.IsDirectory) await ExpandDirectoryAsync(job, fs, cts.Token).ConfigureAwait(false);
                    else if (job.Direction == TransferDirection.Upload) await UploadFileAsync(job, fs, options, cts.Token).ConfigureAwait(false);
                    else await DownloadFileAsync(job, fs, options, cts.Token).ConfigureAwait(false);

                    if (job.State == TransferState.Running)
                    {
                        job.State = TransferState.Completed;
                        job.Transferred = job.Size;
                        job.Error = null;
                    }
                    job.CompletedUtc = DateTimeOffset.UtcNow;
                    if (job.State == TransferState.Completed && !job.IsDirectory)
                        _audit?.Record(AuditKind.TransferCompleted, $"{(job.Direction == TransferDirection.Upload ? "Uploaded" : "Downloaded")} {job.FileName} ({TransferJob.FormatBytes(job.Size)})", null, job.SessionName);
                    break;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    bool paused;
                    lock (_gate) paused = _pauseRequested.Remove(job.Id);
                    if (_shutdown.IsCancellationRequested) { job.State = TransferState.Paused; job.Error = "Interrupted when SessionCTRL closed. Resume to continue."; }
                    else if (paused) { job.State = TransferState.Paused; job.Error = null; }
                    else
                    {
                        job.State = TransferState.Cancelled;
                        job.CompletedUtc = DateTimeOffset.UtcNow;
                        DeleteLocalTemp(job);
                        await DeleteRemoteTempAsync(job).ConfigureAwait(false);
                    }
                    break;
                }
                catch (Exception ex) when (IsPermanent(ex) || job.Attempts > options.Retries)
                {
                    job.State = TransferState.Failed;
                    job.Error = Describe(ex);
                    job.CompletedUtc = DateTimeOffset.UtcNow;
                    _audit?.Record(AuditKind.TransferFailed, $"{job.FileName}: {job.Error}", null, job.SessionName);
                    _log?.Warn("transfer", $"{job.FileName} failed: {job.Error}");
                    if (IsConnectionProblem(ex)) ResetConnection(job.SessionId);
                    break;
                }
                catch (Exception ex)
                {
                    _log?.Info("transfer", $"{job.FileName} attempt {job.Attempts} failed, retrying: {Describe(ex)}");
                    if (IsConnectionProblem(ex)) ResetConnection(job.SessionId);
                    try { await Task.Delay(options.RetryDelay * job.Attempts, cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { continue; } // handled by the cancel branch on the next pass
                }
            }
        }
        finally
        {
            job.BytesPerSecond = 0;
            bool requeue;
            lock (_gate)
            {
                if (_running.TryGetValue(job.Id, out var current) && ReferenceEquals(current, cts)) _running.Remove(job.Id);
                _pauseRequested.Remove(job.Id);
                requeue = _resumeAfterExit.Remove(job.Id);
            }
            cts.Dispose();
            Persist(job);
            if (job.IsFinished) JobFinished?.Invoke(this, job);
            if (requeue)
            {
                job.Error = null;
                job.Attempts = 0;
                job.State = TransferState.Queued;
                Persist(job);
            }
            _signal.Release();
        }
    }

    private Task<IRemoteFileSystem> GetConnectionAsync(Guid sessionId, CancellationToken ct)
    {
        while (true)
        {
            var lazy = _connections.GetOrAdd(sessionId, id => new Lazy<Task<IRemoteFileSystem>>(() => _factory.OpenAsync(id, _shutdown.Token)));
            var task = lazy.Value;
            if (task.IsFaulted || task.IsCanceled || (task.IsCompletedSuccessfully && !task.Result.IsConnected))
            {
                _connections.TryRemove(new KeyValuePair<Guid, Lazy<Task<IRemoteFileSystem>>>(sessionId, lazy));
                if (task.IsCompletedSuccessfully) task.Result.Dispose();
                if (task.IsFaulted) return task; // surface the connect error to the job once
                continue;
            }
            return task.WaitAsync(ct);
        }
    }

    // ------------------------------------------------------------------ operations

    private async Task ExpandDirectoryAsync(TransferJob job, IRemoteFileSystem fs, CancellationToken ct)
    {
        if (job.Direction == TransferDirection.Upload)
        {
            var existing = await fs.StatAsync(job.RemotePath, ct).ConfigureAwait(false);
            if (existing == null) await fs.CreateDirectoryAsync(job.RemotePath, ct).ConfigureAwait(false);
            else if (!existing.IsDirectory) throw new IOException($"“{job.RemotePath}” exists and is not a folder.");
            var dir = new DirectoryInfo(job.LocalPath);
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue; // never follow junctions/symlinks
                Add(new TransferJob
                {
                    BatchId = job.BatchId, SessionId = job.SessionId, SessionName = job.SessionName, Direction = TransferDirection.Upload,
                    IsDirectory = entry is DirectoryInfo, LocalPath = entry.FullName, RemotePath = SafeNames.CombineRemote(job.RemotePath, entry.Name),
                    Size = entry is FileInfo fi ? fi.Length : 0, ConflictOverride = job.ConflictOverride,
                });
            }
        }
        else
        {
            Directory.CreateDirectory(job.LocalPath);
            foreach (var e in await fs.ListAsync(job.RemotePath, ct).ConfigureAwait(false))
            {
                if (e.IsSymlink && e.IsDirectory) continue; // avoid loops through symlinked folders
                var localName = SafeNames.ToLocalFileName(e.Name);
                if (localName == null) { _log?.Warn("transfer", $"Skipped unsafe remote name in {job.RemotePath}"); continue; }
                var local = Path.Combine(job.LocalPath, localName);
                if (!SafeNames.IsInside(job.LocalPath, local)) continue;
                Add(new TransferJob
                {
                    BatchId = job.BatchId, SessionId = job.SessionId, SessionName = job.SessionName, Direction = TransferDirection.Download,
                    IsDirectory = e.IsDirectory, LocalPath = local, RemotePath = e.FullPath, Size = e.IsDirectory ? 0 : e.Size,
                    ConflictOverride = job.ConflictOverride,
                });
            }
        }
    }

    internal static string RemoteTempPath(TransferJob job)
        => SafeNames.CombineRemote(SafeNames.RemoteParent(job.RemotePath), "." + SafeNames.RemoteFileName(job.RemotePath) + "." + job.Id.ToString("N")[..8] + TempSuffix);

    internal static string LocalTempPath(TransferJob job)
        => Path.Combine(Path.GetDirectoryName(job.LocalPath)!, Path.GetFileName(job.LocalPath) + "." + job.Id.ToString("N")[..8] + TempSuffix);

    private async Task UploadFileAsync(TransferJob job, IRemoteFileSystem fs, TransferQueueOptions options, CancellationToken ct)
    {
        var local = new FileInfo(job.LocalPath);
        if (!local.Exists) throw new FileNotFoundException("The local file no longer exists.", job.LocalPath);
        job.Size = local.Length;
        var source = new FileFacts(local.Length, local.LastWriteTimeUtc);

        var existing = await fs.StatAsync(job.RemotePath, ct).ConfigureAwait(false);
        if (existing != null)
        {
            if (existing.IsDirectory) throw new IOException($"A folder named “{existing.Name}” already exists.");
            var outcome = await ResolveConflictAsync(job, options, source, new FileFacts(existing.Size, existing.ModifiedUtc), canResume: false,
                name => fs.StatAsync(SafeNames.CombineRemote(SafeNames.RemoteParent(job.RemotePath), name), ct).GetAwaiter().GetResult() != null, ct).ConfigureAwait(false);
            if (outcome.Decision == ConflictDecision.Skip) { MarkSkipped(job); return; }
            if (outcome.Decision == ConflictDecision.Rename) job.RemotePath = SafeNames.CombineRemote(SafeNames.RemoteParent(job.RemotePath), outcome.TargetName);
        }

        var temp = RemoteTempPath(job);
        long offset = 0;
        if (fs.SupportsResume && options.Resume)
        {
            var partial = await fs.StatAsync(temp, ct).ConfigureAwait(false);
            if (partial != null && partial.Size <= local.Length) offset = partial.Size;
        }

        await using (var stream = new FileStream(job.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            stream.Seek(offset, SeekOrigin.Begin);
            await using var progress = new ProgressStream(stream, job, offset, options.BandwidthBytesPerSecond, ct);
            await fs.UploadAsync(progress, temp, offset, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        var uploaded = await fs.StatAsync(temp, ct).ConfigureAwait(false);
        if (uploaded == null || uploaded.Size != local.Length)
            throw new IOException($"Upload incomplete: the server has {uploaded?.Size ?? 0} of {local.Length} bytes.");
        if (options.VerifyChecksum)
        {
            var sourceHash = await RemoteFileOperations.Sha256LocalFileAsync(job.LocalPath, ct).ConfigureAwait(false);
            var destinationHash = await RemoteFileOperations.Sha256RemoteFileAsync(fs, temp, ct).ConfigureAwait(false);
            if (!string.Equals(sourceHash, destinationHash, StringComparison.OrdinalIgnoreCase))
            {
                try { await fs.DeleteFileAsync(temp, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
                throw new IOException($"Checksum mismatch after upload: remote SHA-256 {destinationHash} does not match local source {sourceHash}.");
            }
        }
        await fs.RenameAsync(temp, job.RemotePath, overwrite: true, ct).ConfigureAwait(false);
        if (options.PreserveTimestamps)
        {
            try { await fs.SetModifiedTimeAsync(job.RemotePath, local.LastWriteTimeUtc, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log?.Debug("transfer", "Could not set remote time: " + ex.Message); }
        }
    }

    private async Task DownloadFileAsync(TransferJob job, IRemoteFileSystem fs, TransferQueueOptions options, CancellationToken ct)
    {
        var remote = await fs.StatAsync(job.RemotePath, ct).ConfigureAwait(false) ?? throw new FileNotFoundException("The remote file no longer exists.", job.RemotePath);
        if (remote.IsDirectory) throw new IOException("The remote item is a folder.");
        job.Size = remote.Size;
        var source = new FileFacts(remote.Size, remote.ModifiedUtc);
        Directory.CreateDirectory(Path.GetDirectoryName(job.LocalPath)!);

        if (File.Exists(job.LocalPath))
        {
            var existing = new FileInfo(job.LocalPath);
            var dir = existing.DirectoryName!;
            var outcome = await ResolveConflictAsync(job, options, source, new FileFacts(existing.Length, existing.LastWriteTimeUtc), canResume: false,
                name => File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)), ct).ConfigureAwait(false);
            if (outcome.Decision == ConflictDecision.Skip) { MarkSkipped(job); return; }
            if (outcome.Decision == ConflictDecision.Rename) job.LocalPath = Path.Combine(dir, outcome.TargetName);
        }
        else if (Directory.Exists(job.LocalPath)) throw new IOException($"A local folder named “{Path.GetFileName(job.LocalPath)}” already exists.");

        var temp = LocalTempPath(job);
        long offset = 0;
        if (fs.SupportsResume && options.Resume && File.Exists(temp))
        {
            var len = new FileInfo(temp).Length;
            if (len <= remote.Size) offset = len;
        }

        // OpenOrCreate (not Create): Windows refuses FileMode.Create on an existing hidden file.
        await using (var stream = new FileStream(temp, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            if (offset > 0) stream.Seek(offset, SeekOrigin.Begin);
            else stream.SetLength(0);
            File.SetAttributes(temp, File.GetAttributes(temp) | FileAttributes.Hidden);
            await using var progress = new ProgressStream(stream, job, offset, options.BandwidthBytesPerSecond, ct);
            await fs.DownloadAsync(job.RemotePath, progress, offset, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        var got = new FileInfo(temp).Length;
        if (got != remote.Size) throw new IOException($"Download incomplete: received {got} of {remote.Size} bytes.");
        if (options.VerifyChecksum)
        {
            var sourceHash = await RemoteFileOperations.Sha256RemoteFileAsync(fs, job.RemotePath, ct).ConfigureAwait(false);
            var destinationHash = await RemoteFileOperations.Sha256LocalFileAsync(temp, ct).ConfigureAwait(false);
            if (!string.Equals(sourceHash, destinationHash, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(temp); } catch (Exception) { }
                throw new IOException($"Checksum mismatch after download: local SHA-256 {destinationHash} does not match remote source {sourceHash}.");
            }
        }
        File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.Hidden);
        File.Move(temp, job.LocalPath, overwrite: true);
        if (options.PreserveTimestamps && remote.ModifiedUtc is { } m)
        {
            try { File.SetLastWriteTimeUtc(job.LocalPath, m.UtcDateTime); } catch (IOException) { }
        }
    }

    private async Task<ConflictOutcome> ResolveConflictAsync(TransferJob job, TransferQueueOptions options, FileFacts source, FileFacts existing, bool canResume, Func<string, bool> exists, CancellationToken ct)
    {
        var policy = job.ConflictOverride ?? options.ConflictPolicy;
        var name = job.Direction == TransferDirection.Upload ? SafeNames.RemoteFileName(job.RemotePath) : Path.GetFileName(job.LocalPath);
        if (policy == ConflictPolicy.Ask && _applyToAll.TryGetValue(job.BatchId, out var remembered))
            return ConflictResolver.Resolve(ConflictPolicy.Ask, name, source, existing, exists, () => remembered);

        if (policy != ConflictPolicy.Ask) return ConflictResolver.Resolve(policy, name, source, existing, exists);

        // One prompt at a time so concurrent workers don't stack dialogs.
        await _promptLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_applyToAll.TryGetValue(job.BatchId, out remembered))
                return ConflictResolver.Resolve(ConflictPolicy.Ask, name, source, existing, exists, () => remembered);
            var target = job.Direction == TransferDirection.Upload ? job.Destination : job.LocalPath;
            var response = await _prompts.ResolveConflictAsync(new TransferConflictRequest(name, target, source, existing, canResume), ct).ConfigureAwait(false);
            if (response.ApplyToAll) _applyToAll[job.BatchId] = response.Decision;
            return ConflictResolver.Resolve(ConflictPolicy.Ask, name, source, existing, exists, () => response.Decision);
        }
        finally { _promptLock.Release(); }
    }

    private static void MarkSkipped(TransferJob job)
    {
        job.State = TransferState.Skipped;
        job.Error = "Skipped (already exists)";
    }

    private static void DeleteLocalTemp(TransferJob job)
    {
        if (job.Direction != TransferDirection.Download || job.IsDirectory) return;
        try { var t = LocalTempPath(job); if (File.Exists(t)) File.Delete(t); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task DeleteRemoteTempAsync(TransferJob job)
    {
        if (job.Direction != TransferDirection.Upload || job.IsDirectory) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var fs = await GetConnectionAsync(job.SessionId, cts.Token).ConfigureAwait(false);
            var temp = RemoteTempPath(job);
            if (await fs.StatAsync(temp, cts.Token).ConfigureAwait(false) != null) await fs.DeleteFileAsync(temp, cts.Token).ConfigureAwait(false);
        }
        catch (Exception) { /* best effort; the temp file is hidden and clearly named */ }
    }

    private static bool IsPermanent(Exception ex) => ex is FileNotFoundException or UnauthorizedAccessException or NotSupportedException
        or Renci.SshNet.Common.SftpPermissionDeniedException or Renci.SshNet.Common.SftpPathNotFoundException
        or Ssh.ConnectionFailedException { Kind: Core.Connections.FailureKind.Authentication or Core.Connections.FailureKind.HostKeyRejected or Core.Connections.FailureKind.HostKeyChanged or Core.Connections.FailureKind.Cancelled or Core.Connections.FailureKind.Configuration }
        || (ex is IOException io && (io.HResult & 0xFFFF) is 0x70 /* disk full */ or 0x27);

    private static bool IsConnectionProblem(Exception ex) => ex is Renci.SshNet.Common.SshConnectionException or System.Net.Sockets.SocketException or ObjectDisposedException
        or Ssh.ConnectionFailedException or Renci.SshNet.Common.SshOperationTimeoutException;

    private static string Describe(Exception ex) => ex switch
    {
        Renci.SshNet.Common.SftpPermissionDeniedException => "Permission denied on the server.",
        Renci.SshNet.Common.SftpPathNotFoundException => "The remote path does not exist.",
        UnauthorizedAccessException => "Access denied on this computer.",
        FileNotFoundException f => f.Message,
        Ssh.ConnectionFailedException c => c.Message,
        _ => Core.Security.Redactor.Redact(ex.Message),
    };

    // ------------------------------------------------------------------ persistence

    private readonly ConcurrentDictionary<Guid, long> _lastPersist = new();

    internal void Persist(TransferJob job, bool force = true)
    {
        if (_db == null) return;
        var now = Stopwatch.GetTimestamp();
        if (!force && _lastPersist.TryGetValue(job.Id, out var last) && Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromSeconds(2)) return;
        _lastPersist[job.Id] = now;
        if (job.IsDirectory && job.State == TransferState.Completed) { DeleteRow(job.Id); return; }
        _ = _db.WriteAsync((c, tx) => Database.Exec(c, """
            INSERT INTO transfers (id, session_id, session_name, direction, local_path, remote_path, size, transferred, state, error, attempts, conflict, created_utc, completed_utc)
            VALUES ($id, $s, $sn, $d, $l, $r, $size, $t, $st, $e, $a, $c, $cr, $co)
            ON CONFLICT(id) DO UPDATE SET local_path = $l, remote_path = $r, size = $size, transferred = $t, state = $st, error = $e, attempts = $a, completed_utc = $co;
            """, tx, ("$id", job.Id.ToString()), ("$s", job.SessionId.ToString()), ("$sn", job.SessionName), ("$d", (int)job.Direction + (job.IsDirectory ? 10 : 0)),
            ("$l", job.LocalPath), ("$r", job.RemotePath), ("$size", job.Size), ("$t", job.Transferred), ("$st", (int)job.State), ("$e", job.Error),
            ("$a", job.Attempts), ("$c", job.ConflictOverride is { } p ? (int)p + 1 : 0), ("$cr", job.CreatedUtc.Iso()), ("$co", job.CompletedUtc.Db())));
    }

    private void DeleteRow(Guid id) => _ = _db?.WriteAsync((c, tx) => Database.Exec(c, "DELETE FROM transfers WHERE id = $id;", tx, ("$id", id.ToString())));

    /// <summary>Restores history and unfinished jobs (as paused) after a restart.</summary>
    public void LoadHistory(int keepDays)
    {
        if (_db == null) return;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-keepDays).Iso();
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM transfers WHERE completed_utc IS NOT NULL AND completed_utc < $c;", tx, ("$c", cutoff)));
        var jobs = _db.Read(c => Database.Query(c, "SELECT * FROM transfers ORDER BY created_utc LIMIT 5000;", r =>
        {
            var dir = r.I("direction");
            var conflict = r.I("conflict");
            var job = new TransferJob
            {
                Id = r.G("id"), SessionId = r.G("session_id"), SessionName = r.S("session_name"),
                Direction = (TransferDirection)(dir % 10), IsDirectory = dir >= 10, CreatedUtc = r.D("created_utc"),
                ConflictOverride = conflict > 0 ? (ConflictPolicy)(conflict - 1) : null,
                LocalPath = r.S("local_path"), RemotePath = r.S("remote_path"),
            };
            job.Size = r.L("size");
            job.Transferred = r.L("transferred");
            var state = (TransferState)r.I("state");
            job.Error = r.Str("error");
            job.Attempts = r.I("attempts");
            job.CompletedUtc = r.DN("completed_utc");
            if (state is TransferState.Queued or TransferState.Running or TransferState.Paused)
            {
                state = TransferState.Paused;
                job.Error = "Interrupted when SessionCTRL closed. Resume to continue.";
            }
            job.State = state;
            return job;
        }));
        lock (_gate) _jobs.AddRange(jobs);
        foreach (var j in jobs) JobAdded?.Invoke(this, j);
    }

    public void ClearHistory()
    {
        ClearFinished();
        _ = _db?.WriteAsync((c, tx) => Database.Exec(c, "DELETE FROM transfers WHERE completed_utc IS NOT NULL;", tx));
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        try { _scheduler.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        lock (_gate) foreach (var cts in _running.Values) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        foreach (var lazy in _connections.Values)
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully) lazy.Value.Result.Dispose();
        _connections.Clear();
    }
}

/// <summary>Wraps a local stream: reports progress, measures speed, enforces the bandwidth limit, honours cancellation.</summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly TransferJob _job;
    private readonly long _limit;
    private readonly CancellationToken _ct;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _position;
    private long _windowBytes;
    private long _windowStartMs;
    private long _speedBytes;
    private long _speedStartMs;

    public ProgressStream(Stream inner, TransferJob job, long startOffset, long bytesPerSecondLimit, CancellationToken ct)
    {
        _inner = inner;
        _job = job;
        _position = startOffset;
        _limit = bytesPerSecondLimit;
        _ct = ct;
        _job.Transferred = startOffset;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        var n = _inner.Read(buffer, offset, count);
        Account(n).GetAwaiter().GetResult();
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _ct.ThrowIfCancellationRequested();
        var n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        await Account(n).ConfigureAwait(false);
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        _inner.Write(buffer, offset, count);
        Account(count).GetAwaiter().GetResult();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _ct.ThrowIfCancellationRequested();
        await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await Account(buffer.Length).ConfigureAwait(false);
    }

    private async Task Account(int n)
    {
        if (n <= 0) return;
        _position += n;
        _job.Transferred = _position;
        var now = _clock.ElapsedMilliseconds;

        _speedBytes += n;
        if (now - _speedStartMs >= 500)
        {
            _job.BytesPerSecond = _speedBytes * 1000.0 / Math.Max(1, now - _speedStartMs);
            _speedBytes = 0;
            _speedStartMs = now;
        }

        if (_limit > 0)
        {
            _windowBytes += n;
            var elapsed = now - _windowStartMs;
            var allowedMs = _windowBytes * 1000 / _limit;
            if (allowedMs > elapsed) await Task.Delay(TimeSpan.FromMilliseconds(allowedMs - elapsed), _ct).ConfigureAwait(false);
            if (elapsed >= 1000) { _windowBytes = 0; _windowStartMs = _clock.ElapsedMilliseconds; }
        }
    }

    protected override void Dispose(bool disposing)
    {
        // The inner stream is owned by the caller.
        base.Dispose(disposing);
    }
}
