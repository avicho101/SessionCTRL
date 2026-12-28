namespace SessionCTRL.Core.Archives;

public enum ArchiveCommandKind
{
    None,
    /// <summary>Open the Archive Manager tab on an existing archive.</summary>
    Open,
    /// <summary>Open the Archive Manager with the extract dialog ready for an archive.</summary>
    ExtractPrompt,
    /// <summary>Extract the archive next to itself (into the archive's folder).</summary>
    ExtractHere,
    /// <summary>Extract the archive into a new sub-folder named after the archive.</summary>
    ExtractToFolder,
    /// <summary>Open the Archive Manager with the create dialog prefilled with the selected files and folders.</summary>
    Create,
    /// <summary>Open the "Add to another archive" dialog for the selected archive file(s): pick an existing archive to add them into, or a new archive name.</summary>
    AddToArchive,
}

/// <summary>An archive action requested from the command line or the File Explorer context menu.</summary>
public sealed record ArchiveCommandRequest(ArchiveCommandKind Kind, string ArchivePath = "", IReadOnlyList<string>? Sources = null, ArchiveFormat Format = ArchiveFormat.Auto)
{
    public IReadOnlyList<string> SourcePaths => Sources ?? Array.Empty<string>();
}

/// <summary>
/// Parses SessionCTRL's archive command-line switches used by the File Explorer integration:
/// <c>--archive-open &lt;file&gt;</c>, <c>--archive-extract &lt;file&gt;</c>, <c>--archive-extract-here &lt;file&gt;</c>,
/// <c>--archive-extract-to &lt;file&gt;</c>, <c>--archive-create &lt;path&gt;…</c>, <c>--archive-add-to &lt;archive&gt;…</c> and optional <c>--archive-format &lt;format&gt;</c>.
/// </summary>
public static class ArchiveCommandLine
{
    public const string OpenSwitch = "--archive-open";
    public const string ExtractSwitch = "--archive-extract";
    public const string ExtractHereSwitch = "--archive-extract-here";
    public const string ExtractToSwitch = "--archive-extract-to";
    public const string CreateSwitch = "--archive-create";
    public const string AddToSwitch = "--archive-add-to";
    public const string FormatSwitch = "--archive-format";

    public static bool HasArchiveCommand(string[]? args)
    {
        if (args == null) return false;
        foreach (var a in args)
            if (IsSwitch(a)) return true;
        return false;
    }

    public static bool IsSwitch(string arg) => arg.ToLowerInvariant() is OpenSwitch or ExtractSwitch or ExtractHereSwitch or ExtractToSwitch or CreateSwitch or AddToSwitch or FormatSwitch;

    /// <summary>Parses archive switches. Returns null when the arguments contain no archive command.</summary>
    public static ArchiveCommandRequest? TryParse(string[]? args)
    {
        if (args == null || args.Length == 0) return null;
        ArchiveCommandKind kind = ArchiveCommandKind.None;
        string? archivePath = null;
        var sources = new List<string>();
        var format = ArchiveFormat.Auto;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            var lower = a.ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (lower)
            {
                case OpenSwitch: kind = ArchiveCommandKind.Open; archivePath = Next() ?? archivePath; break;
                case ExtractSwitch: kind = ArchiveCommandKind.ExtractPrompt; archivePath = Next() ?? archivePath; break;
                case ExtractHereSwitch: kind = ArchiveCommandKind.ExtractHere; archivePath = Next() ?? archivePath; break;
                case ExtractToSwitch: kind = ArchiveCommandKind.ExtractToFolder; archivePath = Next() ?? archivePath; break;
                case CreateSwitch:
                    kind = ArchiveCommandKind.Create;
                    // Every following argument up to the next switch is a source path (Explorer may pass several).
                    while (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        sources.Add(args[++i]);
                    break;
                case AddToSwitch:
                    kind = ArchiveCommandKind.AddToArchive;
                    // The selected archive file(s) to add into another archive; Explorer may pass several over separate launches.
                    while (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        sources.Add(args[++i]);
                    break;
                case FormatSwitch:
                    if (Next() is { } f && ArchiveFormats.TryParse(f, out var parsed)) format = parsed;
                    break;
                default:
                    // Explorer passes the clicked item as "%1"; without a switch the first argument that is an existing path is opened as an archive.
                    if (IsPathLike(a))
                    {
                        if (kind == ArchiveCommandKind.None) { kind = ArchiveCommandKind.Open; archivePath ??= a; }
                        else if (kind is ArchiveCommandKind.Create or ArchiveCommandKind.AddToArchive) sources.Add(a);
                    }
                    break;
            }
        }
        if (kind == ArchiveCommandKind.None) return null;
        if (kind is ArchiveCommandKind.Create or ArchiveCommandKind.AddToArchive)
        {
            if (sources.Count == 0) return null;
            return new ArchiveCommandRequest(kind, "", sources, format);
        }
        if (string.IsNullOrWhiteSpace(archivePath)) return null;
        return new ArchiveCommandRequest(kind, archivePath, null, format);
    }

    private static bool IsPathLike(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return false;
        if (arg.Length >= 2 && arg[1] == ':') return true;
        if (arg.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        return arg.Contains('\\') || arg.Contains('/') || File.Exists(arg) || Directory.Exists(arg);
    }
}
