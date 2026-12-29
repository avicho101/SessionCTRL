using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Sync;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Sync;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

public sealed class LocalEntry
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public bool IsDrive { get; init; }
    public bool IsParent { get; init; }
    public long Size { get; init; }
    public DateTime? Modified { get; init; }
    public string SizeText => IsDirectory ? "" : TransferJob.FormatBytes(Size);
    public string IconKey => IsDrive ? "Icon.Drive" : IsDirectory ? "Icon.Folder" : "Icon.File";
}

public sealed class RemoteRow
{
    public RemoteRow(RemoteEntry entry, bool isParent = false) { Entry = entry; IsParent = isParent; }
    public RemoteEntry Entry { get; }
    public bool IsParent { get; }
    public string Name => IsParent ? ".." : Entry.Name;
    public bool IsDirectory => Entry.IsDirectory;
    public string SizeText => Entry.IsDirectory ? "" : TransferJob.FormatBytes(Entry.Size);
    public string Modified => Entry.ModifiedUtc?.ToLocalTime().ToString("g") ?? "";
    public string Permissions => Entry.PermissionsText;
    public string IconKey => Entry.IsDirectory ? "Icon.Folder" : Entry.IsSymlink ? "Icon.Link" : "Icon.File";
}

/// <summary>One recursive remote search match (name, folder relative to the search root, size and modified time).</summary>
public sealed class RemoteSearchHit
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string Folder { get; init; } = ".";
    public bool IsDirectory { get; init; }
    public bool IsSymlink { get; init; }
    public long Size { get; init; }
    public string SizeText => IsDirectory ? "" : TransferJob.FormatBytes(Size);
    public string Modified { get; init; } = "";
    public string KindText => IsDirectory ? "Folder" : "File";
}

/// <summary>Connection handle for the file browser so it shows up in the central registry.</summary>
public sealed class FilesConnection : ConnectionHandle
{
    public FilesConnection(Session session) : base(session, ConnectionKind.Files) { }
    public void Set(ConnectionStatus status) => SetStatus(status);
    public void SetRoute(string? route, IReadOnlyList<KeyValuePair<string, string>> details) { Route = route; Details = details; }
}

