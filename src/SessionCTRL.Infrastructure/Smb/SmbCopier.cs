using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Infrastructure.Smb;

/// <summary>What to copy and how. Paths may be UNC paths (<c>\\PC\Share\folder</c>) or local folders.</summary>
public sealed class SmbCopyRequest
{
    public required string Source { get; init; }
    public required string Destination { get; init; }
    public SmbCredentials? SourceCredentials { get; init; }
    public SmbCredentials? DestinationCredentials { get; init; }
    public ConflictPolicy ConflictPolicy { get; init; } = ConflictPolicy.Ask;
    public bool PreserveTimestamps { get; init; } = true;
    /// <summary>Bytes per read/write. Large sequential buffers keep SMB transfers at line rate.</summary>
    public int BufferSize { get; init; } = 1024 * 1024;
    /// <summary>Minimum time between progress updates for a file being copied (0 reports every chunk).</summary>
    public int ProgressIntervalMs { get; init; } = 100;
}

public enum SmbCopyItemState { Pending, Copying, Completed, Skipped, Failed, Cancelled }

public enum SmbCopyPhase { Planned, Copying, Completed, Cancelled }

/// <summary>One file in an SMB copy. Property changes may be raised from a worker thread (like TransferJob).</summary>
public sealed class SmbCopyItem : INotifyPropertyChanged
{
    private SmbCopyItemState _state;
    private long _bytesCopied;
    private string? _error;
    private string? _note;
    private string _destinationPath = "";

    public int Index { get; init; }
    /// <summary>Path relative to the source folder, or just the file name for a single-file copy.</summary>
    public string RelativePath { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public string DestinationPath { get => _destinationPath; set => Set(ref _destinationPath, value); }
    public long Size { get; init; }
    public long ActualBytes { get; private set; }

    public SmbCopyItemState State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(Progress));
        }
    }

    public long BytesCopied
    {
        get => _bytesCopied;
        set { if (Set(ref _bytesCopied, value)) OnPropertyChanged(nameof(Progress)); }
    }

    public string? Error { get => _error; set => Set(ref _error, value); }
    /// <summary>Extra outcome detail such as the new name after an automatic rename.</summary>
    public string? Note { get => _note; set => Set(ref _note, value); }

    public bool IsFinished => State is SmbCopyItemState.Completed or SmbCopyItemState.Skipped or SmbCopyItemState.Failed or SmbCopyItemState.Cancelled;
    public bool IsFailed => State == SmbCopyItemState.Failed;
    public double Progress => Size <= 0
        ? (State is SmbCopyItemState.Completed or SmbCopyItemState.Skipped ? 1 : 0)
        : Math.Clamp((double)BytesCopied / Size, 0, 1);

    internal void SetActualBytes(long value) => ActualBytes = value;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>The work list computed before bytes start moving.</summary>
public sealed class SmbCopyPlan
{
    public required IReadOnlyList<SmbCopyItem> Items { get; init; }
    /// <summary>Folders to create at the destination (including the destination root when copying a folder).</summary>
    public required IReadOnlyList<string> Directories { get; init; }
    public long TotalBytes { get; init; }
}

/// <summary>Progress snapshot reported to the UI. <see cref="Plan"/> is set on the Planned update.</summary>
public sealed record SmbCopyUpdate(SmbCopyPhase Phase, SmbCopyPlan? Plan, SmbCopyItem? Item, long ProcessedBytes, long TotalBytes,
    int FinishedFiles, int TotalFiles, double BytesPerSecond);

