using System.Collections.Concurrent;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Tests;

/// <summary>
/// In-memory remote file system for transfer-queue tests. Data moves in fixed chunks; a per-chunk hook lets
/// tests block, slow down or fail a transfer at a precise point. Supports resume from an offset.
/// </summary>
public sealed class FakeRemoteFileSystem : IRemoteFileSystem
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _mtimes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirs = new(StringComparer.Ordinal) { "/" };
    private int _activeTransfers;
    private int _maxActiveTransfers;

    public int ChunkSize { get; set; } = 1024;
    public bool SupportsResume { get; set; } = true;
    public string ProtocolName => "FAKE";
    public bool IsConnected => true;
    public bool SupportsPermissions => false;

    /// <summary>Called before each chunk is transferred: (remote path, chunk index, token).</summary>
    public Func<string, int, CancellationToken, Task>? BeforeChunk { get; set; }

    /// <summary>Exceptions thrown by the next upload/download calls (one per call), before any data moves.</summary>
    public ConcurrentQueue<Exception> TransferFailures { get; } = new();

    public ConcurrentQueue<(string Path, long Offset)> UploadCalls { get; } = new();
    public ConcurrentQueue<(string Path, long Offset)> DownloadCalls { get; } = new();

    public int ActiveTransfers => Volatile.Read(ref _activeTransfers);
    public int MaxActiveTransfers => Volatile.Read(ref _maxActiveTransfers);

    // ---------------------------------------------------------------- test helpers

    public void AddDirectory(string path)
    {
        lock (_gate)
        {
            for (var p = path; p != "/"; p = SafeNames.RemoteParent(p)) _dirs.Add(p);
        }
    }

    public void AddFile(string path, byte[] content, DateTimeOffset? mtime = null)
    {
        AddDirectory(SafeNames.RemoteParent(path));
        lock (_gate)
        {
            _files[path] = content.ToArray();
            _mtimes[path] = mtime ?? DateTimeOffset.UtcNow;
        }
    }

    public byte[]? GetFile(string path) { lock (_gate) return _files.TryGetValue(path, out var b) ? b.ToArray() : null; }

    public bool DirectoryExists(string path) { lock (_gate) return _dirs.Contains(path); }

    public IReadOnlyList<string> FilePaths { get { lock (_gate) return _files.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(); } }

    public IReadOnlyList<string> TempFiles => FilePaths.Where(p => p.EndsWith(TransferQueue.TempSuffix, StringComparison.Ordinal)).ToList();

    // ---------------------------------------------------------------- IRemoteFileSystem

    public Task<string> GetHomeDirectoryAsync(CancellationToken ct) => Task.FromResult("/");

    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_dirs.Contains(path)) throw new DirectoryNotFoundException(path);
            var list = new List<RemoteEntry>();
            foreach (var d in _dirs.Where(d => d != "/" && SafeNames.RemoteParent(d) == path))
                list.Add(new RemoteEntry(SafeNames.RemoteFileName(d), d, true, false, 0, null, null, null));
            foreach (var (p, data) in _files.Where(f => SafeNames.RemoteParent(f.Key) == path))
                list.Add(new RemoteEntry(SafeNames.RemoteFileName(p), p, false, false, data.Length, _mtimes[p], null, null));
            return Task.FromResult<IReadOnlyList<RemoteEntry>>(list);
        }
    }

    /// <summary>Called at the start of every <see cref="StatAsync"/>.</summary>
    public Func<string, CancellationToken, Task>? BeforeStat { get; set; }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        if (BeforeStat is { } hook) await hook(path, ct);
        return await StatCoreAsync(path);
    }

    private Task<RemoteEntry?> StatCoreAsync(string path)
    {
        lock (_gate)
        {
            if (_dirs.Contains(path)) return Task.FromResult<RemoteEntry?>(new RemoteEntry(SafeNames.RemoteFileName(path), path, true, false, 0, null, null, null));
            if (_files.TryGetValue(path, out var data)) return Task.FromResult<RemoteEntry?>(new RemoteEntry(SafeNames.RemoteFileName(path), path, false, false, data.Length, _mtimes[path], null, null));
            return Task.FromResult<RemoteEntry?>(null);
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_dirs.Contains(SafeNames.RemoteParent(path))) throw new DirectoryNotFoundException(path);
            if (_dirs.Contains(path) || _files.ContainsKey(path)) throw new IOException("exists: " + path);
            _dirs.Add(path);
        }
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(string path, CancellationToken ct)
    {
        lock (_gate) { _files.Remove(path); _mtimes.Remove(path); }
        return Task.CompletedTask;
    }

    public Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var f in _files.Keys.Where(k => k.StartsWith(path + "/", StringComparison.Ordinal)).ToList()) _files.Remove(f);
            _dirs.RemoveWhere(d => d == path || d.StartsWith(path + "/", StringComparison.Ordinal));
        }
        return Task.CompletedTask;
    }

    public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_files.TryGetValue(from, out var data)) throw new FileNotFoundException(from);
            if (!overwrite && _files.ContainsKey(to)) throw new IOException("exists: " + to);
            _files.Remove(from);
            _files[to] = data;
            _mtimes[to] = _mtimes[from];
            _mtimes.Remove(from);
        }
        return Task.CompletedTask;
    }

    public Task SetPermissionsAsync(string path, int mode, CancellationToken ct) => Task.CompletedTask;

    public Task SetModifiedTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken ct)
    {
        lock (_gate) { if (_files.ContainsKey(path)) _mtimes[path] = modifiedUtc; }
        return Task.CompletedTask;
    }

    public async Task UploadAsync(Stream source, string remotePath, long offset, CancellationToken ct)
    {
        UploadCalls.Enqueue((remotePath, offset));
        Enter();
        try
        {
            if (TransferFailures.TryDequeue(out var failure)) throw failure;
            lock (_gate)
            {
                if (!_dirs.Contains(SafeNames.RemoteParent(remotePath))) throw new DirectoryNotFoundException(remotePath);
                var existing = offset > 0 && _files.TryGetValue(remotePath, out var e) ? e : Array.Empty<byte>();
                if (existing.Length < offset) throw new IOException("offset beyond end of file");
                _files[remotePath] = existing.Take((int)offset).ToArray();
                _mtimes[remotePath] = DateTimeOffset.UtcNow;
            }
            var buffer = new byte[ChunkSize];
            for (var chunk = 0; ; chunk++)
            {
                if (BeforeChunk is { } hook) await hook(remotePath, chunk, ct);
                ct.ThrowIfCancellationRequested();
                var read = await source.ReadAsync(buffer, ct);
                if (read == 0) break;
                lock (_gate) _files[remotePath] = _files[remotePath].Concat(buffer.Take(read)).ToArray();
            }
        }
        finally { Exit(); }
    }

    public async Task DownloadAsync(string remotePath, Stream destination, long offset, CancellationToken ct)
    {
        DownloadCalls.Enqueue((remotePath, offset));
        Enter();
        try
        {
            if (TransferFailures.TryDequeue(out var failure)) throw failure;
            byte[] data;
            lock (_gate)
            {
                if (!_files.TryGetValue(remotePath, out var d)) throw new FileNotFoundException("no such remote file", remotePath);
                data = d.ToArray();
            }
            var pos = (int)offset;
            for (var chunk = 0; pos < data.Length; chunk++)
            {
                if (BeforeChunk is { } hook) await hook(remotePath, chunk, ct);
                ct.ThrowIfCancellationRequested();
                var n = Math.Min(ChunkSize, data.Length - pos);
                await destination.WriteAsync(data.AsMemory(pos, n), ct);
                pos += n;
            }
            await destination.FlushAsync(ct);
        }
        finally { Exit(); }
    }

    private void Enter()
    {
        var now = Interlocked.Increment(ref _activeTransfers);
        int max;
        while (now > (max = Volatile.Read(ref _maxActiveTransfers)) && Interlocked.CompareExchange(ref _maxActiveTransfers, now, max) != max) { }
    }

    private void Exit() => Interlocked.Decrement(ref _activeTransfers);

    public void Dispose() { /* shared by tests; nothing to release */ }
}

public sealed class FakeFileSystemFactory : IRemoteFileSystemFactory
{
    private int _opens;

    public FakeFileSystemFactory(IRemoteFileSystem fs) { FileSystem = fs; }

    public IRemoteFileSystem FileSystem { get; }
    public int Opens => Volatile.Read(ref _opens);

    public Task<IRemoteFileSystem> OpenAsync(Guid sessionId, CancellationToken ct)
    {
        Interlocked.Increment(ref _opens);
        return Task.FromResult(FileSystem);
    }
}
