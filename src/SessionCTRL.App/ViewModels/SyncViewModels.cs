using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Sync;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Sync;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

public sealed record SyncDirectionOption(SyncDirection Value, string Label, string Hint);
public sealed record SyncDirectionChoice(SyncDirection Value, string Label);
public sealed record SyncSessionOption(Guid Id, string Label);

/// <summary>One row of the sync preview: a pending copy or delete with its reason and size.</summary>
public sealed class SyncChangeRow
{
    public bool IsDelete { get; init; }
    public string Action { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string Detail { get; init; } = "";
}

/// <summary>
/// Folder sync / mirror jobs window: saved one-way sync jobs with preview (new, changed and extra files),
/// optional deletion of extras at the destination, run with progress/cancel and persistence of the last run.
/// </summary>
public sealed partial class SyncViewModel : ObservableObject
{
    private readonly Hub _hub;
    private readonly Guid? _defaultSessionId;
    private readonly string _defaultLocal;
    private readonly string _defaultRemote;
    private CancellationTokenSource? _cts;
    private SyncPlan? _previewPlan;
    private SyncJob? _previewJob;
    private bool _loadingJob;
    private Guid _currentJobId;
    private DateTimeOffset _currentCreatedUtc;
    private Guid _currentSessionId;
    private string _currentSessionName = "";
    private string? _currentSessionHost;

    public SyncViewModel(Hub hub, Session? defaultSession, string? localFolder, string? remoteFolder)
    {
        _hub = hub;
        _defaultLocal = Directory.Exists(localFolder) ? localFolder! : "";
        _defaultRemote = string.IsNullOrWhiteSpace(remoteFolder) ? "/" : remoteFolder!;
        Directions = new[]
        {
            new SyncDirectionChoice(SyncDirection.LocalToRemote, "Local folder → Remote folder (upload)"),
            new SyncDirectionChoice(SyncDirection.RemoteToLocal, "Remote folder → Local folder (download)"),
        };
        _selectedDirection = Directions[0];
        Sessions = new ObservableCollection<SyncSessionOption>();
        foreach (var s in hub.Store.Sessions
                     .OrderByDescending(x => x.LastConnectedUtc ?? DateTimeOffset.MinValue)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            Sessions.Add(new SyncSessionOption(s.Id, $"{s.Name} ({s.Host})"));
        _defaultSessionId = defaultSession?.Id
            ?? hub.Store.Sessions.OrderByDescending(x => x.LastConnectedUtc ?? DateTimeOffset.MinValue).Select(x => (Guid?)x.Id).FirstOrDefault();
        Jobs = new ObservableCollection<SyncJob>();
        foreach (var j in hub.Store.SyncJobs) Jobs.Add(j);
        StartNewJob();
    }

    public event EventHandler? CloseRequested;
    public ObservableCollection<SyncJob> Jobs { get; }
    public ObservableCollection<SyncSessionOption> Sessions { get; }
    public ObservableCollection<SyncChangeRow> PreviewChanges { get; } = new();
    public IReadOnlyList<SyncDirectionChoice> Directions { get; }

    [ObservableProperty] private SyncSessionOption? _selectedSession;

    [ObservableProperty] private SyncJob? _selectedJob;
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editLocalFolder = "";
    [ObservableProperty] private string _editRemoteFolder = "";
    [ObservableProperty] private bool _editDeleteExtras;
    [ObservableProperty] private SyncDirectionChoice _selectedDirection;
    [ObservableProperty] private string _sessionLabel = "";
    [ObservableProperty] private string _directionHint = "";
    [ObservableProperty] private string _previewSummary = "Preview shows what would be copied or deleted — nothing is changed until you run the sync.";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string? _progressText;

    public bool IsIdle => !IsBusy;
    public bool HasSelectedJob => SelectedJob != null;
    public bool HasPreview => _previewPlan != null;
    public bool HasChanges => _previewPlan?.HasChanges == true;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public string ModeHint => EditDeleteExtras
        ? "Mirror: extra files and folders at the destination that are not in the source are deleted (listed in the preview first)."
        : "Sync: new and changed files are copied one way; files that exist only at the destination are left alone.";

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        if (value) ProgressPercent = 0;
    }

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnEditDeleteExtrasChanged(bool value) { OnPropertyChanged(nameof(ModeHint)); if (!_loadingJob) ClearPreview(); }
    partial void OnEditLocalFolderChanged(string value) { if (!_loadingJob) ClearPreview(); }
    partial void OnEditRemoteFolderChanged(string value) { if (!_loadingJob) ClearPreview(); }
    partial void OnEditNameChanged(string value) { if (!_loadingJob) ClearPreview(); }
    partial void OnSelectedDirectionChanged(SyncDirectionChoice value)
    {
        DirectionHint = value?.Value == SyncDirection.RemoteToLocal
            ? "Source: remote folder. Destination: local folder. New and changed files are downloaded."
            : "Source: local folder. Destination: remote folder. New and changed files are uploaded.";
        if (!_loadingJob) ClearPreview();
    }

