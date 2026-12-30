using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Snippets;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

/// <summary>One row of the Start page "Active sessions" panel: a live connection tab or the running TFTP server with quick actions.</summary>
public sealed class ActiveSessionRow
{
    public ActiveSessionRow(TabViewModel tab) { Tab = tab; }

    private ActiveSessionRow(TftpService tftp) { Tftp = tftp; }

    public static ActiveSessionRow ForTftp(TftpService tftp) => new(tftp);

    public TabViewModel? Tab { get; }
    public TftpService? Tftp { get; }
    public bool IsTftp => Tftp != null;
    public string Title => IsTftp ? "TFTP server" : Tab!.Title;
    public string Subtitle => IsTftp
        ? $"{Tftp!.StatusText} · Folder: {Tftp.RootFolder}"
        : string.IsNullOrWhiteSpace(Tab!.Subtitle) ? (Tab.Status?.Label ?? "") : $"{Tab.Subtitle} · {Tab.Status?.Label}";
    public string StatusLabel => IsTftp ? "Running" : Tab!.Status?.Label ?? "Active";
    public ConnectionState? State => IsTftp ? ConnectionState.Connected : Tab!.State;
    public string IconKey => IsTftp ? "Icon.Server" : Tab!.IconKey;
    public bool IsDetached => !IsTftp && Tab!.IsDetached;
    public bool CanDetach => !IsTftp;
    public string DetachLabel => IsDetached ? "Reattach" : "Detach";
    public string LocationLabel => IsDetached ? "Detached window" : "In main window";
    public string DetachToolTip => IsDetached ? "Move this session back into the main window as a tab" : "Move this session into its own window; the connection stays open";
    public string GoToToolTip => IsTftp ? "Open the TFTP server tab" : "Bring this session to the front";
    public string GoToAutomationName => IsTftp ? "Open TFTP server tab" : $"Go to {Title}";
    public string DisconnectLabel => IsTftp ? "Stop server" : "Disconnect";
    public string DisconnectToolTip => IsTftp ? "Stop the TFTP server" : "Disconnect this session (the tab stays open so you can reconnect)";
    public string DisconnectAutomationName => IsTftp ? "Stop TFTP server" : $"Disconnect {Title}";
}

