using System.Text;

namespace SessionCTRL.Core.Usb;

public enum UsbWriteMode
{
    FormatOnly,
    IsoImage,
    DdImage,
}

public enum UsbPartitionScheme
{
    Mbr,
    Gpt,
}

public enum UsbFileSystem
{
    Fat32,
    Ntfs,
    ExFat,
    FreeDos,
}

public enum UsbImageKind
{
    Unknown,
    Raw,
    Iso9660,
    Udf,
}

/// <summary>One candidate USB disk. Only non-system, non-boot USB/removable disks are ever offered.</summary>
public sealed record UsbDriveInfo(
    int Number,
    string Model,
    long SizeBytes,
    string BusType,
    bool IsSystem,
    bool IsBoot,
    bool IsReadOnly,
    string PartitionStyle,
    string DriveLetter,
    string VolumeLabel,
    string FileSystem,
    bool IsRemovable)
{
    public string SizeText => UsbBootableRules.FormatBytes(SizeBytes);
    public string Title => $"Disk {Number}: {Model} ({SizeText})";
    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(DriveLetter)) parts.Add($"{DriveLetter}:");
            if (!string.IsNullOrWhiteSpace(VolumeLabel)) parts.Add(VolumeLabel);
            if (!string.IsNullOrWhiteSpace(FileSystem)) parts.Add(FileSystem);
            if (!string.IsNullOrWhiteSpace(PartitionStyle) && !PartitionStyle.Equals("RAW", StringComparison.OrdinalIgnoreCase)) parts.Add(PartitionStyle);
            if (!string.IsNullOrWhiteSpace(BusType)) parts.Add(BusType);
            if (IsReadOnly) parts.Add("read-only");
            return parts.Count == 0 ? "USB drive" : string.Join(" - ", parts);
        }
    }
    public override string ToString() => Title;
}

public sealed record UsbImageInfo(string Path, long SizeBytes, UsbImageKind Kind, bool IsBootable)
{
    public bool IsIsoLike => Kind is UsbImageKind.Iso9660 or UsbImageKind.Udf;
    public string SizeText => UsbBootableRules.FormatBytes(SizeBytes);
}

/// <summary>Everything the elevated helper needs to create bootable media or format a USB disk.</summary>
public sealed record UsbWriteRequest
{
    public int DiskNumber { get; init; }
    public string DiskModel { get; init; } = "";
    public long DiskSizeBytes { get; init; }
    public string ImagePath { get; init; } = "";
    public UsbWriteMode Mode { get; init; }
    public UsbPartitionScheme PartitionScheme { get; init; } = UsbPartitionScheme.Mbr;
    public UsbFileSystem FileSystem { get; init; } = UsbFileSystem.Fat32;
    public string VolumeLabel { get; init; } = "SESSIONCTRL";
    public bool QuickFormat { get; init; } = true;
    public UsbImageKind ImageKind { get; init; }
    public bool ImageBootable { get; init; }
}

public sealed record UsbProgress(int Percent, string Message);

/// <summary>Pure, testable safety rules and image inspection for the USB bootable media tool.</summary>
public static class UsbBootableRules
{
    public const string DefaultLabel = "SESSIONCTRL";
    public const long Fat32MaxFileBytes = 4L * 1024 * 1024 * 1024 - 1;
    private static readonly char[] InvalidLabelChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    public static string FileSystemName(UsbFileSystem fs) => fs switch
    {
        UsbFileSystem.Fat32 => "FAT32",
        UsbFileSystem.Ntfs => "NTFS",
        UsbFileSystem.ExFat => "exFAT",
        UsbFileSystem.FreeDos => "FreeDOS (FAT32 compatible)",
        _ => "FAT32",
    };

    /// <summary>The file system name passed to Windows Format-Volume. FreeDOS uses FAT32 under the hood.</summary>
    public static string FormatVolumeFileSystemName(UsbFileSystem fs) => fs switch
    {
        UsbFileSystem.Ntfs => "NTFS",
        UsbFileSystem.ExFat => "exFAT",
        _ => "FAT32",
    };

    public static UsbFileSystem ParseFileSystem(string? value) => value?.ToUpperInvariant() switch
    {
        "NTFS" => UsbFileSystem.Ntfs,
        "EXFAT" => UsbFileSystem.ExFat,
        "FREEDOS" or "FREE-DOS" or "DOS" => UsbFileSystem.FreeDos,
        _ => UsbFileSystem.Fat32,
    };

    public static string PartitionSchemeName(UsbPartitionScheme scheme) => scheme == UsbPartitionScheme.Gpt ? "GPT" : "MBR";
    public static string ModeName(UsbWriteMode mode) => mode switch
    {
        UsbWriteMode.FormatOnly => "Non bootable (format only)",
        UsbWriteMode.IsoImage => "ISO image (extract files)",
        _ => "DD image (raw write)",
    };

    public static int MaxLabelLength(UsbFileSystem fs) => fs == UsbFileSystem.Ntfs ? 32 : 11;

    public static long MaxFileSize(UsbFileSystem fs) => fs is UsbFileSystem.Fat32 or UsbFileSystem.FreeDos ? Fat32MaxFileBytes : long.MaxValue;

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes:N0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public static string NormalizeLabel(string? label, UsbFileSystem fs)
    {
        var clean = (label ?? "").Trim();
        if (clean.Length == 0) clean = fs == UsbFileSystem.FreeDos ? "FREEDOS" : DefaultLabel;
        var max = MaxLabelLength(fs);
        return clean.Length <= max ? clean : clean[..max].TrimEnd();
    }