public sealed class SmbCopyResult
{
    public required SmbCopyPlan Plan { get; init; }
    public IReadOnlyList<SmbCopyItem> Items => Plan.Items;
    public bool Cancelled { get; init; }
    public TimeSpan Elapsed { get; init; }
    public int CompletedCount => Items.Count(i => i.State == SmbCopyItemState.Completed);
    public int SkippedCount => Items.Count(i => i.State == SmbCopyItemState.Skipped);
    public int FailedCount => Items.Count(i => i.State == SmbCopyItemState.Failed);
    public int CancelledCount => Items.Count(i => i.State == SmbCopyItemState.Cancelled);
    public long BytesCopied => Items.Where(i => i.State == SmbCopyItemState.Completed).Sum(i => i.ActualBytes);
    public double AverageBytesPerSecond => Elapsed.TotalSeconds > 0 ? BytesCopied / Elapsed.TotalSeconds : 0;
}

/// <summary>
/// Copies files and folders over Windows file sharing (SMB) or between local folders. Each file is written to a
/// temporary name next to the target and renamed into place when complete, so a cancelled or failed copy never
/// leaves a half-written destination file. Large sequential 1 MiB buffers keep LAN copies fast. Existing files
/// follow the shared <see cref="ConflictPolicy"/> rules (ask, overwrite, skip, rename, overwrite if newer).
/// </summary>
public sealed class SmbCopyEngine
{
    private readonly ISmbConnector _connector;

    public SmbCopyEngine(ISmbConnector? connector = null) { _connector = connector ?? WindowsSmbConnector.Instance; }