    partial void OnSelectedSessionChanged(SyncSessionOption? value)
    {
        if (_loadingJob) return;
        _currentSessionId = value?.Id ?? Guid.Empty;
        var s = value != null ? _hub.Store.GetSession(value.Id) : null;
        _currentSessionName = s?.Name ?? "";
        _currentSessionHost = s?.Host;
        UpdateSessionLabel();
        Error = null;
        ClearPreview();
    }

    private void UpdateSessionLabel(string? extra = null)
    {
        var label = _currentSessionId != Guid.Empty
            ? _hub.Store.GetSession(_currentSessionId) is { } s
                ? $"Session: {s.Name} ({s.Host})"
                : $"Session: {_currentSessionName} — this session no longer exists. Pick another session, or delete this job."
            : Sessions.Count == 0
                ? "No saved sessions yet. Create an SSH or file-transfer session first — folder sync connects to it over SFTP/SCP."
                : "Pick the session (server) this sync connects to.";
        SessionLabel = label + extra;
    }

    partial void OnSelectedJobChanged(SyncJob? value)
    {
        OnPropertyChanged(nameof(HasSelectedJob));
        if (value == null) return;
        _loadingJob = true;
        try
        {
            EditName = value.Name;
            EditLocalFolder = value.LocalFolder;
            EditRemoteFolder = value.RemoteFolder;
            EditDeleteExtras = value.DeleteExtras;
            SelectedDirection = Directions.FirstOrDefault(d => d.Value == value.Direction) ?? Directions[0];
            _currentJobId = value.Id;
            _currentCreatedUtc = value.CreatedUtc;
            _currentSessionId = value.SessionId;
            _currentSessionName = value.SessionName;
            var session = _hub.Store.GetSession(value.SessionId);
            _currentSessionHost = session?.Host;
            SelectedSession = session != null ? Sessions.FirstOrDefault(o => o.Id == value.SessionId) : null;
            UpdateSessionLabel(value.LastRunUtc is { } lr ? $" · last run {lr.ToLocalTime():g}: {value.LastResult}" : "");
            Error = null;
            Status = null;
        }
        finally { _loadingJob = false; }
        ClearPreview();
    }

    private void StartNewJob()
    {
        _loadingJob = true;
        try
        {
            SelectedJob = null;
            _currentJobId = Guid.NewGuid();
            _currentCreatedUtc = DateTimeOffset.UtcNow;
            var pick = (_defaultSessionId is { } id ? Sessions.FirstOrDefault(o => o.Id == id) : null) ?? Sessions.FirstOrDefault();
            SelectedSession = pick;
            var s = pick != null ? _hub.Store.GetSession(pick.Id) : null;
            _currentSessionId = pick?.Id ?? Guid.Empty;
            _currentSessionName = s?.Name ?? "";
            _currentSessionHost = s?.Host;
            EditName = s != null ? $"{s.Name} sync" : "Folder sync";
            EditLocalFolder = _defaultLocal;
            EditRemoteFolder = _defaultRemote;
            EditDeleteExtras = false;
            SelectedDirection = Directions[0];
            UpdateSessionLabel();
            Error = null;
            Status = null;
        }
        finally { _loadingJob = false; }
        ClearPreview();
    }

    private void ClearPreview()
    {
        _previewPlan = null;
        _previewJob = null;
        PreviewChanges.Clear();
        PreviewSummary = "Preview shows what would be copied or deleted — nothing is changed until you run the sync.";
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(HasChanges));
    }

    private void ReloadJobs(Guid? selectId)
    {
        Jobs.Clear();
        foreach (var j in _hub.Store.SyncJobs) Jobs.Add(j);
        if (selectId is { } id && Jobs.FirstOrDefault(j => j.Id == id) is { } match) { SelectedJob = match; }
        else { SelectedJob = null; OnPropertyChanged(nameof(HasSelectedJob)); }
    }

