using System.Collections.Concurrent;
using System.Reflection;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Tests;

public sealed class TransferQueueTests : IDisposable
{
    private readonly TempDir _dir = new("rhxfer");
    private readonly FakeRemoteFileSystem _fs = new() { ChunkSize = 1024 };
    private readonly FakePrompts _prompts = new();
    private readonly Session _session = new() { Name = "fake", Host = "fake.example.com" };
    private readonly ConcurrentDictionary<Guid, TransferJob> _finished = new();
    private readonly TransferQueueOptions _options = new()
    {
        Concurrency = 3,
        ConflictPolicy = ConflictPolicy.Ask,
        Retries = 2,
        RetryDelay = TimeSpan.FromMilliseconds(20),
        Resume = true,
        PreserveTimestamps = true,
    };

    public TransferQueueTests() => _fs.AddDirectory("/up");

    public void Dispose() => _dir.Dispose();

    private TransferQueue NewQueue()
    {
        var q = new TransferQueue(new FakeFileSystemFactory(_fs), _prompts, () => _options);
        q.JobFinished += (_, j) => _finished[j.Id] = j;
        return q;
    }

    private static byte[] Bytes(int length, int seed = 1)
    {
        var b = new byte[length];
        new Random(seed).NextBytes(b);
        return b;
    }