    public async Task<SmbCopyResult> CopyAsync(SmbCopyRequest request, IProgress<SmbCopyUpdate>? progress = null,
        Func<TransferConflictRequest, CancellationToken, Task<TransferConflictResponse>>? ask = null, CancellationToken ct = default)
    {
        if (!SmbPath.TryParse(request.Source, out var source, out var error)) throw new SmbCopyException("Source path: " + error);
        if (!SmbPath.TryParse(request.Destination, out var dest, out var destError)) throw new SmbCopyException("Destination path: " + destError);

        var destIsDirHint = SmbPath.EndsWithSeparator(request.Destination);

        using var connections = new ConnectionSet(_connector);
        connections.Open(source, request.SourceCredentials);
        connections.Open(dest, request.DestinationCredentials);

        ct.ThrowIfCancellationRequested();

        var sourceIsDir = Directory.Exists(source.FullPath);
        if (!sourceIsDir && !File.Exists(source.FullPath))
            throw new SmbCopyException($"The source {source.FullPath} does not exist or cannot be reached.");

        var destExistsDir = Directory.Exists(dest.FullPath);
        var destExistsFile = !destExistsDir && File.Exists(dest.FullPath);

        var plan = BuildPlan(request, source, dest, sourceIsDir, destExistsDir, destExistsFile, destIsDirHint);
        progress?.Report(new SmbCopyUpdate(SmbCopyPhase.Planned, plan, null, 0, plan.TotalBytes, 0, plan.Items.Count, 0));

        var items = plan.Items;
        var bufferSize = Math.Clamp(request.BufferSize, 64 * 1024, 16 * 1024 * 1024);
        var reportIntervalMs = Math.Max(0, request.ProgressIntervalMs);
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        var clock = Stopwatch.StartNew();
        var reportClock = Stopwatch.StartNew();
        long lastReportMs = 0;
        long finishedBytes = 0;
        var finishedFiles = 0;
        ConflictDecision? applyToAll = null;
        var cancelled = false;

        void Report(SmbCopyPhase phase, SmbCopyItem? item, long currentBytes)
        {
            if (progress == null) return;
            var processed = finishedBytes + currentBytes;
            var seconds = clock.Elapsed.TotalSeconds;
            progress.Report(new SmbCopyUpdate(phase, phase == SmbCopyPhase.Planned ? plan : null, item, processed, plan.TotalBytes,
                finishedFiles, items.Count, seconds > 0 ? processed / seconds : 0));
        }

        try
        {
            foreach (var dir in plan.Directories)
            {
                ct.ThrowIfCancellationRequested();
                try { Directory.CreateDirectory(dir); }
                catch (Exception ex) when (IsIo(ex)) { throw new SmbCopyException($"Could not create the folder {dir}: {Describe(ex)}", ex); }
            }

            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }

                try
                {
                    var destPath = item.DestinationPath;
                    var srcInfo = new FileInfo(item.SourcePath);
                    if (!srcInfo.Exists) throw new FileNotFoundException("The source file disappeared before it was copied.", item.SourcePath);

                    if (File.Exists(destPath))
                    {
                        var outcome = await ResolveConflictAsync(request, item, destPath, srcInfo, ask, () => applyToAll, d => applyToAll = d, ct).ConfigureAwait(false);
                        if (outcome.Decision == ConflictDecision.Skip)
                        {
                            item.State = SmbCopyItemState.Skipped;
                            item.Note = "Already exists";
                            item.BytesCopied = 0;
                            finishedFiles++;
                            finishedBytes += item.Size;
                            Report(SmbCopyPhase.Copying, item, 0);
                            continue;
                        }
                        if (outcome.Decision == ConflictDecision.Rename && outcome.TargetName != Path.GetFileName(destPath))
                        {
                            var dir = Path.GetDirectoryName(destPath) ?? "";
                            destPath = Path.Combine(dir, outcome.TargetName);
                            item.DestinationPath = destPath;
                            item.Note = $"Saved as {outcome.TargetName}";
                        }
                    }

                    item.State = SmbCopyItemState.Copying;
                    item.BytesCopied = 0;
                    Report(SmbCopyPhase.Copying, item, 0);

                    var tempPath = destPath + ".sessionctrl-part";
                    try
                    {
                        var copied = await CopyOneAsync(item.SourcePath, tempPath, item, buffer, bufferSize, ct,
                            copiedSoFar =>
                            {
                                var ms = reportClock.ElapsedMilliseconds;
                                if (ms - lastReportMs >= reportIntervalMs)
                                {
                                    lastReportMs = ms;
                                    Report(SmbCopyPhase.Copying, item, copiedSoFar);
                                }
                            }).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();

                        if (File.Exists(destPath)) ClearReadOnly(destPath);
                        File.Move(tempPath, destPath, overwrite: true);
                        if (request.PreserveTimestamps) ApplyTimestamps(srcInfo, destPath);

                        item.SetActualBytes(copied);
                        item.BytesCopied = copied;
                        item.State = SmbCopyItemState.Completed;
                        finishedFiles++;
                        finishedBytes += copied;
                        Report(SmbCopyPhase.Copying, item, 0);
                    }
                    catch (OperationCanceledException)
                    {
                        TryDelete(tempPath);
                        item.State = SmbCopyItemState.Cancelled;
                        throw;
                    }
                    catch (Exception ex) when (IsIo(ex) || ex is SmbCopyException)
                    {
                        TryDelete(tempPath);
                        item.State = SmbCopyItemState.Failed;
                        item.Error = Describe(ex);
                        finishedFiles++;
                        finishedBytes += item.Size;
                        Report(SmbCopyPhase.Copying, item, 0);
                    }
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex) when (IsIo(ex))
                {
                    item.State = SmbCopyItemState.Failed;
                    item.Error = Describe(ex);
                    finishedFiles++;
                    finishedBytes += item.Size;
                    Report(SmbCopyPhase.Copying, item, 0);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (cancelled)
        {
            foreach (var item in items)
                if (item.State == SmbCopyItemState.Pending) item.State = SmbCopyItemState.Cancelled;
        }

        clock.Stop();
        progress?.Report(new SmbCopyUpdate(cancelled ? SmbCopyPhase.Cancelled : SmbCopyPhase.Completed, null, null,
            finishedBytes, plan.TotalBytes, finishedFiles, items.Count,
            clock.Elapsed.TotalSeconds > 0 ? finishedBytes / clock.Elapsed.TotalSeconds : 0));

        return new SmbCopyResult { Plan = plan, Cancelled = cancelled, Elapsed = clock.Elapsed };
    }

    // ------------------------------------------------------------------ planning

    private static SmbCopyPlan BuildPlan(SmbCopyRequest request, SmbPath source, SmbPath dest, bool sourceIsDir,
        bool destExistsDir, bool destExistsFile, bool destIsDirHint)
    {
        var items = new List<SmbCopyItem>();
        var directories = new List<string>();

        if (sourceIsDir)
        {
            if (destExistsFile)
                throw new SmbCopyException($"The destination {dest.FullPath} is a file. To copy a folder, choose a destination folder.");

            var srcRoot = SmbPath.NormalizeForCompare(source.FullPath);
            var destRoot = SmbPath.NormalizeForCompare(dest.FullPath);
            if (IsSameOrInside(srcRoot, destRoot))
                throw new SmbCopyException("The destination is the source folder or inside it. Choose a destination outside the source folder.");

            directories.Add(destRoot);

            List<string> sourceDirs, sourceFiles;
            try
            {
                sourceDirs = Directory.EnumerateDirectories(source.FullPath, "*", SearchOption.AllDirectories).ToList();
                sourceFiles = Directory.EnumerateFiles(source.FullPath, "*", SearchOption.AllDirectories).ToList();
            }
            catch (Exception ex) when (IsIo(ex))
            {
                throw new SmbCopyException($"Could not list the source folder {source.FullPath}: {Describe(ex)}", ex);
            }

            foreach (var dir in sourceDirs)
            {
                var rel = Path.GetRelativePath(source.FullPath, dir);
                directories.Add(Path.Combine(destRoot, rel));
            }
            foreach (var file in sourceFiles)
            {
                var rel = Path.GetRelativePath(source.FullPath, file);
                var info = new FileInfo(file);
                items.Add(new SmbCopyItem
                {
                    Index = items.Count, RelativePath = rel, SourcePath = file, DestinationPath = Path.Combine(destRoot, rel), Size = info.Length,
                });
            }
        }
        else
        {
            var name = Path.GetFileName(source.FullPath);
            var destFile = destExistsDir || destIsDirHint ? Path.Combine(dest.FullPath, name) : dest.FullPath;
            if (string.Equals(SmbPath.NormalizeForCompare(destFile), SmbPath.NormalizeForCompare(source.FullPath), StringComparison.OrdinalIgnoreCase))
                throw new SmbCopyException("The source and destination are the same file.");
            var parent = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(parent)) directories.Add(parent);
            var info = new FileInfo(source.FullPath);
            items.Add(new SmbCopyItem
            {
                Index = 0, RelativePath = name, SourcePath = source.FullPath, DestinationPath = destFile, Size = info.Length,
            });
        }

        return new SmbCopyPlan
        {
            Items = items,
            Directories = directories.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            TotalBytes = items.Sum(i => i.Size),
        };
    }