    private SyncJob? BuildJob(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(EditName)) { error = "Give the sync job a name."; return null; }
        var local = (EditLocalFolder ?? "").Trim();
        if (local.Length == 0) { error = "Choose a local folder."; return null; }
        if (local.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(local)) { error = "Enter a full local folder path (for example C:\\Users\\me\\site)."; return null; }
        var remote = (EditRemoteFolder ?? "").Trim().Replace('\\', '/');
        if (remote.Length == 0) { error = "Enter the remote folder path on the server."; return null; }
        if (!remote.StartsWith('/')) remote = "/" + remote;
        if (SelectedDirection == null) { error = "Choose a direction."; return null; }
        if (SelectedDirection.Value == SyncDirection.LocalToRemote && !Directory.Exists(local)) { error = "The local source folder does not exist."; return null; }
        var session = _currentSessionId != Guid.Empty ? _hub.Store.GetSession(_currentSessionId) : null;
        if (session == null)
        {
            error = _currentSessionId != Guid.Empty
                ? "The session for this job no longer exists. Pick another session, or delete this job."
                : Sessions.Count == 0
                    ? "Add a saved SSH or file-transfer session first — folder sync needs a server to connect to."
                    : "Choose the session (server) this sync connects to.";
            return null;
        }
        try { local = Path.GetFullPath(local); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { error = "The local folder path is not valid."; return null; }
        return new SyncJob
        {
            Id = _currentJobId, Name = EditName.Trim(), CreatedUtc = _currentCreatedUtc,
            SessionId = session.Id, SessionName = session.Name,
            Direction = SelectedDirection.Value, LocalFolder = local, RemoteFolder = remote, DeleteExtras = EditDeleteExtras,
        };
    }

    [RelayCommand]
    private void NewJob() => StartNewJob();

    [RelayCommand]
    private void BrowseLocalFolder()
    {
        var picked = FilePicker.Folder("Choose the local sync folder", Directory.Exists(EditLocalFolder) ? EditLocalFolder : null);
        if (picked != null) EditLocalFolder = picked;
    }

    [RelayCommand]
    private void SaveJob()
    {
        if (BuildJob(out var err) is not { } job) { Error = err; Status = null; return; }
        try
        {
            _hub.Store.SaveSyncJob(job);
            _currentJobId = job.Id;
            _currentCreatedUtc = job.CreatedUtc;
            ReloadJobs(job.Id);
            Error = null;
            Status = "Job saved. It can be run again from this window at any time.";
            _hub.Notify.Success("Sync job saved", $"\"{job.Name}\" · {job.Summary}");
        }
        catch (Exception ex) { Error = "Could not save the job: " + ex.Message; }
    }

    [RelayCommand]
    private async Task DeleteJob()
    {
        if (SelectedJob is not { } job) return;
        if (!await _hub.Dialogs.ConfirmAsync("Delete sync job?", $"\"{job.Name}\" will be removed from the saved jobs. Files are not touched.", "Delete", danger: true)) return;
        _hub.Store.DeleteSyncJob(job.Id);
        StartNewJob();
        Error = null;
        Status = "Job deleted.";
    }

    [RelayCommand]
    private void Preview() => _hub.Fire(PreviewCoreAsync, "Preview failed");

    [RelayCommand]
    private void Run() => _hub.Fire(RunCoreAsync, "Sync failed");

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task Close()
    {
        if (IsBusy)
        {
            if (!await _hub.Dialogs.ConfirmAsync("Sync is running", "Cancel the running sync and close this window? Files already copied are kept.", "Cancel sync and close")) return;
            _cts?.Cancel();
        }
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task<bool> BuildPreviewAsync(SyncJob job, CancellationToken ct)
    {
        using var fs = await _hub.Files.OpenAsync(job.SessionId, ct);
        var plan = await FolderSyncRunner.PreviewAsync(job, fs, ct);
        ct.ThrowIfCancellationRequested();
        _previewPlan = plan;
        _previewJob = job;
        PreviewChanges.Clear();
        foreach (var c in plan.Changes)
        {
            var delete = c.Kind == SyncChangeKind.Delete;
            PreviewChanges.Add(new SyncChangeRow
            {
                IsDelete = delete,
                Action = delete ? "Delete" : c.IsDirectory ? "Folder" : "Copy",
                RelativePath = c.RelativePath + (c.IsDirectory ? "/" : ""),
                Detail = $"{c.Reason} · {(c.IsDirectory ? "folder" : TransferJob.FormatBytes(c.Size))}",
            });
        }
        PreviewSummary = plan.Summary;
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(HasChanges));
        return true;
    }

    private async Task PreviewCoreAsync()
    {
        if (IsBusy) return;
        if (BuildJob(out var err) is not { } job) { Error = err; Status = null; return; }
        Error = null;
        Status = "Comparing folders…";
        IsBusy = true;
        ProgressText = null;
        _cts = new CancellationTokenSource();
        try
        {
            await BuildPreviewAsync(job, _cts.Token);
            Status = $"Preview ready ({DateTime.Now:HH:mm:ss}). Nothing has been copied or deleted yet.";
        }
        catch (OperationCanceledException) { Status = "Preview cancelled."; }
        catch (Exception ex) { Error = "Preview failed: " + DescribeError(ex); Status = null; }
        finally { IsBusy = false; _cts?.Dispose(); _cts = null; }
    }

