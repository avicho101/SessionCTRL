using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.Zip;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.GZip;
using SharpCompress.Writers.SevenZip;
using SharpCompress.Writers.Tar;
using SharpCompress.Writers.Zip;
using SessionCTRL.Core.Archives;
using ArchiveOperationException = SessionCTRL.Core.Archives.ArchiveOperationException;
using CryptographicException = System.Security.Cryptography.CryptographicException;
using ZlZipEntry = ICSharpCode.SharpZipLib.Zip.ZipEntry;
using ZlZipFile = ICSharpCode.SharpZipLib.Zip.ZipFile;
using ZlZipOutputStream = ICSharpCode.SharpZipLib.Zip.ZipOutputStream;

namespace SessionCTRL.Infrastructure.Archives;

/// <summary>
/// The Archive Manager engine: lists, extracts, creates, updates, splits and tests archives through SharpCompress.
/// Reading supports ZIP, 7z, RAR/RAR5, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, BZ2, XZ, ZST and LZIP, including
/// numbered split volumes such as <c>name.7z.001</c>. Creating supports 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ,
/// optionally split into numbered volumes (.001, .002, …).
/// </summary>
public sealed class ArchiveEngine
{
    public const string TempPrefix = ".sessionctrl-archive-";
    private const int BufferSize = 128 * 1024;

    // =================================================================== listing

    /// <summary>Opens the archive and returns its format, volumes and every entry.</summary>
    public Task<ArchiveListing> ListAsync(string archivePath, string? password = null, CancellationToken ct = default)
        => Task.Run(() => List(archivePath, password, ct), ct);

    public ArchiveListing List(string archivePath, string? password = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) throw new ArchiveFormatException("No archive was selected.");
        var volumes = ResolveParts(archivePath);
        if (volumes.Count == 0 || !File.Exists(volumes[0])) throw new ArchiveFormatException($"The archive was not found: {archivePath}");
        var format = DetectFormat(archivePath, volumes[0]);
        var warnings = new List<string>();
        var entries = new List<ArchiveEntryModel>();
        using var old = OldArchive.Open(volumes, format, MakeReaderOptions(password), allowSequentialFallback: true);
        var encrypted = old.Encrypted || old.AnyEncryptedEntries;
        foreach (var e in old.Enumerate())
        {
            ct.ThrowIfCancellationRequested();
            var key = e.Key;
            if (string.IsNullOrEmpty(key) && ArchiveFormats.IsSingleFileFormat(format))
                key = Path.GetFileName(archivePath);
            var isDir = e.IsDirectory || key.EndsWith('/');
            if (!string.IsNullOrEmpty(key) && !isDir && !ArchivePath.IsSafe(key)) warnings.Add($"Unsafe path in archive: {key}");
            entries.Add(new ArchiveEntryModel(key, ArchivePath.DisplayName(key), isDir, e.Size, e.CompressedSize, e.ModifiedUtc, e.IsEncrypted, e.LinkTarget, e.IsSplit));
        }
        if (string.IsNullOrEmpty(password) && entries.Any(e => e.IsEncrypted) && (old.Encrypted || old.Sequential))
            throw new ArchivePasswordException();

