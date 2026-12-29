namespace SessionCTRL.Core.Archives;

/// <summary>What to do when an extracted file already exists at the destination.</summary>
public enum ArchiveOverwritePolicy
{
    /// <summary>Ask the caller; the service treats it like Skip when used directly.</summary>
    Ask,
    Overwrite,
    Skip,
    Rename,
}

/// <summary>How adding files to an existing archive treats entries that are not part of the update.</summary>
public enum ArchiveUpdateMode
{
    /// <summary>Add new files and replace entries with the same name (7-Zip "Add and replace files").</summary>
    AddAndReplace,
    /// <summary>Only replace entries that already exist; new files are not added (7-Zip "Update and add files" without new names).</summary>
    UpdateExisting,
    /// <summary>Mirror the sources: entries not present in the sources are removed (7-Zip "Synchronize").</summary>
    Synchronize,
}

/// <summary>One entry (file, folder or link) listed inside an archive.</summary>
public sealed record ArchiveEntryModel(
    string Key,
    string Name,
    bool IsDirectory,
    long Size,
    long CompressedSize,
    DateTime? ModifiedUtc,
    bool IsEncrypted,
    string? LinkTarget = null,
    bool IsSplit = false)
{
    /// <summary>Forward-slash relative path inside the archive, trimmed of a trailing slash.</summary>
    public string Path => Key.TrimEnd('/');

    /// <summary>Compression ratio label, e.g. "42%"; "-" for folders or unknown sizes.</summary>
    public string RatioText => IsDirectory || Size <= 0 ? "-" : ArchiveVolumeSize.FormatRatio(CompressedSize, Size);
}

/// <summary>The result of listing an archive: format, volumes and all entries.</summary>
public sealed class ArchiveListing
{
    public string ArchivePath { get; init; } = "";
    public ArchiveFormat Format { get; init; }
    public IReadOnlyList<string> Volumes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ArchiveEntryModel> Entries { get; init; } = Array.Empty<ArchiveEntryModel>();
    public bool IsSolid { get; init; }
    public bool IsEncrypted { get; init; }
    public bool UsedSequentialReader { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public long TotalSize => Entries.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size));
    public long TotalCompressedSize => Entries.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.CompressedSize));
    public int FileCount => Entries.Count(e => !e.IsDirectory);
    public int FolderCount => Entries.Count(e => e.IsDirectory);

    /// <summary>Total size on disk of every volume part.</summary>
    public long ArchiveBytes
    {
        get
        {
            long sum = 0;
            foreach (var v in Volumes)
            {
                try { sum += new FileInfo(v).Length; } catch (Exception) { }
            }
            return sum;
        }
    }
}

/// <summary>Options for extracting entries.</summary>
public sealed class ArchiveExtractOptions
{
    public string DestinationFolder { get; set; } = "";
    public ArchiveOverwritePolicy Overwrite { get; set; } = ArchiveOverwritePolicy.Ask;
    public string? Password { get; set; }
    /// <summary>Keep the folder structure stored in the archive. When false every file is extracted flat into the destination.</summary>
    public bool KeepPaths { get; set; } = true;
    public bool PreserveTimestamps { get; set; } = true;
    /// <summary>Only extract entries whose <see cref="ArchiveEntryModel.Path"/> is in this set; null extracts everything.</summary>
    public IReadOnlySet<string>? SelectedPaths { get; set; }
    /// <summary>When true, folder entries are created even when empty.</summary>
    public bool CreateEmptyFolders { get; set; } = true;
    /// <summary>When true and the archive is a split volume set, delete every volume part after a successful extraction.</summary>
    public bool DeleteVolumesAfterExtract { get; set; }
}

/// <summary>Options for creating an archive or adding files to an existing one.</summary>
public sealed class ArchiveCreateOptions
{
    public ArchiveFormat Format { get; set; } = ArchiveFormat.Zip;
    /// <summary>0 (store) to 9 (maximum).</summary>
    public int CompressionLevel { get; set; } = 5;
    public string? Password { get; set; }
    /// <summary>When greater than zero the finished archive is split into parts of at most this many bytes: name.001, name.002, …</summary>
    public long VolumeSizeBytes { get; set; }
    public ArchiveUpdateMode UpdateMode { get; set; } = ArchiveUpdateMode.AddAndReplace;
}

/// <summary>What the engine is doing right now.</summary>
public enum ArchivePhase { Idle, Scanning, Reading, Extracting, Compressing, Testing, Splitting, Done }

/// <summary>
/// Cooperative pause switch for long archive operations. The engine's worker thread calls <see cref="WaitIfPaused"/>
/// between chunks (inside file reads and between entries); pausing parks that thread until <see cref="Resume"/> is called
/// or the operation's cancellation token fires (which throws <see cref="OperationCanceledException"/> and aborts the
/// operation). Safe to use from any thread: the UI calls Pause/Resume while the worker waits.
/// </summary>
public sealed class ArchivePauseGate
{
    private readonly ManualResetEventSlim _resume = new(initialState: true);
    private int _paused;

    public bool IsPaused => Volatile.Read(ref _paused) == 1;

    public void Pause()
    {
        if (Interlocked.Exchange(ref _paused, 1) == 1) return;
        _resume.Reset();
    }

    public void Resume()
    {
        if (Interlocked.Exchange(ref _paused, 0) == 0) return;
        _resume.Set();
    }

    /// <summary>Blocks while paused (and throws when cancelled meanwhile); returns immediately when running.</summary>
    public void WaitIfPaused(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _paused) == 0) return;
        ct.ThrowIfCancellationRequested();
        _resume.Wait(ct);
        ct.ThrowIfCancellationRequested();
    }
}

/// <summary>Progress snapshot reported while an archive operation runs.</summary>
public sealed record ArchiveProgress(ArchivePhase Phase, long CompletedBytes, long TotalBytes, string CurrentItem, int FilesDone, int FilesTotal)
{
    public double Percent => TotalBytes > 0 ? Math.Clamp(100d * CompletedBytes / TotalBytes, 0, 100) : (Phase == ArchivePhase.Done ? 100 : 0);
}

/// <summary>Outcome of an extract, create, update or test operation.</summary>
public sealed class ArchiveResult
{
    public bool Success { get; set; } = true;
    public string Message { get; set; } = "";
    /// <summary>Archive file or volume paths produced by the operation.</summary>
    public List<string> ArchivePaths { get; set; } = new();
    public int FilesProcessed { get; set; }
    public int EntriesExtracted { get; set; }
    public int FoldersExtracted { get; set; }
    public int Skipped { get; set; }
    public long BytesProcessed { get; set; }
    public int Failures { get; set; }
    public List<string> Warnings { get; set; } = new();
    /// <summary>Split archive volume files deleted after extraction (only when DeleteVolumesAfterExtract was requested).</summary>
    public List<string> DeletedVolumes { get; set; } = new();
    public TimeSpan Elapsed { get; set; }
}

/// <summary>Base error type for archive operations; the message is safe to show to the user.</summary>
public class ArchiveOperationException : Exception
{
    public ArchiveOperationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Wrong or missing password for an encrypted archive.</summary>
public sealed class ArchivePasswordException : ArchiveOperationException
{
    public ArchivePasswordException(string message = "The archive is password protected or the password is incorrect.", Exception? inner = null) : base(message, inner) { }
}

/// <summary>The file is not a supported archive or is damaged.</summary>
public sealed class ArchiveFormatException : ArchiveOperationException
{
    public ArchiveFormatException(string message, Exception? inner = null) : base(message, inner) { }
}