    public static string? ValidateLabel(string? label, UsbFileSystem fs)
    {
        var clean = (label ?? "").Trim();
        if (clean.Length == 0) return null; // the default label is used
        if (clean.Length > MaxLabelLength(fs))
            return $"{(fs == UsbFileSystem.Ntfs ? "NTFS" : FileSystemName(fs))} volume labels can have at most {MaxLabelLength(fs)} characters.";
        if (clean.Any(c => InvalidLabelChars.Contains(c)) || clean.Any(char.IsControl))
            return "The volume label cannot contain \\ / : * ? \" < > | or control characters.";
        if (clean is "." or "..") return "Choose a different volume label.";
        return null;
    }

    /// <summary>Returns null when the disk is a safe target, otherwise a clear refusal reason.</summary>
    public static string? ValidateDrive(UsbDriveInfo? drive)
    {
        if (drive == null) return "Choose a USB drive.";
        if (drive.Number < 0) return "Invalid disk number.";
        if (drive.IsSystem || drive.IsBoot) return "This is the system or boot disk. SessionCTRL refuses to touch it.";
        if (!drive.IsRemovable && !string.Equals(drive.BusType, "USB", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(drive.BusType, "Removable", StringComparison.OrdinalIgnoreCase))
            return $"Disk {drive.Number} is not a USB/removable drive ({drive.BusType}).";
        if (drive.IsReadOnly) return "The USB drive is read-only (write-protected). Remove the write protection or use another drive.";
        if (drive.SizeBytes < 64L * 1024 * 1024) return "The selected drive is too small to be a useful USB target.";
        return null;
    }

    /// <summary>Validates the request before anything is formatted or written. Never performs disk I/O except reading image headers.</summary>
    public static string? ValidateRequest(UsbWriteRequest request)
    {
        if (request.DiskNumber < 0) return "Choose a USB drive.";
        var labelError = ValidateLabel(request.VolumeLabel, request.FileSystem);
        if (labelError != null) return labelError;
        if (request.FileSystem == UsbFileSystem.FreeDos && request.Mode != UsbWriteMode.DdImage && request.PartitionScheme != UsbPartitionScheme.Mbr)
            return "FreeDOS requires the BIOS or UEFI (MBR) partition scheme.";
        if (request.Mode == UsbWriteMode.FormatOnly) return null;
        if (string.IsNullOrWhiteSpace(request.ImagePath) || !File.Exists(request.ImagePath))
            return "Choose an image file (.iso, .img, .bin, .raw, .dd, .wic).";
        UsbImageInfo info;
        try { info = InspectImage(request.ImagePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "The image file could not be read: " + ex.Message;
        }
        if (info.SizeBytes <= 0) return "The image file is empty.";
        if (request.Mode == UsbWriteMode.IsoImage)
        {
            if (!info.IsIsoLike) return "This file is not a recognized ISO 9660 / UDF image. Choose DD image mode to write it raw.";
            if (request.DiskSizeBytes > 0 && info.SizeBytes > request.DiskSizeBytes)
                return "The ISO image is larger than the selected USB drive.";
        }
        else if (request.Mode == UsbWriteMode.DdImage)
        {
            if (request.DiskSizeBytes > 0 && info.SizeBytes > request.DiskSizeBytes)
                return "The image is larger than the selected USB drive.";
        }
        return null;
    }

    /// <summary>
    /// Lightweight header inspection: detects ISO 9660, UDF and El Torito boot records in the first 64 KiB.
    /// Unknown extensions are treated as raw images for DD mode.
    /// </summary>
    public static UsbImageInfo InspectImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Image path is empty.", nameof(path));
        var full = Path.GetFullPath(path);
        var file = new FileInfo(full);
        if (!file.Exists) throw new FileNotFoundException("Image file not found.", full);
        var size = file.Length;
        var ext = file.Extension.ToLowerInvariant();
        var header = new byte[64 * 1024];
        int read;
        using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            read = fs.Read(header, 0, header.Length);

        var iso = false;
        var udf = false;
        var bootable = false;
        for (var sector = 16; sector < 32; sector++)
        {
            var offset = sector * 2048;
            if (offset + 2048 > read) break;
            var id = Encoding.ASCII.GetString(header, offset + 1, 5);
            if (id == "CD001")
            {
                if (header[offset] == 1) iso = true;
                if (header[offset] == 0 && Encoding.ASCII.GetString(header, offset + 7, 23) == "EL TORITO SPECIFICATION") bootable = true;
            }
            var vrs = Encoding.ASCII.GetString(header, offset + 1, 5);
            if (vrs is "BEA01" or "NSR02" or "NSR03") udf = true;
        }
        var family = (ext is ".iso" or ".udf");
        var kind = iso ? UsbImageKind.Iso9660
            : udf ? UsbImageKind.Udf
            : family ? UsbImageKind.Unknown
            : UsbImageKind.Raw;
        return new UsbImageInfo(full, size, kind, bootable);
    }

    public static string ImageKindText(UsbImageKind kind) => kind switch
    {
        UsbImageKind.Iso9660 => "ISO 9660",
        UsbImageKind.Udf => "UDF (ISO/UDF)",
        UsbImageKind.Raw => "Raw disk image",
        _ => "Unknown / not an ISO",
    };
}
