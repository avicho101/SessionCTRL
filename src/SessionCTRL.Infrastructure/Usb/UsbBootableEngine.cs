using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SessionCTRL.Core.Usb;

namespace SessionCTRL.Infrastructure.Usb;

/// <summary>
/// Elevated side of the USB bootable media tool. Only called inside the short-lived helper process started
/// with UAC (SessionCTRL.exe --usb-helper &lt;pipe&gt;). Every operation re-checks the disk is a non-system USB disk.
/// </summary>
internal static class UsbBootableEngine
{
    public static async Task ExecuteAsync(UsbWriteRequest request, Action<UsbProgress> progress, Action<string> log, CancellationToken ct)
    {
        var validation = UsbBootableRules.ValidateRequest(request);
        if (validation != null) throw new InvalidOperationException(validation);
        switch (request.Mode)
        {
            case UsbWriteMode.FormatOnly:
                await FormatOnlyAsync(request, progress, log, ct).ConfigureAwait(false);
                break;
            case UsbWriteMode.IsoImage:
                await WriteIsoAsync(request, progress, log, ct).ConfigureAwait(false);
                break;
            case UsbWriteMode.DdImage:
                await WriteDdAsync(request, progress, log, ct).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException("Unknown USB write mode.");
        }
    }

    // ------------------------------------------------------------ modes

    private static async Task FormatOnlyAsync(UsbWriteRequest request, Action<UsbProgress> progress, Action<string> log, CancellationToken ct)
    {
        progress(new UsbProgress(2, "Checking the USB drive"));
        var output = await RunPowerShellAsync(BuildFormatScript(request), progress, log, ct).ConfigureAwait(false);
        var root = ParseMarker(output, "ROOT|");
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Windows did not report the formatted USB volume.");
        progress(new UsbProgress(100, "USB drive formatted and ready"));
        log($"Volume ready at {root}");
    }