/// <summary>Start page: active sessions, recent sessions and the main entry points.</summary>
public sealed partial class WelcomeViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly HashSet<TabViewModel> _watched = new();

    public WelcomeViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "Start";
        hub.Store.Changed += (_, e) => { if (e.Kind == DataKind.Sessions) Hub.OnUi(Refresh); };
        _main.Tabs.CollectionChanged += (_, _) => SyncActiveSessions();
        _main.DetachedTabs.CollectionChanged += (_, _) => SyncActiveSessions();
        hub.Tftp.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TftpService.IsRunning) or nameof(TftpService.StatusText) or nameof(TftpService.IsBusy))
                Hub.OnUi(RefreshActiveSessions);
        };
        Refresh();
        SyncActiveSessions();
    }

    public override string IconKey => "Icon.Home";
    public MainViewModel Main => _main;
    public ObservableCollection<SessionNode> Recent { get; } = new();
    public ObservableCollection<SessionNode> Favorites { get; } = new();
    public ObservableCollection<ActiveSessionRow> ActiveSessions { get; } = new();
    [ObservableProperty] private int _sessionCount;
    [ObservableProperty] private int _folderCount;
    [ObservableProperty] private bool _isSessionsSection = true;
    public bool IsToolsSection => !IsSessionsSection;
    partial void OnIsSessionsSectionChanged(bool value) => OnPropertyChanged(nameof(IsToolsSection));
    public bool HasSessions => SessionCount > 0;
    public bool HasRecent => Recent.Count > 0;
    public bool HasFavorites => Favorites.Count > 0;
    public bool HasActiveSessions => ActiveSessions.Count > 0;

    private void SyncActiveSessions()
    {
        var current = _main.Tabs.Concat(_main.DetachedTabs).Where(t => t.IsConnectionTab).ToList();
        foreach (var t in _watched.Where(t => !current.Contains(t)).ToList())
        {
            t.PropertyChanged -= OnTabPropertyChanged;
            _watched.Remove(t);
        }
        foreach (var t in current)
            if (_watched.Add(t)) t.PropertyChanged += OnTabPropertyChanged;
        RefreshActiveSessions();
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.Status) or nameof(TabViewModel.State) or nameof(TabViewModel.Title) or nameof(TabViewModel.Subtitle) or nameof(TabViewModel.IsDetached))
            RefreshActiveSessions();
    }

    private void RefreshActiveSessions()
    {
        ActiveSessions.Clear();
        foreach (var t in _main.Tabs.Concat(_main.DetachedTabs).Where(t => t.IsConnectionTab && t.Status is { IsActive: true }))
            ActiveSessions.Add(new ActiveSessionRow(t));
        if (_hub.Tftp.IsRunning) ActiveSessions.Add(ActiveSessionRow.ForTftp(_hub.Tftp));
        OnPropertyChanged(nameof(HasActiveSessions));
    }

    [RelayCommand] private void GoToActive(ActiveSessionRow? row)
    {
        if (row == null) return;
        if (row.IsTftp) _main.OpenTftp();
        else if (row.Tab != null) _main.ActivateTab(row.Tab);
    }
    [RelayCommand] private void ToggleDetachActive(ActiveSessionRow? row)
    {
        if (row?.Tab is not { } tab) return;
        if (tab.IsDetached) _main.DockBack(tab);
        else _main.MoveToNewWindow(tab);
    }
    [RelayCommand] private void DisconnectActive(ActiveSessionRow? row)
    {
        if (row == null) return;
        if (row.IsTftp)
        {
            _hub.Fire(async () =>
            {
                await _hub.Tftp.StopAsync();
                _hub.Notify.Info("TFTP server stopped");
            });
            return;
        }
        if (row.Tab != null) _main.DisconnectTab(row.Tab);
    }

    public void Refresh()
    {
        var sessions = _hub.Store.Sessions;
        SessionCount = sessions.Count;
        FolderCount = _hub.Store.Folders.Count;
        Recent.Clear();
        foreach (var s in sessions.Where(s => s.LastConnectedUtc != null).OrderByDescending(s => s.LastConnectedUtc).Take(8)) Recent.Add(new SessionNode(s, 0));
        Favorites.Clear();
        foreach (var s in sessions.Where(s => s.IsFavorite).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Take(8)) Favorites.Add(new SessionNode(s, 0));
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(HasFavorites));
    }

    [RelayCommand] private void Connect(SessionNode? n) { if (n != null && _hub.Store.GetSession(n.Session.Id) is { } s) _main.Connect(s); }
    [RelayCommand] private void NewSsh() => _main.NewSession(ConnectionProtocol.Ssh);
    [RelayCommand] private void OpenTftp() => _main.OpenTftp();
    [RelayCommand] private void OpenSmbCopy() => _main.OpenSmbCopy();
    [RelayCommand] private void OpenPowerShell() => _main.OpenPowerShell();
    [RelayCommand] private void OpenShortcuts() => _main.OpenShortcuts();
    [RelayCommand] private void OpenBrowser() => _main.OpenBrowserTab();
    [RelayCommand] private void OpenEditor() => _main.OpenTextEditor();
    [RelayCommand] private void NewTextFile() => _main.NewTextFile();
    [RelayCommand] private void OpenServices() => _main.OpenServices();
    [RelayCommand] private void OpenAdUserStatus() => _main.OpenAdUserStatus();
    [RelayCommand] private void OpenPing() => _main.OpenPing();
    [RelayCommand] private void OpenNetworkTools() => _main.OpenNetworkTools();
    [RelayCommand] private void OpenUsbBootable() => _main.OpenUsbBootable();
    [RelayCommand] private void ShowSessions() => IsSessionsSection = true;
    [RelayCommand] private void ShowTools() => IsSessionsSection = false;
    [RelayCommand] private void OpenLogs() => _main.OpenLogs();
    [RelayCommand] private void OpenArchiveManager() => _main.OpenArchiveManager();
    [RelayCommand] private void OpenVault() => _main.OpenVault("credentials", null);
    [RelayCommand] private void OpenFolderSync() => _main.OpenFolderSync();
    [RelayCommand] private void NewRdp() => _main.NewSession(ConnectionProtocol.Rdp);
    [RelayCommand] private void NewSftp() => _main.NewSession(ConnectionProtocol.Sftp);
    [RelayCommand] private void Import() => _main.ImportCommand.Execute(null);
    [RelayCommand] private void QuickConnect() => _main.FocusQuickConnect();
}

public sealed partial class SnippetItem : ObservableObject
{
    public override string ToString() => Name ?? "";

    public SnippetItem(Snippet s) { Model = s; }
    public Snippet Model { get; }
    public string Name => Model.Name;
    public bool IsPinned => Model.IsPinned;
    public string PinToolTip => IsPinned ? "Unpin from the SSH terminal snippet bar" : "Pin to the SSH terminal snippet bar";
    public string Preview => Model.Body.Replace("\r", "").Replace('\n', ' ') is var p && p.Length > 80 ? p[..80] + "…" : Model.Body.Replace("\r", "").Replace('\n', ' ');
}

