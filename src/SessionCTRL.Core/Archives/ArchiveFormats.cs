using System.Text.RegularExpressions;

namespace SessionCTRL.Core.Archives;

/// <summary>Archive container / compression formats known to the Archive Manager.</summary>
public enum ArchiveFormat
{
    Auto = 0,
    Zip,
    SevenZip,
    Tar,
    TarGz,
    TarBz2,
    TarXz,
    Gzip,
    Bzip2,
    Xz,
    Rar,
    Zstd,
    Lzip,
}

/// <summary>Describes one format: its extension(s), whether SessionCTRL can open it and whether it can create it.</summary>
public sealed record ArchiveFormatInfo(ArchiveFormat Format, string Name, string Description, string[] Extensions, bool CanOpen, bool CanCreate, string[]? SaveExtensions = null)
{
    /// <summary>First extension used for the save dialog (e.g. ".7z", ".zip", ".tar.gz").</summary>
    public string SaveExtension => SaveExtensions is { Length: > 0 } ? SaveExtensions[0] : Extensions[0];

    /// <summary>Win32 / common save-dialog filter, for example "ZIP archive (*.zip)|*.zip".</summary>
    public string SaveFilter => $"{Name} (*{SaveExtension})|*{SaveExtension}";
}

/// <summary>The format catalogue: detection from names and magic bytes, split-volume naming, filters and default names.</summary>
public static class ArchiveFormats
{
    private static readonly ArchiveFormatInfo[] AllFormats =
    {
        new(ArchiveFormat.SevenZip, "7-Zip archive", "LZMA / LZMA2 compressed archive, read and created. Supports splitting into volumes.", new[] { ".7z" }, true, true),
        new(ArchiveFormat.Zip, "ZIP archive", "The most widely supported archive format, read and created. Supports splitting into volumes.", new[] { ".zip" }, true, true),
        new(ArchiveFormat.Tar, "TAR archive", "Uncompressed tape archive with POSIX long names, read and created.", new[] { ".tar" }, true, true),
        new(ArchiveFormat.TarGz, "TAR.GZ archive", "Gzip-compressed tar archive, read and created.", new[] { ".tar.gz", ".tgz" }, true, true, new[] { ".tar.gz" }),
        new(ArchiveFormat.TarBz2, "TAR.BZ2 archive", "Bzip2-compressed tar archive, read and created.", new[] { ".tar.bz2", ".tbz2", ".tbz" }, true, true, new[] { ".tar.bz2" }),
        new(ArchiveFormat.Gzip, "Gzip file", "Single-file gzip compression, read and created.", new[] { ".gz" }, true, true),
        new(ArchiveFormat.TarXz, "TAR.XZ archive", "XZ (LZMA2) compressed tar archive, read only.", new[] { ".tar.xz", ".txz" }, true, false),
        new(ArchiveFormat.Bzip2, "Bzip2 file", "Single-file bzip2 compression, read only.", new[] { ".bz2" }, true, false),
        new(ArchiveFormat.Xz, "XZ file", "Single-file XZ compression, read only.", new[] { ".xz" }, true, false),
        new(ArchiveFormat.Rar, "RAR archive", "RAR and RAR5 archives (including multi-volume .partN.rar), read only.", new[] { ".rar" }, true, false),
        new(ArchiveFormat.Zstd, "Zstandard file", "Zstandard compressed tar or single file, read only.", new[] { ".zst", ".tar.zst", ".tzst" }, true, false),
        new(ArchiveFormat.Lzip, "LZip / LZMA archive", "LZip and LZMA compressed tar or single file, read only.", new[] { ".lz", ".lzma", ".tar.lz", ".tlz" }, true, false),
    };

    private static readonly Dictionary<ArchiveFormat, ArchiveFormatInfo> ByFormat = AllFormats.ToDictionary(f => f.Format);

    public static IReadOnlyList<ArchiveFormatInfo> All => AllFormats;
    public static IReadOnlyList<ArchiveFormatInfo> CreatableFormats => AllFormats.Where(f => f.CanCreate).ToList();
    public static IReadOnlyList<ArchiveFormatInfo> ReadableFormats => AllFormats.Where(f => f.CanOpen).ToList();

    public static ArchiveFormatInfo Info(ArchiveFormat format) =>
        ByFormat.TryGetValue(format, out var info) ? info : ByFormat[ArchiveFormat.Zip];

