using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Usb;
using SessionCTRL.Infrastructure.Usb;

namespace SessionCTRL.App.ViewModels;

public sealed record UsbModeOption(UsbWriteMode Mode, string Label, string Description)
{
    public override string ToString() => Label;
}

public sealed record UsbSchemeOption(UsbPartitionScheme Scheme, string Label)
{
    public override string ToString() => Label;
}

public sealed record UsbFileSystemOption(UsbFileSystem FileSystem, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Rufus-style USB bootable media tool: format, ISO image extraction or raw DD image write.</summary>
public sealed partial class UsbBootableViewModel : TabViewModel
{
    private readonly Hub _hub;
    private readonly UsbBootableService _service = new();
    private CancellationTokenSource? _cts;

    public UsbBootableViewModel(Hub hub)
    {
        _hub = hub;
        Title = "USB bootable media";
        Subtitle = "Create bootable USB drives from ISO or disk images";
        Modes = new[]
        {
            new UsbModeOption(UsbWriteMode.FormatOnly, "Non bootable (format only)", "Format the USB drive without writing an image."),
            new UsbModeOption(UsbWriteMode.IsoImage, "ISO image (extract files)", "Extract all files from an ISO 9660 / UDF image (Windows setup, UEFI Linux ISOs with EFI files)."),
            new UsbModeOption(UsbWriteMode.DdImage, "DD image (raw write)", "Write the image byte-for-byte directly to the USB drive (Linux hybrid ISOs and raw .img files)."),
        };
        Schemes = new[]
        {
            new UsbSchemeOption(UsbPartitionScheme.Mbr, "BIOS or UEFI (MBR)"),
            new UsbSchemeOption(UsbPartitionScheme.Gpt, "UEFI only (GPT)"),
        };
        FileSystems = new[]
        {
            new UsbFileSystemOption(UsbFileSystem.Fat32, "FAT32 (default; max file 4 GB)"),
            new UsbFileSystemOption(UsbFileSystem.FreeDos, "FreeDOS (FAT32 compatible, 8.3 label)"),
            new UsbFileSystemOption(UsbFileSystem.Ntfs, "NTFS (large files, Windows)"),
            new UsbFileSystemOption(UsbFileSystem.ExFat, "exFAT (large files, cross-platform)"),
        };
        _selectedMode = Modes[1];
        _selectedScheme = Schemes[0];
        _selectedFileSystem = FileSystems[0];
        _volumeLabel = UsbBootableRules.DefaultLabel;
        hub.Fire(RefreshDrivesAsync);
    }

    public override string IconKey => "Icon.Drive";
    public IReadOnlyList<UsbModeOption> Modes { get; }
    public IReadOnlyList<UsbSchemeOption> Schemes { get; }
    public IReadOnlyList<UsbFileSystemOption> FileSystems { get; }
    public ObservableCollection<UsbDriveInfo> Drives { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    [ObservableProperty] private UsbDriveInfo? _selectedDrive;
    [ObservableProperty] private UsbModeOption _selectedMode;
    [ObservableProperty] private UsbSchemeOption _selectedScheme;
    [ObservableProperty] private UsbFileSystemOption _selectedFileSystem;
    [ObservableProperty] private string _volumeLabel;
    [ObservableProperty] private bool _quickFormat = true;
    [ObservableProperty] private string _imagePath = "";
    [ObservableProperty] private string _imageInfoText = "";
    [ObservableProperty] private bool _hasImage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private int _progressPercent;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _statusText;
    [ObservableProperty] private bool _isRefreshing;

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasStatus => !string.IsNullOrEmpty(StatusText);
    public bool HasDrives => Drives.Count > 0;
    public bool IsIdle => !IsBusy;
    public bool CanCancel => IsBusy;
    public bool UsesFormatting => SelectedMode?.Mode != UsbWriteMode.DdImage;
    public bool FormattingEditable => UsesFormatting && !IsBusy;
    public bool IsDdMode => SelectedMode?.Mode == UsbWriteMode.DdImage;
    public bool IsImageRequired => SelectedMode?.Mode != UsbWriteMode.FormatOnly;
    public string ModeHint => SelectedMode?.Description ?? "";
    public bool IsFreeDos => SelectedFileSystem?.FileSystem == UsbFileSystem.FreeDos;
    public string FileSystemHint => IsFreeDos
        ? "FreeDOS uses FAT32 under the hood: SessionCTRL formats a FAT32 volume with a FreeDOS-style 11-character label and an active MBR partition. Use MBR (BIOS or UEFI), and provide the FreeDOS system files (KERNEL.SYS, COMMAND.COM) via an ISO image or raw image if you need a bootable FreeDOS disk."
        : "";
    public string StartButtonText => SelectedMode?.Mode switch
    {
        UsbWriteMode.FormatOnly => "Format USB drive",
        UsbWriteMode.DdImage => "Write image (DD)",
        _ => "Create bootable USB",
    };
    public string DrivesSummary => IsRefreshing ? "Scanning for USB drives..." : Drives.Count == 0
        ? "No USB/removable drives found. Insert a USB drive and click Refresh."
        : $"{Drives.Count} USB drive{(Drives.Count == 1 ? "" : "s")} found. System and boot disks are hidden.";

    partial void OnSelectedDriveChanged(UsbDriveInfo? value)
    {
        Error = null;
        StartCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedModeChanged(UsbModeOption value)
    {
        OnPropertyChanged(nameof(UsesFormatting));
        OnPropertyChanged(nameof(FormattingEditable));
        OnPropertyChanged(nameof(IsDdMode));
        OnPropertyChanged(nameof(IsImageRequired));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(StartButtonText));
        Error = null;
    }
    partial void OnSelectedFileSystemChanged(UsbFileSystemOption value)
    {
        Error = null;
        if (value.FileSystem == UsbFileSystem.FreeDos && SelectedScheme.Scheme != UsbPartitionScheme.Mbr)
            SelectedScheme = Schemes[0];
        OnPropertyChanged(nameof(IsFreeDos));
        OnPropertyChanged(nameof(FileSystemHint));
    }
    partial void OnQuickFormatChanged(bool value) => Error = null;
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(FormattingEditable));
        OnPropertyChanged(nameof(CanCancel));
        StartCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RefreshDrivesCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsRefreshingChanged(bool value) { OnPropertyChanged(nameof(DrivesSummary)); RefreshDrivesCommand.NotifyCanExecuteChanged(); }
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusTextChanged(string? value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnImagePathChanged(string value) => InspectSelectedImage();
    partial void OnImageInfoTextChanged(string value) => OnPropertyChanged(nameof(ImageInfoText));

    private bool CanStart() => !IsBusy && SelectedDrive != null;
    private bool CanRefresh() => !IsBusy && !IsRefreshing;
    private bool CanCancelOperation() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshDrivesAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var keep = SelectedDrive?.Number;
            var drives = await _service.EnumerateDrivesAsync().ConfigureAwait(true);
            Drives.Clear();
            foreach (var d in drives) Drives.Add(d);
            SelectedDrive = drives.FirstOrDefault(d => d.Number == keep) ?? drives.FirstOrDefault();
            OnPropertyChanged(nameof(HasDrives));
            OnPropertyChanged(nameof(DrivesSummary));
            if (drives.Count == 0) StatusText = "No safe USB drives found. Insert a USB flash drive or external USB disk.";
            else StatusText = $"{drives.Count} USB drive{(drives.Count == 1 ? "" : "s")} ready.";
        }
        catch (Exception ex)
        {
            Error = "Could not list USB drives: " + ex.Message;
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private void BrowseImage()
    {
        var picked = FilePicker.Open("Choose an ISO or disk image",
            "Disk images (*.iso;*.img;*.bin;*.raw;*.dd;*.wic;*.udf)|*.iso;*.img;*.bin;*.raw;*.dd;*.wic;*.udf|ISO images (*.iso)|*.iso|Raw disk images (*.img;*.bin;*.raw;*.dd;*.wic)|*.img;*.bin;*.raw;*.dd;*.wic|All files (*.*)|*.*");
        if (picked.Length > 0) ImagePath = picked[0];
    }

    [RelayCommand]
    private void ClearImage()
    {
        ImagePath = "";
    }

    private void InspectSelectedImage()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(ImagePath))
        {
            HasImage = false;
            ImageInfoText = "No image selected. Choose an ISO or disk image, or use Non bootable (format only).";
            return;
        }
        try
        {
            var info = UsbBootableRules.InspectImage(ImagePath);
            HasImage = true;
            var boot = info.IsBootable ? " - El Torito boot record detected" : "";
            ImageInfoText = $"{UsbBootableRules.ImageKindText(info.Kind)} - {info.SizeText}{boot}";
            if (info.IsIsoLike) SelectedMode = Modes.First(m => m.Mode == UsbWriteMode.IsoImage);
            else if (info.Kind == UsbImageKind.Raw) SelectedMode = Modes.First(m => m.Mode == UsbWriteMode.DdImage);
            else if (SelectedMode.Mode == UsbWriteMode.FormatOnly) SelectedMode = Modes.First(m => m.Mode == UsbWriteMode.DdImage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            HasImage = false;
            ImageInfoText = "Could not read the image file: " + ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        Error = null;
        StatusText = null;
        if (SelectedDrive is not { } drive) { Error = "Choose a USB drive."; return; }
        var labelError = UsbBootableRules.ValidateLabel(VolumeLabel, SelectedFileSystem.FileSystem);
        if (labelError != null) { Error = labelError; return; }
        var mode = SelectedMode.Mode;
        if (mode != UsbWriteMode.FormatOnly && string.IsNullOrWhiteSpace(ImagePath)) { Error = "Choose an image file to write."; return; }
        var fullImagePath = "";
        if (mode != UsbWriteMode.FormatOnly)
        {
            try { fullImagePath = Path.GetFullPath(ImagePath); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { Error = "The image path is not valid: " + ex.Message; return; }
        }
        UsbImageInfo? imageInfo = null;
        if (mode != UsbWriteMode.FormatOnly)
        {
            try { imageInfo = UsbBootableRules.InspectImage(fullImagePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Error = "Could not read the image file: " + ex.Message; return;
            }
            if (mode == UsbWriteMode.IsoImage && !imageInfo.IsIsoLike)
            {
                Error = "This file is not a recognized ISO 9660 / UDF image. Use DD image mode to write it raw."; return;
            }
            if (drive.SizeBytes > 0 && imageInfo.SizeBytes > drive.SizeBytes)
            {
                Error = "The image is larger than the selected USB drive."; return;
            }
        }
        var request = new UsbWriteRequest
        {
            DiskNumber = drive.Number,
            DiskModel = drive.Model,
            DiskSizeBytes = drive.SizeBytes,
            ImagePath = mode == UsbWriteMode.FormatOnly ? "" : fullImagePath,
            Mode = mode,
            PartitionScheme = SelectedScheme.Scheme,
            FileSystem = SelectedFileSystem.FileSystem,
            VolumeLabel = UsbBootableRules.NormalizeLabel(VolumeLabel, SelectedFileSystem.FileSystem),
            QuickFormat = QuickFormat,
            ImageKind = imageInfo?.Kind ?? UsbImageKind.Unknown,
            ImageBootable = imageInfo?.IsBootable ?? false,
        };
        var validation = UsbBootableRules.ValidateRequest(request);
        if (validation != null) { Error = validation; return; }

        var driveName = $"Disk {drive.Number}: {drive.Model} ({drive.SizeText})";
        var detail = $"Drive: {driveName}\nMode: {SelectedMode.Label}\n";
        if (mode != UsbWriteMode.FormatOnly)
            detail += $"Image: {Path.GetFileName(ImagePath)} ({imageInfo!.SizeText})\n";
        if (mode != UsbWriteMode.DdImage)
            detail += $"Target system: {SelectedScheme.Label}\nFile system: {UsbBootableRules.FileSystemName(SelectedFileSystem.FileSystem)}\nVolume label: {UsbBootableRules.NormalizeLabel(VolumeLabel, SelectedFileSystem.FileSystem)}\nFormat: {(QuickFormat ? "Quick" : "Full")}\n";
        detail += "\nALL DATA ON THIS USB DRIVE WILL BE PERMANENTLY ERASED. Windows will ask for administrator permission (UAC).";
        var ok = await _hub.Dialogs.ConfirmAsync(
            mode == UsbWriteMode.FormatOnly ? "Format USB drive?" : "Erase USB drive and write image?",
            $"This will erase every file on {driveName}.",
            mode == UsbWriteMode.FormatOnly ? "Format drive" : "Erase and write",
            danger: true,
            detail: detail);
        if (!ok) return;

        IsBusy = true;
        ProgressPercent = 0;
        ProgressText = "Waiting for Windows administrator permission (UAC)...";
        LogLines.Clear();
        AddLog($"{DateTime.Now:T} Starting {SelectedMode.Label} on {driveName}");
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var progress = new Progress<UsbProgress>(p =>
        {
            ProgressPercent = Math.Clamp(p.Percent, 0, 100);
            ProgressText = p.Message;
        });
        try
        {
            var result = await _service.WriteAsync(request, progress, msg => Hub.OnUi(() => AddLog(msg)), ct);
            if (result.Cancelled)
            {
                StatusText = "Cancelled.";
                ProgressText = "Cancelled.";
                AddLog("Cancelled.");
            }
            else if (!result.Success)
            {
                Error = result.Error ?? "The USB operation failed.";
                ProgressText = "Failed.";
                AddLog("Failed: " + Error);
                _hub.Notify.Error("USB operation failed", Error);
            }
            else
            {
                ProgressPercent = 100;
                ProgressText = "Done";
                StatusText = mode == UsbWriteMode.FormatOnly ? "USB drive formatted." : "Bootable USB media is ready.";
                AddLog("Done.");
                _hub.Notify.Success("USB media ready", StatusText);
                _hub.Audit.Record(AuditKind.Security, $"USB disk {drive.Number} {SelectedMode.Label} ({drive.Model})");
                _hub.Log.Info("usb", $"USB disk {drive.Number} completed {SelectedMode.Label} ({drive.Model}, {drive.SizeText})");
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
            ProgressText = "Cancelled.";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            ProgressText = "Failed.";
            AddLog("Failed: " + ex.Message);
            _hub.Notify.Error("USB operation failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
            _ = RefreshDrivesAfterAsync();
        }
    }

    private async Task RefreshDrivesAfterAsync()
    {
        await Task.Delay(1200).ConfigureAwait(true);
        if (IsBusy) return;
        try { await RefreshDrivesAsync().ConfigureAwait(true); } catch (Exception) { }
    }

    private void AddLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        LogLines.Add(line);
        if (LogLines.Count > 300) LogLines.RemoveAt(0);
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void Cancel()
    {
        ProgressText = "Cancelling...";
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
