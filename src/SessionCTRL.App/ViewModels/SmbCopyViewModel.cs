using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Storage;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Smb;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

public sealed record SmbConflictOption(ConflictPolicy Policy, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A local drive or folder offered by the SMB copy "This PC" button.</summary>
public sealed record LocalPlace(string Label, string Path);

/// <summary>One row in the SMB copy file list (refreshed on the UI thread as progress arrives).</summary>
public sealed class SmbCopyRow : ObservableObject
{
    public SmbCopyRow(SmbCopyItem item) { Item = item; }
    public SmbCopyItem Item { get; }
    public string Name => Item.RelativePath;
    public string DestinationPath => Item.DestinationPath;
    public string SizeText => TransferJob.FormatBytes(Item.Size);
    public double Progress => Item.Progress * 100;
    public bool IsRunning => Item.State == SmbCopyItemState.Copying;
    public bool IsFailed => Item.IsFailed;
    public bool IsVerified => Item.Verified;
    public bool HasNote => !string.IsNullOrEmpty(Item.Note);

    public string IconKey => Item.State switch
    {
        SmbCopyItemState.Completed => "Icon.Check",
        SmbCopyItemState.Failed => "Icon.Error",
        SmbCopyItemState.Skipped => "Icon.Minus",
        SmbCopyItemState.Copying => "Icon.Transfer",
        _ => "Icon.Clock",
    };

    public string StateText => Item.State switch
    {
        SmbCopyItemState.Pending => "Waiting",
        SmbCopyItemState.Copying => Item.Size > 0
            ? $"{TransferJob.FormatBytes(Math.Min(Item.BytesCopied, Item.Size))} of {SizeText} · {Item.Progress * 100:0}%"
            : "Copying",
        SmbCopyItemState.Completed => Item.Note ?? "Copied",
        SmbCopyItemState.Skipped => Item.Note ?? "Skipped (already exists)",
        SmbCopyItemState.Failed => Item.Error ?? "Failed",
        _ => "Cancelled",
    };

    public void Refresh()
    {
        foreach (var p in new[]
                 {
                     nameof(DestinationPath), nameof(SizeText), nameof(Progress), nameof(IsRunning), nameof(IsFailed),
                     nameof(IsVerified), nameof(HasNote), nameof(IconKey), nameof(StateText),
                 })
            OnPropertyChanged(p);
    }
}

/// <summary>
/// The SMB copy tool tab: copy files or folders to and from Windows PCs over SMB (UNC paths such as
/// \\PC\Share or \\PC\C$), or between local folders, with optional per-side sign-in.
/// </summary>
public sealed partial class SmbCopyViewModel : TabViewModel
{
    private readonly Hub _hub;
    private readonly SmbCopyEngine _engine = new();
    private readonly SmbPathSuggester _suggester = new();
    private readonly Dictionary<SmbCopyItem, SmbCopyRow> _rows = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _destinationSuggestCts;
    private int _destinationSuggestionGeneration;
    private bool _destinationFocused;
    private bool _closed;
    private SmbCopyRequest? _lastRequest;
    private SmbCopyResult? _lastResult;
    private const string RecentSourcesKey = "smbcopy.recent.sources";
    private const string RecentDestinationsKey = "smbcopy.recent.destinations";

    public SmbCopyViewModel(Hub hub)
    {
        _hub = hub;
        Title = "SMB copy";
        ConflictOptions = new[]
        {
            new SmbConflictOption(ConflictPolicy.Ask, "Ask me for each file"),
            new SmbConflictOption(ConflictPolicy.Overwrite, "Replace the existing file"),
            new SmbConflictOption(ConflictPolicy.Skip, "Keep the existing file (skip)"),
            new SmbConflictOption(ConflictPolicy.Rename, "Keep both (add a number)"),
            new SmbConflictOption(ConflictPolicy.OverwriteIfNewer, "Replace only if the source is newer"),
        };
        var s = hub.Settings.Current;
        _selectedConflict = ConflictOptions.FirstOrDefault(o => o.Policy == s.ConflictPolicy) ?? ConflictOptions[0];
        _preserveTimestamps = s.PreserveTimestamps;
        _verifyCopy = s.VerifyTransferChecksum;
        foreach (var path in RecentPaths.Parse(hub.Store.GetState(RecentSourcesKey))) RecentSources.Add(path);
        foreach (var path in RecentPaths.Parse(hub.Store.GetState(RecentDestinationsKey))) RecentDestinations.Add(path);
    }

    public override string IconKey => "Icon.Transfer";
    public IReadOnlyList<SmbConflictOption> ConflictOptions { get; }
    public ObservableCollection<SmbCopyRow> Items { get; } = new();
    public ObservableCollection<string> RecentSources { get; } = new();
    public ObservableCollection<string> RecentDestinations { get; } = new();
    public ObservableCollection<SmbSuggestion> DestinationSuggestions { get; } = new();

    [ObservableProperty] private bool _isDestinationSuggestionsOpen;
    [ObservableProperty] private string? _destinationSuggestionNote;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCopyCommand))]
    private string _sourcePath = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCopyCommand))]
    private string _destinationPath = "";

    [ObservableProperty] private string _sourceUser = "";
    [ObservableProperty] private string _destinationUser = "";
    [ObservableProperty] private SmbConflictOption _selectedConflict;
    [ObservableProperty] private bool _preserveTimestamps;
    [ObservableProperty] private bool _verifyCopy;
    [ObservableProperty] private bool _syncMode;
    [ObservableProperty] private bool _deleteExtras;

    public bool IsSyncModeOff => !SyncMode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCopyCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCopyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearListCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryFailedCommand))]
    private bool _isCopying;

    public bool HasFailed => _lastResult?.FailedCount > 0;

    partial void OnSyncModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSyncModeOff));
        if (!value) DeleteExtras = false;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCopyCommand))]
    private bool _isCancelling;

    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _statusText = "Choose what to copy, then start the copy.";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private string? _error;

    /// <summary>Passwords come straight from the PasswordBoxes; they are never bound, saved or logged.</summary>
    public string SourcePassword { get; set; } = "";
    public string DestinationPassword { get; set; } = "";

    /// <summary>Raised after a copy ends so the view can clear its PasswordBoxes.</summary>
    public event EventHandler? PasswordsCleared;

    public bool HasItems => Items.Count > 0;

    partial void OnSourcePathChanged(string value) => Error = null;

    partial void OnDestinationPathChanged(string value)
    {
        Error = null;
        ScheduleDestinationSuggestions(immediate: false);
    }

    partial void OnDestinationUserChanged(string value)
    {
        if (_destinationFocused && !IsCopying) ScheduleDestinationSuggestions(immediate: true);
    }

    /// <summary>Called by the view when the destination PasswordBox changes (passwords never go through bindings).</summary>
    public void SetDestinationPassword(string value)
    {
        if (DestinationPassword == value) return;
        DestinationPassword = value;
        if (_destinationFocused && !IsCopying) ScheduleDestinationSuggestions(immediate: true);
    }

    public void ClearSecrets()
    {
        SourcePassword = "";
        DestinationPassword = "";
        PasswordsCleared?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ destination path completion

    /// <summary>True while the destination box has keyboard focus so suggestions know whether to show a popup.</summary>
    public void SetDestinationFocus(bool focused)
    {
        if (_destinationFocused == focused) return;
        _destinationFocused = focused;
        if (!focused)
        {
            CancelDestinationSuggestions();
            DestinationSuggestions.Clear();
            DestinationSuggestionNote = null;
            IsDestinationSuggestionsOpen = false;
        }
        else if (!IsCopying && !string.IsNullOrWhiteSpace(DestinationPath))
        {
            ScheduleDestinationSuggestions(immediate: true);
        }
    }

    public void AcceptDestinationSuggestion(SmbSuggestion? suggestion)
    {
        if (suggestion == null) return;
        var previous = DestinationPath;
        DestinationPath = suggestion.Path;
        if (string.Equals(previous, suggestion.Path, StringComparison.Ordinal))
            ScheduleDestinationSuggestions(immediate: true);
    }

    public void DismissDestinationSuggestions()
    {
        CancelDestinationSuggestions();
        DestinationSuggestions.Clear();
        DestinationSuggestionNote = null;
        IsDestinationSuggestionsOpen = false;
    }

    private void CancelDestinationSuggestions()
    {
        _destinationSuggestionGeneration++;
        var cts = _destinationSuggestCts;
        _destinationSuggestCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    private void ScheduleDestinationSuggestions(bool immediate)
    {
        if (_closed) return;
        CancelDestinationSuggestions();
        var text = (DestinationPath ?? "").Trim();
        if (!_destinationFocused || IsCopying || text.Length == 0 || !SmbDestinationCompletion.TryParseQuery(text, out _))
        {
            DestinationSuggestions.Clear();
            DestinationSuggestionNote = null;
            IsDestinationSuggestionsOpen = false;
            return;
        }
        var generation = _destinationSuggestionGeneration;
        var cts = new CancellationTokenSource();
        _destinationSuggestCts = cts;
        DestinationSuggestions.Clear();
        DestinationSuggestionNote = "Looking for folders…";
        IsDestinationSuggestionsOpen = true;
        _ = LoadDestinationSuggestionsAsync(text, generation, immediate, cts.Token);
    }

    private async Task LoadDestinationSuggestionsAsync(string text, int generation, bool immediate, CancellationToken ct)
    {
        try
        {
            if (!immediate) await Task.Delay(220, ct);
            var credentials = new SmbCredentials(DestinationUser.Trim(), DestinationPassword);
            var result = await _suggester.GetSuggestionsAsync(text, credentials, ct);
            ct.ThrowIfCancellationRequested();
            if (_closed || generation != _destinationSuggestionGeneration) return;
            DestinationSuggestions.Clear();
            foreach (var suggestion in result.Suggestions) DestinationSuggestions.Add(suggestion);
            if (result.Suggestions.Count > 0) DestinationSuggestionNote = null;
            else DestinationSuggestionNote = result.Unavailable
                ? "No suggestions — the folder is not reachable or did not respond"
                : "No matching folders";
            IsDestinationSuggestionsOpen = _destinationFocused && !IsCopying;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_closed || generation != _destinationSuggestionGeneration) return;
            DestinationSuggestions.Clear();
            DestinationSuggestionNote = "No suggestions";
            IsDestinationSuggestionsOpen = _destinationFocused && !IsCopying;
            _hub.Log.Debug("smb", "Destination suggestions failed: " + Core.Security.Redactor.Redact(ex.Message));
        }
    }

    // ------------------------------------------------------------------ commands

    private bool CanStartCopy() => !IsCopying && !string.IsNullOrWhiteSpace(SourcePath) && !string.IsNullOrWhiteSpace(DestinationPath);

    [RelayCommand(CanExecute = nameof(CanStartCopy))]
    private async Task StartCopyAsync()
    {
        Error = null;
        DismissDestinationSuggestions();
        _rows.Clear();
        Items.Clear();
        OnPropertyChanged(nameof(HasItems));
        OverallProgress = 0;
        SummaryText = "";

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var request = new SmbCopyRequest
        {
            Source = SourcePath,
            Destination = DestinationPath,
            SourceCredentials = new SmbCredentials(SourceUser.Trim(), SourcePassword),
            DestinationCredentials = new SmbCredentials(DestinationUser.Trim(), DestinationPassword),
            ConflictPolicy = SelectedConflict.Policy,
            PreserveTimestamps = PreserveTimestamps,
            VerifyAfterCopy = VerifyCopy,
            Sync = SyncMode,
            DeleteExtras = SyncMode && DeleteExtras,
        };
        RememberPaths(request.Source, request.Destination);
        _lastRequest = request;
        _lastResult = null;
        OnPropertyChanged(nameof(HasFailed));
        RetryFailedCommand.NotifyCanExecuteChanged();

        IsCopying = true;
        IsCancelling = false;
        StatusText = "Checking the source…";
        var progress = new Progress<SmbCopyUpdate>(OnProgress);
        try
        {
            var result = await _engine.CopyAsync(request, progress, AskConflictAsync, ct);
            _lastResult = result;
            ApplyResult(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                StatusText = "Copy cancelled before any file was copied.";
                _hub.Notify.Info("SMB copy cancelled");
            }
        }
        catch (Exception ex)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            if (!_closed)
            {
                Error = message;
                StatusText = "The copy did not run.";
                _hub.Log.Warn("smb", "SMB copy did not run: " + message);
                _hub.Notify.Error("SMB copy failed", message);
            }
        }
        finally
        {
            IsCopying = false;
            IsCancelling = false;
            _cts?.Dispose();
            _cts = null;
            ClearSecrets();
        }
    }

    private bool CanCancelCopy() => IsCopying && !IsCancelling;

    [RelayCommand(CanExecute = nameof(CanCancelCopy))]
    private void CancelCopy()
    {
        IsCancelling = true;
        StatusText = "Cancelling…";
        _cts?.Cancel();
    }

    private bool CanClearList() => !IsCopying && Items.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearList))]
    private void ClearList()
    {
        _rows.Clear();
        Items.Clear();
        OnPropertyChanged(nameof(HasItems));
        OverallProgress = 0;
        SummaryText = "";
        Error = null;
        StatusText = "Choose what to copy, then start the copy.";
        _lastRequest = null;
        _lastResult = null;
        OnPropertyChanged(nameof(HasFailed));
        ClearListCommand.NotifyCanExecuteChanged();
        RetryFailedCommand.NotifyCanExecuteChanged();
    }

    private bool CanRetryFailed() => !IsCopying && _lastRequest != null && _lastResult?.FailedCount > 0;

    /// <summary>Copies only the files that failed in the last run again, keeping the completed rows as they are.</summary>
    [RelayCommand(CanExecute = nameof(CanRetryFailed))]
    private async Task RetryFailedAsync()
    {
        if (_lastRequest is not { } request || _lastResult is not { } previous) return;
        Error = null;
        var failed = previous.FailedCount;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsCopying = true;
        IsCancelling = false;
        StatusText = $"Retrying {failed} failed file{(failed == 1 ? "" : "s")}.";
        var progress = new Progress<SmbCopyUpdate>(OnProgress);
        try
        {
            var result = await _engine.RetryFailedAsync(request, previous, progress, AskConflictAsync, ct);
            _lastResult = result;
            ApplyResult(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                StatusText = "Retry cancelled.";
                _hub.Notify.Info("SMB retry cancelled");
            }
        }
        catch (Exception ex)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            if (!_closed)
            {
                Error = message;
                StatusText = "The retry did not run.";
                _hub.Log.Warn("smb", "SMB retry did not run: " + message);
                _hub.Notify.Error("SMB retry failed", message);
            }
        }
        finally
        {
            IsCopying = false;
            IsCancelling = false;
            _cts?.Dispose();
            _cts = null;
            ClearSecrets();
            RetryFailedCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void BrowseSourceFolder()
    {
        var picked = FilePicker.Folder("Choose the folder to copy from", ExistingFolder(SourcePath));
        if (picked != null) SourcePath = picked;
    }

    [RelayCommand]
    private void BrowseSourceFile()
    {
        var picked = FilePicker.Open("Choose the file to copy", "All files (*.*)|*.*", initialDir: ExistingFolder(SourcePath));
        if (picked.Length > 0) SourcePath = picked[0];
    }

    [RelayCommand]
    private void BrowseDestinationFolder()
    {
        var picked = FilePicker.Folder("Choose the folder to copy to", ExistingFolder(DestinationPath));
        if (picked != null) DestinationPath = picked;
    }

    [RelayCommand]
    private void BrowseDestinationFile()
    {
        var picked = FilePicker.Save("Choose the destination file", "All files (*.*)|*.*", SuggestedDestinationName());
        if (picked != null) DestinationPath = picked;
    }

    [RelayCommand]
    private void OpenDestination()
    {
        var target = DestinationPath.Trim();
        if (target.Length == 0) return;
        try
        {
            if (!SmbPath.TryParse(target, out var path, out _)) return;
            var folder = Directory.Exists(path.FullPath) ? path.FullPath : Path.GetDirectoryName(path.FullPath);
            if (folder != null && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
                return;
            }
            _hub.Notify.Info("Folder not found", "The destination folder does not exist yet.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            _hub.Notify.Error("Could not open the destination", Core.Security.Redactor.Redact(ex.Message));
        }
    }

    // ------------------------------------------------------------------ progress

    private void OnProgress(SmbCopyUpdate update)
    {
        if (_closed) return;
        if (update.Phase == SmbCopyPhase.Planned && update.Plan is { } plan)
        {
            _rows.Clear();
            Items.Clear();
            foreach (var item in plan.Items)
            {
                var row = new SmbCopyRow(item);
                _rows[item] = row;
                Items.Add(row);
            }
            OnPropertyChanged(nameof(HasItems));
            ClearListCommand.NotifyCanExecuteChanged();
            StatusText = plan.Items.Count == 0
                ? "The source folder is empty. Copying creates the destination folder only."
                : $"Copying {plan.Items.Count:N0} file{(plan.Items.Count == 1 ? "" : "s")} ({TransferJob.FormatBytes(plan.TotalBytes)})…";
            return;
        }

        if (update.Phase is SmbCopyPhase.Completed or SmbCopyPhase.Cancelled)
        {
            OverallProgress = update.Phase == SmbCopyPhase.Completed ? 100 : Progress(update);
        }
        else
        {
            OverallProgress = Progress(update);
        }

        if (update.Item is { } current && _rows.TryGetValue(current, out var active)) active.Refresh();

        var speed = update.BytesPerSecond > 0 ? TransferJob.FormatBytes((long)update.BytesPerSecond) + "/s" : "";
        var remaining = Math.Max(0, update.TotalBytes - update.ProcessedBytes);
        var eta = speed.Length > 0 && update.BytesPerSecond > 1 && remaining > 0 ? " · " + FormatEta(TimeSpan.FromSeconds(remaining / update.BytesPerSecond)) + " left" : "";
        SummaryText = $"{update.FinishedFiles:N0} of {update.TotalFiles:N0} files · {TransferJob.FormatBytes(update.ProcessedBytes)} of {TransferJob.FormatBytes(update.TotalBytes)}{(speed.Length > 0 ? " · " + speed : "")}{eta}";
    }

    private static double Progress(SmbCopyUpdate update)
        => update.TotalBytes > 0 ? Math.Clamp(update.ProcessedBytes * 100.0 / update.TotalBytes, 0, 100) : 0;

    private static string FormatEta(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private void ApplyResult(SmbCopyResult result)
    {
        foreach (var row in Items) row.Refresh();
        ClearListCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasFailed));
        RetryFailedCommand.NotifyCanExecuteChanged();
        if (result.DeleteErrors.Count > 0) Error = "Some extra items could not be deleted:\n" + string.Join("\n", result.DeleteErrors.Take(8));

        var parts = new List<string>();
        if (result.CompletedCount > 0) parts.Add($"{result.CompletedCount:N0} copied");
        if (result.SkippedCount > 0) parts.Add($"{result.SkippedCount:N0} skipped");
        if (result.FailedCount > 0) parts.Add($"{result.FailedCount:N0} failed");
        if (result.CancelledCount > 0) parts.Add($"{result.CancelledCount:N0} cancelled");
        if (result.DeletedCount > 0) parts.Add($"{result.DeletedCount:N0} extras deleted");
        if (result.VerifiedCount > 0) parts.Add($"{result.VerifiedCount:N0} verified (SHA-256)");
        var summary = parts.Count == 0 ? "No files to copy" : string.Join(", ", parts);
        var size = TransferJob.FormatBytes(result.BytesCopied);
        var speed = result.AverageBytesPerSecond > 0 ? $" at {TransferJob.FormatBytes((long)result.AverageBytesPerSecond)}/s" : "";

        if (result.Cancelled)
        {
            StatusText = $"Copy cancelled: {summary} ({size}{speed}).";
        }
        else if (result.FailedCount > 0)
        {
            StatusText = $"Finished with errors: {summary} ({size}{speed}).";
        }
        else if (result.Items.Count == 0)
        {
            StatusText = "Done: the source folder was empty, so only the destination folder was created.";
        }
        else
        {
            StatusText = $"Done: {summary} ({size}{speed}).";
        }

        if (_closed) return;

        var kind = result.FailedCount > 0 ? AuditKind.TransferFailed : AuditKind.TransferCompleted;
        _hub.Audit.Record(kind, $"SMB copy {summary}: {SourcePath.Trim()} → {DestinationPath.Trim()}");

        if (result.Cancelled)
            _hub.Notify.Info("SMB copy cancelled", $"{summary} ({size}).");
        else if (result.FailedCount > 0)
            _hub.Notify.Warning("SMB copy finished with errors", $"{summary}. See the file list for details.");
        else if (result.Items.Count == 0)
            _hub.Notify.Success("SMB copy complete", "No files to copy; the destination folder is ready.");
        else
            _hub.Notify.Success("SMB copy complete", $"{summary} ({size}){speed}.", "Open", () => OpenDestinationCommand.Execute(null));
    }

    private async Task<TransferConflictResponse> AskConflictAsync(TransferConflictRequest request, CancellationToken ct)
    {
        var dialog = new ConflictDialog(request);
        using var reg = ct.Register(() => dialog.Cancel());
        return await _hub.Dialogs.ShowAsync(dialog).ConfigureAwait(false) ?? new TransferConflictResponse(ConflictDecision.Skip, false);
    }

    // ------------------------------------------------------------------ recent paths

    /// <summary>Remembers a source or destination path in the persisted recent list (most recent first, max 8).</summary>
    private void RememberPaths(string source, string destination)
    {
        void Remember(ObservableCollection<string> list, string path, string key)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var updated = RecentPaths.Add(list, path);
            list.Clear();
            foreach (var item in updated) list.Add(item);
            _hub.Store.SetState(key, RecentPaths.Serialize(list));
        }
        Remember(RecentSources, source, RecentSourcesKey);
        Remember(RecentDestinations, destination, RecentDestinationsKey);
    }

    public void ClearRecentPaths(bool sources)
    {
        if (sources) { RecentSources.Clear(); _hub.Store.SetState(RecentSourcesKey, "[]"); }
        else { RecentDestinations.Clear(); _hub.Store.SetState(RecentDestinationsKey, "[]"); }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A drive or folder on this PC for the "This PC" picker in the path rows.</summary>
    public static IReadOnlyList<LocalPlace> LocalPlaces()
    {
        var places = new List<LocalPlace>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string label, string? path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path) || !seen.Add(path)) return;
            places.Add(new LocalPlace(label, path));
        }
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady) continue;
                    var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.DriveType.ToString() : drive.VolumeLabel;
                    Add($"{label} ({drive.Name.TrimEnd('\\')})", drive.RootDirectory.FullName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("User folder", profile);
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (profile.Length > 0) Add("Downloads", Path.Combine(profile, "Downloads"));
        return places;
    }

    private static string? ExistingFolder(string path)
    {
        try
        {
            var text = path.Trim().Trim('"');
            if (text.Length == 0) return null;
            if (Directory.Exists(text)) return text;
            var parent = Path.GetDirectoryName(text);
            return parent != null && Directory.Exists(parent) ? parent : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private string SuggestedDestinationName()
    {
        try
        {
            if (SmbPath.TryParse(SourcePath, out var source, out _) && source.Kind == SmbPathKind.Local && File.Exists(source.FullPath))
                return Path.GetFileName(source.FullPath);
        }
        catch (Exception) { /* fall through to a generic name */ }
        return "copied-file";
    }

    public override async Task<bool> CloseAsync()
    {
        if (IsCopying)
        {
            var ok = await _hub.Dialogs.ConfirmAsync("Cancel the copy?", "A copy is still running. Closing this tab cancels it; the file in progress is removed.",
                "Cancel copy and close", danger: true);
            if (!ok) return false;
            _closed = true;
            _cts?.Cancel();
        }
        else
        {
            _closed = true;
        }
        CancelDestinationSuggestions();
        ClearSecrets();
        return true;
    }
}