/// <summary>Dual-pane local/remote file browser for an SFTP (or SCP) session.</summary>
public sealed partial class FilesTabViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly FilesConnection _handle;
    private IRemoteFileSystem? _fs;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _searchCts;
    private readonly Dictionary<string, OpenedRemoteFile> _openedFiles = new(StringComparer.Ordinal);

    public FilesTabViewModel(MainViewModel main, Hub hub, Session session)
    {
        _main = main;
        _hub = hub;
        SessionModel = session;
        Title = session.Name;
        Subtitle = "Files";
        _handle = new FilesConnection(session);
        Status = ConnectionStatus.Idle;
        _handle.StatusChanged += (_, s) => Hub.OnUi(() => { Status = s; _main.OnTabStatusChanged(this); });
        hub.Registry.Register(_handle);
        _localPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        hub.Transfers.JobFinished += OnJobFinished;
        hub.Settings.Changed += OnSettingsChanged;
        RemoteSearchResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRemoteSearchResults));
        LoadLocal(_localPath);
    }

    /// <summary>Opens the folder sync / mirror jobs window with this session, local folder and remote folder prefilled.</summary>
    [RelayCommand]
    private void OpenSync() => _main.OpenFolderSync(SessionModel, LocalPath, RemotePath);

    private void OnSettingsChanged(object? sender, EventArgs e) => Hub.OnUi(() => OnPropertyChanged(nameof(VerifyTransfers)));

    /// <summary>Global setting: verify uploads/downloads with SHA-256 (toggleable here or in Settings &gt; Transfers).</summary>
    public bool VerifyTransfers
    {
        get => _hub.Settings.Current.VerifyTransferChecksum;
        set
        {
            if (_hub.Settings.Current.VerifyTransferChecksum == value) return;
            _hub.Settings.Update(s => s.VerifyTransferChecksum = value);
            OnPropertyChanged();
        }
    }

    public Session SessionModel { get; }
    public override Session? Session => SessionModel;
    public override string IconKey => "Icon.Files";
    public override string? WorkspaceKind => "files";
    public override bool IsConnectionTab => true;
    public override TabCategory Category => TabCategory.SshScp;

    public ObservableCollection<LocalEntry> LocalEntries { get; } = new();
    public ObservableCollection<RemoteRow> RemoteEntries { get; } = new();
    [ObservableProperty] private string _localPath;
    [ObservableProperty] private string _remotePath = "";
    [ObservableProperty] private string _localPathInput = "";
    [ObservableProperty] private string _remotePathInput = "";
    [ObservableProperty] private bool _isLoadingRemote;
    [ObservableProperty] private string? _remoteError;
    [ObservableProperty] private string? _localError;
    [ObservableProperty] private string _protocolName = "SFTP";
    [ObservableProperty] private bool _supportsResume = true;
    [ObservableProperty] private string _remoteFilter = "";
    [ObservableProperty] private string _localFilter = "";
    [ObservableProperty] private ConflictPolicy? _conflictOverride;

    // ---- remote file search ----
    [ObservableProperty] private bool _isRemoteSearchOpen;
    [ObservableProperty] private string _remoteSearchPattern = "";
    [ObservableProperty] private string? _remoteSearchStatus;
    [ObservableProperty] private bool _isRemoteSearching;
    public ObservableCollection<RemoteSearchHit> RemoteSearchResults { get; } = new();
    public bool HasRemoteSearchResults => RemoteSearchResults.Count > 0;
    public bool CanRunRemoteSearch => !IsRemoteSearching;
    partial void OnIsRemoteSearchingChanged(bool value) => OnPropertyChanged(nameof(CanRunRemoteSearch));

    public IReadOnlyList<LocalEntry> SelectedLocal { get; set; } = Array.Empty<LocalEntry>();
    public IReadOnlyList<RemoteRow> SelectedRemote { get; set; } = Array.Empty<RemoteRow>();

    public bool IsConnected => Status?.State == ConnectionState.Connected;
    public bool CanReconnect => Status is null || Status.State is ConnectionState.Failed or ConnectionState.Disconnected or ConnectionState.Idle;

    partial void OnRemoteFilterChanged(string value) => ApplyRemoteFilter();
    partial void OnLocalFilterChanged(string value) => LoadLocal(LocalPath);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Status))
        {
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(CanReconnect));
        }
    }

    // ------------------------------------------------------------- connection

    public async Task ConnectAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _handle.Set(new ConnectionStatus(ConnectionState.Connecting, $"Opening {_hub.Settings.Resolve(SessionModel).TransferProtocol} to {SessionModel.Host}…"));
        try
        {
            var latest = _hub.Store.GetSession(SessionModel.Id) ?? SessionModel;
            var fs = await _hub.Files.OpenAsync(latest, ct);
            _fs?.Dispose();
            _fs = fs;
            ProtocolName = fs.ProtocolName;
            SupportsResume = fs.SupportsResume;
            var route = fs is SftpFileSystem s ? s.Route : latest.Host;
            _handle.SetRoute(route, new List<KeyValuePair<string, string>> { new("Protocol", fs.ProtocolName), new("Route", route) });
            _handle.Set(new ConnectionStatus(ConnectionState.Connected, $"Connected via {fs.ProtocolName}{(fs.SupportsResume ? "" : " (no resume)")}"));
            _hub.Store.MarkConnected(latest.Id);
            _hub.Audit.Record(AuditKind.Connect, $"{fs.ProtocolName} file browser connected", latest);
            var initial = _hub.Settings.Resolve(latest).InitialRemotePath;
            var start = string.IsNullOrWhiteSpace(initial) ? await fs.GetHomeDirectoryAsync(ct) : initial!;
            await NavigateRemoteAsync(start);
        }
        catch (ConnectionFailedException ex)
        {
            _handle.Set(new ConnectionStatus(ex.Kind == FailureKind.Cancelled ? ConnectionState.Disconnected : ConnectionState.Failed, ex.Message, ex.Kind));
        }
        catch (OperationCanceledException)
        {
            _handle.Set(new ConnectionStatus(ConnectionState.Disconnected, "Cancelled."));
        }
        catch (Exception ex)
        {
            _handle.Set(new ConnectionStatus(ConnectionState.Failed, ex.Message, FailureKind.Unknown));
        }
    }

    [RelayCommand]
    private void Reconnect() => _hub.Fire(ConnectAsync);

    [RelayCommand]
    private void Disconnect()
    {
        _cts?.Cancel();
        _fs?.Dispose();
        _fs = null;
        RemoteEntries.Clear();
        _handle.Set(new ConnectionStatus(ConnectionState.Disconnected, "Disconnected."));
    }

    [RelayCommand]
    private void OpenTerminal() => _main.Connect(SessionModel, forceTerminal: true);

    [RelayCommand]
    private void EditSession() => _main.EditSession(SessionModel.Id);

    private async Task<T?> RemoteOpAsync<T>(Func<IRemoteFileSystem, CancellationToken, Task<T>> op, string failure)
    {
        if (_fs is not { } fs || !fs.IsConnected)
        {
            RemoteError = "Not connected.";
            if (_fs != null) _handle.Set(new ConnectionStatus(ConnectionState.Disconnected, "The connection was lost.", FailureKind.Network));
            return default;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            return await op(fs, cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var msg = ex switch
            {
                Renci.SshNet.Common.SftpPermissionDeniedException => "Permission denied.",
                Renci.SshNet.Common.SftpPathNotFoundException => "The path does not exist.",
                _ => Core.Security.Redactor.Redact(ex.Message),
            };
            RemoteError = $"{failure}: {msg}";
            if (!fs.IsConnected) _handle.Set(new ConnectionStatus(ConnectionState.Disconnected, "The connection was lost.", FailureKind.Network));
            return default;
        }
        catch (OperationCanceledException)
        {
            RemoteError = $"{failure}: the server did not respond in time.";
            return default;
        }
    }

    // ------------------------------------------------------------- remote

    private List<RemoteEntry> _remoteAll = new();

    public async Task NavigateRemoteAsync(string path)
    {
        IsLoadingRemote = true;
        RemoteError = null;
        try
        {
            var list = await RemoteOpAsync(async (fs, ct) => await fs.ListAsync(path, ct), "Could not open the folder");
            if (list == null) return;
            RemotePath = path;
            RemotePathInput = path;
            _remoteAll = list.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ApplyRemoteFilter();
        }
        finally { IsLoadingRemote = false; }
    }

    private void ApplyRemoteFilter()
    {
        RemoteEntries.Clear();
        if (RemotePath != "/" && RemotePath.Length > 0)
            RemoteEntries.Add(new RemoteRow(new RemoteEntry("..", SafeNames.RemoteParent(RemotePath), true, false, 0, null, null, null), isParent: true));
        foreach (var e in _remoteAll)
        {
            if (RemoteFilter.Length > 0 && e.Name.IndexOf(RemoteFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            RemoteEntries.Add(new RemoteRow(e));
        }
    }

    [RelayCommand] private void RemoteUp() => _hub.Fire(() => NavigateRemoteAsync(SafeNames.RemoteParent(RemotePath)));
    [RelayCommand] private void RemoteRefresh() => _hub.Fire(() => NavigateRemoteAsync(RemotePath));
    [RelayCommand] private void RemoteGo() => _hub.Fire(() => NavigateRemoteAsync(string.IsNullOrWhiteSpace(RemotePathInput) ? "/" : RemotePathInput.Trim()));
    [RelayCommand] private void RemoteHome() => _hub.Fire(async () =>
    {
        var home = await RemoteOpAsync((fs, ct) => fs.GetHomeDirectoryAsync(ct), "Could not find the home folder");
        if (home != null) await NavigateRemoteAsync(home);
    });

    public void OpenRemote(RemoteRow row)
    {
        if (row.IsParent || row.IsDirectory) { _hub.Fire(() => NavigateRemoteAsync(row.Entry.FullPath)); return; }
        // Double-clicking a small text/config file opens it in the built-in remote text editor; other files
        // download as before.
        if (TextFileInspector.IsLikelyTextName(row.Name) && row.Entry.Size <= TextFileInspector.MaxEditableBytes)
        {
            OpenRemoteEditor(row.Entry);
            return;
        }
        Download(new[] { row });
    }

    /// <summary>Opens a remote file in the built-in text editor tab (SFTP read, syntax highlighting, atomic save with .bak backup).</summary>
    public void OpenRemoteEditor(RemoteEntry entry)
    {
        if (entry.IsDirectory) { _hub.Notify.Info("Folders cannot be edited", "Select a text or configuration file."); return; }
        if (entry.Size > TextFileInspector.MaxEditableBytes)
        {
            _hub.Notify.Warning("File is too large for the editor", $"\"{entry.Name}\" is {TransferJob.FormatBytes(entry.Size)}; the built-in editor opens files up to {TransferJob.FormatBytes(TextFileInspector.MaxEditableBytes)}.");
            return;
        }
        _main.OpenRemoteEditor(SessionModel, entry.FullPath);
    }

    [RelayCommand]
    private void RemoteEdit()
    {
        var row = SelectedRemote.FirstOrDefault(r => !r.IsParent);
        if (row == null) { _hub.Notify.Info("Select a remote file first", "Select a text or configuration file to edit."); return; }
        OpenRemoteEditor(row.Entry);
    }

    // ------------------------------------------------------------- recursive remote file search

    [RelayCommand]
    private void OpenRemoteSearch()
    {
        IsRemoteSearchOpen = true;
        if (string.IsNullOrEmpty(RemoteSearchStatus) || !IsRemoteSearching)
            RemoteSearchStatus = $"Searches recursively under {RemotePath}. Use * and ? wildcards, or plain text to match part of a name.";
    }

    [RelayCommand]
    private void CloseRemoteSearch()
    {
        CancelRemoteSearch();
        IsRemoteSearchOpen = false;
    }

    [RelayCommand]
    private void CancelRemoteSearch()
    {
        _searchCts?.Cancel();
        if (IsRemoteSearching) RemoteSearchStatus = "Search cancelled.";
    }

    [RelayCommand]
    private void RunRemoteSearch() => _hub.Fire(() => RunRemoteSearchAsync(), "Remote search failed");

    private async Task RunRemoteSearchAsync()
    {
        if (IsRemoteSearching) { _searchCts?.Cancel(); return; }
        if (RemoteFileSearch.ValidatePattern(RemoteSearchPattern) is { } err) { RemoteSearchStatus = err; return; }
        if (_fs is not { IsConnected: true } fs)
        {
            RemoteSearchStatus = "Connect to the server before searching.";
            return;
        }
        var pattern = RemoteSearchPattern.Trim();
        var baseFolder = RemotePath;
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ct = cts.Token;
        IsRemoteSearching = true;
        RemoteSearchResults.Clear();
        RemoteSearchStatus = $"Searching under {baseFolder}…";
        var truncated = false;
        var errors = 0;
        try
        {
            var stack = new Stack<(string Path, string Rel, int Depth)>();
            stack.Push((baseFolder, "", 0));
            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                var (dir, relDir, depth) = stack.Pop();
                IReadOnlyList<RemoteEntry> entries;
                try { entries = await fs.ListAsync(dir, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { errors++; continue; }
                foreach (var e in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.Name is "." or "..") continue;
                    var rel = relDir.Length == 0 ? e.Name : relDir + "/" + e.Name;
                    if (RemoteFileSearch.IsMatch(e.Name, pattern))
                    {
                        if (RemoteSearchResults.Count >= RemoteFileSearch.MaxResults) { truncated = true; break; }
                        RemoteSearchResults.Add(new RemoteSearchHit
                        {
                            Name = e.Name, FullPath = e.FullPath, Folder = relDir.Length == 0 ? "." : relDir,
                            IsDirectory = e.IsDirectory, IsSymlink = e.IsSymlink, Size = e.Size,
                            Modified = e.ModifiedUtc?.ToLocalTime().ToString("g") ?? "",
                        });
                    }
                    if (e.IsDirectory && !e.IsSymlink && depth < 16) stack.Push((e.FullPath, rel, depth + 1));
                }
                if (truncated) break;
            }
            if (ct.IsCancellationRequested)
            {
                RemoteSearchStatus = "Search cancelled.";
                return;
            }
            var count = RemoteSearchResults.Count;
            RemoteSearchStatus = count == 0
                ? $"No files or folders match \"{pattern}\" under {baseFolder}." + (errors > 0 ? $" ({errors} folder(s) could not be read.)" : "")
                : $"{count}{(truncated ? "+" : "")} match{(count == 1 && !truncated ? "" : "es")} for \"{pattern}\" under {baseFolder}" + (truncated ? $" (showing the first {RemoteFileSearch.MaxResults})" : "") + ".";
        }
        catch (OperationCanceledException) { RemoteSearchStatus = "Search cancelled."; }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) { IsRemoteSearching = false; _searchCts = null; }
        }
    }

    [RelayCommand]
    private void OpenRemoteSearchResult(RemoteSearchHit? hit)
    {
        if (hit == null) return;
        _searchCts?.Cancel();
        IsRemoteSearchOpen = false;
        var target = hit.IsDirectory ? hit.FullPath : SafeNames.RemoteParent(hit.FullPath);
        _hub.Fire(() => NavigateRemoteAsync(target));
    }

    // ------------------------------------------------------------- open with default app

    [RelayCommand]
    private void RemoteOpenWith()
    {
        var row = SelectedRemote.FirstOrDefault(r => !r.IsParent);
        if (row == null) { _hub.Notify.Info("Select a remote file first", "Right-click a remote file and choose Open with default app."); return; }
        if (row.IsDirectory) { _hub.Notify.Info("Folders cannot be opened here", "Open with default app downloads a remote file, opens it locally with its default app and offers to upload changes back."); return; }
        _hub.Fire(() => OpenRemoteWithAsync(row.Entry), "Could not open the remote file");
    }

    /// <summary>
    /// Downloads a remote file to a temporary local copy, launches it with the default Windows app and watches
    /// the copy for changes. When it changes locally, a notification offers to upload the changes back.
    /// </summary>
    public async Task OpenRemoteWithAsync(RemoteEntry entry)
    {
        if (_fs is not { IsConnected: true } fs) { _hub.Notify.Warning("Not connected", "Connect to the server first."); return; }
        var safeName = SafeNames.ToLocalFileName(entry.Name) ?? "remote-file";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.FullPath)))[..12].ToLowerInvariant();
        var folder = Path.Combine(_hub.Paths.DataRoot, "temp", "opened", SessionModel.Id.ToString("N"), hash);
        Directory.CreateDirectory(folder);
        var localPath = Path.Combine(folder, safeName);
        var tracked = _openedFiles.TryGetValue(entry.FullPath, out var existing) && File.Exists(localPath) ? existing : null;
        if (tracked != null)
        {
            string localHash;
            try { localHash = await RemoteFileOperations.Sha256LocalFileAsync(localPath, CancellationToken.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { localHash = ""; }
            // Pending local edits: keep them and just reopen the existing copy instead of overwriting them.
            if (!string.Equals(localHash, tracked.UploadedHash, StringComparison.OrdinalIgnoreCase))
            {
                tracked.LastLength = new FileInfo(localPath).Length;
                tracked.LastWriteUtc = File.GetLastWriteTimeUtc(localPath);
                LaunchLocalFile(localPath);
                return;
            }
        }
        try
        {
            await RemoteFileOperations.DownloadFileAtomicAsync(fs, entry.FullPath, localPath, _hub.Settings.Current.VerifyTransferChecksum, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _hub.Notify.Error("Could not download the remote file", ex.Message);
            return;
        }
        var info = new FileInfo(localPath);
        var opened = new OpenedRemoteFile
        {
            RemotePath = entry.FullPath, LocalPath = localPath, Cts = new CancellationTokenSource(),
            UploadedHash = await RemoteFileOperations.Sha256LocalFileAsync(localPath, CancellationToken.None),
            LastLength = info.Length, LastWriteUtc = info.LastWriteTimeUtc,
        };
        if (tracked != null) { try { tracked.Cts.Cancel(); } catch (Exception) { } }
        _openedFiles[entry.FullPath] = opened;
        _ = WatchOpenedFileAsync(opened);
        LaunchLocalFile(localPath);
    }

    private void LaunchLocalFile(string localPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true });
            _hub.Notify.Info("Opened local copy", $"{Path.GetFileName(localPath)} was downloaded from {SessionModel.Name}. Changes made locally are detected — you are offered to upload them back.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            _hub.Notify.Error("Could not open the file", ex.Message);
        }
    }

    private async Task WatchOpenedFileAsync(OpenedRemoteFile entry)
    {
        var ct = entry.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1500, ct); } catch (OperationCanceledException) { break; }
            try
            {
                if (!File.Exists(entry.LocalPath)) continue;
                var info = new FileInfo(entry.LocalPath);
                if (info.Length == entry.LastLength && info.LastWriteTimeUtc == entry.LastWriteUtc) continue;
                // Give the app that saved the file a moment to finish writing, then read the settled state.
                try { await Task.Delay(800, ct); } catch (OperationCanceledException) { break; }
                info.Refresh();
                if (!info.Exists) continue;
                entry.LastLength = info.Length;
                entry.LastWriteUtc = info.LastWriteTimeUtc;
                string hash;
                try { hash = await RemoteFileOperations.Sha256LocalFileAsync(entry.LocalPath, ct); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (string.Equals(hash, entry.UploadedHash, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.PromptPending && string.Equals(entry.PendingHash, hash, StringComparison.OrdinalIgnoreCase)) continue;
                entry.PendingHash = hash;
                entry.PromptPending = false;
                Hub.OnUi(() => OfferUploadOpenedFile(entry));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void OfferUploadOpenedFile(OpenedRemoteFile entry)
    {
        if (entry.PromptPending || entry.PendingHash == null || string.Equals(entry.PendingHash, entry.UploadedHash, StringComparison.OrdinalIgnoreCase)) return;
        entry.PromptPending = true;
        var name = Path.GetFileName(entry.RemotePath);
        _hub.Audit.Record(AuditKind.SessionChanged, $"Local changes detected in {name} opened from {entry.RemotePath}", SessionModel);
        _hub.Notify.Info($"{name} changed locally",
            $"\"{name}\" was modified on this PC. Upload the changes back to {SessionModel.Name}:{entry.RemotePath}?",
            "Upload changes", () => _hub.Fire(() => UploadOpenedFileAsync(entry), "Could not upload the changes"));
    }

    private async Task UploadOpenedFileAsync(OpenedRemoteFile entry)
    {
        entry.PromptPending = false;
        if (!File.Exists(entry.LocalPath)) { _hub.Notify.Warning("The local copy is missing", $"{Path.GetFileName(entry.RemotePath)} was removed from the temporary folder."); return; }
        try
        {
            var session = _hub.Store.GetSession(SessionModel.Id) ?? SessionModel;
            using var fs = await _hub.Files.OpenAsync(session, CancellationToken.None);
            var hash = await RemoteFileOperations.Sha256LocalFileAsync(entry.LocalPath, CancellationToken.None);
            await RemoteFileOperations.UploadFileAtomicAsync(fs, entry.LocalPath, entry.RemotePath, _hub.Settings.Current.VerifyTransferChecksum, CancellationToken.None);
            entry.UploadedHash = hash;
            entry.PendingHash = null;
            var info = new FileInfo(entry.LocalPath);
            entry.LastLength = info.Length;
            entry.LastWriteUtc = info.LastWriteTimeUtc;
            _hub.Notify.Success("Changes uploaded", $"{Path.GetFileName(entry.RemotePath)} was uploaded back to {SessionModel.Name}:{entry.RemotePath}.", "Open folder", () => _hub.Fire(() => NavigateRemoteAsync(SafeNames.RemoteParent(entry.RemotePath))));
            _hub.Fire(() => NavigateRemoteAsync(RemotePath));
        }
        catch (Exception ex)
        {
            entry.PromptPending = false;
            _hub.Notify.Error("Could not upload the changes", ex.Message);
        }
    }

    private sealed class OpenedRemoteFile
    {
        public required string RemotePath { get; init; }
        public required string LocalPath { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public string UploadedHash { get; set; } = "";
        public string? PendingHash { get; set; }
        public bool PromptPending { get; set; }
        public long LastLength { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }

    [RelayCommand]
    private async Task RemoteNewFolder()
    {
        var name = await _hub.Dialogs.ShowAsync(new InputDialog { Title = "New remote folder", Label = "Folder name", PrimaryText = "Create", Validate = SafeNames.ValidateRemoteName });
        if (name == null) return;
        await RemoteOpAsync(async (fs, ct) => { await fs.CreateDirectoryAsync(SafeNames.CombineRemote(RemotePath, name.Trim()), ct); return true; }, "Could not create the folder");
        await NavigateRemoteAsync(RemotePath);
    }

    [RelayCommand]
    private async Task RemoteRename()
    {
        var row = SelectedRemote.FirstOrDefault(r => !r.IsParent);
        if (row == null) return;
        var dlg = new InputDialog { Title = "Rename", Label = "New name", PrimaryText = "Rename", Validate = SafeNames.ValidateRemoteName, Text = row.Name };
        var name = await _hub.Dialogs.ShowAsync(dlg);
        if (name == null || name == row.Name) return;
        var target = SafeNames.CombineRemote(SafeNames.RemoteParent(row.Entry.FullPath), name.Trim());
        var exists = await RemoteOpAsync(async (fs, ct) => await fs.StatAsync(target, ct) != null, "Could not check the name");
        if (exists && !await _hub.Dialogs.ConfirmAsync("Replace existing item?", $"“{name}” already exists in this folder. Replace it?", "Replace", danger: true)) return;
        await RemoteOpAsync(async (fs, ct) => { await fs.RenameAsync(row.Entry.FullPath, target, exists, ct); return true; }, "Could not rename");
        await NavigateRemoteAsync(RemotePath);
    }

    [RelayCommand]
    private async Task RemoteDelete()
    {
        var rows = SelectedRemote.Where(r => !r.IsParent).ToList();
        if (rows.Count == 0) return;
        var hasDirs = rows.Any(r => r.IsDirectory);
        var dlg = new ConfirmDialog
        {
            Title = rows.Count == 1 ? $"Delete “{rows[0].Name}” from the server?" : $"Delete {rows.Count} items from the server?",
            Message = (hasDirs ? "Folders are deleted with everything inside them. " : "") + "This cannot be undone.",
            Items = rows.Take(12).Select(r => (r.IsDirectory ? "📁 " : "") + r.Entry.FullPath).ToList(),
            PrimaryText = "Delete permanently",
            IsDanger = true,
        };
        if ((await _hub.Dialogs.ShowAsync(dlg))?.Confirmed != true) return;
        foreach (var r in rows)
        {
            var ok = await RemoteOpAsync(async (fs, ct) =>
            {
                if (r.IsDirectory && !r.Entry.IsSymlink) await fs.DeleteDirectoryAsync(r.Entry.FullPath, ct);
                else await fs.DeleteFileAsync(r.Entry.FullPath, ct);
                return true;
            }, $"Could not delete {r.Name}");
            if (!ok) break;
        }
        _hub.Audit.Record(AuditKind.SessionChanged, $"Deleted {rows.Count} remote item(s) in {RemotePath}", SessionModel);
        await NavigateRemoteAsync(RemotePath);
    }

    [RelayCommand]
    private async Task RemotePermissions()
    {
        var row = SelectedRemote.FirstOrDefault(r => !r.IsParent);
        if (row == null || _fs is not { SupportsPermissions: true }) return;
        var dlg = new PermissionsDialog(row.Entry.Name, row.Entry.Permissions ?? 0x1A4, row.IsDirectory);
        var mode = await _hub.Dialogs.ShowAsync(dlg);
        if (mode == null) return;
        if (dlg.Recursive && row.IsDirectory)
        {
            if (!await _hub.Dialogs.ConfirmAsync("Apply recursively?", $"Set {Convert.ToString(mode.Value, 8)} on every file and folder inside “{row.Name}”?", "Apply to all", danger: true)) return;
            await RemoteOpAsync(async (fs, ct) => { await ChmodRecursive(fs, row.Entry.FullPath, mode.Value, ct); return true; }, "Could not change permissions");
        }
        else await RemoteOpAsync(async (fs, ct) => { await fs.SetPermissionsAsync(row.Entry.FullPath, mode.Value, ct); return true; }, "Could not change permissions");
        await NavigateRemoteAsync(RemotePath);
    }

    private static async Task ChmodRecursive(IRemoteFileSystem fs, string path, int mode, CancellationToken ct)
    {
        await fs.SetPermissionsAsync(path, mode, ct);
        foreach (var e in await fs.ListAsync(path, ct))
        {
            if (e.IsSymlink) continue;
            if (e.IsDirectory) await ChmodRecursive(fs, e.FullPath, mode, ct);
            else await fs.SetPermissionsAsync(e.FullPath, mode, ct);
        }
    }

    [RelayCommand]
    private void DownloadSelected() => Download(SelectedRemote.Where(r => !r.IsParent).ToList());

    public void Download(IReadOnlyList<RemoteRow> rows)
    {
        if (rows.Count == 0) return;
        if (!Directory.Exists(LocalPath)) { LocalError = "Choose a local folder first."; return; }
        _hub.Transfers.EnqueueDownloads(_hub.Store.GetSession(SessionModel.Id) ?? SessionModel, rows.Select(r => r.Entry), LocalPath, ConflictOverride);
        _main.ShowTransfers();
    }

    // ------------------------------------------------------------- local

    public void LoadLocal(string path)
    {
        LocalError = null;
        try
        {
            var list = new List<LocalEntry>();
            if (string.IsNullOrEmpty(path))
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                    list.Add(new LocalEntry { Name = $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})".Trim(), FullPath = d.RootDirectory.FullName, IsDirectory = true, IsDrive = true });
            }
            else
            {
                var dir = new DirectoryInfo(path);
                list.Add(new LocalEntry { Name = "..", FullPath = dir.Parent?.FullName ?? "", IsDirectory = true, IsParent = true });
                foreach (var d in dir.EnumerateDirectories().Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                    if (LocalFilter.Length == 0 || d.Name.Contains(LocalFilter, StringComparison.OrdinalIgnoreCase))
                        list.Add(new LocalEntry { Name = d.Name, FullPath = d.FullName, IsDirectory = true, Modified = d.LastWriteTime });
                foreach (var f in dir.EnumerateFiles().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                    if (LocalFilter.Length == 0 || f.Name.Contains(LocalFilter, StringComparison.OrdinalIgnoreCase))
                        list.Add(new LocalEntry { Name = f.Name, FullPath = f.FullName, Size = f.Length, Modified = f.LastWriteTime });
            }
            LocalEntries.Clear();
            foreach (var e in list) LocalEntries.Add(e);
            LocalPath = path;
            LocalPathInput = string.IsNullOrEmpty(path) ? "This PC" : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            LocalError = ex is UnauthorizedAccessException ? "Access to this folder is denied." : ex.Message;
        }
    }

    public void OpenLocal(LocalEntry e)
    {
        if (e.IsDirectory) LoadLocal(e.FullPath);
        else Upload(new[] { e.FullPath });
    }

    [RelayCommand] private void LocalUp() => LoadLocal(Directory.GetParent(LocalPath)?.FullName ?? "");
    [RelayCommand] private void LocalRefresh() => LoadLocal(LocalPath);
    [RelayCommand] private void LocalHome() => LoadLocal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    [RelayCommand] private void LocalGo()
    {
        var p = LocalPathInput.Trim();
        if (p.Length == 0 || p == "This PC") { LoadLocal(""); return; }
        if (Directory.Exists(p)) LoadLocal(Path.GetFullPath(p));
        else LocalError = "That folder does not exist.";
    }

    [RelayCommand]
    private async Task LocalNewFolder()
    {
        if (string.IsNullOrEmpty(LocalPath)) return;
        var name = await _hub.Dialogs.ShowAsync(new InputDialog
        {
            Title = "New folder", Label = "Folder name", PrimaryText = "Create",
            Validate = n => string.IsNullOrWhiteSpace(n) || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "Enter a valid folder name." : null,
        });
        if (name == null) return;
        try { Directory.CreateDirectory(Path.Combine(LocalPath, name.Trim())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LocalError = ex.Message; }
        LoadLocal(LocalPath);
    }

    [RelayCommand]
    private async Task LocalDelete()
    {
        var items = SelectedLocal.Where(e => !e.IsParent && !e.IsDrive).ToList();
        if (items.Count == 0) return;
        if (!await _hub.Dialogs.ConfirmAsync(items.Count == 1 ? $"Move “{items[0].Name}” to the Recycle Bin?" : $"Move {items.Count} items to the Recycle Bin?", "You can restore them from the Recycle Bin.", "Move to Recycle Bin")) return;
        foreach (var e in items)
        {
            try
            {
                if (e.IsDirectory) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(e.FullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(e.FullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { LocalError = ex.Message; break; }
        }
        LoadLocal(LocalPath);
    }

    [RelayCommand]
    private void UploadSelected() => Upload(SelectedLocal.Where(e => !e.IsParent && !e.IsDrive).Select(e => e.FullPath).ToList());

    public void Upload(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        if (!IsConnected) { RemoteError = "Connect to the server first."; return; }
        _hub.Transfers.EnqueueUploads(_hub.Store.GetSession(SessionModel.Id) ?? SessionModel, paths, RemotePath, ConflictOverride);
        _main.ShowTransfers();
    }

    [RelayCommand]
    private void OpenLocalInExplorer()
    {
        if (Directory.Exists(LocalPath)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{LocalPath}\"") { UseShellExecute = true });
    }

    private void OnJobFinished(object? sender, TransferJob job)
    {
        if (job.SessionId != SessionModel.Id) return;
        Hub.OnUi(() =>
        {
            if (job.Direction == TransferDirection.Upload && SafeNames.RemoteParent(job.RemotePath) == RemotePath) _hub.Fire(() => NavigateRemoteAsync(RemotePath));
            if (job.Direction == TransferDirection.Download && string.Equals(Path.GetDirectoryName(job.LocalPath), LocalPath, StringComparison.OrdinalIgnoreCase)) LoadLocal(LocalPath);
        });
    }

    public override async Task<bool> CloseAsync()
    {
        var pending = _hub.Transfers.Jobs.Count(j => j.SessionId == SessionModel.Id && j.IsActive);
        if (pending > 0 && !await _hub.Dialogs.ConfirmAsync("Transfers still running", $"{pending} transfer(s) for this session will keep running in the background. Close the file browser?", "Close"))
            return false;
        _cts?.Cancel();
        _searchCts?.Cancel();
        _searchCts = null;
        foreach (var opened in _openedFiles.Values) { try { opened.Cts.Cancel(); } catch (Exception) { } }
        _openedFiles.Clear();
        _hub.Transfers.JobFinished -= OnJobFinished;
        _hub.Settings.Changed -= OnSettingsChanged;
        _fs?.Dispose();
        _hub.Registry.Unregister(_handle);
        return true;
    }
}

public sealed partial class PermissionsDialog : DialogBase<int?>
{
    public PermissionsDialog(string name, int mode, bool isDirectory)
    {
        Title = $"Permissions — {name}";
        Width = 420;
        IsDirectory = isDirectory;
        _mode = mode & 0xFFF;
#pragma warning disable MVVMTK0034 // set the field directly so OnOctalChanged does not re-parse
        _octal = Convert.ToString(_mode, 8).PadLeft(3, '0');
#pragma warning restore MVVMTK0034
    }

    public bool IsDirectory { get; }
    private int _mode;
    [ObservableProperty] private string _octal;
    [ObservableProperty] private bool _recursive;
    [ObservableProperty] private string? _error;

    private bool Bit(int b) => (_mode & (1 << b)) != 0;
    private void SetBit(int b, bool v)
    {
        _mode = v ? _mode | (1 << b) : _mode & ~(1 << b);
        Octal = Convert.ToString(_mode, 8).PadLeft(3, '0'); // re-parses to the same mode
        OnPropertyChanged(string.Empty);
    }

    public bool OwnerRead { get => Bit(8); set => SetBit(8, value); }
    public bool OwnerWrite { get => Bit(7); set => SetBit(7, value); }
    public bool OwnerExec { get => Bit(6); set => SetBit(6, value); }
    public bool GroupRead { get => Bit(5); set => SetBit(5, value); }
    public bool GroupWrite { get => Bit(4); set => SetBit(4, value); }
    public bool GroupExec { get => Bit(3); set => SetBit(3, value); }
    public bool OtherRead { get => Bit(2); set => SetBit(2, value); }
    public bool OtherWrite { get => Bit(1); set => SetBit(1, value); }
    public bool OtherExec { get => Bit(0); set => SetBit(0, value); }

    partial void OnOctalChanged(string value)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(value ?? "", "^[0-7]{3,4}$"))
        {
            _mode = Convert.ToInt32(value, 8);
            Error = null;
            OnPropertyChanged(string.Empty);
        }
        else Error = "Use three or four octal digits, for example 644 or 755.";
    }

    [RelayCommand]
    private void Apply()
    {
        if (Error != null) return;
        Complete(_mode);
    }
}
