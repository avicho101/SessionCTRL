using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Archives;
using SessionCTRL.Infrastructure.Archives;
using PathUtil = SessionCTRL.Core.Archives.ArchivePath;
namespace SessionCTRL.App.ViewModels;

/// <summary>One row in the Archive Manager file list.</summary>
public sealed class ArchiveEntryRow
{
    public ArchiveEntryRow(ArchiveEntryModel model, string? locationHint = null)
    {
        Model = model;
        LocationHint = locationHint ?? "";
    }

    public ArchiveEntryModel Model { get; }
    public string Name => Model.Name;
    public string Path => Model.Path;
    public string Key => Model.Key;
    public bool IsDirectory => Model.IsDirectory;
    public bool IsEncrypted => Model.IsEncrypted;
    public long Size => Model.Size;
    public string SizeText => IsDirectory ? "" : ArchiveVolumeSize.Format(Model.Size);
    public string PackedText => IsDirectory || Model.Size <= 0 ? "" : ArchiveVolumeSize.Format(Model.CompressedSize);
    public string RatioText => Model.RatioText;
    public string ModifiedText => Model.ModifiedUtc is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
    public string KindText => IsDirectory ? "Folder" : DescribeKind(Name);
    public string LocationHint { get; }
    public bool HasLocationHint => LocationHint.Length > 0;
    public string IconKey => IsDirectory ? "Icon.Folder" : "Icon.File";
    public Geometry? IconData => Application.Current?.TryFindResource(IconKey) as Geometry;
    public string ToolTip
    {
        get
        {
            var t = $"{Path}\nSize: {(IsDirectory ? "-" : SizeText + " (" + Model.Size.ToString("N0") + " bytes)")}";
            if (!IsDirectory && Model.Size > 0) t += $"   Packed: {PackedText} ({RatioText})";
            if (ModifiedText.Length > 0) t += $"\nModified: {ModifiedText}";
            if (IsEncrypted) t += "\nEncrypted";
            if (!string.IsNullOrEmpty(Model.LinkTarget)) t += $"\nSymbolic link → {Model.LinkTarget}";
            return t;
        }
    }

    private static string DescribeKind(string name)
    {
        var ext = System.IO.Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (ext.Length == 0) return "File";
        return ext switch
        {
            "txt" or "md" or "log" or "cfg" or "conf" or "ini" or "json" or "xml" or "yaml" or "yml" or "csv" => "Document",
            "exe" or "msi" or "dll" => "Program",
            "zip" or "7z" or "rar" or "tar" or "gz" or "bz2" or "xz" or "zst" => "Archive",
            "png" or "jpg" or "jpeg" or "gif" or "bmp" or "webp" or "ico" => "Image",
            "mp3" or "wav" or "flac" or "ogg" => "Audio",
            "mp4" or "mkv" or "avi" or "mov" => "Video",
            _ => ext.ToUpperInvariant() + " file",
        };
    }
}

/// <summary>One file or folder queued for a new archive (Create dialog).</summary>
public sealed class CreateSourceRow
{
    public CreateSourceRow(string fullPath)
    {
        FullPath = fullPath;
        IsFolder = Directory.Exists(fullPath);
        Name = System.IO.Path.GetFileName(fullPath.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(Name)) Name = fullPath;
        Size = IsFolder || !File.Exists(fullPath) ? 0 : new FileInfo(fullPath).Length;
        if (IsFolder)
        {
            try { Size = new DirectoryInfo(fullPath).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch (Exception) { }
        }
    }

    public string FullPath { get; }
    public string Name { get; }
    public bool IsFolder { get; }
    public long Size { get; }
    public string SizeText => IsFolder ? "Folder · " + ArchiveVolumeSize.Format(Size) : ArchiveVolumeSize.Format(Size);
    public Geometry? IconData => Application.Current?.TryFindResource(IsFolder ? "Icon.Folder" : "Icon.File") as Geometry;
    public string LocationText => System.IO.Path.GetDirectoryName(FullPath) ?? "";
}

public sealed record ArchiveFormatChoice(ArchiveFormat Format, string Label, string Description);
public sealed record ArchiveLevelChoice(int Level, string Label);
public sealed record ArchiveUpdateModeChoice(ArchiveUpdateMode Mode, string Label, string Description);
public sealed record ArchiveOverwriteChoice(ArchiveOverwritePolicy Policy, string Label);
public sealed record ArchiveBreadcrumb(string Label, string Path, bool IsLast, bool IsFirst = false);

/// <summary>
/// The Archive Manager tab: a 7-Zip-style archive workspace with navigation inside archives, extract/create/update,
/// split volumes, test, delete/rename and File Explorer context-menu integration.
/// </summary>
public sealed partial class ArchiveManagerViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly ArchiveEngine _engine = new();
    private readonly ArchivePauseGate _pauseGate = new();
    private IReadOnlyList<ArchiveEntryModel> _allEntries = Array.Empty<ArchiveEntryModel>();
    private ArchiveListing? _listing;
    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _archivePassword;
    private CancellationTokenSource? _cts;
    private string? _pendingArchivePath;
    private Func<Task>? _pendingPasswordAction;
    private string? _createExistingArchive;
    private string? _createExistingPassword;
    private bool _createExistingEncrypted;

