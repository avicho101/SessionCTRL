using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Transfers;
using Renci.SshNet;
using Renci.SshNet.Common;
using Session = SessionCTRL.Core.Models.Session;

namespace SessionCTRL.App.ViewModels;

/// <summary>Implemented by the terminal view so view models can drive the emulator.</summary>
public interface ITerminalSurface
{
    void FocusTerminal();
    void OpenSearch();
    void ClearScreen();
    void SelectAll();
    void CopySelection();
    void Paste(string text, bool pressEnter = false);
    void ApplyOptions();
    void ClearScrollback();
    void ResetTerminal();
    void ShowZoom(int percent, double fontSize);
    void WriteNotice(string text);
    Task<string?> GetBufferTextAsync();
}

/// <summary>What the WebView2/xterm.js terminal control needs from whatever owns a terminal surface (SSH pane or local PowerShell).</summary>
public interface ITerminalPane
{
    ITerminalSurface? Surface { get; set; }
    string? RemoteTitle { get; set; }
    bool IsFocused { get; set; }
    Session? TerminalSession { get; }
    string? TerminalSchemeName { get; }
    bool ShouldFocus { get; }
    byte[] Subscribe(Action<byte[]> handler);
    void Unsubscribe(Action<byte[]> handler);
    void Resize(uint cols, uint rows);
    void Input(string text);
    void InputBinary(byte[] data);
    void RequestPaste();
    void Focused();
    void Bell();

    /// <summary>True when dropping local files on this pane should upload them over SFTP (connected SSH/SFTP session).</summary>
    bool CanAcceptDroppedFiles { get; }
    /// <summary>Shows or hides the "drop files to upload" hint while a drag hovers over the pane.</summary>
    void SetFileDragOver(bool active);
    /// <summary>Starts uploading local files or folders dropped onto the pane via the SFTP/SCP transfer queue.</summary>
    void UploadDroppedFiles(IReadOnlyList<string> paths);
}

/// <summary>Bounded buffer of recent output so a re-created terminal view can restore the screen.</summary>
public sealed class ReplayBuffer
{
    private readonly int _capacity;
    private readonly LinkedList<byte[]> _chunks = new();
    private int _size;

    public ReplayBuffer(int capacity = 2 * 1024 * 1024) { _capacity = capacity; }

    public void Add(byte[] data)
    {
        _chunks.AddLast(data);
        _size += data.Length;
        while (_size > _capacity && _chunks.First != null)
        {
            _size -= _chunks.First.Value.Length;
            _chunks.RemoveFirst();
        }
    }

    public byte[] Snapshot()
    {
        var result = new byte[_size];
        var offset = 0;
        foreach (var c in _chunks) { Buffer.BlockCopy(c, 0, result, offset, c.Length); offset += c.Length; }
        return result;
    }

    public void Clear() { _chunks.Clear(); _size = 0; }
}

/// <summary>One terminal surface. The primary pane is the session's main shell; extra panes open more shells on the same connection.</summary>
public sealed partial class TerminalPaneViewModel : ObservableObject, IDisposable, ITerminalPane
{
    private readonly object _gate = new();
    private readonly ReplayBuffer _replay = new();
    private readonly List<Action<byte[]>> _subscribers = new();
    private ShellStream? _extraShell;
    private uint _cols = 120, _rows = 32;

    public TerminalPaneViewModel(TerminalTabViewModel tab, bool isPrimary)
    {
        Tab = tab;
        IsPrimary = isPrimary;
    }

    public TerminalTabViewModel Tab { get; }
    public Session? TerminalSession => Tab.SessionModel;
    public string? TerminalSchemeName => null;
    public bool IsPrimary { get; }
    public Guid Id { get; } = Guid.NewGuid();
    public ITerminalSurface? Surface { get; set; }
    public bool ShouldFocus => Tab.ActivePane == this && Tab.IsSelected;
    public void Focused() { Tab.ActivePane = this; IsFocused = true; }
    public void Bell() { if (!Tab.IsSelected) Tab.HasActivity = true; }
    [ObservableProperty] private string? _remoteTitle;
    [ObservableProperty] private string? _currentDirectory;
    [ObservableProperty] private bool _isFocused;
    [ObservableProperty] private bool _isClosed;

    public uint Columns => _cols;
    public uint Rows => _rows;