/// <summary>Snippet library: reusable commands with variables and secure prompts.</summary>
public sealed partial class SnippetsViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;

    public SnippetsViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "Snippets";
        hub.Store.Changed += (_, e) => { if (e.Kind == DataKind.Snippets) Hub.OnUi(Reload); };
        Reload();
    }

    public override string IconKey => "Icon.Snippet";
    public ObservableCollection<SnippetItem> Items { get; } = new();
    [ObservableProperty] private string _search = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))] private SnippetItem? _selected;
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editBody = "";
    [ObservableProperty] private string _editDescription = "";
    [ObservableProperty] private bool _editAppendNewline = true;
    [ObservableProperty] private bool _editPinned;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isNew;

    public bool HasSelection => Selected != null || IsNew;
    public bool IsEmpty => Items.Count == 0 && Search.Length == 0;
    public string PromptSummary
    {
        get
        {
            var p = SnippetExpander.GetPrompts(EditBody);
            return p.Count == 0 ? "No prompts." : "Asks for: " + string.Join(", ", p.Select(x => x.IsSecret ? x.Label + " (hidden)" : x.Label));
        }
    }

    partial void OnSearchChanged(string value) => Reload();
    partial void OnEditBodyChanged(string value) => OnPropertyChanged(nameof(PromptSummary));
    partial void OnIsNewChanged(bool value) => OnPropertyChanged(nameof(HasSelection));

    partial void OnSelectedChanged(SnippetItem? value)
    {
        if (value == null) return;
        IsNew = false;
        EditName = value.Model.Name;
        EditBody = value.Model.Body;
        EditDescription = value.Model.Description ?? "";
        EditAppendNewline = value.Model.AppendNewline;
        EditPinned = value.Model.IsPinned;
        Error = null;
    }

    private void Reload()
    {
        var keep = Selected?.Model.Id;
        Items.Clear();
        foreach (var s in _hub.Store.Snippets)
        {
            if (Search.Length > 0 && Core.Search.FuzzyMatcher.BestScore(Search, (s.Name, 3), (s.Body, 1), (s.Description, 1)) <= 0) continue;
            Items.Add(new SnippetItem(s));
        }
        Selected = Items.FirstOrDefault(i => i.Model.Id == keep);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        IsNew = true;
        EditName = "";
        EditBody = "";
        EditDescription = "";
        EditAppendNewline = true;
        EditPinned = false;
        Error = null;
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(EditName)) { Error = "Give the snippet a name."; return; }
        if (string.IsNullOrEmpty(EditBody)) { Error = "The snippet is empty."; return; }
        if (EditBody.Length > 64 * 1024) { Error = "Snippets are limited to 64 KB."; return; }
        var s = IsNew || Selected == null ? new Snippet() : Selected.Model;
        s.Name = EditName.Trim();
        s.Body = EditBody;
        s.Description = string.IsNullOrWhiteSpace(EditDescription) ? null : EditDescription.Trim();
        s.AppendNewline = EditAppendNewline;
        s.IsPinned = EditPinned;
        s.UpdatedUtc = DateTimeOffset.UtcNow;
        _hub.Store.SaveSnippet(s);
        IsNew = false;
        Selected = Items.FirstOrDefault(i => i.Model.Id == s.Id);
        _hub.Notify.Success("Snippet saved", s.Name);
    }

    [RelayCommand]
    private async Task Delete()
    {
        if (Selected == null) return;
        if (!await _hub.Dialogs.ConfirmAsync("Delete snippet?", $"“{Selected.Name}” will be deleted.", "Delete", danger: true)) return;
        _hub.Store.DeleteSnippet(Selected.Model.Id);
        Selected = null;
    }

    /// <summary>Pins or unpins a snippet; pinned snippets appear as one-click buttons in every SSH terminal tab.</summary>
    [RelayCommand]
    private void TogglePin(SnippetItem? item)
    {
        var s = item?.Model ?? Selected?.Model;
        if (s == null) return;
        s.IsPinned = !s.IsPinned;
        _hub.Store.SaveSnippet(s);
        _hub.Notify.Info(s.IsPinned ? "Snippet pinned" : "Snippet unpinned",
            s.IsPinned ? $"\"{s.Name}\" now appears in the pinned snippet bar of every SSH terminal." : $"\"{s.Name}\" was removed from the terminal snippet bar.");
    }

    [RelayCommand]
    private void Run(SnippetItem? item)
    {
        var s = item?.Model ?? Selected?.Model;
        if (s == null) return;
        _hub.Fire(() => _main.RunSnippetAsync(s), "Snippet failed");
    }

    [RelayCommand]
    private void InsertVariable(string token) => EditBody += token;
}