    public static string DisplayName(ArchiveFormat format) => Info(format).Name;

    /// <summary>Every extension the Archive Manager can open (lower case, with dot), longest first so compound extensions win.</summary>
    public static IReadOnlyList<string> ReadableExtensions { get; } =
        AllFormats.Where(f => f.CanOpen).SelectMany(f => f.Extensions).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(e => e.Length).ToList();

    /// <summary>Open-file-dialog filter for all readable archives.</summary>
    public static string OpenFilter
    {
        get
        {
            var all = string.Join(";", ReadableExtensions.Select(e => "*" + e));
            // The first filter pattern lists every archive extension plus the numbered split-volume suffix (*.001) in ONE pattern token.
            var parts = new List<string> { "All supported archives|" + all + ";*.001" };
            foreach (var f in AllFormats.Where(f => f.CanOpen))
                parts.Add($"{f.Name}|" + string.Join(";", f.Extensions.Select(e => "*" + e)));
            parts.Add("All files|*.*");
            return string.Join("|", parts);
        }
    }

    /// <summary>Save-dialog filter for the formats SessionCTRL can create.</summary>
    public static string SaveFilter(ArchiveFormat selected)
    {
        var list = CreatableFormats.ToList();
        var chosen = list.FirstOrDefault(f => f.Format == selected) ?? list[0];
        var ordered = new List<ArchiveFormatInfo> { chosen }.Concat(list.Where(f => f.Format != chosen.Format)).ToList();
        return string.Join("|", ordered.Select(f => f.SaveFilter));
    }

    public static bool TryParse(string? text, out ArchiveFormat format)
    {
        format = ArchiveFormat.Auto;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().TrimStart('.').ToLowerInvariant();
        foreach (var f in AllFormats)
        {
            if (string.Equals(f.Name, text.Trim(), StringComparison.OrdinalIgnoreCase) || f.Extensions.Any(e => e.TrimStart('.') == t) || FormatToken(f.Format) == t)
            {
                format = f.Format;
                return true;
            }
        }
        return false;
    }

    public static string FormatToken(ArchiveFormat format) => format switch
    {
        ArchiveFormat.SevenZip => "7z",
        ArchiveFormat.Zip => "zip",
        ArchiveFormat.Tar => "tar",
        ArchiveFormat.TarGz => "tar.gz",
        ArchiveFormat.TarBz2 => "tar.bz2",
        ArchiveFormat.TarXz => "tar.xz",
        ArchiveFormat.Gzip => "gz",
        ArchiveFormat.Bzip2 => "bz2",
        ArchiveFormat.Xz => "xz",
        ArchiveFormat.Rar => "rar",
        ArchiveFormat.Zstd => "zst",
        ArchiveFormat.Lzip => "lz",
        _ => "auto",
    };

    private static readonly Regex SplitPartRegex = new(@"^(?<base>.+)\.(?<num>\d{3,})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>True when the path looks like a numbered volume part such as <c>backup.zip.001</c>.</summary>
    public static bool TryGetSplitPart(string path, out string basePath, out int partNumber)
    {
        basePath = "";
        partNumber = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;
        var name = Path.GetFileName(path);
        var m = SplitPartRegex.Match(name);
        if (!m.Success || !int.TryParse(m.Groups["num"].Value, out var n) || n <= 0) return false;
        basePath = Path.Combine(Path.GetDirectoryName(path) ?? "", m.Groups["base"].Value);
        partNumber = n;
        return true;
    }

    /// <summary>
    /// Resolves the list of files that make up an archive. A numbered volume part (for example <c>data.7z.001</c>)
    /// expands to every contiguous <c>.001</c>, <c>.002</c>, … part; anything else is a single file. Opening part
    /// 002 or higher starts from the first part so the complete archive is read.
    /// </summary>
    public static IReadOnlyList<string> ResolveVolumes(string path)
    {
        if (!TryGetSplitPart(path, out var basePath, out _)) return new[] { path };
        var first = basePath + ".001";
        if (!File.Exists(first)) return new[] { path };
        var parts = new List<string>();
        for (var i = 1; i < 10000; i++)
        {
            var candidate = basePath + "." + i.ToString("000");
            if (!File.Exists(candidate)) break;
            parts.Add(candidate);
        }
        return parts;
    }

    /// <summary>True when an archive exists behind the path, including the first part of a split archive.</summary>
    public static bool Exists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (File.Exists(path)) return true;
        return TryGetSplitPart(path, out var basePath, out _) && File.Exists(basePath + ".001");
    }