    private static bool IsSameOrInside(string root, string candidate)
    {
        var r = root.TrimEnd('\\');
        var c = candidate.TrimEnd('\\');
        return c.Equals(r, StringComparison.OrdinalIgnoreCase) || c.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ conflict handling

    private static async Task<ConflictOutcome> ResolveConflictAsync(SmbCopyRequest request, SmbCopyItem item, string destPath, FileInfo srcInfo,
        Func<TransferConflictRequest, CancellationToken, Task<TransferConflictResponse>>? ask,
        Func<ConflictDecision?> getApplyToAll, Action<ConflictDecision> setApplyToAll, CancellationToken ct)
    {
        var name = Path.GetFileName(destPath);
        var dir = Path.GetDirectoryName(destPath) ?? "";
        var dstInfo = new FileInfo(destPath);
        var sourceFacts = new FileFacts(item.Size, srcInfo.LastWriteTimeUtc);
        var existingFacts = new FileFacts(dstInfo.Length, dstInfo.LastWriteTimeUtc);
        bool Exists(string sibling) => File.Exists(Path.Combine(dir, sibling));

        var policy = request.ConflictPolicy;
        if (policy == ConflictPolicy.Ask && getApplyToAll() is { } remembered)
            return ConflictResolver.Resolve(FromDecision(remembered), name, sourceFacts, existingFacts, Exists);

        if (policy != ConflictPolicy.Ask)
            return ConflictResolver.Resolve(policy, name, sourceFacts, existingFacts, Exists);

        var response = ask == null
            ? new TransferConflictResponse(ConflictDecision.Skip, false)
            : await ask(new TransferConflictRequest(name, destPath, sourceFacts, existingFacts, false), ct).ConfigureAwait(false);
        if (response.ApplyToAll) setApplyToAll(response.Decision);
        return ConflictResolver.Resolve(ConflictPolicy.Ask, name, sourceFacts, existingFacts, Exists, () => response.Decision);
    }

    private static ConflictPolicy FromDecision(ConflictDecision decision) => decision switch
    {
        ConflictDecision.Overwrite => ConflictPolicy.Overwrite,
        ConflictDecision.Rename => ConflictPolicy.Rename,
        _ => ConflictPolicy.Skip,
    };

    // ------------------------------------------------------------------ file I/O

    private static async Task<long> CopyOneAsync(string sourcePath, string tempPath, SmbCopyItem item, byte[] buffer, int bufferSize,
        CancellationToken ct, Action<long> onProgress)
    {
        // bufferSize 1: no extra internal FileStream buffering; we move the whole 1 MiB buffer per call.
        await using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var n = await src.ReadAsync(buffer.AsMemory(0, bufferSize), ct).ConfigureAwait(false);
            if (n == 0) break;
            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            total += n;
            item.BytesCopied = total;
            onProgress(total);
        }
        await dst.FlushAsync(ct).ConfigureAwait(false);
        return total;
    }