        return new ArchiveListing
        {
            ArchivePath = archivePath,
            Format = format,
            Volumes = volumes,
            Entries = entries,
            IsSolid = old.Solid,
            IsEncrypted = encrypted,
            UsedSequentialReader = old.Sequential,
            Warnings = warnings,
        };
    }

    /// <summary>Reads one entry into memory (used for previews and small files). Fails when the entry is larger than <paramref name="maxBytes"/>.</summary>
    public Task<byte[]> ReadEntryAsync(string archivePath, string entryKey, string? password = null, int maxBytes = 64 * 1024 * 1024, CancellationToken ct = default)
        => Task.Run(() =>
        {
            var volumes = ResolveParts(archivePath);
            if (volumes.Count == 0) throw new ArchiveFormatException($"The archive was not found: {archivePath}");
            var format = DetectFormat(archivePath, volumes[0]);
            var wanted = entryKey.TrimEnd('/');
            using var old = OldArchive.Open(volumes, format, MakeReaderOptions(password), allowSequentialFallback: true);
            foreach (var e in old.Enumerate())
            {
                ct.ThrowIfCancellationRequested();
                var k = e.Key.TrimEnd('/');
                if (!string.Equals(k, wanted, StringComparison.Ordinal) && !(string.IsNullOrEmpty(k) && ArchiveFormats.IsSingleFileFormat(format))) continue;
                if (e.IsDirectory) return Array.Empty<byte>();
                if (e.Size > maxBytes) throw new ArchiveOperationException($"The entry is larger than {ArchiveVolumeSize.Format(maxBytes)} and is too big to preview.");
                using var s = e.OpenStream();
                using var ms = new MemoryStream();
                var buffer = new byte[BufferSize];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    ms.Write(buffer, 0, n);
                    if (ms.Length > maxBytes) throw new ArchiveOperationException($"The entry is larger than {ArchiveVolumeSize.Format(maxBytes)} and is too big to preview.");
                }
                return ms.ToArray();
            }
            throw new ArchiveOperationException($"The entry was not found in the archive: {ArchivePath.DisplayName(entryKey)}");
        }, ct);

    // =================================================================== extraction

    /// <summary>Extracts the archive (or selected entries) honoring overwrite policy, sanitised paths, cancellation and an optional pause gate.</summary>
    public Task<ArchiveResult> ExtractAsync(string archivePath, ArchiveExtractOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
        => Task.Run(() => Extract(archivePath, options, progress, ct, pause), ct);

    public ArchiveResult Extract(string archivePath, ArchiveExtractOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
    {
        if (string.IsNullOrWhiteSpace(options.DestinationFolder)) throw new ArchiveOperationException("Choose a destination folder.");
        var started = DateTime.UtcNow;
        var volumes = ResolveParts(archivePath);
        if (volumes.Count == 0 || !File.Exists(volumes[0])) throw new ArchiveFormatException($"The archive was not found: {archivePath}");
        var format = DetectFormat(archivePath, volumes[0]);
        var destRoot = Path.GetFullPath(options.DestinationFolder);
        Directory.CreateDirectory(destRoot);

        using var metaSource = OldArchive.Open(volumes, format, MakeReaderOptions(options.Password), allowSequentialFallback: true);
        var meta = metaSource.Enumerate().ToList();
        if (string.IsNullOrEmpty(options.Password) && meta.Any(e => e.IsEncrypted) && (metaSource.Encrypted || metaSource.Sequential))
            throw new ArchivePasswordException();
        var sequential = metaSource.Sequential;
        var singleFile = ArchiveFormats.IsSingleFileFormat(format);
        var defaultName = StripArchiveExtension(Path.GetFileName(archivePath), format);
        var selected = meta.Where(e => IsSelected(e.Key, options.SelectedPaths)).ToList();
        var filesTotal = selected.Count(e => !e.IsDirectory && string.IsNullOrEmpty(e.LinkTarget));
        long total = selected.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size));

        var result = new ArchiveResult();
        var reporter = new ProgressReporter(progress);
        var filesDone = 0;
        reporter.Report(ArchivePhase.Extracting, 0, total, "", 0, filesTotal);

        void Handle(OldEntry entry, Func<Stream> open)
        {
            ct.ThrowIfCancellationRequested();
            pause?.WaitIfPaused(ct);
            var rawKey = entry.Key;
            if (string.IsNullOrEmpty(rawKey) && singleFile) rawKey = defaultName;
            var isDir = entry.IsDirectory || rawKey.EndsWith('/');

            // Symbolic links inside archives are never followed or recreated: they are a common escape vector.
            if (!isDir && !string.IsNullOrEmpty(entry.LinkTarget))
            {
                result.Skipped++;
                result.Warnings.Add($"Skipped symbolic link: {rawKey}");
                return;
            }
            var sanitized = ArchivePath.Sanitize(rawKey);
            if (sanitized == null)
            {
                result.Skipped++;
                result.Warnings.Add($"Skipped unsafe entry: {rawKey}");
                return;
            }
            var target = ArchivePath.Resolve(destRoot, rawKey, options.KeepPaths);
            if (target == null)
            {
                result.Skipped++;
                result.Warnings.Add($"Skipped entry outside the destination: {rawKey}");
                return;
            }
            if (isDir)
            {
                if (options.CreateEmptyFolders && options.KeepPaths)
                {
                    if (File.Exists(target)) { result.Skipped++; result.Warnings.Add($"Skipped folder (a file has the same name): {rawKey}"); return; }
                    Directory.CreateDirectory(target);
                    result.FoldersExtracted++;
                }
                return;
            }
            if (File.Exists(target))
            {
                if (options.Overwrite == ArchiveOverwritePolicy.Rename) target = ArchivePath.MakeUnique(target);
                else if (options.Overwrite == ArchiveOverwritePolicy.Overwrite) { }
                else // Skip, and Ask without a pre-resolved decision, never overwrite silently
                {
                    result.Skipped++;
                    filesDone++;
                    reporter.Report(ArchivePhase.Extracting, reporter.Completed, total, sanitized, filesDone, filesTotal);
                    return;
                }
            }
            if (Directory.Exists(target))
            {
                result.Skipped++;
                result.Warnings.Add($"Skipped file (a folder has the same name): {rawKey}");
                return;
            }
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = target + ".sessionctrl-part";
            try
            {
                using (var src = open())
                using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
                {
                    var buffer = new byte[BufferSize];
                    while (true)
                    {
                        // Checked per chunk (not per file) so Cancel and Pause act mid-file on large or slow entries.
                        ct.ThrowIfCancellationRequested();
                        pause?.WaitIfPaused(ct);
                        var n = src.Read(buffer, 0, buffer.Length);
                        if (n <= 0) break;
                        ct.ThrowIfCancellationRequested();
                        fs.Write(buffer, 0, n);
                        reporter.AddBytes(n);
                    }
                }
                if (options.PreserveTimestamps && entry.ModifiedUtc is { } mtime)
                {
                    try { File.SetLastWriteTimeUtc(temp, mtime); } catch (Exception) { }
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
            }
            catch (OperationCanceledException)
            {
                TryDelete(temp);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                if (IsPasswordError(ex)) throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
                throw new ArchiveOperationException($"Extracting “{sanitized}” failed: {ex.Message}", ex);
            }
            result.EntriesExtracted++;
            result.FilesProcessed++;
            filesDone++;
            reporter.Report(ArchivePhase.Extracting, reporter.Completed, total, sanitized, filesDone, filesTotal);
        }

        if (!sequential)
        {
            // Random access: every entry can be opened independently from the live archive.
            foreach (var entry in metaSource.Enumerate())
            {
                if (!IsSelected(entry.Key, options.SelectedPaths)) continue;
                var e = entry;
                Handle(e, () => e.OpenStream());
            }
        }
        else
        {
            // Sequential formats (tar.gz, tar.bz2, raw gz/bz2): one forward pass over a fresh reader.
            using var reader = OldArchive.Open(volumes, format, MakeReaderOptions(options.Password), allowSequentialFallback: true);
            foreach (var entry in reader.Enumerate())
            {
                if (!IsSelected(entry.Key, options.SelectedPaths)) continue;
                var e = entry;
                Handle(e, () => e.OpenStream());
            }
        }

        reporter.Report(ArchivePhase.Done, Math.Max(total, reporter.Completed), Math.Max(total, reporter.Completed), "", filesTotal, filesTotal);
        result.BytesProcessed = reporter.Completed;
        result.Elapsed = DateTime.UtcNow - started;
        result.Message = result.EntriesExtracted == 0 && result.FoldersExtracted == 0
            ? (result.Skipped > 0 ? "Nothing was extracted (existing files were skipped)." : "The archive contains no files to extract.")
            : $"Extracted {result.EntriesExtracted} file{(result.EntriesExtracted == 1 ? "" : "s")}" + (result.Skipped > 0 ? $", skipped {result.Skipped}" : "") + $" ({ArchiveVolumeSize.Format(result.BytesProcessed)}).";
        if (options.DeleteVolumesAfterExtract && volumes.Count > 1 && (result.EntriesExtracted > 0 || result.FoldersExtracted > 0))
        {
            // Release the archive readers before deleting the volume files they were opened from.
            metaSource.Dispose();
            var failed = new List<string>();
            foreach (var v in volumes)
            {
                try
                {
                    if (File.Exists(v)) { File.Delete(v); result.DeletedVolumes.Add(v); }
                }
                catch (Exception ex)
                {
                    failed.Add($"{Path.GetFileName(v)}: {ex.Message}");
                }
            }
            if (result.DeletedVolumes.Count > 0)
                result.Message += $" Deleted {result.DeletedVolumes.Count} split archive volume{(result.DeletedVolumes.Count == 1 ? "" : "s")}.";
            if (failed.Count > 0)
            {
                var warning = "Could not delete split archive parts: " + string.Join("; ", failed) + ".";
                result.Warnings.Add(warning);
                result.Message += " " + warning;
            }
        }
        return result;
    }

    private static bool IsSelected(string key, IReadOnlySet<string>? selected)
    {
        if (selected == null) return true;
        var path = (key ?? "").TrimEnd('/');
        if (selected.Contains(path)) return true;
        // Selecting a folder selects everything inside it.
        var slash = path.LastIndexOf('/');
        while (slash > 0)
        {
            path = path[..slash];
            if (selected.Contains(path)) return true;
            slash = path.LastIndexOf('/');
        }
        return false;
    }

    // =================================================================== create / update

    /// <summary>Creates a new archive from files and folders, or adds to / updates an existing archive, optionally splitting it into volumes. Cancellation and pause are honoured chunk by chunk inside files.</summary>
    public Task<ArchiveResult> CreateOrUpdateAsync(string archivePath, IReadOnlyList<string> sources, ArchiveCreateOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
        => Task.Run(() => CreateOrUpdate(archivePath, sources, options, progress, ct, pause), ct);

    public ArchiveResult CreateOrUpdate(string archivePath, IReadOnlyList<string> sources, ArchiveCreateOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) throw new ArchiveOperationException("Choose a file name for the archive.");
        if (sources == null || sources.Count == 0) throw new ArchiveOperationException("Add at least one file or folder to the archive.");
        foreach (var s in sources)
            if (!File.Exists(s) && !Directory.Exists(s)) throw new ArchiveOperationException($"Source not found: {s}");

        var started = DateTime.UtcNow;
        var result = new ArchiveResult();
        var reporter = new ProgressReporter(progress);
        archivePath = Path.GetFullPath(archivePath);
        var dirOfArchive = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(dirOfArchive)) Directory.CreateDirectory(dirOfArchive);

        var existingParts = ExistingArchiveParts(archivePath);
        var exists = existingParts.Count > 0;
        var format = options.Format != ArchiveFormat.Auto ? options.Format : exists ? DetectFormat(archivePath, existingParts[0]) : ArchiveFormats.DetectFromPath(archivePath);
        if (format == ArchiveFormat.Auto) format = ArchiveFormat.Zip;
        if (!ArchiveFormats.Info(format).CanCreate)
            throw new ArchiveOperationException($"{ArchiveFormats.FormatToken(format).ToUpperInvariant()} archives are read-only in SessionCTRL: they can be opened and extracted, but only 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ can be created or updated.");
        if (!string.IsNullOrEmpty(options.Password) && format != ArchiveFormat.Zip)
            throw new ArchiveOperationException("Password protection is only supported for ZIP archives. Choose ZIP to create a password-protected archive.");

        reporter.Report(ArchivePhase.Scanning, 0, 0, "Scanning sources", 0, 0);
        var items = CollectSourceItems(sources, archivePath, format, result.Warnings, ct, pause);

        // Read the existing entries (metadata first; streams are read in a second pass while writing).
        var oldEntries = new List<OldEntry>();
        var oldSequential = false;
        ArchiveFormat oldFormat = format;
        ReaderOptions readerOptions = MakeReaderOptions(options.Password);
        if (exists)
        {
            oldFormat = DetectFormat(archivePath, existingParts[0]);
            if (!ArchiveFormats.Info(oldFormat).CanCreate)
                throw new ArchiveOperationException($"{ArchiveFormats.FormatToken(oldFormat).ToUpperInvariant()} archives are read-only in SessionCTRL. Extract the archive and create a new one instead.");
            format = oldFormat;
            using var meta = OldArchive.Open(existingParts, oldFormat, readerOptions, allowSequentialFallback: true);
            oldSequential = meta.Sequential;
            oldEntries = meta.Enumerate().ToList();
            if (string.IsNullOrEmpty(options.Password) && oldEntries.Any(e => e.IsEncrypted)) throw new ArchivePasswordException();
            if (oldEntries.Count == 0 && oldSequential)
            {
                // Some single-stream formats have no seekable index; that is fine, nothing to keep.
            }
        }
        else
        {
            readerOptions = MakeReaderOptions(null);
        }
        var singleFile = ArchiveFormats.IsSingleFileFormat(format);
        if (singleFile && items.Any(i => i.IsDirectory)) throw new ArchiveOperationException("Gzip compresses a single file, not a folder. Choose 7z, ZIP or TAR to compress folders.");
        if (singleFile && items.Count > 1) throw new ArchiveOperationException("Gzip compresses a single file. Select exactly one file.");
        if (items.Count == 0) throw new ArchiveOperationException("The selected folders are empty — there is nothing to compress.");

        // Decide what the new archive contains.
        var sourceByPath = new Dictionary<string, SourceItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items) sourceByPath[it.EntryPath.TrimEnd('/')] = it;

        var keepOld = exists && options.UpdateMode != ArchiveUpdateMode.Synchronize;
        var oldToWrite = new List<OldEntry>();
        var sourcesToWrite = new List<SourceItem>(items);
        if (keepOld)
        {
            var existingPaths = new HashSet<string>(oldEntries.Where(e => !e.IsDirectory).Select(e => e.Key.TrimEnd('/')), StringComparer.OrdinalIgnoreCase);
            if (options.UpdateMode == ArchiveUpdateMode.UpdateExisting)
            {
                // Only files whose names already exist in the archive are replaced; new names are not added.
                sourcesToWrite = items.Where(i => existingPaths.Contains(i.EntryPath.TrimEnd('/')) && !i.IsDirectory).ToList();
                if (sourcesToWrite.Count == 0)
                    throw new ArchiveOperationException("Update existing only replaces files that are already in the archive, and none of the selected files match.");
            }
            var replaced = new HashSet<string>(sourcesToWrite.Where(i => !i.IsDirectory).Select(i => i.EntryPath.TrimEnd('/')), StringComparer.OrdinalIgnoreCase);
            foreach (var e in oldEntries)
            {
                if (singleFile) { if (replaced.Count > 0) break; oldToWrite.Add(e); continue; }
                if (e.IsDirectory) { oldToWrite.Add(e); continue; }
                if (replaced.Contains(e.Key.TrimEnd('/'))) continue; // superseded by the new source file
                oldToWrite.Add(e);
            }
        }

        long total = oldToWrite.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size)) + sourcesToWrite.Where(i => !i.IsDirectory).Sum(i => i.Size);
        var filesTotal = oldToWrite.Count(e => !e.IsDirectory) + sourcesToWrite.Count(i => !i.IsDirectory);
        var filesDone = 0;
        reporter.Report(ArchivePhase.Compressing, 0, total, "", 0, filesTotal);

        var temp = Path.Combine(string.IsNullOrEmpty(dirOfArchive) ? "." : dirOfArchive, TempPrefix + Guid.NewGuid().ToString("N")[..10] + ".tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.SequentialScan))
            {
                var writer = OpenWriter(fs, format, options.CompressionLevel, options.Password);
                try
                {
                    // 1. Kept entries from the existing archive, streamed entry by entry.
                    if (oldToWrite.Count > 0)
                    {
                        if (!oldSequential)
                        {
                            // Stream each kept entry straight from the old archive in its original order.
                            var keepKeys = new HashSet<string>(oldToWrite.Select(e => e.Key), StringComparer.Ordinal);
                            using var oldArchive = OldArchive.Open(existingParts, oldFormat, readerOptions, allowSequentialFallback: false);
                            foreach (var e in oldArchive.Enumerate())
                            {
                                ct.ThrowIfCancellationRequested();
                                pause?.WaitIfPaused(ct);
                                if (!keepKeys.Contains(e.Key)) continue;
                                if (e.IsDirectory) { if (!singleFile) writer.WriteDirectory(EnsureTrailingSlash(e.Key), e.ModifiedUtc); continue; }
                                using var s = e.OpenStream();
                                using var counted = new ProgressReadStream(s, n => reporter.AddBytes(n), e.Size, ct, pause);
                                reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, e.Key, filesDone, filesTotal);
                                writer.Write(e.Key, counted, e.ModifiedUtc);
                                filesDone++;
                                reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, e.Key, filesDone, filesTotal);
                            }
                        }
                        else
                        {
                            // Sequential formats (tar.gz / tar.bz2): one forward pass over the old archive, writing only kept entries.
                            var keepKeys = new HashSet<string>(oldToWrite.Select(e => e.Key), StringComparer.Ordinal);
                            using var streamOld = OldArchive.Open(existingParts, oldFormat, readerOptions, allowSequentialFallback: true);
                            foreach (var e in streamOld.Enumerate())
                            {
                                ct.ThrowIfCancellationRequested();
                                pause?.WaitIfPaused(ct);
                                if (!keepKeys.Contains(e.Key)) continue;
                                if (e.IsDirectory) { writer.WriteDirectory(EnsureTrailingSlash(e.Key), e.ModifiedUtc); continue; }
                                using var s = e.OpenStream();
                                using var counted = new ProgressReadStream(s, n => reporter.AddBytes(n), e.Size, ct, pause);
                                reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, e.Key, filesDone, filesTotal);
                                writer.Write(e.Key, counted, e.ModifiedUtc);
                                filesDone++;
                                reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, e.Key, filesDone, filesTotal);
                            }
                        }
                    }

                    // 2. New / replaced files and (implicit) folders from the sources.
                    var writtenDirs = new HashSet<string>(oldToWrite.Where(e => e.IsDirectory).Select(e => e.Key.TrimEnd('/')), StringComparer.OrdinalIgnoreCase);
                    foreach (var it in sourcesToWrite)
                    {
                        ct.ThrowIfCancellationRequested();
                        pause?.WaitIfPaused(ct);
                        if (it.IsDirectory)
                        {
                            if (singleFile) continue;
                            if (writtenDirs.Add(it.EntryPath.TrimEnd('/')))
                                writer.WriteDirectory(EnsureTrailingSlash(it.EntryPath), it.ModifiedUtc);
                            continue;
                        }
                        if (!singleFile)
                        {
                            // Make sure parent folders exist as explicit entries (keeps empty folder structure and is friendlier to other tools).
                            var parent = ArchivePath.ParentFolder(it.EntryPath);
                            var chain = new List<string>();
                            while (!string.IsNullOrEmpty(parent)) { chain.Add(parent); parent = ArchivePath.ParentFolder(parent); }
                            for (var i = chain.Count - 1; i >= 0; i--)
                                if (writtenDirs.Add(chain[i])) writer.WriteDirectory(EnsureTrailingSlash(chain[i]), it.ModifiedUtc);
                        }
                        using var src = new FileStream(it.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
                        using var counted = new ProgressReadStream(src, n => reporter.AddBytes(n), it.Size, ct, pause);
                        reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, it.EntryPath, filesDone, filesTotal);
                        writer.Write(it.EntryPath, counted, it.ModifiedUtc);
                        filesDone++;
                        reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, it.EntryPath, filesDone, filesTotal);
                    }
                }
                finally
                {
                    // Cancelling mid-entry can leave the writer unable to finish its central directory; the temp file is discarded
                    // either way, so a dispose error during cancellation must never hide the OperationCanceledException.
                    try { writer.Dispose(); } catch (Exception) when (ct.IsCancellationRequested) { }
                }
            }

            // 3. Replace the old archive, splitting into volumes when requested.
            if (options.VolumeSizeBytes > 0)
            {
                ct.ThrowIfCancellationRequested();
                reporter.Report(ArchivePhase.Splitting, 0, 0, "Splitting into volumes", filesDone, filesTotal);
                foreach (var p in existingParts) TryDelete(p);
                TryDelete(archivePath);
                var parts = SplitIntoVolumes(temp, archivePath, options.VolumeSizeBytes, ct, pause);
                TryDelete(temp);
                result.ArchivePaths.AddRange(parts);
                result.Message = $"Created {parts.Count} volume{(parts.Count == 1 ? "" : "s")} ({ArchiveVolumeSize.Format(options.VolumeSizeBytes)} each)";
            }
            else
            {
                foreach (var p in existingParts) TryDelete(p);
                TryDelete(archivePath);
                File.Move(temp, archivePath, overwrite: true);
                result.ArchivePaths.Add(archivePath);
                result.Message = exists ? "Archive updated" : "Archive created";
            }
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            TryDelete(temp);
            throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        reporter.Report(ArchivePhase.Done, Math.Max(total, reporter.Completed), Math.Max(total, reporter.Completed), "", filesTotal, filesTotal);
        result.FilesProcessed = filesDone;
        result.BytesProcessed = reporter.Completed;
        result.Elapsed = DateTime.UtcNow - started;
        return result;
    }

    /// <summary>Deletes entries (folders delete everything below them) by rewriting the archive atomically.</summary>
    public Task<ArchiveResult> DeleteEntriesAsync(string archivePath, IReadOnlyCollection<string> paths, string? password = null, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
        => Task.Run(() => Rewrite(archivePath, password, key =>
        {
            var k = key.TrimEnd('/');
            foreach (var p in paths)
            {
                var target = p.TrimEnd('/');
                if (string.Equals(k, target, StringComparison.OrdinalIgnoreCase)) return null;
                if (k.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase)) return null;
            }
            return key;
        }, progress, ct, pause), ct);

    /// <summary>Renames one entry (a folder renames everything below it) by rewriting the archive atomically.</summary>
    public Task<ArchiveResult> RenameEntryAsync(string archivePath, string entryPath, string newName, string? password = null, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
        => Task.Run(() =>
        {
            var cleanName = newName?.Trim() ?? "";
            if (cleanName.Length == 0 || cleanName.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || cleanName is "." or "..")
                throw new ArchiveOperationException("Enter a valid name without slashes or the characters \\ / : * ? \" < > |.");
            var target = entryPath.TrimEnd('/');
            var parent = ArchivePath.ParentFolder(target);
            var newPath = string.IsNullOrEmpty(parent) ? cleanName : parent + "/" + cleanName;
            return Rewrite(archivePath, password, key =>
            {
                var trailingSlash = key.EndsWith('/');
                var k = key.TrimEnd('/');
                string? mapped = null;
                if (string.Equals(k, target, StringComparison.OrdinalIgnoreCase)) mapped = newPath;
                else if (k.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase)) mapped = newPath + k[target.Length..];
                if (mapped == null) return key;
                return trailingSlash ? mapped + "/" : mapped;
            }, progress, ct, pause);
        }, ct);

    private ArchiveResult Rewrite(string archivePath, string? password, Func<string, string?> mapKey, IProgress<ArchiveProgress>? progress, CancellationToken ct, ArchivePauseGate? pause = null)
    {
        var started = DateTime.UtcNow;
        var parts = ExistingArchiveParts(archivePath);
        if (parts.Count == 0) throw new ArchiveFormatException($"The archive was not found: {archivePath}");
        var format = DetectFormat(archivePath, parts[0]);
        if (!ArchiveFormats.Info(format).CanCreate)
            throw new ArchiveOperationException($"{ArchiveFormats.FormatToken(format).ToUpperInvariant()} archives are read-only in SessionCTRL and cannot be modified. Extract the archive and create a new one instead.");
        long volumeSize = parts.Count > 1 && ArchiveFormats.TryGetSplitPart(parts[0], out _, out _) ? new FileInfo(parts[0]).Length : 0;
        var singleFile = ArchiveFormats.IsSingleFileFormat(format);
        var reporter = new ProgressReporter(progress);
        var result = new ArchiveResult();
        var dir = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? ".";
        var temp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N")[..10] + ".tmp");
        var readerOptions = MakeReaderOptions(password);

        // Metadata pass (also validates the password before touching anything).
        List<OldEntry> meta;
        bool sequential;
        using (var probe = OldArchive.Open(parts, format, readerOptions, allowSequentialFallback: true))
        {
            meta = probe.Enumerate().ToList();
            sequential = probe.Sequential;
            if (string.IsNullOrEmpty(password) && meta.Any(e => e.IsEncrypted)) throw new ArchivePasswordException();
        }
        long total = meta.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size));
        var filesTotal = meta.Count(e => !e.IsDirectory);
        var filesDone = 0;
        reporter.Report(ArchivePhase.Compressing, 0, total, "", 0, filesTotal);
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.SequentialScan))
            {
                var writer = OpenWriter(fs, format, 5, password);
                try
                {
                    if (!sequential)
                    {
                        using var oldArchive = OldArchive.Open(parts, format, readerOptions, allowSequentialFallback: false);
                        foreach (var e in oldArchive.Enumerate())
                        {
                            ct.ThrowIfCancellationRequested();
                            pause?.WaitIfPaused(ct);
                            var key = mapKey(e.Key);
                            if (key == null) continue;
                            if (e.IsDirectory) { if (!singleFile) writer.WriteDirectory(EnsureTrailingSlash(key), e.ModifiedUtc); continue; }
                            using var s = e.OpenStream();
                            using var counted = new ProgressReadStream(s, n => reporter.AddBytes(n), e.Size, ct, pause);
                            reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, key, filesDone, filesTotal);
                            writer.Write(key, counted, e.ModifiedUtc);
                            filesDone++;
                            reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, key, filesDone, filesTotal);
                        }
                    }
                    else
                    {
                        using var streamOld = OldArchive.Open(parts, format, readerOptions, allowSequentialFallback: true);
                        foreach (var e in streamOld.Enumerate())
                        {
                            ct.ThrowIfCancellationRequested();
                            pause?.WaitIfPaused(ct);
                            var key = mapKey(e.Key);
                            if (key == null) continue;
                            if (e.IsDirectory) { if (!singleFile) writer.WriteDirectory(EnsureTrailingSlash(key), e.ModifiedUtc); continue; }
                            using var s = e.OpenStream();
                            using var counted = new ProgressReadStream(s, n => reporter.AddBytes(n), e.Size, ct, pause);
                            reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, key, filesDone, filesTotal);
                            writer.Write(key, counted, e.ModifiedUtc);
                            filesDone++;
                            reporter.Report(ArchivePhase.Compressing, reporter.Completed, total, key, filesDone, filesTotal);
                        }
                    }
                }
                finally
                {
                    try { writer.Dispose(); } catch (Exception) when (ct.IsCancellationRequested) { }
                }
            }
            ct.ThrowIfCancellationRequested();
            foreach (var p in parts) TryDelete(p);
            TryDelete(archivePath);
            if (volumeSize > 0)
            {
                var newParts = SplitIntoVolumes(temp, archivePath, volumeSize, ct, pause);
                TryDelete(temp);
                result.ArchivePaths.AddRange(newParts);
            }
            else
            {
                File.Move(temp, archivePath, overwrite: true);
                result.ArchivePaths.Add(archivePath);
            }
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            TryDelete(temp);
            throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        reporter.Report(ArchivePhase.Done, total, total, "", filesTotal, filesTotal);
        result.FilesProcessed = filesTotal;
        result.BytesProcessed = total;
        result.Message = "Archive updated";
        result.Elapsed = DateTime.UtcNow - started;
        return result;
    }

    // =================================================================== test

    /// <summary>Reads every entry to verify the archive is intact (like 7-Zip's Test). Reports damaged entries instead of throwing.</summary>
    public Task<ArchiveResult> TestAsync(string archivePath, string? password = null, IProgress<ArchiveProgress>? progress = null, CancellationToken ct = default, ArchivePauseGate? pause = null)
        => Task.Run(() =>
        {
            var started = DateTime.UtcNow;
            var result = new ArchiveResult();
            var parts = ResolveParts(archivePath);
            if (parts.Count == 0 || !File.Exists(parts[0])) throw new ArchiveFormatException($"The archive was not found: {archivePath}");
            var format = DetectFormat(archivePath, parts[0]);
            var reporter = new ProgressReporter(progress);
            using var old = OldArchive.Open(parts, format, MakeReaderOptions(password), allowSequentialFallback: true);
            var meta = old.Enumerate().ToList();
            if (string.IsNullOrEmpty(password) && meta.Any(e => e.IsEncrypted)) throw new ArchivePasswordException();
            var filesTotal = meta.Count(e => !e.IsDirectory);
            long total = meta.Where(e => !e.IsDirectory).Sum(e => Math.Max(0, e.Size));
            reporter.Report(ArchivePhase.Testing, 0, total, "", 0, filesTotal);
            var done = 0;

            void TestOne(Func<Stream> open, string key)
            {
                try
                {
                    using var s = open();
                    var buf = new byte[BufferSize];
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        pause?.WaitIfPaused(ct);
                        var n = s.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        reporter.AddBytes(n);
                    }
                    result.FilesProcessed++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (IsPasswordError(ex)) throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
                    result.Failures++;
                    result.Warnings.Add($"Damaged entry “{ArchivePath.DisplayName(key)}”: {ex.Message}");
                }
                done++;
                reporter.Report(ArchivePhase.Testing, reporter.Completed, total, key, done, filesTotal);
            }

            if (!old.Sequential)
            {
                foreach (var e in old.Enumerate())
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.IsDirectory) continue;
                    var entry = e;
                    TestOne(() => entry.OpenStream(), e.Key);
                }
            }
            else
            {
                using var reader = OldArchive.Open(parts, format, MakeReaderOptions(password), allowSequentialFallback: true);
                foreach (var e in reader.Enumerate())
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.IsDirectory) continue;
                    TestOne(() => e.OpenStream(), e.Key);
                }
            }
            reporter.Report(ArchivePhase.Done, Math.Max(total, reporter.Completed), Math.Max(total, reporter.Completed), "", filesTotal, filesTotal);
            result.Success = result.Failures == 0;
            result.BytesProcessed = reporter.Completed;
            result.Elapsed = DateTime.UtcNow - started;
            result.Message = result.Success
                ? $"No errors found — {result.FilesProcessed} file{(result.FilesProcessed == 1 ? "" : "s")} tested."
                : $"{result.Failures} damaged entr{(result.Failures == 1 ? "y" : "ies")} found while testing {filesTotal} files.";
            return result;
        }, ct);

    // =================================================================== volume splitting

    /// <summary>Splits <paramref name="sourceFile"/> into <c>basePath.001</c>, <c>.002</c>, … parts of at most <paramref name="volumeSize"/> bytes and returns the part paths.</summary>
    public static IReadOnlyList<string> SplitIntoVolumes(string sourceFile, string basePath, long volumeSize, CancellationToken ct = default, ArchivePauseGate? pause = null)
    {
        if (volumeSize <= 0) throw new ArchiveOperationException("The volume size must be greater than zero.");
        var produced = new List<string>();
        try
        {
            using var input = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
            var buffer = new byte[BufferSize];
            var index = 1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var part = basePath + "." + index.ToString("000");
                using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan);
                produced.Add(part);
                long remaining = volumeSize;
                var atEnd = false;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    pause?.WaitIfPaused(ct);
                    var want = (int)Math.Min(buffer.Length, remaining);
                    var read = input.Read(buffer, 0, want);
                    if (read <= 0) { atEnd = true; break; }
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }
                index++;
                if (atEnd || input.Position >= input.Length) break;
            }
            return produced;
        }
        catch
        {
            foreach (var p in produced) TryDelete(p);
            throw;
        }
    }

    // =================================================================== helpers

    /// <summary>Returns the existing archive file(s): a split archive's parts, or the single archive file. Empty when the archive does not exist.</summary>
    public static IReadOnlyList<string> ExistingArchiveParts(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) return Array.Empty<string>();
        var full = Path.GetFullPath(archivePath);
        if (File.Exists(full))
        {
            // Opening .002 is normalised to the complete volume set so updates replace every part.
            if (ArchiveFormats.TryGetSplitPart(full, out var b, out _) && File.Exists(b + ".001")) return ArchiveFormats.ResolveVolumes(full);
            return new[] { full };
        }
        // A split archive addressed by its base name (pack.zip) lives entirely in pack.zip.001, pack.zip.002, …
        if (File.Exists(full + ".001")) return ArchiveFormats.ResolveVolumes(full + ".001");
        if (ArchiveFormats.TryGetSplitPart(full, out var basePath, out _))
        {
            var first = basePath + ".001";
            if (File.Exists(first)) return ArchiveFormats.ResolveVolumes(first);
        }
        return Array.Empty<string>();
    }

    /// <summary>The files that make up an archive: split-volume parts (.001, .002, …), RAR parts, or the single file.</summary>
    public static IReadOnlyList<string> ResolveParts(string archivePath)
    {
        var existing = ExistingArchiveParts(archivePath);
        if (existing.Count > 0) return existing;
        var full = Path.GetFullPath(archivePath);
        if (File.Exists(full))
        {
            try
            {
                var rarParts = ArchiveFactory.GetFileParts(full).ToList();
                if (rarParts.Count > 1) return rarParts;
            }
            catch (Exception) { }
            return new[] { full };
        }
        return Array.Empty<string>();
    }

    /// <summary>Detects the archive format: extension first, then the file's magic bytes, then SharpCompress' own archive type.</summary>
    public static ArchiveFormat DetectFormat(string archivePath, string? firstVolumePath = null)
    {
        var byName = ArchiveFormats.DetectFromPath(archivePath);
        if (byName != ArchiveFormat.Auto) return byName;
        var file = firstVolumePath ?? archivePath;
        if (File.Exists(file))
        {
            try
            {
                Span<byte> head = stackalloc byte[512];
                using var fs = File.OpenRead(file);
                var read = fs.Read(head);
                var byMagic = ArchiveFormats.DetectFromSignature(head[..read]);
                if (byMagic != ArchiveFormat.Auto) return byMagic;
            }
            catch (Exception) { }
            try
            {
                var info = ArchiveFactory.GetArchiveInformation(file);
                if (info?.Type is { } t) return t switch
                {
                    ArchiveType.SevenZip => ArchiveFormat.SevenZip,
                    ArchiveType.Zip => ArchiveFormat.Zip,
                    ArchiveType.Rar => ArchiveFormat.Rar,
                    ArchiveType.Tar => ArchiveFormat.Tar,
                    ArchiveType.GZip => ArchiveFormat.TarGz,
                    _ => ArchiveFormat.Auto,
                };
            }
            catch (Exception) { }
        }
        return ArchiveFormat.Auto;
    }

    private static ReaderOptions MakeReaderOptions(string? password) => new()
    {
        Password = string.IsNullOrEmpty(password) ? null : password,
        LookForHeader = true,
        LeaveStreamOpen = false,
    };

    private static bool IsPasswordError(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is CryptographicException) return true;
            var m = e.Message ?? "";
            if (m.Contains("password", StringComparison.OrdinalIgnoreCase) || m.Contains("encrypt", StringComparison.OrdinalIgnoreCase) || m.Contains("cryptographic", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string EnsureTrailingSlash(string key) => key.EndsWith('/') ? key : key + "/";

    private static string StripArchiveExtension(string fileName, ArchiveFormat format)
    {
        foreach (var ext in ArchiveFormats.Info(format).Extensions.OrderByDescending(e => e.Length))
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return fileName[..^ext.Length];
        return fileName;
    }

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); } } catch (Exception) { }
    }

    private static IWriter OpenWriter(Stream target, ArchiveFormat format, int compressionLevel, string? password = null)
    {
        var level = Math.Clamp(compressionLevel, 0, 9);
        switch (format)
        {
            case ArchiveFormat.Zip:
            {
                if (!string.IsNullOrEmpty(password)) return new EncryptedZipWriter(target, level, password);
                if (level == 0) return new ZipWriter(target, new ZipWriterOptions(CompressionType.None) { CompressionLevel = 0, LeaveStreamOpen = true });
                return new ZipWriter(target, new ZipWriterOptions(CompressionType.Deflate) { CompressionLevel = level, LeaveStreamOpen = true });
            }
            case ArchiveFormat.SevenZip:
                return new SevenZipWriter(target, new SevenZipWriterOptions(CompressionType.LZMA2) { CompressionLevel = Math.Max(1, level), LeaveStreamOpen = true });
            case ArchiveFormat.Tar:
                return new TarWriter(target, new TarWriterOptions(CompressionType.None, true) { LeaveStreamOpen = true });
            case ArchiveFormat.TarGz:
                return new TarWriter(target, new TarWriterOptions(CompressionType.GZip, true) { CompressionLevel = Math.Clamp(level, 1, 9), LeaveStreamOpen = true });
            case ArchiveFormat.TarBz2:
                return new TarWriter(target, new TarWriterOptions(CompressionType.BZip2, true) { LeaveStreamOpen = true });
            case ArchiveFormat.Gzip:
                return new GZipWriter(target, new GZipWriterOptions(Math.Clamp(level, 1, 9)) { LeaveStreamOpen = true });
            default:
                throw new ArchiveOperationException($"{ArchiveFormats.FormatToken(format).ToUpperInvariant()} archives are read-only in SessionCTRL and cannot be created.");
        }
    }

    /// <summary>
    /// Writes WinZip AES-256 encrypted ZIP archives through SharpZipLib (AES-256 in CTR mode with HMAC-SHA1 authentication
    /// and PBKDF2 key derivation - the format 7-Zip, WinRAR and Windows archivers understand). Folder entries are stored
    /// unencrypted because they carry no data, so tools can list the folder tree without asking for the password.
    /// </summary>
    private sealed class EncryptedZipWriter : IWriter
    {
        private readonly ZlZipOutputStream _zip;
        private readonly string _password;

        public EncryptedZipWriter(Stream target, int level, string password)
        {
            _password = password;
            _zip = new ZlZipOutputStream(target) { IsStreamOwner = false, Password = password };
            _zip.SetLevel(level);
        }

        public ArchiveType Type => ArchiveType.Zip;

        public void Write(string entryPath, Stream sourceStream, DateTime? modTime)
        {
            var entry = new ZlZipEntry(entryPath)
            {
                DateTime = (modTime ?? DateTime.UtcNow).ToLocalTime(),
                AESKeySize = 256,
                IsUnicodeText = true,
            };
            _zip.PutNextEntry(entry);
            sourceStream.CopyTo(_zip, 81920);
            _zip.CloseEntry();
        }

        public void WriteDirectory(string entryPath, DateTime? modTime)
        {
            var name = entryPath.EndsWith("/") ? entryPath : entryPath + "/";
            _zip.Password = null;
            try
            {
                var entry = new ZlZipEntry(name)
                {
                    DateTime = (modTime ?? DateTime.UtcNow).ToLocalTime(),
                    IsUnicodeText = true,
                };
                _zip.PutNextEntry(entry);
                _zip.CloseEntry();
            }
            finally { _zip.Password = _password; }
        }

        public void Dispose()
        {
            try { _zip.Finish(); } finally { _zip.Dispose(); }
        }
    }

    /// <summary>One file or folder collected from the sources to be written into the archive.</summary>
    private sealed record SourceItem(string FullPath, string EntryPath, bool IsDirectory, long Size, DateTime ModifiedUtc);

    private static List<SourceItem> CollectSourceItems(IReadOnlyList<string> sources, string archivePath, ArchiveFormat format, List<string> warnings, CancellationToken ct = default, ArchivePauseGate? pause = null)
    {
        var items = new List<SourceItem>();
        var usedTopNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var single = ArchiveFormats.IsSingleFileFormat(format);
        if (single && sources.Count > 1) throw new ArchiveOperationException("Gzip compresses a single file. Select exactly one file.");
        if (single && Directory.Exists(sources[0])) throw new ArchiveOperationException("Gzip compresses a single file, not a folder. Choose 7z, ZIP or TAR to compress folders.");

        foreach (var raw in sources)
        {
            ct.ThrowIfCancellationRequested();
            pause?.WaitIfPaused(ct);
            var source = Path.GetFullPath(raw);
            var top = ArchivePath.SourceName(source);
            if (single)
            {
                items.Add(new SourceItem(source, Path.GetFileName(source), false, new FileInfo(source).Length, File.GetLastWriteTimeUtc(source)));
                continue;
            }
            // Two sources with the same name (from different folders): keep both by renaming the second.
            if (!usedTopNames.Add(top))
            {
                var ext = Path.GetExtension(top);
                var stem = Path.GetFileNameWithoutExtension(top);
                for (var i = 2; ; i++)
                {
                    var candidate = $"{stem} ({i}){ext}";
                    if (usedTopNames.Add(candidate)) { top = candidate; break; }
                }
            }
            if (File.Exists(source))
            {
                items.Add(new SourceItem(source, top, false, new FileInfo(source).Length, File.GetLastWriteTimeUtc(source)));
                continue;
            }
            // Folder: include the folder itself, empty sub-folders, nested folders and files; skip reparse points (junctions / symlinks) and the archive itself.
            var root = source.TrimEnd('\\', '/');
            var stack = new Stack<string>();
            stack.Push(root);
            var dirs = new List<string>();
            var files = new List<string>();
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                pause?.WaitIfPaused(ct);
                var dir = stack.Pop();
                dirs.Add(dir);
                IEnumerable<string> children;
                try { children = Directory.EnumerateFileSystemEntries(dir); }
                catch (Exception ex) { warnings.Add($"Skipped folder “{dir}”: {ex.Message}"); continue; }
                foreach (var child in children.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    pause?.WaitIfPaused(ct);
                    FileAttributes attrs;
                    try { attrs = File.GetAttributes(child); }
                    catch (Exception) { continue; }
                    if (attrs.HasFlag(FileAttributes.ReparsePoint)) { warnings.Add($"Skipped link or junction: {child}"); continue; }
                    if (attrs.HasFlag(FileAttributes.Directory)) stack.Push(child);
                    else files.Add(child);
                }
            }
            foreach (var d in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                pause?.WaitIfPaused(ct);
                var rel = Path.GetRelativePath(root, d).Replace('\\', '/');
                DateTime t;
                try { t = Directory.GetLastWriteTimeUtc(d); } catch (Exception) { t = DateTime.UtcNow; }
                items.Add(new SourceItem(d, rel == "." ? top : top + "/" + rel, true, 0, t));
            }
            foreach (var f in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                pause?.WaitIfPaused(ct);
                var full = Path.GetFullPath(f);
                if (string.Equals(full, archivePath, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsVolumeOf(full, archivePath)) continue;
                var name = Path.GetFileName(full);
                if (name.StartsWith(TempPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                long size; DateTime mtime;
                try { var fi = new FileInfo(full); size = fi.Length; mtime = fi.LastWriteTimeUtc; }
                catch (Exception ex) { warnings.Add($"Skipped file “{full}”: {ex.Message}"); continue; }
                var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
                items.Add(new SourceItem(full, top + "/" + rel, false, size, mtime));
            }
        }
        return items;
    }

    private static bool IsVolumeOf(string candidate, string archivePath)
    {
        if (!candidate.StartsWith(archivePath + ".", StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = candidate[(archivePath.Length + 1)..];
        return suffix.Length >= 3 && suffix.All(char.IsDigit);
    }

    // =================================================================== progress helpers

    private sealed class ProgressReporter
    {
        private readonly IProgress<ArchiveProgress>? _progress;
        private long _lastTicks;
        private long _completed;
        private ArchivePhase _phase;
        private long _total;
        private string _item = "";
        private int _done;
        private int _files;
        public long Completed => Interlocked.Read(ref _completed);
        public ProgressReporter(IProgress<ArchiveProgress>? progress) => _progress = progress;

        public void AddBytes(long count)
        {
            var total = Interlocked.Add(ref _completed, count);
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastTicks);
            if (now - last >= 60 && Interlocked.CompareExchange(ref _lastTicks, now, last) == last)
                _progress?.Report(new ArchiveProgress(_phase, total, _total, _item, _done, _files));
        }

        public void Report(ArchivePhase phase, long completed, long total, string item, int filesDone, int filesTotal)
        {
            _phase = phase; _total = total; _item = item; _done = filesDone; _files = filesTotal;
            if (completed > Completed) Interlocked.Exchange(ref _completed, completed);
            Interlocked.Exchange(ref _lastTicks, Environment.TickCount64);
            _progress?.Report(new ArchiveProgress(phase, Completed, total, item, filesDone, filesTotal));
        }
    }

    /// <summary>
    /// Forward-only read stream wrapper that reports how many bytes were read. It presents the known entry length and a
    /// seekable surface to archive writers that require Length/Position to build their headers.
    /// </summary>
    private sealed class ProgressReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly Action<int> _onRead;
        private readonly long _length;
        private readonly CancellationToken _ct;
        private readonly ArchivePauseGate? _pause;
        private long _position;
        public ProgressReadStream(Stream inner, Action<int> onRead, long knownLength = -1, CancellationToken ct = default, ArchivePauseGate? pause = null)
        {
            _inner = inner;
            _onRead = onRead;
            _length = knownLength >= 0 ? knownLength : (inner.CanSeek ? inner.Length : 0);
            _ct = ct;
            _pause = pause;
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            if (offset == 0 && origin == SeekOrigin.Begin && _position == 0) return 0;
            if (offset == 0 && origin == SeekOrigin.Current) return _position;
            throw new NotSupportedException();
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            // Checked on every chunk (not once per entry) so Cancel aborts and Pause parks the writer mid-file.
            _ct.ThrowIfCancellationRequested();
            _pause?.WaitIfPaused(_ct);
            var n = _inner.Read(buffer, offset, count);
            if (n > 0) { _position += n; _onRead(n); }
            return n;
        }
        public override int Read(Span<byte> buffer)
        {
            _ct.ThrowIfCancellationRequested();
            _pause?.WaitIfPaused(_ct);
            var n = _inner.Read(buffer);
            if (n > 0) { _position += n; _onRead(n); }
            return n;
        }
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }

    // =================================================================== unified old-archive reader

    internal sealed record OldEntry(string Key, bool IsDirectory, long Size, long CompressedSize, DateTime? ModifiedUtc, bool IsEncrypted, string? LinkTarget, bool IsSplit, Func<Stream> OpenStream);

    /// <summary>
    /// Uniform reader over random-access archives (ArchiveFactory: zip, 7z, rar, tar, tar.xz, tar.zst, gz) and sequential
    /// compressed tar archives (ReaderFactory: tar.gz, tar.bz2, lz …). Sequential archives are read in one forward pass,
    /// so callers enumerate them twice (metadata pass, then a fresh reader for streaming).
    /// </summary>
    private sealed class OldArchive : IDisposable
    {
        public IArchive? Archive { get; private init; }
        public IReader? Reader { get; private init; }
        /// <summary>Encrypted ZIPs are read through SharpZipLib (WinZip AES and ZipCrypto), which handles every entry mix reliably.</summary>
        public ZlZipFile? ZipLib { get; private init; }
        private IReadOnlyList<OldEntry>? ZipLibEntries { get; init; }
        private string? TempJoinedPath { get; init; }
        public bool Sequential => Reader != null;
        public bool Solid { get; private init; }
        public bool Encrypted { get; private init; }
        public bool AnyEncryptedEntries { get; private init; }

        private static DateTime? ToUtc(DateTime? t) => t switch
        {
            null => null,
            { Kind: DateTimeKind.Local } => t.Value.ToUniversalTime(),
            { Kind: DateTimeKind.Unspecified } => DateTime.SpecifyKind(t.Value, DateTimeKind.Utc),
            _ => t,
        };

        public static OldArchive Open(IReadOnlyList<string> parts, ArchiveFormat format, ReaderOptions options, bool allowSequentialFallback)
        {
            // Encrypted ZIP entries are read with SharpZipLib: SharpCompress' random-access Zip reader fails on WinZip AES
            // and its sequential reader cannot walk past directory entries in encrypted archives.
            if (format == ArchiveFormat.Zip && TryOpenEncryptedZip(parts, options, out var zipLibArchive)) return zipLibArchive;
            Exception? archiveFactoryError = null;
            if (!PreferSequential(format))
            {
                try
                {
                    IArchive archive = parts.Count > 1
                        ? ArchiveFactory.OpenArchive(parts.Select(p => new FileInfo(p)).ToList(), options)
                        : ArchiveFactory.OpenArchive(parts[0], options);
                    List<OldEntry> entries;
                    try { entries = SnapshotEntries(archive); }
                    catch (Exception ex) when (IsPasswordError(ex)) { archive.Dispose(); throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex); }
                    catch (Exception ex) when (IsPasswordError(ex) || (ex.InnerException != null && IsPasswordError(ex.InnerException))) { archive.Dispose(); throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex); }
                    return new OldArchive
                    {
                        Archive = archive,
                        Solid = SafeBool(() => archive.IsSolid),
                        Encrypted = SafeBool(() => archive.IsEncrypted),
                        AnyEncryptedEntries = entries.Any(e => e.IsEncrypted),
                    };
                }
                catch (Exception ex) when (ex is not ArchivePasswordException and not OperationCanceledException)
                {
                    if (IsPasswordError(ex)) throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
                    archiveFactoryError = ex;
                    if (!allowSequentialFallback || !CanFallback(format)) throw new ArchiveFormatException(DescribeOpenError(parts[0], ex), ex);
                }
            }

            try
            {
                var reader = OpenSequential(parts[0], options);
                return new OldArchive { Reader = reader };
            }
            catch (Exception ex) when (ex is not ArchivePasswordException and not OperationCanceledException)
            {
                if (IsPasswordError(ex)) throw new ArchivePasswordException("The archive is password protected or the password is incorrect (or the entry is damaged).", ex);
                throw new ArchiveFormatException(DescribeOpenError(parts[0], archiveFactoryError ?? ex), archiveFactoryError ?? ex);
            }
        }

        private static bool TryOpenEncryptedZip(IReadOnlyList<string> parts, ReaderOptions options, out OldArchive result)
        {
            result = null!;
            string? joined = null;
            try
            {
                var file = parts[0];
                if (parts.Count > 1)
                {
                    // Split encrypted ZIP: check whether any entry is encrypted, then join the parts into a temporary file
                    // (SharpZipLib needs one seekable file for random access and AES authentication).
                    var anyEncrypted = false;
                    try
                    {
                        using var archive = ArchiveFactory.OpenArchive(parts.Select(p => new FileInfo(p)).ToList(), new ReaderOptions());
                        foreach (var e in archive.Entries) if (e.IsEncrypted) { anyEncrypted = true; break; }
                    }
                    catch (Exception) { return false; }
                    if (!anyEncrypted) return false;
                    joined = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N")[..10] + ".zip");
                    using (var output = new FileStream(joined, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize))
                        foreach (var part in parts)
                            using (var input = File.OpenRead(part))
                                input.CopyTo(output, BufferSize);
                    file = joined;
                }

                var zf = new ZlZipFile(file);
                if (!string.IsNullOrEmpty(options.Password)) zf.Password = options.Password;
                List<OldEntry> entries;
                try { entries = SnapshotZipLibEntries(zf); }
                catch (Exception) { zf.Close(); if (joined != null) TryDelete(joined); return false; }
                if (!entries.Any(e => e.IsEncrypted))
                {
                    // An ordinary (unencrypted) ZIP: SharpCompress handles it directly.
                    zf.Close();
                    if (joined != null) TryDelete(joined);
                    return false;
                }
                result = new OldArchive
                {
                    ZipLib = zf,
                    ZipLibEntries = entries,
                    Encrypted = true,
                    AnyEncryptedEntries = true,
                    TempJoinedPath = joined,
                };
                return true;
            }
            catch (Exception)
            {
                if (joined != null) TryDelete(joined);
                return false;
            }
        }

        private static List<OldEntry> SnapshotZipLibEntries(ZlZipFile zf)
        {
            var list = new List<OldEntry>();
            foreach (ZlZipEntry entry in zf)
            {
                var name = entry.Name ?? "";
                long size = entry.Size < 0 ? 0 : entry.Size;
                long compressed = 0;
                try { compressed = entry.CompressedSize; } catch (Exception) { }
                // SharpZipLib exposes the DOS timestamp as local wall-clock time.
                DateTime? modified = entry.DateTime == default ? null : DateTime.SpecifyKind(entry.DateTime, DateTimeKind.Local).ToUniversalTime();
                var e = entry;
                list.Add(new OldEntry(name, entry.IsDirectory || name.EndsWith('/'), size, Math.Max(0, compressed), modified, entry.IsCrypted, null, false, () => zf.GetInputStream(e)));
            }
            return list;
        }

        private static IReader OpenSequential(string path, ReaderOptions options)
        {
            var reader = ReaderFactory.OpenReader(path, options);
            try
            {
                // Probe the first entry so unsupported / encrypted archives fail here with a clear error, then restart.
                if (reader.MoveToNextEntry())
                {
                    reader.Dispose();
                    reader = ReaderFactory.OpenReader(path, options);
                }
                return reader;
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        private static string DescribeOpenError(string path, Exception ex)
        {
            var name = Path.GetFileName(path);
            if (IsPasswordError(ex)) return "The archive is password protected or the password is incorrect.";
            var msg = ex.Message ?? "";
            if (msg.Contains("Cannot determine compressed stream type", StringComparison.OrdinalIgnoreCase) || msg.Contains("InvalidFormat", StringComparison.OrdinalIgnoreCase))
                return $"“{name}” is not a supported archive or the file is damaged.";
            if (msg.Contains("not supported", StringComparison.OrdinalIgnoreCase))
                return $"“{name}” uses a compression method or feature that is not supported.";
            return $"Could not open “{name}”: {msg}";
        }

        private static bool PreferSequential(ArchiveFormat format) => format is ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.Bzip2 or ArchiveFormat.Lzip;
        private static bool CanFallback(ArchiveFormat format) => format is ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.TarXz or ArchiveFormat.Bzip2 or ArchiveFormat.Xz or ArchiveFormat.Zstd or ArchiveFormat.Lzip or ArchiveFormat.Auto or ArchiveFormat.Tar or ArchiveFormat.Gzip;

        private static List<OldEntry> SnapshotEntries(IArchive archive)
        {
            var list = new List<OldEntry>();
            foreach (var e in archive.Entries)
            {
                var entry = e;
                long compressed = 0;
                try { compressed = entry.CompressedSize; } catch (Exception) { compressed = 0; }
                list.Add(new OldEntry(
                    entry.Key ?? "",
                    entry.IsDirectory || (entry.Key ?? "").EndsWith('/'),
                    Math.Max(0, entry.Size),
                    Math.Max(0, compressed),
                    ToUtc(entry.LastModifiedTime),
                    entry.IsEncrypted,
                    entry.LinkTarget,
                    entry.IsSplitAfter,
                    () => entry.OpenEntryStream()));
            }
            return list;
        }

        private List<OldEntry>? _randomSnapshot;
        private bool _sequentialStarted;

        /// <summary>
        /// Enumerates entries lazily. For random-access archives every entry can be opened independently (seekable).
        /// For sequential archives (tar.gz, tar.bz2) the caller must read an entry's stream fully before moving to the next.
        /// </summary>
        public IEnumerable<OldEntry> Enumerate()
        {
            if (ZipLibEntries != null)
            {
                foreach (var e in ZipLibEntries) yield return e;
                yield break;
            }
            if (Archive != null)
            {
                _randomSnapshot ??= SnapshotEntries(Archive);
                foreach (var e in _randomSnapshot) yield return e;
                yield break;
            }
            var reader = Reader!;
            if (_sequentialStarted) yield break;
            _sequentialStarted = true;
            while (reader.MoveToNextEntry())
            {
                var e = reader.Entry;
                var key = e.Key ?? "";
                long compressed = 0;
                try { compressed = e.CompressedSize; } catch (Exception) { compressed = 0; }
                yield return new OldEntry(key, e.IsDirectory || key.EndsWith('/'), Math.Max(0, e.Size), Math.Max(0, compressed), ToUtc(e.LastModifiedTime), e.IsEncrypted, e.LinkTarget, e.IsSplitAfter, () => reader.OpenEntryStream());
            }
        }

        private static bool SafeBool(Func<bool> f) { try { return f(); } catch (Exception) { return false; } }
        private static bool IsPasswordError(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is CryptographicException) return true;
                var m = e.Message ?? "";
                if (m.Contains("password", StringComparison.OrdinalIgnoreCase) || m.Contains("encrypt", StringComparison.OrdinalIgnoreCase) || m.Contains("cryptographic", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public void Dispose()
        {
            try { Archive?.Dispose(); } catch (Exception) { }
            try { Reader?.Dispose(); } catch (Exception) { }
            try { ZipLib?.Close(); } catch (Exception) { }
            if (TempJoinedPath != null) TryDelete(TempJoinedPath);
        }
    }
}