    /// <summary>Atomically returns buffered output and subscribes to new output.</summary>
    public byte[] Subscribe(Action<byte[]> handler)
    {
        lock (_gate)
        {
            _subscribers.Add(handler);
            return _replay.Snapshot();
        }
    }

    public void Unsubscribe(Action<byte[]> handler)
    {
        lock (_gate) _subscribers.Remove(handler);
    }

    internal void Emit(byte[] data)
    {
        Action<byte[]>[] subs;
        lock (_gate)
        {
            _replay.Add(data);
            subs = _subscribers.ToArray();
        }
        foreach (var s in subs) s(data);
        if (!Tab.IsSelected) Hub.OnUi(() => Tab.HasActivity = true);
    }

    internal void EmitNotice(string text) => Emit(Encoding.UTF8.GetBytes("\r\n\x1b[38;5;244m" + text + "\x1b[0m\r\n"));

    public void Input(string text) => Tab.RouteInput(this, Encoding.UTF8.GetBytes(text));

    public void InputBinary(byte[] data) => Tab.RouteInput(this, data);

    public bool CanAcceptDroppedFiles => Tab.Connection.Status.State == ConnectionState.Connected;

    public void SetFileDragOver(bool active) => Tab.IsFileDragOver = active;

    public void UploadDroppedFiles(IReadOnlyList<string> paths)
    {
        Tab.IsFileDragOver = false;
        Tab.Hub.Fire(() => Tab.HandleFileDropAsync(paths, this), "Upload failed");
    }

    /// <summary>Called when the user presses a paste shortcut inside this pane.</summary>
    public void RequestPaste()
    {
        Tab.ActivePane = this;
        Tab.PasteCommand.Execute(null);
    }

    internal void SendRaw(byte[] data)
    {
        if (IsPrimary) Tab.Connection.Send(data);
        else
        {
            var shell = _extraShell;
            if (shell == null) return;
            try { shell.Write(data, 0, data.Length); shell.Flush(); }
            catch (Exception ex) when (ex is ObjectDisposedException or SshException or IOException) { CloseExtra("The shell closed."); }
        }
    }

    public void Resize(uint cols, uint rows)
    {
        _cols = cols;
        _rows = rows;
        if (IsPrimary) Tab.Connection.Resize(cols, rows);
        else
        {
            try { _extraShell?.ChangeWindowSize(cols, rows, 0, 0); }
            catch (Exception ex) when (ex is ObjectDisposedException or SshException) { }
        }
    }

    /// <summary>Opens an additional shell on the tab's existing SSH connection.</summary>
    internal void OpenExtraShell()
    {
        if (IsPrimary) return;
        var client = Tab.Connection.Client;
        if (client is not { IsConnected: true }) { EmitNotice("[SessionCTRL] Waiting for the connection…"); return; }
        try
        {
            var term = Tab.Hub.Settings.Resolve(Tab.SessionModel).TerminalType ?? "xterm-256color";
            var shell = client.CreateShellStream(term, _cols, _rows, 0, 0, 64 * 1024,
                new Dictionary<TerminalModes, uint> { [TerminalModes.ECHO] = 1, [TerminalModes.IUTF8] = 1 });
            shell.DataReceived += (_, e) => Emit(e.Data);
            shell.Closed += (_, _) => CloseExtra("The shell closed.");
            _extraShell = shell;
            IsClosed = false;
        }
        catch (Exception ex)
        {
            EmitNotice("[SessionCTRL] Could not open another shell: " + ex.Message);
        }
    }

    internal void CloseExtra(string reason)
    {
        var shell = Interlocked.Exchange(ref _extraShell, null);
        if (shell == null) return;
        try { shell.Dispose(); } catch (Exception) { }
        EmitNotice("[SessionCTRL] " + reason);
        Hub.OnUi(() => IsClosed = true);
    }

    public void Dispose()
    {
        var shell = Interlocked.Exchange(ref _extraShell, null);
        try { shell?.Dispose(); } catch (Exception) { }
        lock (_gate) { _subscribers.Clear(); _replay.Clear(); }
    }
}

public abstract class PaneNode : ObservableObject { }

public sealed class PaneLeaf : PaneNode
{
    public PaneLeaf(TerminalPaneViewModel pane) { Pane = pane; }
    public TerminalPaneViewModel Pane { get; }
}

