using System.Text;
using SessionCTRL.Core.Usb;
using SessionCTRL.Infrastructure.Usb;

namespace SessionCTRL.Tests;

public class UsbBootableTests
{
    private static UsbDriveInfo Drive(int number = 3, bool system = false, bool boot = false, bool readOnly = false, string bus = "USB", long size = 32L * 1024 * 1024 * 1024)
        => new(number, "USB Flash Disk", size, bus, system, boot, readOnly, "MBR", "E", "USB_DATA", "FAT32", bus == "Removable");

    [Fact]
    public void OnlySafeUsbOrRemovableNonSystemDrivesAreAccepted()
    {
        Assert.Null(UsbBootableRules.ValidateDrive(Drive()));
        Assert.Null(UsbBootableRules.ValidateDrive(Drive(bus: "Removable")));
        Assert.Contains("system or boot", UsbBootableRules.ValidateDrive(Drive(system: true)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("system or boot", UsbBootableRules.ValidateDrive(Drive(boot: true)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("read-only", UsbBootableRules.ValidateDrive(Drive(readOnly: true)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a USB", UsbBootableRules.ValidateDrive(Drive(bus: "NVMe")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Choose a USB drive", UsbBootableRules.ValidateDrive(null));
        Assert.Contains("too small", UsbBootableRules.ValidateDrive(Drive(size: 1024 * 1024)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LabelsAreValidatedPerFileSystemAndNormalized()
    {
        Assert.Null(UsbBootableRules.ValidateLabel("", UsbFileSystem.Fat32));
        Assert.Null(UsbBootableRules.ValidateLabel("USB_DATA", UsbFileSystem.Fat32));
        Assert.NotNull(UsbBootableRules.ValidateLabel("TWELVECHARS1", UsbFileSystem.Fat32)); // 12 chars > FAT32/exFAT 11
        Assert.Null(UsbBootableRules.ValidateLabel("TWELVECHARS1", UsbFileSystem.Ntfs));
        Assert.NotNull(UsbBootableRules.ValidateLabel("bad:label", UsbFileSystem.Ntfs));
        Assert.Equal(UsbBootableRules.DefaultLabel, UsbBootableRules.NormalizeLabel("  ", UsbFileSystem.Fat32));
        Assert.Equal("ABCDEFGHIJK", UsbBootableRules.NormalizeLabel("ABCDEFGHIJKLMNOP", UsbFileSystem.Fat32));
        Assert.Equal("ABCDEFGHIJKLMNOP", UsbBootableRules.NormalizeLabel("ABCDEFGHIJKLMNOP", UsbFileSystem.Ntfs));
        Assert.Equal("FAT32", UsbBootableRules.FileSystemName(UsbFileSystem.Fat32));
        Assert.Equal("exFAT", UsbBootableRules.FileSystemName(UsbFileSystem.ExFat));
        Assert.Equal("FreeDOS (FAT32 compatible)", UsbBootableRules.FileSystemName(UsbFileSystem.FreeDos));
        Assert.Equal("FAT32", UsbBootableRules.FormatVolumeFileSystemName(UsbFileSystem.FreeDos));
        Assert.Equal(UsbFileSystem.FreeDos, UsbBootableRules.ParseFileSystem("FreeDOS"));
        Assert.Equal(11, UsbBootableRules.MaxLabelLength(UsbFileSystem.FreeDos));
        Assert.Equal("FREEDOS", UsbBootableRules.NormalizeLabel("", UsbFileSystem.FreeDos));
        Assert.Equal(UsbBootableRules.Fat32MaxFileBytes, UsbBootableRules.MaxFileSize(UsbFileSystem.Fat32));
        Assert.Equal(UsbBootableRules.Fat32MaxFileBytes, UsbBootableRules.MaxFileSize(UsbFileSystem.FreeDos));
        Assert.Equal(long.MaxValue, UsbBootableRules.MaxFileSize(UsbFileSystem.Ntfs));
    }

    [Fact]
    public void InspectImageDetectsIsoUdfElToritoAndRawImages()
    {
        using var dir = new TempDir();
        var isoPath = dir.Combine("boot.iso");
        var bytes = new byte[64 * 1024];
        var pvd = 16 * 2048;
        bytes[pvd] = 1;
        Encoding.ASCII.GetBytes("CD001").CopyTo(bytes, pvd + 1);
        var boot = 17 * 2048;
        bytes[boot] = 0;
        Encoding.ASCII.GetBytes("CD001").CopyTo(bytes, boot + 1);
        Encoding.ASCII.GetBytes("EL TORITO SPECIFICATION").CopyTo(bytes, boot + 7);
        File.WriteAllBytes(isoPath, bytes);
        var info = UsbBootableRules.InspectImage(isoPath);
        Assert.Equal(UsbImageKind.Iso9660, info.Kind);
        Assert.True(info.IsBootable);
        Assert.True(info.IsIsoLike);
        Assert.Equal(bytes.Length, info.SizeBytes);

        var udfPath = dir.Combine("disc.udf");
        var udf = new byte[64 * 1024];
        var vrs = 16 * 2048;
        Encoding.ASCII.GetBytes("BEA01").CopyTo(udf, vrs + 1);
        File.WriteAllBytes(udfPath, udf);
        Assert.Equal(UsbImageKind.Udf, UsbBootableRules.InspectImage(udfPath).Kind);

        var rawPath = dir.Combine("disk.img");
        File.WriteAllBytes(rawPath, new byte[4096]);
        Assert.Equal(UsbImageKind.Raw, UsbBootableRules.InspectImage(rawPath).Kind);

        var fakeIso = dir.Combine("notreally.iso");
        File.WriteAllBytes(fakeIso, new byte[4096]);
        Assert.Equal(UsbImageKind.Unknown, UsbBootableRules.InspectImage(fakeIso).Kind);
        Assert.False(UsbBootableRules.InspectImage(fakeIso).IsIsoLike);
    }

    [Fact]
    public void ValidateRequestRefusesMissingOrOversizedImagesAndWrongIsoMode()
    {
        using var dir = new TempDir();
        var drive = Drive(size: 8L * 1024 * 1024);
        var format = new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = drive.SizeBytes, Mode = UsbWriteMode.FormatOnly, VolumeLabel = "USB" };
        Assert.Null(UsbBootableRules.ValidateRequest(format));
        Assert.Null(UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, Mode = UsbWriteMode.FormatOnly, FileSystem = UsbFileSystem.FreeDos, PartitionScheme = UsbPartitionScheme.Mbr, VolumeLabel = "" }));
        Assert.Contains("FreeDOS requires", UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, Mode = UsbWriteMode.FormatOnly, FileSystem = UsbFileSystem.FreeDos, PartitionScheme = UsbPartitionScheme.Gpt, VolumeLabel = "" })!, StringComparison.OrdinalIgnoreCase);
        // DD mode ignores file-system/partition options, so FreeDOS + GPT is harmless there.
        var ddImage = dir.Combine("freedos.img");
        File.WriteAllBytes(ddImage, new byte[1024]);
        Assert.Null(UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = drive.SizeBytes, ImagePath = ddImage, Mode = UsbWriteMode.DdImage, FileSystem = UsbFileSystem.FreeDos, PartitionScheme = UsbPartitionScheme.Gpt }));

        var rawPath = dir.Combine("image.img");
        File.WriteAllBytes(rawPath, new byte[1024 * 1024]);
        Assert.Null(UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = drive.SizeBytes, ImagePath = rawPath, Mode = UsbWriteMode.DdImage }));
        Assert.Contains("not a recognized ISO", UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = drive.SizeBytes, ImagePath = rawPath, Mode = UsbWriteMode.IsoImage }), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("larger", UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = 512 * 1024, ImagePath = rawPath, Mode = UsbWriteMode.DdImage }), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Choose", UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, Mode = UsbWriteMode.DdImage, ImagePath = "" }), StringComparison.OrdinalIgnoreCase);

        var isoPath = dir.Combine("small.iso");
        var iso = new byte[64 * 1024];
        iso[16 * 2048] = 1;
        Encoding.ASCII.GetBytes("CD001").CopyTo(iso, 16 * 2048 + 1);
        File.WriteAllBytes(isoPath, iso);
        Assert.Null(UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, DiskSizeBytes = drive.SizeBytes, ImagePath = isoPath, Mode = UsbWriteMode.IsoImage }));
        Assert.Contains("volume labels", UsbBootableRules.ValidateRequest(new UsbWriteRequest { DiskNumber = 3, ImagePath = isoPath, Mode = UsbWriteMode.IsoImage, FileSystem = UsbFileSystem.Fat32, VolumeLabel = "TWELVECHARS1" }), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParsesUsbDriveListAndDropsSystemOrBootDisks()
    {
        const string json = """
[
 {"Number":1,"Model":"System NVMe","SizeBytes":1000000000000,"BusType":"NVMe","IsSystem":true,"IsBoot":true,"IsReadOnly":false,"PartitionStyle":"GPT","DriveLetter":"C","VolumeLabel":"Windows","FileSystem":"NTFS","IsRemovable":false},
 {"Number":4,"Model":"SanDisk Ultra","SizeBytes":32000000000,"BusType":"USB","IsSystem":false,"IsBoot":false,"IsReadOnly":false,"PartitionStyle":"MBR","DriveLetter":"E","VolumeLabel":"USB_DATA","FileSystem":"FAT32","IsRemovable":false},
 {"Number":5,"Model":"Read Only Stick","SizeBytes":8000000000,"BusType":"USB","IsSystem":false,"IsBoot":false,"IsReadOnly":true,"PartitionStyle":"RAW","DriveLetter":"","VolumeLabel":"","FileSystem":"","IsRemovable":false}
]
""";
        var drives = UsbBootableService.ParseDrives(json);
        Assert.Equal(2, drives.Count);
        Assert.Equal(4, drives[0].Number);
        Assert.Equal("SanDisk Ultra", drives[0].Model);
        Assert.Equal("E", drives[0].DriveLetter);
        Assert.Equal("USB_DATA", drives[0].VolumeLabel);
        Assert.True(drives[1].IsReadOnly);
        Assert.Empty(UsbBootableService.ParseDrives("not json"));
        Assert.Empty(UsbBootableService.ParseDrives(""));
    }

    [Fact]
    public void PowerShellScriptsIncludeSafetyChecksAndQuoteUserValues()
    {
        var request = new UsbWriteRequest
        {
            DiskNumber = 7,
            DiskModel = "USB",
            DiskSizeBytes = 32L * 1024 * 1024 * 1024,
            ImagePath = @"C:\O'Brien\setup.iso",
            Mode = UsbWriteMode.IsoImage,
            PartitionScheme = UsbPartitionScheme.Gpt,
            FileSystem = UsbFileSystem.Ntfs,
            VolumeLabel = "O'Brien",
        };
        var clear = UsbBootableEngine.BuildClearDiskScript(7);
        Assert.Contains("$n = 7", clear);
        Assert.Contains("$disk.IsSystem -or $disk.IsBoot", clear);
        Assert.Contains("BusType -notin @('USB','Removable')", clear);
        Assert.Contains("Clear-Disk", clear);
        Assert.Contains("Dismount-Volume", clear);

        var format = UsbBootableEngine.BuildFormatScript(request);
        Assert.Contains("$scheme = 'GPT'", format);
        Assert.Contains("$fs = 'NTFS'", format);
        Assert.Contains("$label = 'O''Brien'", format);
        Assert.Contains("Initialize-Disk", format);
        Assert.Contains("New-Partition", format);
        Assert.Contains("Format-Volume", format);
        Assert.Contains("if ($scheme -eq 'MBR')", format); // active flag only for MBR partitions

        var freeDos = UsbBootableEngine.BuildFormatScript(new UsbWriteRequest
        {
            DiskNumber = 9,
            DiskSizeBytes = 32L * 1024 * 1024 * 1024,
            Mode = UsbWriteMode.FormatOnly,
            PartitionScheme = UsbPartitionScheme.Mbr,
            FileSystem = UsbFileSystem.FreeDos,
            VolumeLabel = "",
        });
        Assert.Contains("$scheme = 'MBR'", freeDos);
        Assert.Contains("$fs = 'FAT32'", freeDos); // FreeDOS uses FAT32 under the hood
        Assert.Contains("$label = 'FREEDOS'", freeDos);

        var mount = UsbBootableEngine.BuildMountIsoScript(request.ImagePath);
        Assert.Contains(@"'C:\O''Brien\setup.iso'", mount);
        Assert.Contains("Mount-DiskImage", mount);
        var dismount = UsbBootableEngine.BuildDismountIsoScript(request.ImagePath);
        Assert.Contains(@"'C:\O''Brien\setup.iso'", dismount);
    }
}