    private static void ApplyTimestamps(FileInfo source, string destPath)
    {
        try { File.SetLastWriteTimeUtc(destPath, source.LastWriteTimeUtc); } catch (Exception ex) when (IsIo(ex)) { }
        try { File.SetCreationTimeUtc(destPath, source.CreationTimeUtc); } catch (Exception ex) when (IsIo(ex)) { }
    }

    private static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (IsIo(ex)) { }
    }

    private static bool IsIo(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access denied.",
        FileNotFoundException => "The file disappeared before it was copied.",
        DirectoryNotFoundException => "The folder does not exist.",
        IOException io when (io.HResult & 0xFFFF) is 0x70 or 0x27 => "The destination disk is full.",
        IOException io when (io.HResult & 0xFFFF) is 0x20 => "Another program is using the file.",
        IOException io when (io.HResult & 0xFFFF) is 0x21 => "The file is locked by another program.",
        SmbCopyException => ex.Message,
        _ => ex.Message,
    };

    /// <summary>Opens one temporary connection per distinct share and credential set, and closes them afterwards.</summary>
    private sealed class ConnectionSet : IDisposable
    {
        private readonly ISmbConnector _connector;
        private readonly List<(string Root, string User, string Password, IDisposable Handle)> _open = new();

        public ConnectionSet(ISmbConnector connector) { _connector = connector; }

        public void Open(SmbPath path, SmbCredentials? credentials)
        {
            if (!path.IsUnc || path.ShareRoot is not { } root || credentials == null || credentials.IsEmpty) return;
            foreach (var existing in _open)
                if (existing.Root.Equals(root, StringComparison.OrdinalIgnoreCase)
                    && existing.User == credentials.UserName && existing.Password == credentials.Password) return;
            _open.Add((root, credentials.UserName, credentials.Password, _connector.Connect(root, credentials.UserName, credentials.Password)));
        }

        public void Dispose()
        {
            for (var i = _open.Count - 1; i >= 0; i--)
            {
                try { _open[i].Handle.Dispose(); } catch (Exception) { /* best effort */ }
            }
            _open.Clear();
        }
    }
}