    private async Task RunCoreAsync()
    {
        if (IsBusy) return;
        if (BuildJob(out var err) is not { } job) { Error = err; Status = null; return; }
        Error = null;
        IsBusy = true;
        ProgressPercent = 0;
        ProgressText = null;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            if (_previewPlan == null || _previewJob == null || !SameJob(_previewJob, job))
            {
                Status = "Comparing folders…";
                await BuildPreviewAsync(job, ct);
            }
            var plan = _previewPlan!;
            if (!plan.HasChanges)
            {
                Status = "Already in sync — nothing to copy or delete.";
                RecordRun(job, "Already in sync");
                Status = "Already in sync — nothing to copy or delete.";
                _hub.Notify.Info("Already in sync", $"{job.Name}: {plan.Summary}");
                return;
            }
            var from = job.Direction == SyncDirection.LocalToRemote ? job.LocalFolder : $"{job.SessionName}:{job.RemoteFolder}";
            var to = job.Direction == SyncDirection.LocalToRemote ? $"{job.SessionName}:{job.RemoteFolder}" : job.LocalFolder;
            var message = $"{plan.Summary}.\n\nFrom: {from}\nTo: {to}" + (plan.DeleteCount > 0 ? "\n\nExtra items at the destination that are not in the source will be permanently deleted." : "");
            var dlg = new ConfirmDialog
            {
                Title = $"Run {(job.DeleteExtras ? "mirror" : "sync")} \"{job.Name}\"?",
                Message = message,
                PrimaryText = plan.DeleteCount > 0 ? "Sync and delete extras" : "Run sync",
                IsDanger = plan.DeleteCount > 0,
            };
            if ((await _hub.Dialogs.ShowAsync(dlg))?.Confirmed != true) { Status = "Sync cancelled."; return; }

            Status = "Syncing…";
            ProgressText = "Starting…";
            using var fs = await _hub.Files.OpenAsync(job.SessionId, ct);
            var progress = new Progress<SyncProgress>(p =>
            {
                ProgressPercent = p.Total == 0 ? 0 : Math.Clamp(p.Completed * 100.0 / p.Total, 0, 100);
                ProgressText = string.IsNullOrEmpty(p.Current) ? $"{p.Completed} / {p.Total}" : $"{p.Completed} / {p.Total} · {p.Current}";
            });
            var result = await FolderSyncRunner.RunAsync(job, plan, fs, _hub.Settings.Current.VerifyTransferChecksum, progress, ct);
            ProgressPercent = 100;
            ProgressText = result.Summary;
            Status = result.Summary;
            RecordRun(job, result.Summary);
            Status = result.Summary;
            _hub.Audit.Record(AuditKind.TransferCompleted, $"Folder sync \"{job.Name}\": {result.Summary}", null, job.SessionName);
            _previewPlan = null;
            _previewJob = null;
            PreviewChanges.Clear();
            PreviewSummary = "Run finished. Preview again to see remaining differences.";
            OnPropertyChanged(nameof(HasPreview));
            OnPropertyChanged(nameof(HasChanges));
            if (result.Failed > 0)
            {
                Error = $"{result.Failed} item(s) failed:\n" + string.Join("\n", result.Errors.Take(10));
                _hub.Notify.Warning("Folder sync finished with errors", $"{job.Name}: {result.Summary}. {string.Join("; ", result.Errors.Take(3))}");
            }
            else _hub.Notify.Success("Folder sync finished", $"{job.Name}: {result.Summary}");
        }
        catch (OperationCanceledException)
        {
            Status = "Sync cancelled. Files already copied are kept.";
            _previewPlan = null;
            _previewJob = null;
            OnPropertyChanged(nameof(HasPreview));
        }
        catch (Exception ex) { Error = "Sync failed: " + DescribeError(ex); Status = null; }
        finally { IsBusy = false; _cts?.Dispose(); _cts = null; }
    }

    private void RecordRun(SyncJob job, string summary)
    {
        var stored = _hub.Store.GetSyncJob(job.Id);
        if (stored == null) return;
        stored.LastRunUtc = DateTimeOffset.UtcNow;
        stored.LastResult = summary;
        _hub.Store.SaveSyncJob(stored);
        ReloadJobs(stored.Id);
    }

    private static bool SameJob(SyncJob a, SyncJob b) => a.Id == b.Id && a.SessionId == b.SessionId && a.Direction == b.Direction
        && a.LocalFolder == b.LocalFolder && a.RemoteFolder == b.RemoteFolder && a.DeleteExtras == b.DeleteExtras;

    private static string DescribeError(Exception ex)
    {
        var e = ex;
        while (e.InnerException != null && e is AggregateException or ConnectionFailedException) e = e.InnerException;
        return e.Message;
    }
}