public sealed class PaneSplit : PaneNode
{
    public PaneSplit(bool vertical, PaneNode first, PaneNode second)
    {
        Vertical = vertical;
        First = first;
        Second = second;
    }

    /// <summary>True: side by side (split right). False: stacked (split down).</summary>
    public bool Vertical { get; }
    public PaneNode First { get; set; }
    public PaneNode Second { get; set; }
}

/// <summary>A foldable category of quick commands in an SSH terminal.</summary>
public sealed partial class SshQuickCommandGroup : ObservableObject
{
    public SshQuickCommandGroup(string name, IReadOnlyList<Core.Shell.SshQuickCommand> commands)
    {
        Name = name;
        Commands = commands;
    }

    public string Name { get; }
    public IReadOnlyList<Core.Shell.SshQuickCommand> Commands { get; }
    [ObservableProperty] private bool _isExpanded = true;
}

/// <summary>An SSH terminal tab: one connection, one or more panes, tunnels, logging and reconnect.</summary>
public sealed partial class TerminalTabViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private CancellationTokenSource? _connectCts;
    private readonly Dictionary<Guid, PendingDrop> _drops = new();
    private string? _dropRemoteDirectory;

    public TerminalTabViewModel(MainViewModel main, Hub hub, Session session)
    {
        _main = main;
        Hub = hub;
        SessionModel = session;
        Title = session.Name;
        Subtitle = session.Host;
        Connection = new SshTerminalSession(session, hub.Connector, hub.Settings, hub.Audit, hub.Log, hub.Paths.SessionLogsFolder);
        Connection.StatusChanged += (_, s) => Hub.OnUi(() => OnConnectionStatus(s));
        Connection.Tunnels.Changed += (_, _) => Hub.OnUi(() => main.Tunnels.Refresh());
        Status = Connection.Status;
        Primary = new TerminalPaneViewModel(this, isPrimary: true);
        Connection.Output += Primary.Emit;
        Root = new PaneLeaf(Primary);
        ActivePane = Primary;
        QuickCommandsOpen = hub.Store.GetState(QuickCommandsStateKey) != "0";
        RefreshQuickCommands(force: true);
        UpdateZoomText();
        hub.Store.Changed += OnStoreChanged;
        hub.Settings.Changed += OnSettingsChanged;
        hub.Transfers.JobFinished += OnTransferJobFinished;
        ReloadPinnedSnippets();
        hub.Registry.Register(Connection);
    }

    private const string QuickCommandsStateKey = "ui.ssh.quickcommands";

    partial void OnQuickCommandsOpenChanged(bool value)
    {
        try { Hub.Store.SetState(QuickCommandsStateKey, value ? "1" : "0"); } catch (Exception) { }
    }

    public Hub Hub { get; }
    public Session SessionModel { get; private set; }
    public override Session? Session => SessionModel;
    public SshTerminalSession Connection { get; }
    public TerminalPaneViewModel Primary { get; }
    public override string IconKey => "Icon.Terminal";
    public override string? WorkspaceKind => "ssh";
    public override bool IsConnectionTab => true;
    public override TabCategory Category => TabCategory.SshScp;

    [ObservableProperty] private PaneNode _root;
    [ObservableProperty] private TerminalPaneViewModel _activePane;
    [ObservableProperty] private bool _isBroadcastTarget;
    [ObservableProperty] private bool _showFailure;
    [ObservableProperty] private bool _quickCommandsOpen = true;
    [ObservableProperty] private bool _quickCommandsExpanded = true;
    [ObservableProperty] private bool _isFileDragOver;
    [ObservableProperty] private IReadOnlyList<SshQuickCommandGroup> _quickCommandGroups = Array.Empty<SshQuickCommandGroup>();
    [ObservableProperty] private string _quickCommandsTitle = "QUICK COMMANDS";
    [ObservableProperty] private string? _quickCommandsBadge;
    [ObservableProperty] private string? _quickCommandsNote;
    [ObservableProperty] private string _zoomText = "100%";
    [ObservableProperty] private string? _paneStatus;

    partial void OnRootChanged(PaneNode value) => UpdatePaneStatus();
    partial void OnActivePaneChanged(TerminalPaneViewModel value) => UpdatePaneStatus();

    private void UpdatePaneStatus()
    {
        if (Root == null || ActivePane == null) return;
        var panes = Panes.ToList();
        PaneStatus = panes.Count > 1 ? $"Pane {Math.Max(0, panes.IndexOf(ActivePane)) + 1} of {panes.Count}" : null;
    }

    /// <summary>Rebuilds the quick-command groups from the session's device type / detected device, preserving category expand state.</summary>
    private void RefreshQuickCommands(bool force)
    {
        var set = Core.Shell.SshQuickCommandSelector.Resolve(SessionModel.DeviceKind, SessionModel.DetectedDevice);
        var title = set.Title.ToUpperInvariant();
        var groups = set.Categories
            .Select(c => new SshQuickCommandGroup(c, set.Commands.Where(q => q.Category == c).ToList()))
            .Where(g => g.Commands.Count > 0)
            .ToList();
        var unchanged = QuickCommandGroups.Count == groups.Count && QuickCommandsTitle == title && QuickCommandsBadge == set.Badge && QuickCommandsNote == set.Note
                        && QuickCommandGroups.Zip(groups, (a, b) => a.Name == b.Name && a.Commands.SequenceEqual(b.Commands)).All(x => x);
        if (!force && unchanged) return;
        var expanded = QuickCommandGroups.ToDictionary(g => g.Name, g => g.IsExpanded);
        foreach (var g in groups)
            if (expanded.TryGetValue(g.Name, out var wasExpanded)) g.IsExpanded = wasExpanded;
        QuickCommandsTitle = title;
        QuickCommandsBadge = set.Badge;
        QuickCommandsNote = string.IsNullOrEmpty(set.Note) ? null : set.Note;
        QuickCommandGroups = groups;
    }

    private void RefreshSessionFromStore()
    {
        var latest = Hub.Store.GetSession(SessionModel.Id);
        if (latest != null)
        {
            if (latest.Name != SessionModel.Name) Title = latest.Name;
            if (latest.Host != SessionModel.Host) Subtitle = latest.Host;
            SessionModel = latest;
            Connection.UpdateSession(latest);
        }
        RefreshQuickCommands(force: false);
        UpdateZoomText();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Hub.OnUi(UpdateZoomText);

    public double CurrentFontSize => Hub.Settings.Resolve(SessionModel).TerminalFontSize ?? Core.Shell.TerminalZoom.DefaultFontSize;

    private void UpdateZoomText() => ZoomText = Core.Shell.TerminalZoom.FormatPercent(CurrentFontSize);

    [RelayCommand] private void ZoomIn() => ZoomBy(1);
    [RelayCommand] private void ZoomOut() => ZoomBy(-1);
    [RelayCommand] private void ZoomReset() => SetTerminalFontSize(Core.Shell.TerminalZoom.Reset());
    [RelayCommand] private void ClearScrollback() => ActivePane.Surface?.ClearScrollback();
    [RelayCommand] private void ResetTerminal() => ActivePane.Surface?.ResetTerminal();

    /// <summary>Changes the terminal font size by whole points (±1), clamped to 6–48 and persisted in the resolved terminal font setting.</summary>
    public void ZoomBy(int steps) => SetTerminalFontSize(Core.Shell.TerminalZoom.Adjust(CurrentFontSize, steps));

    public void SetTerminalFontSize(double requested)
    {
        var target = Core.Shell.TerminalZoom.Clamp(requested);
        if (Math.Abs(target - CurrentFontSize) > 0.001)
        {
            PersistTerminalFontSize(target);
            UpdateZoomText();
            foreach (var p in Panes) p.Surface?.ApplyOptions();
        }
        var final = CurrentFontSize;
        ActivePane.Surface?.ShowZoom(Core.Shell.TerminalZoom.Percent(final), final);
    }

    /// <summary>Writes the new size back to the layer that currently supplies the font size (global default, folder defaults or the session).</summary>
    private void PersistTerminalFontSize(double size)
    {
        var resolved = Hub.Settings.Resolver.ResolveDetailed(SessionModel.FolderId, SessionModel.Settings);
        var source = resolved.TryGetValue(nameof(SettingsBag.TerminalFontSize), out var rv) ? rv.Source : new SettingSource(SettingSourceKind.Global, "Global", null);
        switch (source.Kind)
        {
            case SettingSourceKind.Global:
                Hub.Settings.Update(s => s.ConnectionDefaults.TerminalFontSize = size);
                break;
            case SettingSourceKind.Folder when source.Id is { } folderId:
                var folder = Hub.Store.GetFolder(folderId);
                if (folder != null) { folder.Defaults.TerminalFontSize = size; Hub.Store.SaveFolder(folder); }
                else Hub.Settings.Update(s => s.ConnectionDefaults.TerminalFontSize = size);
                break;
            default:
                var session = Hub.Store.GetSession(SessionModel.Id);
                if (session != null) { session.Settings.TerminalFontSize = size; Hub.Store.SaveSession(session); }
                else SessionModel.Settings.TerminalFontSize = size;
                break;
        }
    }

    /// <summary>Snippets pinned in the library; shown as one-click buttons at the bottom of every SSH terminal.</summary>
    public ObservableCollection<Snippet> PinnedSnippets { get; } = new();
    public bool HasPinnedSnippets => PinnedSnippets.Count > 0;

    private void OnStoreChanged(object? sender, DataChangedEventArgs e)
    {
        if (e.Kind == DataKind.Snippets) Hub.OnUi(ReloadPinnedSnippets);
        else if (e.Kind is DataKind.Sessions or DataKind.Folders) Hub.OnUi(RefreshSessionFromStore);
    }

    private void ReloadPinnedSnippets()
    {
        var keepIds = PinnedSnippets.Select(s => s.Id).ToList();
        var pinned = Hub.Store.Snippets.Where(s => s.IsPinned).ToList();
        var same = pinned.Count == keepIds.Count && pinned.Select(s => s.Id).SequenceEqual(keepIds)
                   && pinned.Zip(PinnedSnippets, (a, b) => a.Name == b.Name && a.Body == b.Body && a.Description == b.Description && a.AppendNewline == b.AppendNewline).All(x => x);
        if (!same)
        {
            PinnedSnippets.Clear();
            foreach (var s in pinned) PinnedSnippets.Add(s);
        }
        OnPropertyChanged(nameof(HasPinnedSnippets));
    }

    /// <summary>Runs a pinned snippet in this tab (prompts and hidden values are handled exactly like the library).</summary>
    [RelayCommand]
    private void RunPinnedSnippet(Snippet? snippet)
    {
        if (snippet != null) Hub.Fire(() => _main.RunSnippetAsync(snippet, this), "Snippet failed");
    }

    [RelayCommand]
    private void UnpinSnippet(Snippet? snippet)
    {
        if (snippet == null) return;
        var stored = Hub.Store.Snippets.FirstOrDefault(s => s.Id == snippet.Id);
        if (stored == null) return;
        stored.IsPinned = false;
        Hub.Store.SaveSnippet(stored);
        Hub.Notify.Info("Snippet unpinned", $"\"{stored.Name}\" was removed from the terminal snippet bar.");
    }

    // ------------------------------------------------------------------ drag & drop upload

    private sealed class PendingDrop
    {
        public PendingDrop(TerminalPaneViewModel pane, string directory, Dictionary<Guid, string> jobPaths)
        {
            Pane = pane;
            Directory = directory;
            JobPaths = jobPaths;
            Remaining = jobPaths.Keys.ToHashSet();
        }

        public TerminalPaneViewModel Pane { get; }
        public string Directory { get; }
        public Dictionary<Guid, string> JobPaths { get; }
        public HashSet<Guid> Remaining { get; }
        public List<string> Completed { get; } = new();
        public int Failed { get; set; }
    }

    /// <summary>
    /// Uploads local files or folders dropped onto the terminal tab over SFTP/SCP (through the transfer queue, so
    /// progress and conflicts appear in Transfers) and inserts the remote path(s) at the active prompt when done.
    /// </summary>
    public async Task HandleFileDropAsync(IReadOnlyList<string> paths, TerminalPaneViewModel? pane = null)
    {
        IsFileDragOver = false;
        var target = pane ?? ActivePane;
        if (Connection.Status.State != ConnectionState.Connected)
        {
            Hub.Notify.Warning($"{Title} is not connected", "Connect the SSH session before dropping files to upload them.");
            return;
        }
        var items = paths.Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (items.Count == 0) return;

        var resolved = Hub.Settings.Resolve(SessionModel);
        var protocol = resolved.TransferProtocol == FileTransferProtocol.Scp ? "SCP" : "SFTP";
        string remoteDir;
        try
        {
            if (!string.IsNullOrWhiteSpace(resolved.InitialRemotePath))
            {
                remoteDir = resolved.InitialRemotePath!.Trim();
            }
            else
            {
                if (_dropRemoteDirectory == null)
                {
                    using var fs = await Hub.Files.OpenAsync(SessionModel, CancellationToken.None);
                    _dropRemoteDirectory = (await fs.GetHomeDirectoryAsync(CancellationToken.None)).Trim();
                }
                remoteDir = _dropRemoteDirectory;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Hub.Notify.Error("Could not prepare the upload", "Could not open an " + protocol + " connection to find the remote folder: " + ex.Message);
            return;
        }
        if (string.IsNullOrEmpty(remoteDir)) remoteDir = "/";

        var batch = Hub.Transfers.EnqueueUploads(SessionModel, items, remoteDir, null);
        var jobs = Hub.Transfers.Jobs.Where(j => j.BatchId == batch).ToList();
        if (jobs.Count == 0) return;
        var jobPaths = jobs.ToDictionary(j => j.Id, j => j.RemotePath);
        _drops[batch] = new PendingDrop(target, remoteDir, jobPaths);
        target.EmitNotice($"[SessionCTRL] Uploading {jobs.Count} item{(jobs.Count == 1 ? "" : "s")} to {remoteDir} via {protocol}. The remote path is inserted here when the upload finishes.");
        _main.ShowTransfers();
    }

    private void OnTransferJobFinished(object? sender, TransferJob job)
    {
        if (job.Direction != TransferDirection.Upload) return;
        Hub.OnUi(() => CompleteDropJob(job));
    }

    private void CompleteDropJob(TransferJob job)
    {
        if (!_drops.TryGetValue(job.BatchId, out var drop) || !drop.Remaining.Remove(job.Id)) return;
        if (job.State == TransferState.Completed && drop.JobPaths.TryGetValue(job.Id, out var remotePath)) drop.Completed.Add(remotePath);
        else if (job.State == TransferState.Failed) drop.Failed++;
        if (drop.Remaining.Count > 0) return;
        _drops.Remove(job.BatchId);
        if (drop.Completed.Count == 0)
        {
            Hub.Notify.Warning("Upload failed", $"No files were uploaded to {SessionModel.Name}. Open Transfers for details.");
            return;
        }
        var quoted = drop.Completed.Select(Core.EnvironmentVariableParser.ShellQuote);
        var inserted = string.Join(" ", quoted);
        drop.Pane.EmitNotice($"[SessionCTRL] Uploaded {drop.Completed.Count} item{(drop.Completed.Count == 1 ? "" : "s")} to {drop.Directory}: {string.Join(", ", drop.Completed)}");
        drop.Pane.Surface?.Paste(inserted, pressEnter: false);
        drop.Pane.Surface?.FocusTerminal();
        if (drop.Failed > 0)
            Hub.Notify.Warning("Upload finished with errors", $"{drop.Completed.Count} uploaded, {drop.Failed} failed. The uploaded remote path(s) were inserted at the prompt.");
        else
            Hub.Notify.Success("Upload complete", $"{drop.Completed.Count} item{(drop.Completed.Count == 1 ? "" : "s")} uploaded to {drop.Directory}. The remote path was inserted at the prompt.");
    }

    public IEnumerable<TerminalPaneViewModel> Panes
    {
        get
        {
            IEnumerable<TerminalPaneViewModel> Walk(PaneNode n) => n switch
            {
                PaneLeaf l => new[] { l.Pane },
                PaneSplit s => Walk(s.First).Concat(Walk(s.Second)),
                _ => Array.Empty<TerminalPaneViewModel>(),
            };
            return Walk(Root);
        }
    }

    public bool CanReconnect => Status is null || Status.State is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Idle;
    public string? FailureSuggestion => Status?.Suggestion;
    public bool IsHostKeyProblem => Status?.Failure is FailureKind.HostKeyChanged or FailureKind.HostKeyRejected;
    public string? LogFile => Connection.LogFile;

    private void OnConnectionStatus(ConnectionStatus s)
    {
        Status = s;
        ShowFailure = s.State is ConnectionState.Failed or ConnectionState.Disconnected;
        OnPropertyChanged(nameof(CanReconnect));
        OnPropertyChanged(nameof(FailureSuggestion));
        OnPropertyChanged(nameof(IsHostKeyProblem));
        OnPropertyChanged(nameof(LogFile));
        ReconnectCommand.NotifyCanExecuteChanged();
        if (s.State == ConnectionState.Connected)
        {
            foreach (var p in Panes.Where(p => !p.IsPrimary)) p.OpenExtraShell();
        }
        else if (s.State is ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Reconnecting)
        {
            foreach (var p in Panes.Where(p => !p.IsPrimary)) p.CloseExtra("Connection closed.");
        }
        _main.OnTabStatusChanged(this);
    }

    public async Task ConnectAsync()
    {
        _connectCts?.Cancel();
        _connectCts = new CancellationTokenSource();
        ShowFailure = false;
        try
        {
            await Connection.ConnectAsync(Primary.Columns, Primary.Rows, _connectCts.Token);
            Hub.Store.MarkConnected(SessionModel.Id);
        }
        catch (ConnectionFailedException ex)
        {
            Primary.EmitNotice($"[SessionCTRL] {ex.Message}");
            if (ex.Kind is not FailureKind.Cancelled)
                Hub.Log.Warn("ssh", $"{SessionModel.Name}: {ex.Message}");
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        var latest = Hub.Store.GetSession(SessionModel.Id);
        if (latest != null) { SessionModel = latest; Connection.UpdateSession(latest); Title = latest.Name; }
        _connectCts?.Cancel();
        if (Connection.Status.IsActive)
        {
            Primary.EmitNotice("[SessionCTRL] Reconnecting…");
            await Connection.DisconnectAsync().ConfigureAwait(true);
        }
        Primary.EmitNotice("[SessionCTRL] Reconnecting…");
        await ConnectAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void CancelConnect()
    {
        _connectCts?.Cancel();
        Hub.Fire(Connection.DisconnectAsync);
    }

    [RelayCommand]
    private void Disconnect() => Hub.Fire(Connection.DisconnectAsync);

    [RelayCommand]
    private void ReviewHostKeys() => _main.OpenVault("hosts", SessionModel.Host);

    [RelayCommand]
    private void EditSession() => _main.EditSession(SessionModel.Id);

    [RelayCommand]
    private void SplitRight() => Split(vertical: true);

    [RelayCommand]
    private void SplitDown() => Split(vertical: false);

    public void Split(bool vertical)
    {
        if (Panes.Count() >= 6) { Hub.Notify.Info("Pane limit reached", "A tab can hold up to six panes."); return; }
        var pane = new TerminalPaneViewModel(this, isPrimary: false);
        var target = ActivePane;
        Root = Replace(Root, target, leaf => new PaneSplit(vertical, leaf, new PaneLeaf(pane)));
        ActivePane = pane;
        pane.OpenExtraShell();
    }

    [RelayCommand]
    private void ClosePane()
    {
        var pane = ActivePane;
        if (pane.IsPrimary) { Hub.Notify.Info("This is the main pane", "Close the tab to end the session, or close the other panes."); return; }
        Root = Remove(Root, pane) ?? new PaneLeaf(Primary);
        pane.Dispose();
        ActivePane = Primary;
        Primary.Surface?.FocusTerminal();
    }

    private static PaneNode Replace(PaneNode node, TerminalPaneViewModel target, Func<PaneLeaf, PaneNode> make) => node switch
    {
        PaneLeaf l when l.Pane == target => make(l),
        PaneSplit s => new PaneSplit(s.Vertical, Replace(s.First, target, make), Replace(s.Second, target, make)),
        _ => node,
    };

    private static PaneNode? Remove(PaneNode node, TerminalPaneViewModel target)
    {
        switch (node)
        {
            case PaneLeaf l: return l.Pane == target ? null : l;
            case PaneSplit s:
                var a = Remove(s.First, target);
                var b = Remove(s.Second, target);
                if (a == null) return b;
                if (b == null) return a;
                return new PaneSplit(s.Vertical, a, b);
            default: return node;
        }
    }

    internal void RouteInput(TerminalPaneViewModel source, byte[] data)
    {
        if (IsBroadcastTarget && _main.Broadcast.IsActive) _main.Broadcast.Send(data);
        else source.SendRaw(data);
    }

    [RelayCommand] private void Search() => ActivePane.Surface?.OpenSearch();
    [RelayCommand] private void ClearScreen() => ActivePane.Surface?.ClearScreen();
    [RelayCommand] private void Paste() => _main.PasteIntoPane(ActivePane);
    [RelayCommand] private void ToggleQuickCommands() => QuickCommandsOpen = !QuickCommandsOpen;

    /// <summary>Types a quick command into the active SSH pane and presses Enter.</summary>
    [RelayCommand]
    private void RunQuickCommand(Core.Shell.SshQuickCommand? command)
    {
        if (command == null) return;
        if (Status?.State != ConnectionState.Connected)
        {
            Hub.Notify.Warning($"{Title} is not connected", "Connect the SSH session before running a quick command.");
            return;
        }
        ActivePane.Surface?.Paste(command.Command, pressEnter: true);
        ActivePane.Surface?.FocusTerminal();
    }
    [RelayCommand] private void OpenFiles() => _main.OpenFiles(SessionModel);
    [RelayCommand] private void Duplicate() => _main.Duplicate(this);
    [RelayCommand] private void MoveToWindow() => _main.MoveToNewWindow(this);
    [RelayCommand] private void FullScreen(SessionCTRL.App.Services.MonitorInfo? monitor) => _main.ShowSessionFullScreen(this, monitor);
    [RelayCommand] private void FullScreenAllDisplays() => _main.ShowSessionFullScreenAllDisplays(this);

    /// <summary>Saves the active pane's output (scrollback and screen, as plain text) to a file the user picks.</summary>
    [RelayCommand]
    private void SaveOutput() => Hub.Fire(async () =>
    {
        var surface = ActivePane.Surface;
        var text = surface == null ? null : await surface.GetBufferTextAsync();
        if (text == null) { Hub.Notify.Warning("Nothing to save yet", "The terminal is still loading."); return; }
        var safeName = string.Concat(SessionModel.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        if (safeName.Length == 0) safeName = "terminal";
        var file = SessionCTRL.App.Services.FilePicker.Save("Save terminal output", "Text files (*.txt)|*.txt|Log files (*.log)|*.log|All files (*.*)|*.*",
            $"{safeName} {DateTime.Now:yyyy-MM-dd HHmm}.txt");
        if (file == null) return;
        await File.WriteAllTextAsync(file, text + "\r\n", new System.Text.UTF8Encoding(false));
        var lines = text.Length == 0 ? 0 : text.Split('\n').Length;
        Hub.Audit.Record(AuditKind.Export, $"Saved terminal output to {Path.GetFileName(file)}", SessionModel);
        Hub.Notify.Success("Terminal output saved", $"{lines:N0} lines saved to {Path.GetFileName(file)}.", "Show file",
            () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }));
    }, "Could not save the terminal output");

    [RelayCommand]
    private void OpenLog()
    {
        if (Connection.LogFile is { } f && File.Exists(f))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{f}\"") { UseShellExecute = true });
    }

    public void SendSnippetText(string text, bool pressEnter)
    {
        // Snippets go through the emulator's paste path so bracketed-paste mode is respected;
        // Enter is sent afterwards on the same path so ordering is preserved.
        ActivePane.Surface?.Paste(text, pressEnter);
    }

    public override void Focus() => ActivePane.Surface?.FocusTerminal();

    public override async Task<bool> CloseAsync()
    {
        if (Connection.Status.IsActive && Hub.Settings.Current.ConfirmCloseActive)
        {
            var ok = await Hub.Dialogs.ConfirmAsync("Close active session?", $"“{SessionModel.Name}” is connected. Closing the tab disconnects it{(Connection.Tunnels.Tunnels.Any(t => t.State == TunnelState.Running) ? " and stops its tunnels" : "")}.", "Disconnect and close");
            if (!ok) return false;
        }
        _connectCts?.Cancel();
        Hub.Store.Changed -= OnStoreChanged;
        Hub.Settings.Changed -= OnSettingsChanged;
        Hub.Transfers.JobFinished -= OnTransferJobFinished;
        _drops.Clear();
        foreach (var p in Panes) p.Dispose();
        Hub.Registry.Unregister(Connection);
        await Connection.DisposeAsync();
        return true;
    }
}