    private string LocalFile(string name, byte[] content, string? subdir = null)
    {
        var dir = subdir == null ? _dir.Path : _dir.Combine(subdir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static TransferJob Single(TransferQueue q, Guid batch) => q.Jobs.Single(j => j.BatchId == batch);

    /// <summary>Waits until the job's worker has fully exited (JobFinished raised after cleanup).</summary>
    private Task Finished(TransferJob job) => Wait.UntilAsync(() => _finished.ContainsKey(job.Id), $"job {job.FileName} to finish (state {job.State}, error {job.Error})");

    private static Task InState(TransferJob job, TransferState state) => Wait.UntilAsync(() => job.State == state, $"job {job.FileName} to be {state} (is {job.State}, error {job.Error})");

    /// <summary>True while the queue still tracks a worker for the job (used to wait for a paused worker to exit).</summary>
    private static bool IsTracked(TransferQueue q, Guid id)
    {
        var gate = typeof(TransferQueue).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(q)!;
        var running = (System.Collections.IDictionary)typeof(TransferQueue).GetField("_running", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(q)!;
        lock (gate) return running.Contains(id);
    }

    private static Task WorkerExited(TransferQueue q, TransferJob job) => Wait.UntilAsync(() => !IsTracked(q, job.Id), "worker to exit");

    /// <summary>Hook that blocks a transfer before chunk <paramref name="atChunk"/> until released.</summary>
    private sealed class ChunkBlocker
    {
        public readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly int _atChunk;
        public ChunkBlocker(int atChunk) { _atChunk = atChunk; }

        public async Task Hook(string path, int chunk, CancellationToken ct)
        {
            if (chunk != _atChunk) return;
            Reached.TrySetResult();
            await Release.Task.WaitAsync(ct);
        }

        public Task WaitReached() => Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // ------------------------------------------------------------------ basic upload / download

    [Fact]
    public async Task UploadCompletesAndFinalFileAppearsOnlyAfterCompletion()
    {
        var data = Bytes(10 * 1024 + 333);
        var local = LocalFile("big.bin", data);
        var blocker = new ChunkBlocker(3);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { local }, "/up"));
        Assert.Equal("/up/big.bin", job.RemotePath);
        Assert.Equal(data.Length, job.Size);

        await blocker.WaitReached();
        Assert.Equal(TransferState.Running, job.State);
        Assert.Null(_fs.GetFile("/up/big.bin"));
        var temp = Assert.Single(_fs.TempFiles);
        Assert.StartsWith("/up/.big.bin.", temp);
        Assert.Equal(TransferQueue.RemoteTempPath(job), temp);
        Assert.Equal(3 * 1024, _fs.GetFile(temp)!.Length);
        Assert.InRange(job.Progress, 0.01, 0.99);

        blocker.Release.SetResult();
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(data, _fs.GetFile("/up/big.bin"));
        Assert.Empty(_fs.TempFiles);
        Assert.Equal(1.0, job.Progress);
        Assert.Equal(job.Size, job.Transferred);
        Assert.Null(job.Error);
        Assert.NotNull(job.CompletedUtc);
        Assert.Equal(1, job.Attempts);
    }

    [Fact]
    public async Task DownloadCompletesAndFinalFileAppearsOnlyAfterCompletion()
    {
        var data = Bytes(9000, seed: 7);
        _fs.AddFile("/srv/report.pdf", data, new DateTimeOffset(2024, 3, 4, 5, 6, 7, TimeSpan.Zero));
        var blocker = new ChunkBlocker(4);
        _fs.BeforeChunk = blocker.Hook;
        var target = _dir.Combine("downloads");
        using var q = NewQueue();
        var entry = (await _fs.StatAsync("/srv/report.pdf", default))!;
        var job = Single(q, q.EnqueueDownloads(_session, new[] { entry }, target));
        var final = Path.Combine(target, "report.pdf");
        Assert.Equal(final, job.LocalPath);

        await blocker.WaitReached();
        Assert.False(File.Exists(final));
        var temp = TransferQueue.LocalTempPath(job);
        Assert.True(File.Exists(temp));
        Assert.EndsWith(TransferQueue.TempSuffix, temp);
        Assert.True(File.GetAttributes(temp).HasFlag(FileAttributes.Hidden));

        blocker.Release.SetResult();
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(data, File.ReadAllBytes(final));
        Assert.False(File.GetAttributes(final).HasFlag(FileAttributes.Hidden));
        Assert.Empty(Directory.GetFiles(target, "*" + TransferQueue.TempSuffix));
        Assert.Equal(new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc), File.GetLastWriteTimeUtc(final)); // timestamp preserved
    }

    [Fact]
    public void EnqueueDownloadsSkipsUnsafeNames()
    {
        using var q = NewQueue();
        var entries = new[]
        {
            new RemoteEntry("..", "/x/..", true, false, 0, null, null, null),
            new RemoteEntry("a/b", "/x/a/b", false, false, 1, null, null, null),
            new RemoteEntry("..\\evil", "/x/..\\evil", false, false, 1, null, null, null),
            new RemoteEntry("CON", "/x/CON", false, false, 1, null, null, null),
        };
        var batch = q.EnqueueDownloads(_session, entries, _dir.Combine("dl"), ConflictPolicy.Skip);
        var job = Single(q, batch);
        Assert.Equal(_dir.Combine("dl", "_CON"), job.LocalPath);
    }

    // ------------------------------------------------------------------ conflicts

    [Fact]
    public async Task UploadConflictSkipLeavesRemoteUntouched()
    {
        _fs.AddFile("/up/a.txt", "old"u8.ToArray());
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("a.txt", "new content"u8.ToArray()) }, "/up", ConflictPolicy.Skip));
        await Finished(job);
        Assert.Equal(TransferState.Skipped, job.State);
        Assert.Equal("old"u8.ToArray(), _fs.GetFile("/up/a.txt"));
        Assert.Empty(_fs.UploadCalls);
        Assert.Equal(0, _prompts.ConflictCalls);
    }

    [Fact]
    public async Task UploadConflictOverwriteReplacesOnlyAtTheEnd()
    {
        _fs.AddFile("/up/a.txt", "old"u8.ToArray());
        var data = Bytes(5000);
        var blocker = new ChunkBlocker(2);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("a.txt", data) }, "/up", ConflictPolicy.Overwrite));
        await blocker.WaitReached();
        Assert.Equal("old"u8.ToArray(), _fs.GetFile("/up/a.txt")); // original intact during the transfer
        blocker.Release.SetResult();
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(data, _fs.GetFile("/up/a.txt"));
    }

    [Fact]
    public async Task UploadConflictRenameKeepsBothFiles()
    {
        _fs.AddFile("/up/a.txt", "old"u8.ToArray());
        _fs.AddFile("/up/a (1).txt", "older"u8.ToArray());
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("a.txt", "new"u8.ToArray()) }, "/up", ConflictPolicy.Rename));
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal("/up/a (2).txt", job.RemotePath);
        Assert.Equal("old"u8.ToArray(), _fs.GetFile("/up/a.txt"));
        Assert.Equal("older"u8.ToArray(), _fs.GetFile("/up/a (1).txt"));
        Assert.Equal("new"u8.ToArray(), _fs.GetFile("/up/a (2).txt"));
    }

    [Fact]
    public async Task UploadConflictOverwriteIfNewer()
    {
        _fs.AddFile("/up/stale.txt", "stale"u8.ToArray(), new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
        _fs.AddFile("/up/fresh.txt", "fresh"u8.ToArray(), DateTimeOffset.UtcNow.AddDays(1));
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, new[] { LocalFile("stale.txt", "local"u8.ToArray()), LocalFile("fresh.txt", "local"u8.ToArray()) }, "/up", ConflictPolicy.OverwriteIfNewer);
        var jobs = q.Jobs.Where(j => j.BatchId == batch).ToList();
        foreach (var j in jobs) await Finished(j);
        Assert.Equal(TransferState.Completed, jobs.Single(j => j.FileName == "stale.txt").State);
        Assert.Equal(TransferState.Skipped, jobs.Single(j => j.FileName == "fresh.txt").State);
        Assert.Equal("local"u8.ToArray(), _fs.GetFile("/up/stale.txt"));
        Assert.Equal("fresh"u8.ToArray(), _fs.GetFile("/up/fresh.txt"));
    }

    [Fact]
    public async Task AskWithApplyToAllPromptsOncePerBatch()
    {
        var names = new[] { "one.txt", "two.txt", "three.txt" };
        foreach (var n in names) _fs.AddFile("/up/" + n, "remote"u8.ToArray());
        _prompts.Conflict = _ => new TransferConflictResponse(ConflictDecision.Rename, ApplyToAll: true);
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, names.Select(n => LocalFile(n, "local"u8.ToArray())), "/up");
        var jobs = q.Jobs.Where(j => j.BatchId == batch).ToList();
        foreach (var j in jobs) await Finished(j);

        Assert.Equal(1, _prompts.ConflictCalls);
        Assert.All(jobs, j => Assert.Equal(TransferState.Completed, j.State));
        foreach (var n in names)
        {
            Assert.Equal("remote"u8.ToArray(), _fs.GetFile("/up/" + n));
            Assert.Equal("local"u8.ToArray(), _fs.GetFile("/up/" + Path.GetFileNameWithoutExtension(n) + " (1).txt"));
        }
        var request = Assert.Single(_prompts.ConflictRequests);
        Assert.Equal(5, request.Source.Size);   // "local"
        Assert.Equal(6, request.Existing.Size); // "remote"
        Assert.False(request.CanResume);

        // A new batch asks again.
        _prompts.Conflict = _ => new TransferConflictResponse(ConflictDecision.Skip, ApplyToAll: false);
        var again = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("one.txt", "x"u8.ToArray()) }, "/up"));
        await Finished(again);
        Assert.Equal(TransferState.Skipped, again.State);
        Assert.Equal(2, _prompts.ConflictCalls);
    }

    [Fact]
    public async Task AskWithoutApplyToAllPromptsForEachFile()
    {
        var names = new[] { "a.txt", "b.txt", "c.txt" };
        foreach (var n in names) _fs.AddFile("/up/" + n, "remote"u8.ToArray());
        _prompts.Conflict = _ => new TransferConflictResponse(ConflictDecision.Overwrite, ApplyToAll: false);
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, names.Select(n => LocalFile(n, "local"u8.ToArray())), "/up");
        foreach (var j in q.Jobs.Where(j => j.BatchId == batch).ToList()) await Finished(j);
        Assert.Equal(3, _prompts.ConflictCalls);
        foreach (var n in names) Assert.Equal("local"u8.ToArray(), _fs.GetFile("/up/" + n));
        Assert.Equal(3, _fs.FilePaths.Count);
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip)]
    [InlineData(ConflictPolicy.Overwrite)]
    [InlineData(ConflictPolicy.Rename)]
    public async Task DownloadConflictPolicies(ConflictPolicy policy)
    {
        _fs.AddFile("/srv/data.csv", "remote-data"u8.ToArray());
        var target = _dir.Combine("dl");
        var existing = LocalFile("data.csv", "local"u8.ToArray(), "dl");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/data.csv", default))! }, target, policy));
        await Finished(job);

        switch (policy)
        {
            case ConflictPolicy.Skip:
                Assert.Equal(TransferState.Skipped, job.State);
                Assert.Equal("local"u8.ToArray(), File.ReadAllBytes(existing));
                break;
            case ConflictPolicy.Overwrite:
                Assert.Equal(TransferState.Completed, job.State);
                Assert.Equal("remote-data"u8.ToArray(), File.ReadAllBytes(existing));
                break;
            case ConflictPolicy.Rename:
                Assert.Equal(TransferState.Completed, job.State);
                Assert.Equal(Path.Combine(target, "data (1).csv"), job.LocalPath);
                Assert.Equal("local"u8.ToArray(), File.ReadAllBytes(existing));
                Assert.Equal("remote-data"u8.ToArray(), File.ReadAllBytes(job.LocalPath));
                break;
        }
        Assert.Empty(Directory.GetFiles(target, "*" + TransferQueue.TempSuffix));
    }

    // ------------------------------------------------------------------ cancel / pause / resume

    [Fact]
    public async Task CancelRunningDownloadDeletesTemp()
    {
        _fs.AddFile("/srv/big.iso", Bytes(20_000));
        var blocker = new ChunkBlocker(5);
        _fs.BeforeChunk = blocker.Hook;
        var target = _dir.Combine("dl");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/big.iso", default))! }, target));
        await blocker.WaitReached();
        var temp = TransferQueue.LocalTempPath(job);
        Assert.True(File.Exists(temp));

        q.Cancel(job);
        await Finished(job);
        Assert.Equal(TransferState.Cancelled, job.State);
        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(job.LocalPath));
        Assert.Empty(Directory.GetFiles(target));
    }

    [Fact]
    public async Task CancelRunningUploadDeletesRemoteTemp()
    {
        var blocker = new ChunkBlocker(2);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("u.bin", Bytes(8000)) }, "/up"));
        await blocker.WaitReached();
        Assert.Single(_fs.TempFiles);

        q.Cancel(job);
        await Finished(job);
        Assert.Equal(TransferState.Cancelled, job.State);
        Assert.Empty(_fs.TempFiles);
        Assert.Null(_fs.GetFile("/up/u.bin"));
    }

    [Fact]
    public async Task CancelQueuedJobNeverStartsIt()
    {
        _options.Concurrency = 1;
        var blocker = new ChunkBlocker(0);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, new[] { LocalFile("first.bin", Bytes(100)), LocalFile("second.bin", Bytes(100)) }, "/up");
        var jobs = q.Jobs.Where(j => j.BatchId == batch).ToList();
        await blocker.WaitReached();
        var queued = jobs.Single(j => j.State == TransferState.Queued);
        q.Cancel(queued);
        Assert.Equal(TransferState.Cancelled, queued.State);

        blocker.Release.SetResult();
        var running = jobs.Single(j => j != queued);
        await Finished(running);
        Assert.Equal(TransferState.Completed, running.State);
        await Task.Delay(100);
        Assert.Equal(TransferState.Cancelled, queued.State);
        Assert.Single(_fs.UploadCalls);
    }

    [Fact]
    public async Task PausedDownloadResumesFromOffset()
    {
        var data = Bytes(10 * 1024 + 17, seed: 3);
        _fs.AddFile("/srv/movie.mkv", data);
        var blocker = new ChunkBlocker(3);
        _fs.BeforeChunk = blocker.Hook;
        var target = _dir.Combine("dl");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/movie.mkv", default))! }, target));
        await blocker.WaitReached();

        q.Pause(job);
        await InState(job, TransferState.Paused);
        await WorkerExited(q, job);
        Assert.Null(job.Error);
        var temp = TransferQueue.LocalTempPath(job);
        Assert.Equal(3 * 1024, new FileInfo(temp).Length); // partial data kept
        Assert.False(File.Exists(job.LocalPath));

        _fs.BeforeChunk = null;
        q.Resume(job);
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(data, File.ReadAllBytes(job.LocalPath));
        Assert.Equal(new[] { 0L, 3 * 1024L }, _fs.DownloadCalls.Select(c => c.Offset));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public async Task PausedUploadResumesFromOffset()
    {
        var data = Bytes(7 * 1024 + 5, seed: 4);
        var blocker = new ChunkBlocker(3);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("disk.img", data) }, "/up"));
        await blocker.WaitReached();

        q.Pause(job);
        await InState(job, TransferState.Paused);
        await WorkerExited(q, job);
        var temp = Assert.Single(_fs.TempFiles);
        Assert.Equal(3 * 1024, _fs.GetFile(temp)!.Length);

        _fs.BeforeChunk = null;
        q.Resume(job);
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(data, _fs.GetFile("/up/disk.img"));
        Assert.Equal(new[] { 0L, 3 * 1024L }, _fs.UploadCalls.Select(c => c.Offset));
        Assert.Empty(_fs.TempFiles);
    }

    [Fact]
    public async Task ResumeDisabledRestartsFromZero()
    {
        _options.Resume = false;
        var data = Bytes(6000, seed: 9);
        var blocker = new ChunkBlocker(2);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("x.bin", data) }, "/up"));
        await blocker.WaitReached();
        q.Pause(job);
        await InState(job, TransferState.Paused);
        await WorkerExited(q, job);
        _fs.BeforeChunk = null;
        q.Resume(job);
        await Finished(job);
        Assert.Equal(data, _fs.GetFile("/up/x.bin"));
        Assert.Equal(new[] { 0L, 0L }, _fs.UploadCalls.Select(c => c.Offset));
    }

    [Fact]
    public async Task PauseQueuedJobAndResumeAll()
    {
        _options.Concurrency = 1;
        var blocker = new ChunkBlocker(0);
        _fs.BeforeChunk = blocker.Hook;
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, new[] { LocalFile("p1.bin", Bytes(10)), LocalFile("p2.bin", Bytes(10)) }, "/up");
        var jobs = q.Jobs.Where(j => j.BatchId == batch).ToList();
        await blocker.WaitReached();
        var waiting = jobs.Single(j => j.State == TransferState.Queued);
        q.Pause(waiting);
        Assert.Equal(TransferState.Paused, waiting.State);
        blocker.Release.SetResult();
        var first = jobs.Single(j => j != waiting);
        await Finished(first);
        await Task.Delay(100);
        Assert.Equal(TransferState.Paused, waiting.State); // not picked up while paused

        q.ResumeAll();
        await Finished(waiting);
        Assert.Equal(TransferState.Completed, waiting.State);
    }

    // ------------------------------------------------------------------ retries and failures

    [Fact]
    public async Task TransientFailureIsRetriedThenSucceeds()
    {
        _fs.TransferFailures.Enqueue(new IOException("connection reset by peer"));
        var data = Bytes(3000);
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("r.bin", data) }, "/up"));
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(2, job.Attempts);
        Assert.Equal(2, _fs.UploadCalls.Count);
        Assert.Equal(data, _fs.GetFile("/up/r.bin"));
    }

    [Fact]
    public async Task TransientFailuresExhaustRetries()
    {
        _options.Retries = 2;
        for (var i = 0; i < 5; i++) _fs.TransferFailures.Enqueue(new IOException("network is unreachable"));
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("f.txt", Bytes(10)) }, "/up"));
        await Finished(job);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(3, job.Attempts); // first try + 2 retries
        Assert.Equal(3, _fs.UploadCalls.Count);
        Assert.Null(_fs.GetFile("/up/f.txt"));
        Assert.Contains("network is unreachable", job.Error);
        Assert.StartsWith("Failed", job.StateText);
    }

    [Fact]
    public async Task PermanentFailureIsNotRetried()
    {
        _options.Retries = 5;
        _fs.TransferFailures.Enqueue(new FileNotFoundException("the remote file vanished"));
        _fs.AddFile("/srv/gone.txt", Bytes(10));
        var target = _dir.Combine("dl");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/gone.txt", default))! }, target));
        await Finished(job);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(1, job.Attempts);
        Assert.Single(_fs.DownloadCalls);
        Assert.Contains("vanished", job.Error);
        Assert.False(File.Exists(job.LocalPath));
    }

    [Fact]
    public async Task UnauthorizedAccessIsPermanent()
    {
        _options.Retries = 5;
        _fs.TransferFailures.Enqueue(new UnauthorizedAccessException("denied"));
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("d.bin", Bytes(10)) }, "/up"));
        await Finished(job);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(1, job.Attempts);
        Assert.Single(_fs.UploadCalls);

        // Retry after the cause is fixed.
        await WorkerExited(q, job);
        _finished.Clear();
        q.Retry(job);
        await Finished(job);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal(1, job.Attempts);
    }

    [Fact]
    public async Task DownloadRetryAfterFailureWithoutResumeSupport()
    {
        // e.g. SCP (no resume) and a network blip in the middle of a download.
        _fs.SupportsResume = false;
        var data = Bytes(6000, seed: 11);
        _fs.AddFile("/srv/blip.bin", data);
        var failed = 0;
        _fs.BeforeChunk = (_, chunk, _) => chunk == 2 && Interlocked.Exchange(ref failed, 1) == 0
            ? Task.FromException(new IOException("connection reset by peer"))
            : Task.CompletedTask;
        var target = _dir.Combine("dl");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/blip.bin", default))! }, target));
        await Finished(job);
        Assert.True(job.State == TransferState.Completed, $"state {job.State}, error: {job.Error}");
        Assert.Equal(2, job.Attempts);
        Assert.Equal(data, File.ReadAllBytes(job.LocalPath));
    }

    [Fact]
    public async Task DownloadRetryAfterFailureBeforeFirstByte()
    {
        _fs.TransferFailures.Enqueue(new IOException("connection reset by peer"));
        var data = Bytes(3000, seed: 12);
        _fs.AddFile("/srv/early.bin", data);
        using var q = NewQueue();
        var job = Single(q, q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/srv/early.bin", default))! }, _dir.Combine("dl")));
        await Finished(job);
        Assert.True(job.State == TransferState.Completed, $"state {job.State}, error: {job.Error}");
        Assert.Equal(data, File.ReadAllBytes(job.LocalPath));
    }

    [Fact]
    public async Task MissingRemoteFileFailsWithoutRetry()
    {
        _options.Retries = 5;
        using var q = NewQueue();
        var ghost = new RemoteEntry("ghost.txt", "/srv/ghost.txt", false, false, 10, null, null, null);
        var job = Single(q, q.EnqueueDownloads(_session, new[] { ghost }, _dir.Combine("dl")));
        await Finished(job);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(1, job.Attempts);
        Assert.Empty(_fs.DownloadCalls);
    }

    // ------------------------------------------------------------------ directories and concurrency

    [Fact]
    public async Task DirectoryUploadExpandsRecursively()
    {
        var root = _dir.Combine("project");
        LocalFile("a.txt", "A"u8.ToArray(), "project");
        LocalFile("b.txt", "B"u8.ToArray(), Path.Combine("project", "sub"));
        LocalFile("c.txt", "C"u8.ToArray(), Path.Combine("project", "sub", "deeper"));
        Directory.CreateDirectory(Path.Combine(root, "empty"));

        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, new[] { root }, "/up");
        await Wait.UntilAsync(() => q.Jobs.Count(j => j.BatchId == batch) == 7 && q.Jobs.All(j => j.IsFinished), "directory tree to upload");
        var jobs = q.Jobs.Where(j => j.BatchId == batch).ToList();
        Assert.All(jobs, j => Assert.Equal(TransferState.Completed, j.State));
        Assert.Equal(4, jobs.Count(j => j.IsDirectory));

        Assert.True(_fs.DirectoryExists("/up/project"));
        Assert.True(_fs.DirectoryExists("/up/project/sub/deeper"));
        Assert.True(_fs.DirectoryExists("/up/project/empty"));
        Assert.Equal("A"u8.ToArray(), _fs.GetFile("/up/project/a.txt"));
        Assert.Equal("B"u8.ToArray(), _fs.GetFile("/up/project/sub/b.txt"));
        Assert.Equal("C"u8.ToArray(), _fs.GetFile("/up/project/sub/deeper/c.txt"));
        Assert.Empty(_fs.TempFiles);
    }

    [Fact]
    public async Task DirectoryUploadOntoExistingFileFails()
    {
        _fs.AddFile("/up/project", "i am a file"u8.ToArray());
        var root = _dir.Combine("project");
        LocalFile("a.txt", "A"u8.ToArray(), "project");
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { root }, "/up"));
        await Finished(job);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Single(q.Jobs);
    }

    [Fact]
    public async Task DirectoryDownloadExpandsRecursivelyAndSkipsUnsafeNames()
    {
        _fs.AddFile("/dl/tree/a.txt", "A"u8.ToArray());
        _fs.AddFile("/dl/tree/sub/b.txt", "B"u8.ToArray());
        _fs.AddFile("/dl/tree/CON", "device"u8.ToArray());
        _fs.AddFile("/dl/tree/..\\evil.txt", "evil"u8.ToArray());
        var target = _dir.Combine("local");
        using var q = NewQueue();
        var batch = q.EnqueueDownloads(_session, new[] { (await _fs.StatAsync("/dl/tree", default))! }, target);
        await Wait.UntilAsync(() => q.Jobs.Count(j => j.BatchId == batch) == 5 && q.Jobs.All(j => j.IsFinished), "directory tree to download");
        Assert.All(q.Jobs, j => Assert.Equal(TransferState.Completed, j.State));

        Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(Path.Combine(target, "tree", "a.txt")));
        Assert.Equal("B"u8.ToArray(), File.ReadAllBytes(Path.Combine(target, "tree", "sub", "b.txt")));
        Assert.Equal("device"u8.ToArray(), File.ReadAllBytes(Path.Combine(target, "tree", "_CON")));
        Assert.Empty(Directory.GetFiles(_dir.Path, "evil.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcurrencyLimitIsRespected()
    {
        _options.Concurrency = 2;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fs.BeforeChunk = (_, chunk, ct) => chunk == 0 ? release.Task.WaitAsync(ct) : Task.CompletedTask;
        using var q = NewQueue();
        var batch = q.EnqueueUploads(_session, Enumerable.Range(0, 6).Select(i => LocalFile($"f{i}.bin", Bytes(2000, i))), "/up");

        await Wait.UntilAsync(() => _fs.ActiveTransfers == 2, "two transfers to start");
        await Task.Delay(300); // give a misbehaving scheduler the chance to start more
        Assert.Equal(2, _fs.ActiveTransfers);
        Assert.Equal(2, q.Jobs.Count(j => j.State == TransferState.Running));
        Assert.Equal(4, q.Jobs.Count(j => j.State == TransferState.Queued));

        release.SetResult();
        await Wait.UntilAsync(() => q.Jobs.Where(j => j.BatchId == batch).All(j => j.State == TransferState.Completed), "all uploads to complete");
        Assert.Equal(2, _fs.MaxActiveTransfers);
        Assert.Equal(6, _fs.UploadCalls.Count);
    }

    [Fact]
    public async Task ClearFinishedRemovesOnlyFinishedJobs()
    {
        var blocker = new ChunkBlocker(0);
        using var q = NewQueue();
        var done = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("done.bin", Bytes(10)) }, "/up"));
        await Finished(done);
        _fs.BeforeChunk = blocker.Hook;
        var running = Single(q, q.EnqueueUploads(_session, new[] { LocalFile("running.bin", Bytes(10)) }, "/up"));
        await blocker.WaitReached();
        var removed = new List<TransferJob>();
        q.JobRemoved += (_, j) => removed.Add(j);
        q.ClearFinished();
        Assert.Equal(new[] { done }, removed);
        Assert.Equal(new[] { running }, q.Jobs);
        blocker.Release.SetResult();
        await Finished(running);
    }

    [Fact]
    public async Task ResumingDuringWorkerCleanupKeepsJobControllable()
    {
        var data = Bytes(8 * 1024);
        var local = LocalFile("race.bin", data);
        var firstRun = new ChunkBlocker(1);
        _fs.BeforeChunk = firstRun.Hook;
        using var q = NewQueue();
        var job = Single(q, q.EnqueueUploads(_session, new[] { local }, "/up"));
        await firstRun.WaitReached();

        // Hold the cancelled worker inside its remote-temp cleanup.
        var temp = TransferQueue.RemoteTempPath(job);
        var cleanupReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = 1;
        _fs.BeforeStat = async (p, _) =>
        {
            if (p == temp && Interlocked.Exchange(ref armed, 0) == 1)
            {
                cleanupReached.TrySetResult();
                await cleanupRelease.Task;
            }
        };
        q.Cancel(job);
        await cleanupReached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TransferState.Cancelled, job.State);

        // The user immediately retries the cancelled transfer.
        var secondRun = new ChunkBlocker(1);
        _fs.BeforeChunk = secondRun.Hook;
        q.Retry(job);
        // The retry is accepted immediately but only starts once the old worker has finished its cleanup,
        // so the cleanup can never delete the new run's temp file.
        Assert.Equal(TransferState.Queued, job.State);
        cleanupRelease.SetResult();
        await secondRun.WaitReached();
        await Task.Delay(200);

        // The running transfer must still be cancellable.
        try
        {
            q.Cancel(job);
            await InState(job, TransferState.Cancelled);
        }
        finally { secondRun.Release.TrySetResult(); }
        await Task.Delay(300);
        Assert.Equal(TransferState.Cancelled, job.State);
        Assert.Null(_fs.GetFile("/up/race.bin"));
    }
}
