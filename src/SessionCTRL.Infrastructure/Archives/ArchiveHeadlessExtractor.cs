using SessionCTRL.Core.Archives;

namespace SessionCTRL.Infrastructure.Archives;

/// <summary>Destination and result of a quiet File Explorer extraction.</summary>
public sealed record HeadlessExtractOutcome(string DestinationFolder, ArchiveResult Result);

/// <summary>
/// Runs the "Extract here" and "Extract to folder" File Explorer verbs without opening the SessionCTRL window.
/// Existing files are kept (the new copy is renamed) so a shell verb never destroys data silently.
/// </summary>
public static class ArchiveHeadlessExtractor
{
    public static string DestinationFolder(string archivePath, bool intoFolder)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) throw new ArchiveFormatException("No archive was selected.");
        var full = Path.GetFullPath(archivePath);
        var directory = Path.GetDirectoryName(full) ?? "";
        return intoFolder ? Path.Combine(directory, FolderNameForArchive(full)) : directory;
    }

    /// <summary>Folder name used by "Extract to folder": the archive file name without its archive extension.</summary>
    public static string FolderNameForArchive(string archivePath)
    {
        var name = Path.GetFileName(archivePath);
        if (ArchiveFormats.TryGetSplitPart(archivePath, out var basePath, out _)) name = Path.GetFileName(basePath);
        foreach (var ext in ArchiveFormats.All.SelectMany(f => f.Extensions).OrderByDescending(e => e.Length))
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { name = name[..^ext.Length]; break; }
        }
        return string.IsNullOrWhiteSpace(name) ? "archive" : name;
    }

    public static async Task<HeadlessExtractOutcome> ExtractAsync(string archivePath, bool intoFolder, string? password = null, CancellationToken ct = default)
    {
        if (!File.Exists(archivePath)) throw new ArchiveFormatException("The archive file was not found: " + archivePath);
        var destination = DestinationFolder(archivePath, intoFolder);
        Directory.CreateDirectory(destination);
        var result = await new ArchiveEngine().ExtractAsync(archivePath, new ArchiveExtractOptions
        {
            DestinationFolder = destination,
            Overwrite = ArchiveOverwritePolicy.Rename,
            KeepPaths = true,
            Password = password,
        }, null, ct).ConfigureAwait(false);
        return new HeadlessExtractOutcome(destination, result);
    }
}
