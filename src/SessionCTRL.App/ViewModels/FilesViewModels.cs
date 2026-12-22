using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Ssh;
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
        LoadLocal(_localPath);
    }

    public Session SessionModel { get; }
    public override Session? Session => SessionModel;
    public override string IconKey => "Icon.Files";
    public override string? WorkspaceKind => "files";
    public override bool IsConnectionTab => true;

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
        if (row.IsParent || row.IsDirectory) _hub.Fire(() => NavigateRemoteAsync(row.Entry.FullPath));
        else Download(new[] { row });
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
        _hub.Transfers.JobFinished -= OnJobFinished;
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