    /// <summary>Volume paths written for an archive split into parts of <paramref name="volumeSize"/> bytes.</summary>
    public static IReadOnlyList<string> GetVolumePaths(string archivePath, long totalBytes, long volumeSize)
    {
        var parts = volumeSize <= 0 ? 1 : (int)Math.Max(1, (totalBytes + volumeSize - 1) / volumeSize);
        return Enumerable.Range(1, parts).Select(i => archivePath + "." + i.ToString("000")).ToList();
    }

    /// <summary>Detects a format from a file name (extension or split base name). Returns <see cref="ArchiveFormat.Auto"/> when unknown.</summary>
    public static ArchiveFormat DetectFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ArchiveFormat.Auto;
        if (TryGetSplitPart(path, out var basePath, out _)) return DetectFromPath(basePath);
        var lower = path.ToLowerInvariant();
        foreach (var f in AllFormats.OrderByDescending(f => f.Extensions.Max(e => e.Length)))
            foreach (var ext in f.Extensions)
                if (lower.EndsWith(ext, StringComparison.Ordinal)) return f.Format;
        if (lower.EndsWith(".rar.001", StringComparison.Ordinal)) return ArchiveFormat.Rar;
        return ArchiveFormat.Auto;
    }

    /// <summary>Detects a format from the first bytes of a file (magic numbers).</summary>
    public static ArchiveFormat DetectFromSignature(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 4)
        {
            if (head[0] == 0x50 && head[1] == 0x4B && (head[2] == 0x03 || head[2] == 0x05 || head[2] == 0x07)) return ArchiveFormat.Zip;
            if (head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF) return ArchiveFormat.SevenZip;
            if (head[0] == 0x52 && head[1] == 0x61 && head[2] == 0x72 && head[3] == 0x21) return ArchiveFormat.Rar;
            if (head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD) return ArchiveFormat.Zstd;
        }
        if (head.Length >= 6 && head[0] == 0xFD && head[1] == 0x37 && head[2] == 0x7A && head[3] == 0x58 && head[4] == 0x5A && head[5] == 0x00) return ArchiveFormat.Xz;
        if (head.Length >= 3 && head[0] == 0x42 && head[1] == 0x5A && head[2] == 0x68) return ArchiveFormat.Bzip2;
        if (head.Length >= 2 && head[0] == 0x1F && head[1] == 0x8B) return ArchiveFormat.Gzip;
        if (head.Length >= 4 && head[0] == 0x4C && head[1] == 0x5A && head[2] == 0x49 && head[3] == 0x50) return ArchiveFormat.Lzip;
        if (head.Length >= 263 && head[257] == 0x75 && head[258] == 0x73 && head[259] == 0x74 && head[260] == 0x61 && head[261] == 0x72) return ArchiveFormat.Tar;
        return ArchiveFormat.Auto;
    }

    /// <summary>Default archive file name for a set of sources, e.g. <c>report.zip</c> or <c>logs.7z</c>.</summary>
    public static string SuggestArchiveName(IReadOnlyList<string> sourcePaths, ArchiveFormat format)
    {
        var ext = Info(format).SaveExtension;
        if (sourcePaths.Count == 1)
        {
            var trimmed = sourcePaths[0].TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            if (format == ArchiveFormat.Gzip) return name + ".gz";
            return name + ext;
        }
        return (sourcePaths.Count > 1 ? Path.GetFileName(sourcePaths[0].TrimEnd('\\', '/')) + "-and-more" : "archive") + ext;
    }

    /// <summary>Chooses a save-dialog filter index for a format (1-based, matching <see cref="SaveFilter"/> order).</summary>
    public static int SaveFilterIndex(ArchiveFormat format)
    {
        var list = CreatableFormats.ToList();
        var chosen = list.FirstOrDefault(f => f.Format == format) ?? list[0];
        return list.IndexOf(chosen) + 1;
    }

    /// <summary>True when the format stores a single compressed stream (no entry list inside the archive).</summary>
    public static bool IsSingleFileFormat(ArchiveFormat format) => format is ArchiveFormat.Gzip or ArchiveFormat.Bzip2 or ArchiveFormat.Xz or ArchiveFormat.Zstd;
}