    private static async Task WriteIsoAsync(UsbWriteRequest request, Action<UsbProgress> progress, Action<string> log, CancellationToken ct)
    {
        var image = UsbBootableRules.InspectImage(request.ImagePath);
        if (!image.IsIsoLike)
            throw new InvalidOperationException("This file is not a recognized ISO 9660 / UDF image. Choose DD image mode to write it raw.");
        progress(new UsbProgress(2, "Mounting the ISO image"));
        var isoInfo = new IsoMountInfo();
        try
        {
            var mountOutput = await RunPowerShellAsync(BuildMountIsoScript(image.Path), progress, log, ct).ConfigureAwait(false);
            var info = ParseMarker(mountOutput, "ISOINFO|");
            if (string.IsNullOrWhiteSpace(info)) throw new InvalidOperationException("Windows could not mount the ISO image.");
            var parts = info.Split('|', 2);
            if (parts.Length < 2 || parts[1].Length < 3) throw new InvalidOperationException("Windows did not assign a drive letter to the mounted ISO image.");
            isoInfo = new IsoMountInfo { MountedByUs = parts[0] == "1", Root = parts[1].TrimEnd('\\') + "\\" };
            if (!Directory.Exists(isoInfo.Root)) throw new InvalidOperationException("The mounted ISO volume is not readable.");
            log($"ISO mounted at {isoInfo.Root}");

            var files = new List<(string Source, string Relative, long Length)>();
            long totalBytes = 0, maxFile = 0;
            foreach (var source in Directory.EnumerateFiles(isoInfo.Root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(isoInfo.Root, source);
                if (relative.StartsWith("..", StringComparison.Ordinal)) continue;
                if (relative.StartsWith("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                var length = new FileInfo(source).Length;
                totalBytes += length;
                if (length > maxFile) maxFile = length;
                files.Add((source, relative, length));
            }
            var maxAllowed = UsbBootableRules.MaxFileSize(request.FileSystem);
            if (maxFile > maxAllowed)
            {
                var fsName = UsbBootableRules.FileSystemName(request.FileSystem);
                throw new InvalidOperationException($"The image contains a file larger than {UsbBootableRules.FormatBytes(maxAllowed)}, which {fsName} cannot store. Choose NTFS or exFAT.");
            }
            if (request.DiskSizeBytes > 0 && totalBytes > request.DiskSizeBytes)
                throw new InvalidOperationException($"The ISO contains {UsbBootableRules.FormatBytes(totalBytes)} of files, more than the selected USB drive can hold.");
            log($"ISO files: {files.Count:N0} ({UsbBootableRules.FormatBytes(totalBytes)})");

            progress(new UsbProgress(8, "Preparing and formatting the USB drive"));
            var formatOutput = await RunPowerShellAsync(BuildFormatScript(request), progress, log, ct).ConfigureAwait(false);
            var usbRoot = ParseMarker(formatOutput, "ROOT|");
            if (string.IsNullOrWhiteSpace(usbRoot) || !Directory.Exists(usbRoot))
                throw new InvalidOperationException("Windows did not report the formatted USB volume.");

            long copied = 0;
            var lastReported = DateTime.UtcNow;
            var buffer = new byte[1024 * 1024];
            progress(new UsbProgress(65, "Copying ISO files to the USB drive"));
            foreach (var (source, relative, length) in files)
            {
                ct.ThrowIfCancellationRequested();
                var destination = Path.Combine(usbRoot, relative);
                var directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.SequentialScan))
                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.SequentialScan))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        copied += read;
                        if ((DateTime.UtcNow - lastReported).TotalMilliseconds >= 180)
                        {
                            lastReported = DateTime.UtcNow;
                            var percent = totalBytes > 0 ? 65 + (int)Math.Clamp(copied * 34 / totalBytes, 0, 34) : 99;
                            progress(new UsbProgress(percent, $"Copying {relative} ({UsbBootableRules.FormatBytes(copied)} of {UsbBootableRules.FormatBytes(totalBytes)})"));
                        }
                    }
                    output.Flush(true);
                }
            }
            progress(new UsbProgress(100, "Bootable USB media created"));
            log("Bootable USB media created from the ISO image.");
        }
        finally
        {
            if (isoInfo.MountedByUs && !string.IsNullOrWhiteSpace(isoInfo.Root))
            {
                try { await RunPowerShellAsync(BuildDismountIsoScript(image.Path), null, null, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { }
            }
        }
    }

    private static async Task WriteDdAsync(UsbWriteRequest request, Action<UsbProgress> progress, Action<string> log, CancellationToken ct)
    {
        var image = new FileInfo(request.ImagePath);
        if (!image.Exists) throw new FileNotFoundException("Image file not found.", image.FullName);
        if (image.Length <= 0) throw new InvalidOperationException("The image file is empty.");
        if (request.DiskSizeBytes > 0 && image.Length > request.DiskSizeBytes)
            throw new InvalidOperationException("The image is larger than the selected USB drive.");
        progress(new UsbProgress(2, "Preparing the USB drive for raw writing"));
        await RunPowerShellAsync(BuildClearDiskScript(request.DiskNumber), progress, log, ct).ConfigureAwait(false);
        progress(new UsbProgress(15, "Writing the image to the USB drive"));
        WriteRawImage(request.DiskNumber, image.FullName, image.Length, request.DiskSizeBytes, p =>
            progress(new UsbProgress(15 + (int)Math.Clamp(p * 83L / 100, 0, 83), $"Writing image... {p:0}%")), ct);
        try { await RunPowerShellAsync("Update-HostStorageCache -ErrorAction SilentlyContinue; Write-Output 'PROGRESS|99|Refreshing disk information'", null, null, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { }
        progress(new UsbProgress(100, "Raw image written to the USB drive"));
        log("Raw image written successfully.");
    }

    private sealed class IsoMountInfo
    {
        public bool MountedByUs { get; init; }
        public string Root { get; init; } = "";
    }

    private static string? ParseMarker(string output, string prefix)
    {
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(prefix, StringComparison.Ordinal)) return line[prefix.Length..].Trim();
        }
        return null;
    }

    // ------------------------------------------------------------ PowerShell execution

    private static async Task<string> RunPowerShellAsync(string script, Action<UsbProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sessionctrl-usb-{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(path, script, new UTF8Encoding(true), ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-OutputFormat");
            psi.ArgumentList.Add("Text");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(path);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start PowerShell for the USB operation.");
            var output = new StringBuilder();
            var error = new StringBuilder();
            var outputTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    lock (output) output.AppendLine(line);
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("PROGRESS|", StringComparison.Ordinal))
                    {
                        var parts = trimmed.Split('|', 3);
                        if (parts.Length >= 2 && int.TryParse(parts[1], out var percent))
                        {
                            var message = parts.Length >= 3 ? parts[2].Trim() : "";
                            progress?.Invoke(new UsbProgress(percent, message));
                            if (message.Length > 0) log?.Invoke(message);
                        }
                    }
                }
            });
            var errorTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    lock (error) error.AppendLine(line);
                }
            });
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
                throw;
            }
            if (process.ExitCode != 0)
            {
                var stderr = error.ToString().Trim();
                var stdout = output.ToString().Trim();
                var detail = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
                if (detail.Contains("#< CLIXML", StringComparison.Ordinal)) detail = detail[(detail.IndexOf("#< CLIXML", StringComparison.Ordinal) + 9)..].Trim();
                var last = detail.Replace("\r", "").Split('\n').Select(x => x.Trim()).LastOrDefault(x => x.Length > 0);
                throw new InvalidOperationException("The USB operation failed" + (string.IsNullOrWhiteSpace(last) ? "." : ": " + last));
            }
            return output.ToString();
        }
        finally
        {
            try { File.Delete(path); } catch (Exception) { }
        }
    }

    // ------------------------------------------------------------ scripts

    private static string PsQuote(string value) => "'" + (value ?? "").Replace("'", "''") + "'";

    private static string DiskSafetyPreamble(int diskNumber) => """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$n = __DISK__
$disk = Get-Disk -Number $n -ErrorAction Stop
if ($disk.IsSystem -or $disk.IsBoot) { throw 'Refusing to erase the system or boot disk.' }
if ($disk.BusType -notin @('USB','Removable')) { throw "Refusing to erase a non-USB disk ($($disk.BusType))." }
if ($disk.IsReadOnly) { throw 'The USB drive is read-only (write-protected).' }
""".Replace("__DISK__", diskNumber.ToString());

    private static string DismountVolumesBlock => """
Get-Partition -DiskNumber $n -ErrorAction SilentlyContinue | ForEach-Object {
  try {
    $v = Get-Volume -Partition $_ -ErrorAction SilentlyContinue
    if ($v) { Dismount-Volume -InputObject $v -Force -Confirm:$false -ErrorAction SilentlyContinue }
  } catch { }
}
""";

    internal static string BuildClearDiskScript(int diskNumber) => DiskSafetyPreamble(diskNumber) + "\n" + """
Write-Output 'PROGRESS|8|Dismounting volumes'
__DISMOUNT__
$hadParts = @(Get-Partition -DiskNumber $n -ErrorAction SilentlyContinue).Count -gt 0
try { Clear-Disk -Number $n -RemoveData -RemoveOEM -Confirm:$false -ErrorAction Stop }
catch { if ($hadParts) { throw "Could not clear the USB disk: $($_.Exception.Message)" } }
Update-HostStorageCache -ErrorAction SilentlyContinue
Write-Output 'CLEARED'
""".Replace("__DISMOUNT__", DismountVolumesBlock.TrimEnd());

    internal static string BuildFormatScript(UsbWriteRequest request)
    {
        var scheme = UsbBootableRules.PartitionSchemeName(request.PartitionScheme);
        var fs = UsbBootableRules.FormatVolumeFileSystemName(request.FileSystem);
        var label = UsbBootableRules.NormalizeLabel(request.VolumeLabel, request.FileSystem);
        var quick = request.QuickFormat ? "$true" : "$false";
        return DiskSafetyPreamble(request.DiskNumber) + "\n" + """
$scheme = '__SCHEME__'
$fs = '__FS__'
$label = '__LABEL__'
$quick = __QUICK__
Write-Output 'PROGRESS|22|Dismounting volumes'
__DISMOUNT__
Write-Output 'PROGRESS|30|Clearing the USB disk'
$hadParts = @(Get-Partition -DiskNumber $n -ErrorAction SilentlyContinue).Count -gt 0
try { Clear-Disk -Number $n -RemoveData -RemoveOEM -Confirm:$false -ErrorAction Stop }
catch { if ($hadParts) { throw "Could not clear the USB disk: $($_.Exception.Message)" } }
$disk = Get-Disk -Number $n -ErrorAction Stop
if ($disk.PartitionStyle -eq 'RAW') {
  Write-Output 'PROGRESS|38|Initializing the disk'
  Initialize-Disk -Number $n -PartitionStyle $scheme -Confirm:$false -ErrorAction Stop | Out-Null
} elseif ([string]$disk.PartitionStyle -ne $scheme) {
  throw "The disk is still $($disk.PartitionStyle); expected $scheme after clearing."
}
Write-Output 'PROGRESS|48|Creating the bootable partition'
$part = New-Partition -DiskNumber $n -UseMaximumSize -AssignDriveLetter -ErrorAction Stop
if ($scheme -eq 'MBR') {
  try { Set-Partition -DiskNumber $n -PartitionNumber $part.PartitionNumber -IsActive $true -ErrorAction Stop }
  catch { throw "Could not mark the partition active: $($_.Exception.Message)" }
}
$vol = $null
for ($i = 0; $i -lt 40 -and -not $vol; $i++) {
  Start-Sleep -Milliseconds 250
  $vol = Get-Partition -DiskNumber $n -PartitionNumber $part.PartitionNumber -ErrorAction SilentlyContinue | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
}
if (-not $vol -or -not $vol.DriveLetter) { throw 'Windows did not assign a drive letter to the new USB partition.' }
$letter = [string]$vol.DriveLetter
Write-Output "PROGRESS|58|Formatting $fs volume $letter"
$p = @{ DriveLetter = $letter; FileSystem = $fs; NewFileSystemLabel = $label; Confirm = $false; Force = $true }
if ($quick) { $p.Quick = $true }
try { Format-Volume @p -ErrorAction Stop | Out-Null }
catch { throw "Format failed: $($_.Exception.Message)" }
Write-Output "ROOT|$($letter):\"
Write-Output 'PROGRESS|65|Volume ready'
""".Replace("__SCHEME__", scheme).Replace("__FS__", fs).Replace("__LABEL__", label.Replace("'", "''"))
           .Replace("__QUICK__", quick).Replace("__DISMOUNT__", DismountVolumesBlock.TrimEnd());
    }

    internal static string BuildMountIsoScript(string imagePath) => """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$path = __PATH__
if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Image file not found.' }
$img = Get-DiskImage -ImagePath $path -ErrorAction SilentlyContinue
$weMounted = $false
if (-not $img -or -not $img.Attached) {
  Mount-DiskImage -ImagePath $path -ErrorAction Stop | Out-Null
  $weMounted = $true
}
$vol = $null
for ($i = 0; $i -lt 60 -and -not $vol; $i++) {
  Start-Sleep -Milliseconds 250
  $vol = Get-DiskImage -ImagePath $path -ErrorAction SilentlyContinue | Get-Volume -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Select-Object -First 1
}
if (-not $vol -or -not $vol.DriveLetter) {
  if ($weMounted) { try { Dismount-DiskImage -ImagePath $path -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch { } }
  throw 'Windows could not mount the ISO image or did not assign it a drive letter.'
}
$flag = if ($weMounted) { '1' } else { '0' }
Write-Output "ISOINFO|$flag|$($vol.DriveLetter):\"
""".Replace("__PATH__", PsQuote(imagePath));

    internal static string BuildDismountIsoScript(string imagePath) => """
$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference = 'SilentlyContinue'
Dismount-DiskImage -ImagePath __PATH__ -Confirm:$false | Out-Null
""".Replace("__PATH__", PsQuote(imagePath));

    // ------------------------------------------------------------ raw physical disk write

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    private static void WriteRawImage(int diskNumber, string imagePath, long imageSize, long diskSizeBytes, Action<double> progress, CancellationToken ct)
    {
        var handle = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", 0xC0000000u, 0x00000003u, IntPtr.Zero, 3u, 0x80u, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            var reason = new Win32Exception(err).Message;
            throw new IOException($"Could not open PhysicalDrive{diskNumber} for raw writing ({reason}). Close any window or program using the USB drive and try again.");
        }
        using (handle)
        using (var output = new FileStream(handle, FileAccess.Write, 1024 * 1024, false))
        using (var input = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
        {
            var buffer = new byte[1024 * 1024];
            long written = 0;
            int lastPct = -1;
            var lastReport = DateTime.UtcNow;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var writeLength = read;
                var isLast = input.Position >= input.Length;
                if (isLast && read % 4096 != 0)
                {
                    var padded = ((read + 4095) / 4096) * 4096;
                    if (diskSizeBytes <= 0 || written + padded <= diskSizeBytes)
                    {
                        Array.Clear(buffer, read, padded - read);
                        writeLength = padded;
                    }
                }
                output.Write(buffer, 0, writeLength);
                written += read;
                var pct = imageSize > 0 ? (int)Math.Clamp(written * 100 / imageSize, 0, 100) : 100;
                if (pct != lastPct && (pct == 100 || (DateTime.UtcNow - lastReport).TotalMilliseconds >= 180))
                {
                    lastPct = pct;
                    lastReport = DateTime.UtcNow;
                    progress(pct);
                }
            }
            output.Flush(true);
        }
    }
}