    public ArchiveManagerViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "Archive manager";
        Subtitle = "ZIP, 7z, RAR, TAR, GZ and split volumes";
        CreateFormats = new ObservableCollection<ArchiveFormatChoice>(ArchiveFormats.CreatableFormats.Select(f => new ArchiveFormatChoice(f.Format, f.Name, f.Description)));
        _selectedCreateFormat = CreateFormats[0];
        Levels = new ObservableCollection<ArchiveLevelChoice>
        {
            new(0, "Store (no compression)"), new(1, "Fastest"), new(3, "Fast"), new(5, "Normal"), new(7, "Maximum"), new(9, "Ultra"),
        };
        _selectedCreateLevel = Levels[3];
        UpdateModes = new ObservableCollection<ArchiveUpdateModeChoice>
        {
            new(ArchiveUpdateMode.AddAndReplace, "Add or replace files", "Add new files and replace entries with the same name."),
            new(ArchiveUpdateMode.UpdateExisting, "Update existing files only", "Replace files that already exist; ignored names are not added."),
            new(ArchiveUpdateMode.Synchronize, "Synchronize (mirror)", "The archive ends up containing only the selected files and folders."),
        };
        _selectedUpdateMode = UpdateModes[0];
        OverwriteChoices = new ObservableCollection<ArchiveOverwriteChoice>
        {
            new(ArchiveOverwritePolicy.Overwrite, "Replace existing files"),
            new(ArchiveOverwritePolicy.Skip, "Skip files that already exist"),
            new(ArchiveOverwritePolicy.Rename, "Keep both (rename new files)"),
        };
        _selectedExtractOverwrite = OverwriteChoices[0];
        ApplySettingsDefaults();
        ExplorerIntegrationInstalled = ArchiveShellIntegration.IsInstalled(ExecutablePath());
        NotifyIntegrationLabels();
        // Keep the Explorer button label in sync when the setting is toggled elsewhere (Settings > Archives).
        hub.Settings.Changed += (_, _) => Hub.OnUi(() =>
        {
            ExplorerIntegrationInstalled = ArchiveShellIntegration.IsInstalled(ExecutablePath());
            NotifyIntegrationLabels();
        });
    }

    public override string IconKey => "Icon.Archive";
    public MainViewModel Main => _main;

    // =================================================================== archive state

    [ObservableProperty] private string? _archivePath;
    [ObservableProperty] private bool _hasArchive;
    [ObservableProperty] private string _archiveTitle = "No archive open";
    [ObservableProperty] private string _currentFolder = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _statusText = "Open an archive or create a new one to get started.";
    [ObservableProperty] private string _emptyTitle = "Open an archive or create a new one";
    [ObservableProperty] private string _summaryFormat = "-";
    [ObservableProperty] private string _summaryEntries = "-";
    [ObservableProperty] private string _summarySizes = "-";
    [ObservableProperty] private string _summaryRatio = "-";
    [ObservableProperty] private string _summaryVolumes = "-";
    [ObservableProperty] private string _summaryLocation = "";
    [ObservableProperty] private string _summaryEncryption = "Not encrypted";
    [ObservableProperty] private bool _isEncrypted;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteSplitVolumes))]
    private bool _isSplitArchive;
    [ObservableProperty] private string _selectionSummary = "";
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyTitle = "";
    [ObservableProperty] private string _busyDetail = "";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _isProgressIndeterminate;
    /// <summary>Short progress caption next to the bar, e.g. "42% · 5 of 20 files · 4.2 MB of 10 MB".</summary>
    [ObservableProperty] private string _progressSummary = "";
    /// <summary>True while the current operation is parked by the Pause button (the worker thread waits until Resume or Cancel).</summary>
    [ObservableProperty] private bool _isPaused;
    /// <summary>True when the current operation supports pausing (create/update, extract, test, rename/delete rewrites).</summary>
    [ObservableProperty] private bool _canPause;

    public string PauseButtonText => IsPaused ? "Resume" : "Pause";
    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(PauseButtonText));
    [ObservableProperty] private bool _explorerIntegrationInstalled;
    [ObservableProperty] private string _explorerIntegrationLabel = "";
    [ObservableProperty] private string _supportedFormatsNote = "";

    public ObservableCollection<ArchiveEntryRow> Entries { get; } = new();
    public ObservableCollection<ArchiveBreadcrumb> Breadcrumbs { get; } = new();
    public bool IsEmptyState => !HasArchive;
    public bool HasEntries => Entries.Count > 0;
    public bool IsEmptyFolder => HasArchive && Entries.Count == 0;
    public string ExplorerIntegrationToolTip => ExplorerIntegrationInstalled
        ? "SessionCTRL is in the File Explorer right-click menu for files, folders and archives. Click to remove it."
        : "Add \"Add to archive with SessionCTRL…\" to files and folders and Open / Extract verbs to every supported archive in the File Explorer right-click menu (for this Windows user, no administrator rights needed).";

    partial void OnHasArchiveChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(IsEmptyFolder));
    }

    partial void OnSearchChanged(string value) => RefreshView();

    private void RefreshView()
    {
        var query = Search.Trim();
        IEnumerable<ArchiveEntryModel> visible;
        if (query.Length > 0)
        {
            visible = _allEntries.Where(e => e.Path.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            visible = _allEntries.Where(e => string.Equals(PathUtil.ParentFolder(e.Key), CurrentFolder, StringComparison.OrdinalIgnoreCase));
        }
        var rows = visible
            .OrderByDescending(e => e.IsDirectory)
            .ThenByDescending(e => e.IsDirectory ? e.Path.Count(c => c == '/') : 0)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new ArchiveEntryRow(e, query.Length > 0 ? PathUtil.ParentFolder(e.Key) : null))
            .ToList();
        Entries.Clear();
        foreach (var r in rows) Entries.Add(r);
        BuildBreadcrumbs();
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsEmptyFolder));
        if (HasSelection) UpdateSelectionSummary();
    }

    private void BuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        var name = string.IsNullOrEmpty(ArchivePath) ? "Archive" : System.IO.Path.GetFileName(ArchivePath);
        if (string.IsNullOrEmpty(name)) name = ArchivePath ?? "Archive";
        Breadcrumbs.Add(new ArchiveBreadcrumb(name, "", CurrentFolder.Length == 0, IsFirst: true));
        if (CurrentFolder.Length > 0)
        {
            var parts = CurrentFolder.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var acc = "";
            for (var i = 0; i < parts.Length; i++)
            {
                acc = acc.Length == 0 ? parts[i] : acc + "/" + parts[i];
                Breadcrumbs.Add(new ArchiveBreadcrumb(parts[i], acc, i == parts.Length - 1));
            }
        }
    }

    private void UpdateSummary()
    {
        if (_listing == null) { HasArchive = false; return; }
        var info = ArchiveFormats.Info(_listing.Format);
        SummaryFormat = info.Name;
        SummaryEntries = $"{_listing.FileCount} file{(_listing.FileCount == 1 ? "" : "s")} · {_listing.FolderCount} folder{(_listing.FolderCount == 1 ? "" : "s")}" + (_listing.IsSolid ? " · solid" : "");
        SummarySizes = $"{ArchiveVolumeSize.Format(_listing.TotalSize)} → {ArchiveVolumeSize.Format(_listing.ArchiveBytes)}";
        SummaryRatio = ArchiveVolumeSize.FormatRatio(_listing.ArchiveBytes, _listing.TotalSize);
        IsSplitArchive = _listing.Volumes.Count > 1 && ArchiveFormats.TryGetSplitPart(_listing.Volumes[0], out _, out _);
        SummaryVolumes = IsSplitArchive ? $"{_listing.Volumes.Count} volumes ({ArchiveVolumeSize.Format(new FileInfo(_listing.Volumes[0]).Length)} each)" : "Single file";
        SummaryLocation = string.IsNullOrEmpty(ArchivePath) ? "" : System.IO.Path.GetDirectoryName(ArchivePath) ?? "";
        IsEncrypted = _listing.IsEncrypted || _listing.Entries.Any(e => e.IsEncrypted);
        SummaryEncryption = IsEncrypted ? "Encrypted (password protected)" : "Not encrypted";
        ArchiveTitle = string.IsNullOrEmpty(ArchivePath) ? "No archive open" : System.IO.Path.GetFileName(ArchivePath);
        Subtitle = $"{info.Name} · {ArchiveVolumeSize.Format(_listing.ArchiveBytes)}";
        HasArchive = true;
    }

    // =================================================================== opening archives

    /// <summary>Loads an archive into the manager (asking for a password when it is encrypted), showing progress and errors.</summary>
    public async Task LoadArchiveAsync(string path, string? password = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var parts = ArchiveEngine.ResolveParts(path);
        path = parts.Count > 0 ? parts[0] : path;
        _pendingArchivePath = path;
        _archivePassword = password;
        CancelOperation();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true; CanPause = false; BusyTitle = "Opening archive"; BusyDetail = System.IO.Path.GetFileName(path); ProgressPercent = 0; IsProgressIndeterminate = true; ProgressSummary = "";
        try
        {
            var listing = await _engine.ListAsync(path, _archivePassword, ct);
            ApplyListing(listing);
            if (_listing!.Warnings.Count > 0)
                _hub.Notify.Warning("Archive opened with warnings", string.Join("  ", _listing.Warnings.Take(2)));
        }
        catch (ArchivePasswordException)
        {
            IsBusy = false;
            ShowPasswordPrompt($"“{System.IO.Path.GetFileName(path)}” is password protected. Enter the password to open it.", () => LoadArchiveAsync(path, _archivePassword));
            return;
        }
        catch (OperationCanceledException) { StatusText = "Opening cancelled."; }
        catch (Exception ex)
        {
            _hub.Log.Warn("archives", $"Could not open {path}: {ex.Message}");
            StatusText = ex.Message;
            _hub.Notify.Error("Could not open the archive", ex.Message);
        }
        finally { ResetProgress(); }
    }

    private void ApplyListing(ArchiveListing listing)
    {
        _listing = listing;
        ArchivePath = listing.ArchivePath;
        _allEntries = listing.Entries;
        CurrentFolder = "";
        _selectedPaths.Clear();
        Search = "";
        UpdateSummary();
        RefreshView();
        UpdateSelectionSummary();
        StatusText = IsEncrypted ? "Archive opened. Some entries are encrypted; extraction asks for the password." : "Archive opened.";
    }

    [RelayCommand]
    private void CloseArchive()
    {
        _listing = null; _allEntries = Array.Empty<ArchiveEntryModel>(); ArchivePath = null; _archivePassword = null; CurrentFolder = "";
        Entries.Clear(); Breadcrumbs.Clear(); HasArchive = false; _selectedPaths.Clear(); UpdateSelectionSummary(); UpdateSummary();
        SummaryFormat = "-"; SummaryEntries = "-"; SummarySizes = "-"; SummaryRatio = "-"; SummaryVolumes = "-"; SummaryEncryption = "Not encrypted"; ArchiveTitle = "No archive open"; Subtitle = "ZIP, 7z, RAR, TAR, GZ and split volumes";
        StatusText = "Open an archive or create a new one to get started.";
    }

    [RelayCommand]
    private async Task OpenArchiveDialogAsync()
    {
        var files = FilePicker.Open("Open archive", ArchiveFormats.OpenFilter, multi: false);
        if (files.Length > 0) await LoadArchiveAsync(files[0]);
    }

    [RelayCommand]
    private void NewArchive() => OpenCreateDialog(Array.Empty<string>());

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!string.IsNullOrEmpty(ArchivePath)) await LoadArchiveAsync(ArchivePath!);
    }

    // =================================================================== navigation inside an archive

    [RelayCommand]
    private void NavigateRow(ArchiveEntryRow? row)
    {
        if (row == null) return;
        if (!row.IsDirectory) return;
        _selectedPaths.Clear();
        Search = "";
        CurrentFolder = row.Path;
        RefreshView();
        UpdateSelectionSummary();
        UpdateUp();
    }

    [RelayCommand]
    private void NavigateBreadcrumb(ArchiveBreadcrumb? crumb)
    {
        if (crumb == null) return;
        _selectedPaths.Clear();
        Search = "";
        CurrentFolder = crumb.Path;
        RefreshView();
        UpdateSelectionSummary();
    }

    [RelayCommand]
    private void GoUp()
    {
        if (CurrentFolder.Length == 0) return;
        CurrentFolder = PathUtil.ParentFolder(CurrentFolder);
        Search = "";
        _selectedPaths.Clear();
        RefreshView();
        UpdateSelectionSummary();
    }

    private void UpdateUp() { }

    public bool CanGoUp => CurrentFolder.Length > 0;
    partial void OnCurrentFolderChanged(string value) { OnPropertyChanged(nameof(CanGoUp)); }
    public bool IsFiltering => Search.Trim().Length > 0;

    [RelayCommand]
    private void ClearFilter() => Search = "";

    // =================================================================== selection

    /// <summary>Called by the view whenever the list selection changes.</summary>
    public void SetSelection(IEnumerable<ArchiveEntryRow> rows)
    {
        _selectedPaths.Clear();
        foreach (var r in rows) _selectedPaths.Add(r.Path);
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        HasSelection = _selectedPaths.Count > 0;
        if (!HasSelection) { SelectionSummary = ""; return; }
        var selected = _allEntries.Where(e => !e.IsDirectory && _selectedPaths.Contains(e.Path)).ToList();
        SelectionSummary = _selectedPaths.Count == 1
            ? $"Selected: {PathUtil.DisplayName(_selectedPaths.First())}"
            : $"Selected: {_selectedPaths.Count} items · {ArchiveVolumeSize.Format(selected.Sum(e => Math.Max(0, e.Size)))}";
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(IsFiltering));
    }

    private IReadOnlySet<string>? SelectedPathSet(bool selectedOnly) => selectedOnly && _selectedPaths.Count > 0 ? new HashSet<string>(_selectedPaths, StringComparer.OrdinalIgnoreCase) : null;

    private List<ArchiveEntryModel> SelectedEntries(bool selectedOnly)
    {
        if (!selectedOnly || _selectedPaths.Count == 0) return _allEntries.Where(e => !e.IsDirectory).ToList();
        return _allEntries.Where(e => !e.IsDirectory && IsInSelection(e.Path)).ToList();
    }

    private bool IsInSelection(string path)
    {
        var p = path.TrimEnd('/');
        foreach (var s in _selectedPaths)
        {
            var t = s.TrimEnd('/');
            if (string.Equals(p, t, StringComparison.OrdinalIgnoreCase)) return true;
            if (p.StartsWith(t + "/", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // =================================================================== extract

    [ObservableProperty] private bool _isExtractOpen;
    [ObservableProperty] private string _extractTitle = "Extract files";
    [ObservableProperty] private string _extractDestination = "";
    [ObservableProperty] private ArchiveOverwriteChoice? _selectedExtractOverwrite;
    [ObservableProperty] private bool _extractKeepPaths = true;
    [ObservableProperty] private string _extractPassword = "";
    [ObservableProperty] private bool _extractNeedsPassword;
    [ObservableProperty] private bool _extractSelectedOnly;
    [ObservableProperty] private bool _extractDeleteVolumes;
    [ObservableProperty] private string? _extractError;
    [ObservableProperty] private string _extractScopeText = "";

    /// <summary>The "delete split archive files after extraction" option only applies to full extracts of split-volume archives.</summary>
    public bool CanDeleteSplitVolumes => IsSplitArchive && !ExtractSelectedOnly;
    public ObservableCollection<ArchiveOverwriteChoice> OverwriteChoices { get; }

    [RelayCommand]
    private void ExtractAll() => OpenExtractDialog(selectedOnly: false);

    [RelayCommand]
    private void ExtractSelected() => OpenExtractDialog(selectedOnly: _selectedPaths.Count > 0);

    private void OpenExtractDialog(bool selectedOnly, string? destination = null, ArchiveOverwritePolicy? policy = null)
    {
        if (_listing == null) return;
        ExtractSelectedOnly = selectedOnly && _selectedPaths.Count > 0;
        var count = SelectedEntries(ExtractSelectedOnly).Count;
        var baseName = DefaultExtractFolderName();
        ExtractDestination = destination ?? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ArchivePath ?? "") ?? "", baseName);
        ExtractTitle = ExtractSelectedOnly ? $"Extract {count} selected file{(count == 1 ? "" : "s")}" : $"Extract {count} file{(count == 1 ? "" : "s")}";
        ExtractScopeText = ExtractSelectedOnly ? "Only the selected entries are extracted." : "All files in the archive are extracted.";
        ExtractNeedsPassword = IsEncrypted;
        ExtractKeepPaths = true;
        ExtractDeleteVolumes = false;
        ExtractError = null;
        SelectedExtractOverwrite = OverwriteChoices.FirstOrDefault(o => o.Policy == (policy ?? ArchiveOverwritePolicy.Overwrite)) ?? OverwriteChoices[0];
        IsExtractOpen = true;
    }

    private string DefaultExtractFolderName()
    {
        var name = System.IO.Path.GetFileName(ArchivePath ?? "archive");
        if (ArchiveFormats.TryGetSplitPart(ArchivePath ?? "", out var basePath, out _)) name = System.IO.Path.GetFileName(basePath);
        foreach (var ext in ArchiveFormats.All.SelectMany(f => f.Extensions).OrderByDescending(e => e.Length))
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { name = name[..^ext.Length]; break; }
        }
        if (string.IsNullOrWhiteSpace(name)) name = "archive";
        return name + " (extracted)";
    }

    [RelayCommand]
    private void BrowseExtractDestination()
    {
        var folder = FilePicker.Folder("Extract to folder", Directory.Exists(ExtractDestination) ? ExtractDestination : null);
        if (folder != null) ExtractDestination = folder;
    }

    [RelayCommand]
    private void CancelExtract() => IsExtractOpen = false;

    partial void OnExtractSelectedOnlyChanged(bool value) => OnPropertyChanged(nameof(CanDeleteSplitVolumes));

    [RelayCommand]
    private async Task ConfirmExtractAsync()
    {
        if (string.IsNullOrWhiteSpace(ExtractDestination)) { ExtractError = "Choose a destination folder."; return; }
        if (ExtractNeedsPassword && string.IsNullOrEmpty(ExtractPassword)) { ExtractError = "Enter the archive password."; return; }
        IsExtractOpen = false;
        var policy = SelectedExtractOverwrite?.Policy ?? ArchiveOverwritePolicy.Overwrite;
        var selected = SelectedPathSet(ExtractSelectedOnly);
        var deleteVolumes = ExtractDeleteVolumes && CanDeleteSplitVolumes;
        await RunExtractAsync(ExtractDestination, policy, ExtractKeepPaths, selected, string.IsNullOrEmpty(ExtractPassword) ? _archivePassword : ExtractPassword, deleteVolumes);
    }

    /// <summary>Loads <paramref name="path"/> if it is not already open and runs the quick extract used by the Explorer verbs.</summary>
    public async Task QuickExtractFromPathAsync(string path, bool intoFolder)
    {
        if (!HasArchive || !string.Equals(ArchivePath, path, StringComparison.OrdinalIgnoreCase))
            await LoadArchiveAsync(path);
        if (HasArchive) await QuickExtractAsync(intoFolder);
    }

    /// <summary>Quick action used by the Explorer verbs: extract everything next to the archive (or into a new sub-folder).</summary>
    public async Task QuickExtractAsync(bool intoFolder)
    {
        if (_listing == null || string.IsNullOrEmpty(ArchivePath)) return;
        var dir = System.IO.Path.GetDirectoryName(ArchivePath!) ?? "";
        var dest = intoFolder ? System.IO.Path.Combine(dir, DefaultExtractFolderName().Replace(" (extracted)", "")) : dir;
        var files = _allEntries.Where(e => !e.IsDirectory && string.IsNullOrEmpty(e.LinkTarget) && PathUtil.IsSafe(e.Key)).ToList();
        var conflicts = CountConflicts(files, dest, keepPaths: true, selected: null);
        if (conflicts > 0)
        {
            // Never overwrite silently from a one-click verb: ask in the Extract dialog (preselected "Keep both").
            OpenExtractDialog(selectedOnly: false, destination: dest, policy: ArchiveOverwritePolicy.Rename);
            ExtractKeepPaths = true;
            return;
        }
        await RunExtractAsync(dest, ArchiveOverwritePolicy.Overwrite, keepPaths: true, selected: null, _archivePassword);
    }

    private static int CountConflicts(IEnumerable<ArchiveEntryModel> files, string destRoot, bool keepPaths, IReadOnlySet<string>? selected)
    {
        var count = 0;
        foreach (var e in files)
        {
            if (selected != null && !IsInSet(e.Path, selected)) continue;
            var target = PathUtil.Resolve(destRoot, e.Key, keepPaths);
            if (target != null && File.Exists(target)) count++;
        }
        return count;
    }

    private static bool IsInSet(string path, IReadOnlySet<string> set)
    {
        var p = path.TrimEnd('/');
        if (set.Contains(p)) return true;
        var slash = p.LastIndexOf('/');
        while (slash > 0) { p = p[..slash]; if (set.Contains(p)) return true; slash = p.LastIndexOf('/'); }
        return false;
    }

    private async Task RunExtractAsync(string destination, ArchiveOverwritePolicy policy, bool keepPaths, IReadOnlySet<string>? selected, string? password, bool deleteVolumes = false)
    {
        if (string.IsNullOrEmpty(ArchivePath)) return;
        var archive = ArchivePath!;
        CancelOperation();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true; CanPause = true; BusyTitle = "Extracting"; BusyDetail = System.IO.Path.GetFileName(archive); ProgressPercent = 0; IsProgressIndeterminate = false; ProgressSummary = "";
        try
        {
            var progress = ProgressFor(System.IO.Path.GetFileName(archive));
            var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions
            {
                DestinationFolder = destination, Overwrite = policy, KeepPaths = keepPaths, SelectedPaths = selected, Password = password,
                DeleteVolumesAfterExtract = deleteVolumes,
            }, progress, ct, _pauseGate);
            StatusText = result.Message;
            foreach (var w in result.Warnings.Take(10)) _hub.Log.Warn("archives", w);
            if (result.DeletedVolumes.Count > 0)
            {
                // The split archive parts are gone, so there is nothing left to browse here.
                CloseArchive();
                StatusText = result.Message;
            }
            if (result.EntriesExtracted > 0 || result.FoldersExtracted > 0)
                _hub.Notify.Success("Extraction finished", result.Message, "Open folder", () => OpenInExplorer(destination));
            else
                _hub.Notify.Info("Nothing extracted", result.Message);
        }
        catch (OperationCanceledException) { StatusText = "Extraction cancelled."; }
        catch (ArchivePasswordException ex)
        {
            StatusText = ex.Message;
            ShowPasswordPrompt(ex.Message, () => RunExtractAsync(destination, policy, keepPaths, selected, _archivePassword, deleteVolumes));
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            _hub.Notify.Error("Extraction failed", ex.Message);
        }
        finally { ResetProgress(); }
    }

    /// <summary>Extracts a single entry to the temp folder and opens it with the default application.</summary>
    [RelayCommand]
    private async Task OpenEntryAsync(ArchiveEntryRow? row)
    {
        if (row == null || _listing == null || string.IsNullOrEmpty(ArchivePath)) return;
        if (row.IsDirectory) { NavigateRow(row); return; }
        var ext = System.IO.Path.GetExtension(row.Name).ToLowerInvariant();
        if (ext is ".exe" or ".msi" or ".bat" or ".cmd" or ".com" or ".scr" or ".ps1" or ".vbs" or ".js" or ".jse" or ".wsf" or ".lnk" or ".reg" or ".hta")
        {
            if (!await _hub.Dialogs.ConfirmAsync("Open this file?", $"“{row.Name}” is an executable or script inside the archive.\nOpening it will run it on this PC.", "Open anyway", danger: true)) return;
        }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ArchivePath!)))[..12];
        var tempDir = System.IO.Path.Combine(_hub.Paths.DataRoot, "temp", "archive-open", hash);
        try
        {
            Directory.CreateDirectory(tempDir);
            var target = PathUtil.MakeUnique(System.IO.Path.Combine(tempDir, System.IO.Path.GetFileName(row.Name)));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.Path };
            IsBusy = true; CanPause = false; BusyTitle = "Opening file"; BusyDetail = row.Name; ProgressPercent = 0; IsProgressIndeterminate = true; ProgressSummary = "";
            var extract = await _engine.ExtractAsync(ArchivePath!, new ArchiveExtractOptions { DestinationFolder = System.IO.Path.GetDirectoryName(target)!, Overwrite = ArchiveOverwritePolicy.Rename, KeepPaths = false, SelectedPaths = selected, Password = _archivePassword }, null, CancellationToken.None);
            IsBusy = false;
            if (extract.EntriesExtracted == 0) { _hub.Notify.Warning("Could not open the file", extract.Message); return; }
            // Flat extraction with one selected file lands on the unique name inside the target folder.
            var extracted = Directory.GetFiles(System.IO.Path.GetDirectoryName(target)!, System.IO.Path.GetFileName(row.Name) + "*").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? target;
            Process.Start(new ProcessStartInfo(extracted) { UseShellExecute = true });
            StatusText = $"Opened {row.Name} from a temporary copy.";
        }
        catch (Exception ex)
        {
            _hub.Notify.Error("Could not open the file", ex.Message);
            StatusText = ex.Message;
        }
        finally { ResetProgress(); }
    }

    // =================================================================== test / delete / rename / open folder

    [RelayCommand]
    private async Task TestArchiveAsync()
    {
        if (string.IsNullOrEmpty(ArchivePath)) return;
        CancelOperation(); _cts = new CancellationTokenSource(); var ct = _cts.Token;
        IsBusy = true; CanPause = true; BusyTitle = "Testing archive"; BusyDetail = System.IO.Path.GetFileName(ArchivePath); ProgressPercent = 0; IsProgressIndeterminate = false; ProgressSummary = "";
        try
        {
            var progress = ProgressFor(System.IO.Path.GetFileName(ArchivePath));
            var result = await _engine.TestAsync(ArchivePath!, _archivePassword, progress, ct, _pauseGate);
            StatusText = result.Message;
            if (result.Success) _hub.Notify.Success("Archive is OK", result.Message);
            else _hub.Notify.Error("Archive has errors", result.Message + " " + string.Join(" ", result.Warnings.Take(3)));
        }
        catch (ArchivePasswordException ex) { ShowPasswordPrompt(ex.Message, () => TestArchiveAsync()); }
        catch (OperationCanceledException) { StatusText = "Test cancelled."; }
        catch (Exception ex) { StatusText = ex.Message; _hub.Notify.Error("Test failed", ex.Message); }
        finally { ResetProgress(); }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (_listing == null || string.IsNullOrEmpty(ArchivePath) || _selectedPaths.Count == 0) return;
        var info = ArchiveFormats.Info(_listing.Format);
        if (!info.CanCreate)
        {
            _hub.Notify.Warning("Read-only archive", $"{info.Name} archives cannot be modified in SessionCTRL. Extract what you need and create a new archive instead.");
            return;
        }
        var names = _selectedPaths.Count == 1 ? _selectedPaths.First() : $"{_selectedPaths.Count} selected items";
        if (!await _hub.Dialogs.ConfirmAsync("Delete from archive?", $"Delete {names} from “{ArchiveTitle}”?\nThe archive is rewritten without them.", "Delete", danger: true)) return;
        await RewriteAsync((paths, progress, ct, pause) => _engine.DeleteEntriesAsync(ArchivePath!, paths, _archivePassword, progress, ct, pause), "Deleting entries", "Deleted from archive");
    }

    [RelayCommand]
    private async Task RenameSelectedAsync()
    {
        if (_listing == null || string.IsNullOrEmpty(ArchivePath) || _selectedPaths.Count != 1) return;
        var info = ArchiveFormats.Info(_listing.Format);
        if (!info.CanCreate) { _hub.Notify.Warning("Read-only archive", $"{info.Name} archives cannot be modified in SessionCTRL."); return; }
        var path = _selectedPaths.First();
        var current = PathUtil.DisplayName(path);
        var dialog = new InputDialog
        {
            Title = "Rename entry",
            Message = "New name inside the archive:",
            Label = "Name",
            PrimaryText = "Rename",
            Text = current,
            Validate = t => string.IsNullOrWhiteSpace(t) ? "Enter a name." : t.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 ? "A name cannot contain \\ / : * ? \" < > |" : null,
        };
        var newName = await _hub.Dialogs.ShowAsync(dialog);
        if (string.IsNullOrWhiteSpace(newName) || newName == current) return;
        await RewriteAsync((_, progress, ct, pause) => _engine.RenameEntryAsync(ArchivePath!, path, newName, _archivePassword, progress, ct, pause), "Renaming entry", "Renamed entry");
    }

    private async Task RewriteAsync(Func<IReadOnlyCollection<string>, IProgress<ArchiveProgress>, CancellationToken, ArchivePauseGate, Task<ArchiveResult>> operation, string busyTitle, string okTitle)
    {
        var paths = _selectedPaths.Where(p => !_selectedPaths.Any(other => other.Length > p.Length && other.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase))).ToList();
        CancelOperation(); _cts = new CancellationTokenSource(); var ct = _cts.Token;
        IsBusy = true; CanPause = true; BusyTitle = busyTitle; BusyDetail = ArchiveTitle; ProgressPercent = 0; IsProgressIndeterminate = true; ProgressSummary = "";
        try
        {
            var progress = ProgressFor(ArchiveTitle);
            await operation(paths, progress, ct, _pauseGate);
            var keepFolder = CurrentFolder;
            var password = _archivePassword;
            await LoadArchiveAsync(ArchivePath!, password);
            CurrentFolder = keepFolder;
            RefreshView();
            _hub.Notify.Success(okTitle, ArchiveTitle);
        }
        catch (OperationCanceledException) { StatusText = "Cancelled."; }
        catch (ArchivePasswordException ex) { ShowPasswordPrompt(ex.Message, () => RewriteAsync(operation, busyTitle, okTitle)); }
        catch (Exception ex) { StatusText = ex.Message; _hub.Notify.Error(busyTitle + " failed", ex.Message); }
        finally { ResetProgress(); }
    }

    [RelayCommand]
    private void OpenContainingFolder()
    {
        if (!string.IsNullOrEmpty(ArchivePath)) OpenInExplorer(System.IO.Path.GetDirectoryName(ArchivePath!) ?? "");
    }

    private static void OpenInExplorer(string folder)
    {
        try { if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); } catch (Exception) { }
    }

    // =================================================================== create / add dialog

    public ObservableCollection<ArchiveFormatChoice> CreateFormats { get; }
    public ObservableCollection<ArchiveLevelChoice> Levels { get; }
    public ObservableCollection<ArchiveUpdateModeChoice> UpdateModes { get; }
    public ObservableCollection<CreateSourceRow> CreateSources { get; } = new();

    [ObservableProperty] private bool _isCreateOpen;
    [ObservableProperty] private string _createTitle = "Create archive";
    [ObservableProperty] private string _createPrimaryText = "Create archive";
    [ObservableProperty] private bool _isUpdatingExisting;
    [ObservableProperty] private ArchiveFormatChoice? _selectedCreateFormat;
    [ObservableProperty] private ArchiveLevelChoice? _selectedCreateLevel;
    [ObservableProperty] private ArchiveUpdateModeChoice? _selectedUpdateMode;
    [ObservableProperty] private string _createArchivePath = "";
    [ObservableProperty] private bool _createSplitVolumes;
    [ObservableProperty] private string _createVolumeSizeText = "700m";
    [ObservableProperty] private string? _createError;
    [ObservableProperty] private string _createNote = "";
    [ObservableProperty] private bool _createHasSources;
    [ObservableProperty] private bool _createFormatEditable = true;
    [ObservableProperty] private bool _createEncrypt;
    [ObservableProperty] private string _createPassword = "";
    [ObservableProperty] private string _createPasswordConfirm = "";
    [ObservableProperty] private bool _createCanEncrypt;
    [ObservableProperty] private string _createEncryptHint = "";
    public string VolumeHint => "Part size, e.g. 700m, 4480m (DVD), 4g. Creates name.001, name.002, …";
    public bool CreateShowPassword => CreateEncrypt && CreateCanEncrypt;

    partial void OnCreateEncryptChanged(bool value) => OnPropertyChanged(nameof(CreateShowPassword));

    /// <summary>Enables the password options only for new ZIP archives; updating an existing archive keeps its current encryption.</summary>
    private void UpdateCreateEncryptState()
    {
        var fmt = SelectedCreateFormat?.Format ?? ArchiveFormat.Zip;
        if (IsUpdatingExisting)
        {
            CreateCanEncrypt = false;
            CreateEncrypt = false;
            CreateEncryptHint = _createExistingEncrypted
                ? "This archive is encrypted. Files you add are encrypted with the same password (WinZip AES-256)."
                : "This archive is not encrypted. Create a new ZIP archive to protect it with a password.";
        }
        else
        {
            CreateCanEncrypt = fmt == ArchiveFormat.Zip;
            if (!CreateCanEncrypt) CreateEncrypt = false;
            CreateEncryptHint = CreateCanEncrypt
                ? "WinZip AES-256 encryption with HMAC-SHA1 authentication, readable by 7-Zip, WinRAR and Windows archivers. File data and checksums are encrypted; file names stay visible in the listing."
                : "Password protection is available for ZIP archives only. Choose the ZIP format to enable it.";
        }
        OnPropertyChanged(nameof(CreateShowPassword));
    }

    private void ApplySettingsDefaults()
    {
        var s = _hub.Settings.Current;
        if (ArchiveFormats.TryParse(s.ArchiveDefaultFormat, out var fmt) && ArchiveFormats.Info(fmt).CanCreate)
            SelectedCreateFormat = CreateFormats.FirstOrDefault(f => f.Format == fmt) ?? CreateFormats[0];
        SelectedCreateLevel = Levels.OrderBy(l => Math.Abs(l.Level - Math.Clamp(s.ArchiveCompressionLevel, 0, 9))).First();
        CreateSplitVolumes = s.ArchiveVolumeSizeMb > 0;
        if (s.ArchiveVolumeSizeMb > 0) CreateVolumeSizeText = s.ArchiveVolumeSizeMb + "m";
    }

    partial void OnSelectedCreateFormatChanged(ArchiveFormatChoice? value)
    {
        // Keep the suggested file name in sync with the chosen format when creating a new archive.
        if (_createExistingArchive != null || string.IsNullOrWhiteSpace(CreateArchivePath) || value == null) return;
        var dir = System.IO.Path.GetDirectoryName(CreateArchivePath) ?? "";
        var stem = System.IO.Path.GetFileName(CreateArchivePath);
        if (value.Format == ArchiveFormat.Gzip) { /* keep the source file name, .gz is appended */ }
        foreach (var f in ArchiveFormats.All)
            foreach (var ext in f.Extensions.OrderByDescending(e => e.Length))
                if (stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && stem.Length > ext.Length) { stem = stem[..^ext.Length]; break; }
        var name = stem + (value.Format == ArchiveFormat.Gzip ? ".gz" : ArchiveFormats.Info(value.Format).SaveExtension);
        CreateArchivePath = System.IO.Path.Combine(dir, name);
        UpdateCreateEncryptState();
    }

    partial void OnSelectedCreateLevelChanged(ArchiveLevelChoice? value)
    {
        if (value != null) CreateNote = value.Level == 0 ? "Store: files are packed without compression (fastest)." : $"{value.Label} compression ({value.Level}/9).";
    }

    partial void OnCreateSplitVolumesChanged(bool value) => OnPropertyChanged(nameof(CreateNote));

    /// <summary>Opens the Create dialog for new sources, or the Add dialog when <paramref name="existingArchive"/> is set.</summary>
    public void OpenCreateDialog(IEnumerable<string> sources, string? existingArchive = null, string? existingPassword = null)
    {
        _createExistingArchive = existingArchive;
        // Updating an existing archive needs its password: the caller supplies it when adding to another archive,
        // otherwise the open archive's own password is reused (the classic "Add files" flow).
        _createExistingPassword = existingArchive == null ? null : existingPassword ?? (IsCurrentArchivePath(existingArchive) && IsEncrypted ? _archivePassword : null);
        _createExistingEncrypted = existingArchive != null && IsCurrentArchivePath(existingArchive) && IsEncrypted;
        IsUpdatingExisting = existingArchive != null;
        CreateTitle = IsUpdatingExisting ? "Add to archive" : "Create archive";
        CreatePrimaryText = IsUpdatingExisting ? "Add to archive" : "Create archive";
        CreateFormatEditable = true;
        CreateSources.Clear();
        foreach (var s in sources.Where(File.Exists).Concat(sources.Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!CreateSources.Any(x => string.Equals(x.FullPath, s, StringComparison.OrdinalIgnoreCase))) CreateSources.Add(new CreateSourceRow(s));
        if (existingArchive != null)
        {
            var fmt = ArchiveEngine.DetectFormat(existingArchive);
            SelectedCreateFormat = CreateFormats.FirstOrDefault(f => f.Format == fmt) ?? CreateFormats[0];
            CreateArchivePath = existingArchive;
            var parts = ArchiveEngine.ExistingArchiveParts(existingArchive);
            var split = parts.Count > 1 && ArchiveFormats.TryGetSplitPart(parts[0], out _, out _);
            CreateSplitVolumes = split;
            if (split) CreateVolumeSizeText = new FileInfo(parts[0]).Length + "b";
            SelectedUpdateMode = UpdateModes[0];
            CreateNote = ArchiveFormats.Info(fmt).CanCreate
                ? "Existing files with the same name are replaced; other entries stay in the archive."
                : $"{ArchiveFormats.Info(fmt).Name} archives are read-only in SessionCTRL and cannot be updated.";
        }
        else
        {
            ApplySettingsDefaults();
            SelectedUpdateMode = UpdateModes[0];
            var dir = CreateSources.Count > 0 ? System.IO.Path.GetDirectoryName(CreateSources[0].FullPath) ?? "" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var fmt = SelectedCreateFormat?.Format ?? ArchiveFormat.Zip;
            if (CreateSources.Count > 0)
            {
                var suggested = ArchiveFormats.SuggestArchiveName(CreateSources.Select(s => s.FullPath).ToList(), fmt);
                if (fmt == ArchiveFormat.Gzip) suggested = CreateSources[0].Name + ".gz";
                CreateArchivePath = System.IO.Path.Combine(dir, suggested);
            }
            else CreateArchivePath = System.IO.Path.Combine(dir, "archive" + ArchiveFormats.Info(fmt).SaveExtension);
            CreateNote = "Choose the files and folders to compress, then pick a format and destination.";
        }
        CreateError = null;
        CreateHasSources = CreateSources.Count > 0;
        CreateEncrypt = false;
        CreatePassword = "";
        CreatePasswordConfirm = "";
        UpdateCreateEncryptState();
        IsCreateOpen = true;
    }

    /// <summary>
    /// File Explorer "Add to another archive with SessionCTRL…": asks which archive the selected archive file(s) should be
    /// added to (an existing archive, or a new name typed in the dialog), then opens the Add dialog for that target.
    /// </summary>
    public async Task OpenAddToAnotherArchiveDialogAsync(IReadOnlyList<string> sources)
    {
        var files = sources.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return;
        var firstDir = System.IO.Path.GetDirectoryName(files[0]) ?? "";
        var what = files.Count == 1 ? $"“{System.IO.Path.GetFileName(files[0])}”" : $"{files.Count} selected archives";
        var picked = FilePicker.OpenOrNew($"Add {what} to another archive — choose an existing archive or type a new archive name", ArchiveFormats.OpenFilter, firstDir);
        if (string.IsNullOrWhiteSpace(picked)) return;
        string target;
        try { target = System.IO.Path.GetFullPath(picked.Trim().Trim('"')); }
        catch (Exception ex) { _hub.Notify.Error("Could not add to another archive", "The archive path is not valid: " + ex.Message); return; }
        if (files.Any(f => string.Equals(System.IO.Path.GetFullPath(f), target, StringComparison.OrdinalIgnoreCase)))
        {
            _hub.Notify.Warning("Choose another archive", $"“{System.IO.Path.GetFileName(target)}” is one of the selected archives. An archive cannot be added to itself.");
            return;
        }
        if (File.Exists(target) || ArchiveEngine.ExistingArchiveParts(target).Count > 0)
        {
            await OpenAddToExistingArchiveAsync(files, target);
            return;
        }
        // New target: create an archive that holds the selected archive file(s).
        OpenCreateDialog(files);
        CreateTitle = "Add to another archive";
        CreatePrimaryText = "Add to archive";
        var fmt = ArchiveFormats.DetectFromPath(target);
        if (fmt == ArchiveFormat.Auto)
        {
            var chosen = SelectedCreateFormat?.Format ?? ArchiveFormat.Zip;
            target += ArchiveFormats.Info(chosen).SaveExtension;
        }
        else if (!ArchiveFormats.Info(fmt).CanCreate)
        {
            CreateError = $"{ArchiveFormats.Info(fmt).Name} archives cannot be created in SessionCTRL. Type a .zip, .7z, .tar, .tar.gz, .tar.bz2 or .gz name.";
            return;
        }
        else
        {
            SelectedCreateFormat = CreateFormats.FirstOrDefault(f => f.Format == fmt) ?? SelectedCreateFormat;
        }
        CreateArchivePath = target;
        UpdateCreateEncryptState();
        CreateNote = $"“{System.IO.Path.GetFileName(files[0])}” will be added inside the new archive.";
    }

    /// <summary>Opens the Add dialog for an existing target archive, asking for its password first when it is encrypted.</summary>
    private async Task OpenAddToExistingArchiveAsync(IReadOnlyList<string> files, string target)
    {
        if (IsCurrentArchivePath(target))
        {
            OpenAddDialogForExisting(files, target, password: null, encrypted: IsEncrypted);
            return;
        }
        var encrypted = false;
        try
        {
            await _engine.ListAsync(target, null, CancellationToken.None);
        }
        catch (ArchivePasswordException)
        {
            encrypted = true;
            var openPassword = _archivePassword; // SubmitPasswordAsync temporarily stores the entered password in _archivePassword
            ShowPasswordPrompt($"“{System.IO.Path.GetFileName(target)}” is password protected. Enter its password to add files to it.", () =>
            {
                var entered = _archivePassword;
                _archivePassword = openPassword;
                OpenAddDialogForExisting(files, target, entered, encrypted: true);
                return Task.CompletedTask;
            });
            return;
        }
        catch (Exception)
        {
            // Unreadable target: let the Add dialog report the problem when confirming.
        }
        OpenAddDialogForExisting(files, target, password: null, encrypted);
    }

    private void OpenAddDialogForExisting(IReadOnlyList<string> files, string target, string? password, bool encrypted)
    {
        OpenCreateDialog(files, target, password);
        CreateTitle = "Add to another archive";
        CreatePrimaryText = "Add to archive";
        _createExistingEncrypted = encrypted;
        UpdateCreateEncryptState();
    }

    private bool IsCurrentArchivePath(string path)
    {
        if (string.IsNullOrEmpty(ArchivePath) || string.IsNullOrWhiteSpace(path)) return false;
        try { return string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(ArchivePath), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    [RelayCommand]
    private void CreateAddFiles()
    {
        var files = FilePicker.Open("Add files to the archive", "All files|*.*", multi: true);
        AddCreateSources(files);
    }

    [RelayCommand]
    private void CreateAddFolder()
    {
        var folder = FilePicker.Folder("Add a folder to the archive");
        if (folder != null) AddCreateSources(new[] { folder });
    }

    private void AddCreateSources(IEnumerable<string> paths)
    {
        foreach (var s in paths)
            if (!CreateSources.Any(x => string.Equals(x.FullPath, s, StringComparison.OrdinalIgnoreCase))) CreateSources.Add(new CreateSourceRow(s));
        CreateHasSources = CreateSources.Count > 0;
        CreateError = null;
        if (!IsUpdatingExisting && CreateSources.Count > 0)
        {
            // Refresh the suggested archive name and folder from the new first source.
            var dir = System.IO.Path.GetDirectoryName(CreateSources[0].FullPath) ?? "";
            var fmt = SelectedCreateFormat?.Format ?? ArchiveFormat.Zip;
            var suggested = ArchiveFormats.SuggestArchiveName(CreateSources.Select(s => s.FullPath).ToList(), fmt);
            CreateArchivePath = System.IO.Path.Combine(dir, suggested);
        }
    }

    [RelayCommand]
    private void CreateRemoveSource(CreateSourceRow? row)
    {
        if (row != null) CreateSources.Remove(row);
        CreateHasSources = CreateSources.Count > 0;
        if (CreateSources.Count == 0 && IsUpdatingExisting) CreateError = "Add at least one file or folder to the archive.";
    }

    [RelayCommand]
    private void BrowseCreateArchive()
    {
        var fmt = SelectedCreateFormat?.Format ?? ArchiveFormat.Zip;
        var suggestedName = string.IsNullOrWhiteSpace(CreateArchivePath) ? "archive" + ArchiveFormats.Info(fmt).SaveExtension : System.IO.Path.GetFileName(CreateArchivePath);
        var picked = FilePicker.Save("Save archive as", ArchiveFormats.SaveFilter(fmt), suggestedName);
        if (picked != null) { CreateArchivePath = picked; CreateError = null; }
    }

    [RelayCommand]
    private void CancelCreate() => IsCreateOpen = false;

    [RelayCommand]
    private async Task ConfirmCreateAsync()
    {
        CreateError = null;
        if (CreateSources.Count == 0) { CreateError = "Add at least one file or folder."; return; }
        var rawPath = (CreateArchivePath ?? "").Trim().Trim('"');
        var dir = System.IO.Path.GetDirectoryName(rawPath) ?? "";
        // Treat names typed without a folder as relative to the first source's folder (or Documents for the empty dialog).
        if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(rawPath))
            rawPath = System.IO.Path.Combine(CreateSources.Count > 0 ? System.IO.Path.GetDirectoryName(CreateSources[0].FullPath) ?? "" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), rawPath);
        if (rawPath.Length == 0) { CreateError = "Choose where to save the archive."; return; }
        try { rawPath = System.IO.Path.GetFullPath(rawPath); } catch (Exception ex) { CreateError = "The archive path is not valid: " + ex.Message; return; }
        if (Directory.Exists(rawPath)) { CreateError = "That path is a folder. Enter a file name for the archive."; return; }
        if (!Directory.Exists(System.IO.Path.GetDirectoryName(rawPath))) { CreateError = "The folder for the archive does not exist."; return; }

        var format = IsUpdatingExisting ? ArchiveEngine.DetectFormat(rawPath) : (SelectedCreateFormat?.Format ?? ArchiveFormats.DetectFromPath(rawPath));
        if (format == ArchiveFormat.Auto) format = ArchiveFormat.Zip;
        if (!ArchiveFormats.Info(format).CanCreate) { CreateError = $"{ArchiveFormats.Info(format).Name} archives cannot be created or updated. Choose 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 or GZ."; return; }

        long volumeSize = 0;
        if (CreateSplitVolumes)
        {
            if (!ArchiveVolumeSize.TryParse(CreateVolumeSizeText, out volumeSize, bareIsMegabytes: true))
            { CreateError = "Enter a valid volume size such as 700m, 4480m or 4g."; return; }
            if (volumeSize < 64 * 1024) { CreateError = "Volumes must be at least 64 KB."; return; }
        }

        var sources = CreateSources.Select(s => s.FullPath).ToList();
        var level = SelectedCreateLevel?.Level ?? 5;
        var mode = SelectedUpdateMode?.Mode ?? ArchiveUpdateMode.AddAndReplace;

        if (IsUpdatingExisting && ArchiveFormats.IsSingleFileFormat(format) && sources.Count > 1) { CreateError = "Gzip holds a single file."; return; }
        if (format == ArchiveFormat.Gzip && (sources.Count != 1 || Directory.Exists(sources[0]))) { CreateError = "Gzip compresses a single file. Choose 7z, ZIP or TAR to compress folders or several files."; return; }

        // Password protection: new ZIP archives can be encrypted; updating an existing encrypted archive re-uses its password.
        string? password = null;
        if (IsUpdatingExisting)
        {
            if (ArchiveFormats.Info(format).CanCreate)
                password = _createExistingPassword ?? (IsCurrentArchivePath(rawPath) && IsEncrypted ? _archivePassword : null);
        }
        else if (CreateEncrypt && CreateCanEncrypt)
        {
            if (format != ArchiveFormat.Zip) { CreateError = "Password protection is only available for ZIP archives."; return; }
            if (string.IsNullOrEmpty(CreatePassword)) { CreateError = "Enter a password, or untick “Encrypt with password”. "; return; }
            if (CreatePassword.Length < 4) { CreateError = "Use a password with at least 4 characters."; return; }
            if (!string.Equals(CreatePassword, CreatePasswordConfirm, StringComparison.Ordinal)) { CreateError = "The two passwords do not match."; return; }
            password = CreatePassword;
        }

        var exists = ArchiveEngine.ExistingArchiveParts(rawPath).Count > 0;
        if (!IsUpdatingExisting && exists)
        {
            if (!await _hub.Dialogs.ConfirmAsync("Replace existing archive?", $"“{System.IO.Path.GetFileName(rawPath)}” already exists.\nReplace it with the new archive?", "Replace", danger: true)) return;
        }
        IsCreateOpen = false;
        CancelOperation(); _cts = new CancellationTokenSource(); var ct = _cts.Token;
        var archiveName = System.IO.Path.GetFileName(rawPath);
        IsBusy = true; CanPause = true; BusyTitle = IsUpdatingExisting ? "Adding to archive" : "Creating archive"; BusyDetail = archiveName; ProgressPercent = 0; IsProgressIndeterminate = true; ProgressSummary = "Scanning files…";
        try
        {
            var progress = ProgressFor(archiveName);
            var result = await _engine.CreateOrUpdateAsync(rawPath, sources, new ArchiveCreateOptions { Format = format, CompressionLevel = level, VolumeSizeBytes = volumeSize, UpdateMode = mode, Password = password }, progress, ct, _pauseGate);
            var isUpdate = IsUpdatingExisting;
            CreateEncrypt = false;
            CreatePassword = "";
            CreatePasswordConfirm = "";
            var producedBytes = volumeSize > 0 ? result.ArchivePaths.Sum(p => new FileInfo(p).Length) : (File.Exists(rawPath) ? new FileInfo(rawPath).Length : 0);
            StatusText = $"{result.Message} · {ArchiveVolumeSize.Format(producedBytes)}";
            var produced = result.ArchivePaths.Count > 0 ? result.ArchivePaths[0] : rawPath;
            var folder = System.IO.Path.GetDirectoryName(rawPath) ?? "";
            _hub.Notify.Success(isUpdate ? "Archive updated" : "Archive created", $"{result.Message} · {System.IO.Path.GetFileName(produced)}" + (volumeSize > 0 ? $" ({result.ArchivePaths.Count} volumes)" : ""), "Open folder", () => OpenInExplorer(folder));
            // Updates reload the updated archive (the open one or the target chosen in "Add to another archive"); a new archive is opened too.
            if (isUpdate) await LoadArchiveAsync(rawPath, password);
            else await LoadArchiveAsync(produced, password);
        }
        catch (ArchivePasswordException ex)
        {
            StatusText = ex.Message;
            _hub.Notify.Error(IsUpdatingExisting ? "Could not update the encrypted archive" : "The encrypted archive could not be verified", ex.Message);
        }
        catch (OperationCanceledException) { StatusText = "Cancelled."; }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            _hub.Notify.Error(IsUpdatingExisting ? "Could not update the archive" : "Could not create the archive", ex.Message);
        }
        finally { ResetProgress(); }
    }

    // =================================================================== add to current archive

    [RelayCommand]
    private void AddToArchive()
    {
        if (string.IsNullOrEmpty(ArchivePath)) return;
        OpenCreateDialog(Array.Empty<string>(), ArchivePath);
    }

    // =================================================================== password prompt

    [ObservableProperty] private bool _isPasswordOpen;
    [ObservableProperty] private string _passwordPromptMessage = "";
    [ObservableProperty] private string _passwordPromptText = "";
    [ObservableProperty] private string? _passwordPromptError;

    private void ShowPasswordPrompt(string message, Func<Task> retry)
    {
        _pendingPasswordAction = retry;
        PasswordPromptMessage = message;
        PasswordPromptText = "";
        PasswordPromptError = null;
        IsPasswordOpen = true;
    }

    [RelayCommand]
    private async Task SubmitPasswordAsync()
    {
        if (string.IsNullOrEmpty(PasswordPromptText)) { PasswordPromptError = "Enter the password."; return; }
        _archivePassword = PasswordPromptText;
        PasswordPromptText = "";
        IsPasswordOpen = false;
        var action = _pendingPasswordAction;
        _pendingPasswordAction = null;
        if (action != null) await action();
    }

    [RelayCommand]
    private void CancelPassword()
    {
        _pendingPasswordAction = null;
        PasswordPromptText = "";
        IsPasswordOpen = false;
    }

    // =================================================================== file explorer integration

    private static string ExecutablePath()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return exe;
        var asm = typeof(ArchiveManagerViewModel).Assembly.Location;
        return asm.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? asm[..^4] + ".exe" : asm;
    }

    [RelayCommand]
    private void ToggleExplorerIntegration() => SetExplorerIntegration(!ExplorerIntegrationInstalled, announce: true);

    /// <summary>Installs or removes the File Explorer context-menu integration and remembers the choice in settings.</summary>
    public void SetExplorerIntegration(bool install, bool announce)
    {
        try
        {
            var exe = ExecutablePath();
            if (install)
            {
                ArchiveShellIntegration.Install(exe);
                ExplorerIntegrationInstalled = ArchiveShellIntegration.IsInstalled(exe);
                StatusText = ExplorerIntegrationInstalled ? "File Explorer menu installed: right-click files, folders or archives." : "File Explorer menu could not be verified.";
                if (announce) _hub.Notify.Success("File Explorer menu installed", "Right-click files or folders and choose “Add to archive with SessionCTRL…”, or right-click an archive to open or extract it.");
            }
            else
            {
                ArchiveShellIntegration.Uninstall();
                ExplorerIntegrationInstalled = false;
                StatusText = "File Explorer menu removed.";
                if (announce) _hub.Notify.Info("File Explorer menu removed", "SessionCTRL no longer appears in the Explorer right-click menu.");
            }
            _hub.Settings.Update(s => s.ArchiveExplorerIntegration = install);
            _hub.Log.Info("archives", install ? $"Installed File Explorer archive menu for {exe}" : "Removed File Explorer archive menu");
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            _hub.Notify.Error("File Explorer integration failed", ex.Message);
        }
        NotifyIntegrationLabels();
    }

    private void NotifyIntegrationLabels()
    {
        ExplorerIntegrationLabel = ExplorerIntegrationInstalled ? "Explorer menu: on" : "Add to Explorer menu";
        SupportedFormatsNote = "Open: ZIP, 7z, RAR, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, BZ2, XZ, ZST, LZ and split volumes (.001, .002, …).  Create: 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ.";
    }

    // =================================================================== busy / cancel

    [RelayCommand]
    private void CancelOperation()
    {
        _pauseGate.Resume(); // reset the pause switch so the next operation starts running
        IsPaused = false;
        try { _cts?.Cancel(); } catch (Exception) { }
    }

    /// <summary>Pause/Resume button: parks the worker thread (mid-file for large files) until resumed or cancelled.</summary>
    [RelayCommand]
    private void TogglePause()
    {
        if (!IsBusy || !CanPause) return;
        if (IsPaused) { _pauseGate.Resume(); IsPaused = false; }
        else { _pauseGate.Pause(); IsPaused = true; }
    }

    /// <summary>Builds the progress callback for an engine operation: keeps the busy card (title, detail, bar, summary) up to date.</summary>
    private IProgress<ArchiveProgress> ProgressFor(string fallbackDetail) => new Progress<ArchiveProgress>(p => ApplyProgress(p, fallbackDetail));

    private void ApplyProgress(ArchiveProgress p, string fallbackDetail)
    {
        ProgressPercent = p.Percent;
        IsProgressIndeterminate = p.Phase is ArchivePhase.Scanning or ArchivePhase.Splitting
            || (p.TotalBytes <= 0 && p.Phase is ArchivePhase.Compressing or ArchivePhase.Extracting or ArchivePhase.Testing);
        BusyDetail = string.IsNullOrEmpty(p.CurrentItem) ? fallbackDetail : p.CurrentItem;
        ProgressSummary = FormatProgress(p);
    }

    /// <summary>Human-readable progress line for the busy card (shared by create, update, extract, test and rewrite operations).</summary>
    internal static string FormatProgress(ArchiveProgress p)
    {
        if (p.Phase == ArchivePhase.Scanning) return "Scanning files…";
        if (p.Phase == ArchivePhase.Splitting) return "Splitting into volumes…";
        if (p.Phase == ArchivePhase.Done) return "Finishing…";
        var parts = new List<string>();
        if (p.TotalBytes > 0) parts.Add($"{p.Percent:0}%");
        if (p.FilesTotal > 0) parts.Add($"{Math.Min(p.FilesDone, p.FilesTotal)} of {p.FilesTotal} files");
        if (p.TotalBytes > 0) parts.Add($"{ArchiveVolumeSize.Format(p.CompletedBytes)} of {ArchiveVolumeSize.Format(p.TotalBytes)}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "";
    }

    private void ResetProgress()
    {
        _pauseGate.Resume();
        IsPaused = false;
        CanPause = false;
        IsBusy = false;
        IsProgressIndeterminate = false;
        ProgressSummary = "";
    }

    /// <summary>Called by the view when files are dropped onto the tab: a single archive opens, anything else becomes a new archive.</summary>
    public async Task HandleDropAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (IsCreateOpen)
        {
            AddCreateSources(paths);
            return;
        }
        var singleArchive = paths.Count == 1 && File.Exists(paths[0]) && ArchiveFormats.DetectFromPath(paths[0]) != ArchiveFormat.Auto;
        if (singleArchive)
        {
            if (!HasArchive) { await LoadArchiveAsync(paths[0]); return; }
            if (string.Equals(paths[0], ArchivePath, StringComparison.OrdinalIgnoreCase)) return;
            if (await _hub.Dialogs.ConfirmAsync("Open another archive?", $"Open “{System.IO.Path.GetFileName(paths[0])}” in the Archive Manager and close “{ArchiveTitle}”?", "Open"))
            {
                await LoadArchiveAsync(paths[0]);
                return;
            }
        }
        OpenCreateDialog(paths);
    }

    public void NotifyInitialState() => NotifyIntegrationLabels();
}
