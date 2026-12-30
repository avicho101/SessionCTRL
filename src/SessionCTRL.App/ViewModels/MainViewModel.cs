using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.App.Views;
using SessionCTRL.Core.Archives;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Notifications;
using SessionCTRL.Core.Parsing;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Snippets;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

public sealed record DetailItem(string Label, string Value);

/// <summary>One row in the top-bar smart search: a saved session, a saved link/shortcut or a recently used host.</summary>
public sealed record QuickConnectSuggestion(string Text, string Title, string Subtitle, string IconKey, Session? Session, Shortcut? Shortcut = null);

/// <summary>What is needed to reopen a tab closed by the user (in-memory only, never persisted).</summary>
public sealed record ClosedTabSnapshot(string Kind, Guid SessionId, Session? SessionSnapshot, string? Url, string? ToolKey, IReadOnlyList<string>? Files, string? Title, int Index);

/// <summary>Choice in the tab-strip category picker. Category null shows every tab.</summary>
public sealed record TabCategoryFilterOption(TabCategory? Category, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The main window: explorer, tabbed workspace, panels, quick connect and all global commands.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(Hub hub)
    {
        Hub = hub;
        UiMode = hub.Settings.Current.UiMode;
        Explorer = new ExplorerViewModel(hub);
        Transfers = new TransfersPanelViewModel(hub);
        Tunnels = new TunnelsPanelViewModel(this, hub);
        Activity = new ActivityPanelViewModel(hub);
        Broadcast = new BroadcastController(this, hub);
        SimpleHome = new SimpleHomeViewModel(this, hub);
        Transfers.ShowRequested += (_, _) => ShowTransfers();
        Explorer.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ExplorerViewModel.SelectedNode)) UpdateDetails(); };
        hub.Store.Changed += (_, e) => Hub.OnUi(() =>
        {
            if (e.Kind == DataKind.Sessions) { RefreshTemplates(); UpdateDetails(); }
            if (e.Kind == DataKind.Snippets) RefreshSnippets();
        });
        hub.Registry.StatusChanged += (_, _) => Hub.OnUi(() => { OnPropertyChanged(nameof(ActiveConnections)); UpdateDetails(); });
        hub.Registry.Added += (_, _) => Hub.OnUi(() => OnPropertyChanged(nameof(ActiveConnections)));
        hub.Registry.Removed += (_, _) => Hub.OnUi(() => OnPropertyChanged(nameof(ActiveConnections)));
        hub.Transfers.JobFinished += (_, job) => Hub.OnUi(() => OnLongTransferFinished(job));
        hub.Lock.LockChanged += (_, locked) => Hub.OnUi(() => IsLocked = locked);
        Tabs.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HasTabs)); OnPropertyChanged(nameof(ShowAdvancedEmpty)); Tunnels.Refresh(); RefreshTabCategoryFilters(); };
        RegisterCommands();
        hub.Commands.ApplyOverrides(hub.Settings.Current.Shortcuts);
        RefreshTemplates();
        RefreshSnippets();
        RefreshTabCategoryFilters();
        hub.Tray.MenuProvider = BuildTrayMenu;
        hub.Settings.Changed += (_, _) => Hub.OnUi(SyncUiMode);
    }

    public Hub Hub { get; }
    public SimpleHomeViewModel SimpleHome { get; }
    public ExplorerViewModel Explorer { get; }
    public TransfersPanelViewModel Transfers { get; }
    public TunnelsPanelViewModel Tunnels { get; }
    public ActivityPanelViewModel Activity { get; }
    public BroadcastController Broadcast { get; }
    public NotificationService Notify => Hub.Notify;

    public ObservableCollection<TabViewModel> Tabs { get; } = new();
    public ObservableCollection<TabViewModel> DetachedTabs { get; } = new();
    public ObservableCollection<TabCategoryFilterOption> TabCategoryFilters { get; } = new();
    public ObservableCollection<Session> Templates { get; } = new();
    public ObservableCollection<Snippet> Snippets { get; } = new();
    public ObservableCollection<DetailItem> Details { get; } = new();

    [ObservableProperty] private InterfaceMode _uiMode;
    [ObservableProperty] private TabViewModel? _selectedTab;
    [ObservableProperty] private TabCategoryFilterOption? _selectedTabCategoryFilter;
    [ObservableProperty] private bool _explorerVisible = true;
    [ObservableProperty] private double _explorerWidth = 290;
    [ObservableProperty] private bool _bottomPanelOpen;
    [ObservableProperty] private double _bottomPanelHeight = 220;
    [ObservableProperty] private int _bottomTab;
    [ObservableProperty] private bool _detailsOpen;
    [ObservableProperty] private bool _isFullScreen;
    [ObservableProperty] private bool _isLocked;
    [ObservableProperty] private string _quickConnectText = "";
    [ObservableProperty] private string? _quickConnectError;
    [ObservableProperty] private string? _quickConnectHint;
    [ObservableProperty] private bool _quickSuggestionsOpen;

    /// <summary>Saved sessions and recent hosts shown in the quick-connect dropdown (filtered by what is typed).</summary>
    public ObservableCollection<QuickConnectSuggestion> QuickSuggestions { get; } = new();
    [ObservableProperty] private string? _detailsTitle;
    [ObservableProperty] private string? _detailsSubtitle;
    [ObservableProperty] private string? _detailsNotes;
    [ObservableProperty] private string? _detailsIcon;

    public bool HasTabs => Tabs.Count > 0;
    public bool HasSelectedTab => SelectedTab != null;
    public bool IsSimpleUi => UiMode == InterfaceMode.Simple;
    public bool IsAdvancedUi => !IsSimpleUi;
    /// <summary>Simple UI home is shown when Simple UI is on and no tab is selected.</summary>
    public bool ShowSimpleHome => IsSimpleUi && SelectedTab == null;
    /// <summary>The classic empty-workspace welcome is only for Advanced UI; Simple UI shows its own home.</summary>
    public bool ShowAdvancedEmpty => !HasTabs && IsAdvancedUi;
    /// <summary>Details and bottom panels belong to Advanced UI; Simple UI keeps the workspace clean.</summary>
    public bool ShowDetailsPanel => DetailsOpen && IsAdvancedUi;
    public bool ShowBottomPanel => BottomPanelOpen && IsAdvancedUi;
    public int ActiveConnections => Hub.Registry.ActiveCount;
    public bool HasTemplates => Templates.Count > 0;
    public bool HasSnippets => Snippets.Count > 0;

    /// <summary>Raised for things only the window can do.</summary>
    public event EventHandler? FocusQuickConnectRequested;
    public event EventHandler? FocusSearchRequested;
    public event EventHandler? PaletteRequested;
    public event EventHandler<bool>? FullScreenRequested;
    public event EventHandler<DetachRequest>? DetachRequested;
    /// <summary>Asks the window that shows the tab to enter (monitor) or leave (null) full screen.</summary>
    public event EventHandler<SessionFullScreenRequest>? SessionFullScreenRequested;
    public event EventHandler? RestartRequested;
    public event EventHandler? ExitRequested;
    /// <summary>Asks the main window to come back from the notification area / behind other windows.</summary>
    public event EventHandler? RestoreRequested;
    /// <summary>Asks the window that shows the tab (main window or a detached window) to bring it to the front.</summary>
    public event EventHandler<TabViewModel>? ActivateTabRequested;

    /// <summary>Exits the app (bypassing close-to-tray); the window still asks about active connections.</summary>
    public void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private TerminalTabViewModel? _lastTerminal;
    private TabViewModel? _lastSelectedTab;
    private bool _updatingTabCategory;
    private readonly List<ClosedTabSnapshot> _closedTabs = new();
    private const int MaxClosedTabHistory = 20;
    public bool CanReopenClosedTab => _closedTabs.Count > 0;
    public string? LastClosedTabTitle => _closedTabs.Count > 0 ? _closedTabs[^1].Title : null;

    private static readonly TabCategory[] TabCategoryOrder = { TabCategory.Rdp, TabCategory.SshScp, TabCategory.Web, TabCategory.Tools };

    partial void OnSelectedTabCategoryFilterChanged(TabCategoryFilterOption? value)
    {
        if (_updatingTabCategory || value == null) return;
        ApplyTabCategoryFilter();
    }

    /// <summary>Rebuilds the tab-strip category picker (All + non-empty categories with live counts).</summary>
    private void RefreshTabCategoryFilters()
    {
        var active = SelectedTabCategoryFilter?.Category;
        if (active is { } a && !Tabs.Any(t => t.Category == a)) active = null;
        var options = new List<TabCategoryFilterOption> { new(null, $"All tabs ({Tabs.Count})") };
        foreach (var c in TabCategoryOrder)
        {
            var count = Tabs.Count(t => t.Category == c);
            if (count > 0) options.Add(new(c, $"{ShortCategoryLabel(c)} ({count})"));
        }
        _updatingTabCategory = true;
        try
        {
            TabCategoryFilters.Clear();
            foreach (var o in options) TabCategoryFilters.Add(o);
            SelectedTabCategoryFilter = options.FirstOrDefault(o => o.Category == active) ?? options[0];
        }
        finally { _updatingTabCategory = false; }
        ApplyTabCategoryFilter();
    }

    private static string ShortCategoryLabel(TabCategory category) => category switch
    {
        TabCategory.Rdp => "RDP sessions",
        TabCategory.SshScp => "SSH / SCP sessions",
        TabCategory.Web => "Web pages",
        _ => "Tools",
    };

    /// <summary>Shows only the tabs of the selected category (or every tab for "All tabs").</summary>
    private void ApplyTabCategoryFilter()
    {
        var category = SelectedTabCategoryFilter?.Category;
        foreach (var tab in Tabs)
            tab.IsVisibleInTabStrip = category == null || tab.Category == category;
        if (category is { } active && SelectedTab is { } selected && selected.Category != active)
        {
            var first = Tabs.FirstOrDefault(t => t.Category == active);
            if (first != null) SelectedTab = first;
        }
    }

    private void SelectTabCategory(TabCategory? category)
    {
        var option = TabCategoryFilters.FirstOrDefault(o => o.Category == category) ?? TabCategoryFilters.FirstOrDefault();
        if (option == null || ReferenceEquals(option, SelectedTabCategoryFilter)) return;
        _updatingTabCategory = true;
        try { SelectedTabCategoryFilter = option; }
        finally { _updatingTabCategory = false; }
        ApplyTabCategoryFilter();
    }

    partial void OnSelectedTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null)
        {
            newValue.IsSelected = true;
            _lastSelectedTab = newValue;
            if (newValue is TerminalTabViewModel t) _lastTerminal = t;
            if (newValue.Session is { } s) Explorer.Reselect(s.Id);
        }
        if (!_updatingTabCategory && newValue != null && SelectedTabCategoryFilter?.Category is { } active && newValue.Category != active)
            SelectTabCategory(null);
        OnPropertyChanged(nameof(HasSelectedTab));
        OnPropertyChanged(nameof(ShowSimpleHome));
        UpdateDetails();
    }

    partial void OnQuickConnectTextChanged(string value)
    {
        QuickConnectError = null;
        if (string.IsNullOrWhiteSpace(value)) { QuickConnectHint = null; QuickSuggestionsOpen = true; RefreshQuickSuggestions(); return; }
        var trimmed = value.Trim();
        var exactSession = Hub.Store.Sessions.FirstOrDefault(s => !s.IsTemplate && string.Equals(s.Name, trimmed, StringComparison.CurrentCultureIgnoreCase));
        if (exactSession != null)
        {
            QuickConnectHint = $"{ProtocolName(exactSession.Protocol)} session - press Enter to connect.";
            QuickSuggestionsOpen = true;
            RefreshQuickSuggestions();
            return;
        }
        var exactShortcut = Hub.Store.Shortcuts.FirstOrDefault(s => string.Equals(s.Name, trimmed, StringComparison.CurrentCultureIgnoreCase));
        if (exactShortcut != null)
        {
            QuickConnectHint = $"Saved shortcut - press Enter to open ({Core.Search.TopSearchMatcher.ShortcutDetail(exactShortcut)}).";
            QuickSuggestionsOpen = true;
            RefreshQuickSuggestions();
            return;
        }
        var r = QuickConnectParser.Parse(value, Hub.Settings.Current.DefaultProtocol);
        QuickConnectHint = r.Target is { } t
            ? $"{ProtocolName(t.Protocol)} → {t.DisplayName}{(t.Port is null ? $" (port {t.EffectivePort})" : "")}. Enter to connect, Shift+Enter to connect and save."
            : null;
        QuickSuggestionsOpen = true;
        RefreshQuickSuggestions();
    }

    partial void OnQuickConnectErrorChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value)) CloseQuickSuggestions();
    }

    private const string QuickHistoryStateKey = "quickconnect.history";

    private List<string> LoadQuickConnectHistory()
    {
        var json = Hub.Store.GetState(QuickHistoryStateKey);
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try { return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>(); }
        catch (System.Text.Json.JsonException) { return new List<string>(); }
    }

    private void RememberQuickConnect(string text)
    {
        var entry = text.Trim();
        if (entry.Length == 0) return;
        var list = LoadQuickConnectHistory();
        list.RemoveAll(h => string.Equals(h, entry, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, entry);
        if (list.Count > 12) list.RemoveRange(12, list.Count - 12);
        Hub.Store.SetState(QuickHistoryStateKey, System.Text.Json.JsonSerializer.Serialize(list));
    }

    /// <summary>Rebuilds the quick-connect dropdown: matching saved sessions and recently used host entries.</summary>
    /// <summary>
    /// Credential profile a session signs in with: RDP sessions prefer the RDP credential profile when one is selected
    /// (falling back to the general credential profile if that profile was deleted); every other protocol uses the general one.
    /// </summary>
    private CredentialProfile? EffectiveCredentialFor(Session session, Core.Models.SettingsBag resolved)
        => Hub.Store.GetCredential(resolved.EffectiveCredentialId(session.Protocol)) ?? Hub.Store.GetCredential(resolved.CredentialId);

    public void RefreshQuickSuggestions()
    {
        QuickSuggestions.Clear();
        if (!string.IsNullOrEmpty(QuickConnectError)) return;
        var query = (QuickConnectText ?? "").Trim();
        var sessionItems = new List<(double Score, int Order, QuickConnectSuggestion Item)>();
        var shortcutItems = new List<(double Score, int Order, QuickConnectSuggestion Item)>();
        var historyItems = new List<(double Score, int Order, QuickConnectSuggestion Item)>();
        var order = 0;
        var sessionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Hub.Store.Sessions.Where(s => !s.IsTemplate)
                     .OrderByDescending(s => s.IsFavorite).ThenByDescending(s => s.LastConnectedUtc ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            sessionNames.Add(s.Name);
            var resolved = Hub.Settings.Resolve(s);
            var user = !string.IsNullOrWhiteSpace(resolved.Username) ? resolved.Username : EffectiveCredentialFor(s, resolved)?.Username;
            var score = Core.Search.TopSearchMatcher.ScoreSession(query, s, user);
            if (score <= 0) continue;
            var port = s.Port is { } p && p != Session.DefaultPort(s.Protocol) ? $":{p}" : "";
            var hostPart = (s.Host.Contains(':') ? $"[{s.Host}]" : s.Host) + port;
            var sub = $"{ProtocolName(s.Protocol)} · {(string.IsNullOrEmpty(user) ? "" : user + "@")}{hostPart}" + (s.IsFavorite ? " · Favorite" : "");
            var icon = s.Protocol switch { ConnectionProtocol.Rdp => "Icon.Desktop", ConnectionProtocol.Sftp => "Icon.Files", _ => "Icon.Terminal" };
            sessionItems.Add((score, order++, new QuickConnectSuggestion(s.Name, s.Name, sub, icon, s)));
        }
        foreach (var s in Hub.Store.Shortcuts
                     .OrderByDescending(s => s.IsFavorite).ThenByDescending(s => s.LastOpenedUtc ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var score = Core.Search.TopSearchMatcher.ScoreShortcut(query, s);
            if (score <= 0) continue;
            var icon = s.Kind switch { ShortcutKind.Url => "Icon.Globe", ShortcutKind.File => "Icon.File", ShortcutKind.Folder => "Icon.Folder", _ => "Icon.PowerShell" };
            var sub = Core.Search.TopSearchMatcher.ShortcutDetail(s) + (s.IsFavorite ? " - Favorite" : "");
            shortcutItems.Add((score, order++, new QuickConnectSuggestion(s.Name, s.Name, sub, icon, null, s)));
        }
        foreach (var h in LoadQuickConnectHistory())
        {
            if (string.IsNullOrWhiteSpace(h) || sessionNames.Contains(h)) continue;
            double score;
            if (query.Length == 0) score = 500;
            else
            {
                score = Core.Search.FuzzyMatcher.BestScore(query, (h, 3));
                if (score <= 0) continue;
            }
            historyItems.Add((score, order++, new QuickConnectSuggestion(h, h, "Recent host · click or press Enter to connect again", "Icon.Clock", null)));
        }
        if (query.Length == 0)
        {
            foreach (var x in sessionItems.Take(6)) QuickSuggestions.Add(x.Item);
            foreach (var x in shortcutItems.Take(4)) QuickSuggestions.Add(x.Item);
            foreach (var x in historyItems.Take(3)) QuickSuggestions.Add(x.Item);
        }
        else
        {
            foreach (var x in sessionItems.Concat(shortcutItems).Concat(historyItems).OrderByDescending(x => x.Score).ThenBy(x => x.Order).Take(12)) QuickSuggestions.Add(x.Item);
        }
    }

    /// <summary>Shows the dropdown for the current text (called when the quick-connect box gets focus).</summary>
    public void OpenQuickSuggestions()
    {
        if (!string.IsNullOrEmpty(QuickConnectError)) return;
        QuickSuggestionsOpen = true;
        RefreshQuickSuggestions();
    }

    /// <summary>Hides and forgets the current dropdown rows (after connecting, Esc or a suggestion click).</summary>
    public void CloseQuickSuggestions()
    {
        QuickSuggestionsOpen = false;
        QuickSuggestions.Clear();
    }

    /// <summary>Connects to a saved session picked from the dropdown, or runs a recent host entry through quick connect.</summary>
    public void AcceptQuickSuggestion(QuickConnectSuggestion suggestion)
    {
        CloseQuickSuggestions();
        if (suggestion.Shortcut is { } shortcut)
        {
            QuickConnectError = null;
            QuickConnectText = "";
            CloseQuickSuggestions();
            OpenShortcut(shortcut);
        }
        else if (suggestion.Session is { } saved)
        {
            QuickConnectError = null;
            QuickConnectText = "";
            CloseQuickSuggestions();
            Connect(Hub.Store.GetSession(saved.Id) ?? saved);
        }
        else
        {
            QuickConnectText = suggestion.Text;
            QuickConnectError = null;
            QuickConnectCore(save: false);
        }
    }

    /// <summary>
    /// Opens a saved link/shortcut from the top-bar search (or the Links and Shortcuts deck). URL shortcuts open in
    /// the built-in browser by default; files/folders open with their Windows shell handler and commands run in
    /// the PowerShell workspace. The password-free "last opened" metadata is updated.
    /// </summary>
    public void OpenShortcut(Shortcut shortcut, bool inAppForUrl = true)
    {
        var s = Hub.Store.GetShortcut(shortcut.Id) ?? shortcut;
        switch (s.Kind)
        {
            case ShortcutKind.Url:
                if (!Core.Shortcuts.ShortcutRules.TryNormalizeUrl(s.Target, out var uri))
                {
                    Notify.Warning("This shortcut has no valid web address", s.Target);
                    return;
                }
                if (inAppForUrl) OpenBrowserTab(uri.ToString());
                else TryOpenShortcutTarget(uri.ToString(), s.Name);
                break;
            case ShortcutKind.File:
            case ShortcutKind.Folder:
                if (File.Exists(s.Target) || Directory.Exists(s.Target)) TryOpenShortcutTarget(s.Target, s.Name);
                else { Notify.Warning("Shortcut target not found", s.Target); return; }
                break;
            case ShortcutKind.Command:
                OpenPowerShell(s.Target);
                break;
        }
        Hub.Store.MarkShortcutOpened(s.Id);
    }

    private void TryOpenShortcutTarget(string target, string name)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Notify.Error($"Could not open “{name}”", ex.Message);
        }
    }

    public static string ProtocolName(ConnectionProtocol p) => p switch { ConnectionProtocol.Rdp => "Remote Desktop", ConnectionProtocol.Sftp => "SFTP", _ => "SSH" };

    // =================================================================== commands

    private void RegisterCommands()
    {
        var c = Hub.Commands;
        c.Add("palette", "Command palette", "General", "Ctrl+K, Ctrl+Shift+P", () => PaletteRequested?.Invoke(this, EventArgs.Empty), palette: false);
        c.Add("quickconnect", "Quick connect", "General", "Ctrl+L", FocusQuickConnect);
        c.Add("search", "Search sessions", "General", "Ctrl+F", () => { ExplorerVisible = true; FocusSearchRequested?.Invoke(this, EventArgs.Empty); });
        c.Add("session.new", "New session", "Sessions", "Ctrl+N", () => NewSession(null));
        c.Add("session.newssh", "New SSH session", "Sessions", null, () => NewSession(ConnectionProtocol.Ssh));
        c.Add("session.newrdp", "New Remote Desktop session", "Sessions", null, () => NewSession(ConnectionProtocol.Rdp));
        c.Add("session.newsftp", "New file transfer session", "Sessions", null, () => NewSession(ConnectionProtocol.Sftp));
        c.Add("folder.new", "New folder", "Sessions", "Ctrl+Shift+N", () => Hub.Fire(NewFolderAsync));
        c.Add("session.connect", "Connect selected session", "Sessions", null, ConnectSelected, () => Explorer.SelectedSessions.Count > 0);
        c.Add("session.wake", "Wake PC and connect (Wake-on-LAN)", "Sessions", null, () => { if (Explorer.SelectedSessions.Count == 1) WakeAndConnect(Explorer.SelectedSessions[0]); }, () => Explorer.SelectedSessions.Count == 1);
        c.Add("session.edit", "Edit selected", "Sessions", null, EditSelected, () => Explorer.SelectedNode != null);
        c.Add("session.duplicate", "Duplicate selected session", "Sessions", null, DuplicateSelectedSession, () => Explorer.SelectedSessions.Count == 1);
        c.Add("session.delete", "Delete selected", "Sessions", null, () => Hub.Fire(DeleteSelectedAsync), () => Explorer.SelectedNode != null);
        c.Add("session.bulkedit", "Bulk edit selected sessions", "Sessions", null, () => Hub.Fire(BulkEditAsync), () => Explorer.SelectedSessions.Count > 1);
        c.Add("session.import", "Import sessions (SessionCTRL, RDP, OpenSSH, mRemoteNG, MobaXterm)…", "Sessions", null, () => Hub.Fire(ImportAsync));
        c.Add("session.import.putty", "Import sessions from PuTTY (registry)…", "Sessions", null, () => Hub.Fire(ImportPuttyAsync));
        c.Add("session.import.mobaxterm", "Import sessions from MobaXterm…", "Sessions", null, () => Hub.Fire(ImportMobaXtermAsync));
        c.Add("session.export", "Export sessions…", "Sessions", null, () => Hub.Fire(ExportAsync));
        c.Add("session.exportall", "Export all sessions & folders for another PC (with or without credentials)…", "Sessions", null, () => Hub.Fire(ExportAllAsync));
        c.Add("tab.close", "Close tab", "Tabs", "Ctrl+W, Ctrl+F4", () => { if (SelectedTab != null) Hub.Fire(() => CloseTabAsync(SelectedTab)); }, () => SelectedTab != null);
        c.Add("tab.reopen", "Reopen closed tab", "Tabs", "Ctrl+Shift+T", ReopenClosedTab, () => CanReopenClosedTab);
        c.Add("tab.pin", "Pin or unpin tab", "Tabs", null, () => { if (SelectedTab != null) TogglePinTab(SelectedTab); }, () => SelectedTab != null);
        c.Add("tab.next", "Next tab", "Tabs", "Ctrl+Tab, Ctrl+PageDown", () => CycleTab(1), () => Tabs.Count > 1);
        c.Add("tab.prev", "Previous tab", "Tabs", "Ctrl+Shift+Tab, Ctrl+PageUp", () => CycleTab(-1), () => Tabs.Count > 1);
        for (var i = 1; i <= 9; i++)
        {
            var n = i;
            c.Add($"tab.go{n}", $"Go to tab {n}", "Tabs", $"Ctrl+{n}", () => GoToTab(n), () => Tabs.Count >= (n == 9 ? 1 : n), palette: false);
        }
        c.Add("tab.duplicate", "Duplicate tab", "Tabs", "Ctrl+Shift+D", () => { if (SelectedTab != null) Duplicate(SelectedTab); }, () => SelectedTab is BrowserTabViewModel or { Session: not null, IsConnectionTab: true });
        c.Add("tab.reconnect", "Reconnect", "Tabs", "Ctrl+Shift+R", ReconnectSelected, () => SelectedTab is TerminalTabViewModel or RdpTabViewModel or FilesTabViewModel);
        c.Add("tab.detach", "Detach tab to its own window", "Tabs", null, () => { if (SelectedTab is { CanDetach: true } t) MoveToNewWindow(t); }, () => SelectedTab?.CanDetach == true);
        c.Add("tab.fullscreen", "Full screen session (this monitor)", "Tabs", "Shift+F11", () => { if (SelectedTab is { CanSessionFullScreen: true } t) ShowSessionFullScreen(t, null); }, () => SelectedTab?.CanSessionFullScreen == true);
        for (var i = 1; i <= 4; i++)
        {
            var n = i;
            c.Add($"tab.fullscreen.{n}", $"Full screen session on display {n}", "Tabs", null,
                () => { if (SelectedTab is { CanSessionFullScreen: true } t && Monitors.All().FirstOrDefault(m => m.Number == n) is { } m) ShowSessionFullScreen(t, m); },
                () => SelectedTab?.CanSessionFullScreen == true && Monitors.All().Any(m => m.Number == n) && Monitors.All().Count > 1);
        }
        c.Add("tab.fullscreen.all", "Full screen across all displays (extended)", "Tabs", null,
            () => { if (SelectedTab is { CanSessionFullScreen: true } t) ShowSessionFullScreenAllDisplays(t); },
            () => SelectedTab?.CanSessionFullScreen == true && Monitors.All().Count > 1);
        c.Add("tab.closeall", "Close all tabs", "Tabs", null, () => Hub.Fire(CloseAllAsync), () => Tabs.Count > 0);
        c.Add("terminal.splitright", "Split terminal right", "Terminal", "Alt+Shift+OemPlus", () => (SelectedTab as TerminalTabViewModel)?.Split(true), () => SelectedTab is TerminalTabViewModel);
        c.Add("terminal.splitdown", "Split terminal down", "Terminal", "Alt+Shift+OemMinus", () => (SelectedTab as TerminalTabViewModel)?.Split(false), () => SelectedTab is TerminalTabViewModel);
        c.Add("terminal.closepane", "Close terminal pane", "Terminal", null, () => (SelectedTab as TerminalTabViewModel)?.ClosePaneCommand.Execute(null), () => SelectedTab is TerminalTabViewModel);
        c.Add("terminal.saveoutput", "Save terminal output to a file…", "Terminal", "Ctrl+Shift+S", () => ActiveTerminal()?.SaveOutputCommand.Execute(null), () => ActiveTerminal() != null);
        c.Add("terminal.zoom.in", "Terminal: increase font size (zoom in)", "Terminal", "Ctrl+OemPlus", () => ActiveTerminal()?.ZoomInCommand.Execute(null), () => ActiveTerminal() != null);
        c.Add("terminal.zoom.out", "Terminal: decrease font size (zoom out)", "Terminal", "Ctrl+OemMinus", () => ActiveTerminal()?.ZoomOutCommand.Execute(null), () => ActiveTerminal() != null);
        c.Add("terminal.zoom.reset", "Terminal: reset font size to 100%", "Terminal", "Ctrl+D0", () => ActiveTerminal()?.ZoomResetCommand.Execute(null), () => ActiveTerminal() != null);
        c.Add("terminal.clearscrollback", "Terminal: clear scrollback buffer", "Terminal", null, () => ActiveTerminal()?.ClearScrollbackCommand.Execute(null), () => ActiveTerminal() != null);
        c.Add("terminal.files", "Open file browser for this session", "Terminal", null, () => { if (SelectedTab?.Session is { } s) OpenFiles(s); }, () => SelectedTab is TerminalTabViewModel);
        c.Add("terminal.broadcast", "Broadcast input to sessions…", "Terminal", "Ctrl+Shift+B", Broadcast.Toggle, () => Tabs.OfType<TerminalTabViewModel>().Count() > 1 || Broadcast.IsActive);
        c.Add("view.explorer", "Toggle session explorer", "View", "Ctrl+Shift+E", () => ExplorerVisible = !ExplorerVisible);
        c.Add("view.panel", "Toggle bottom panel", "View", "Ctrl+J", () => BottomPanelOpen = !BottomPanelOpen);
        c.Add("view.details", "Toggle details panel", "View", "Ctrl+Shift+I", () => DetailsOpen = !DetailsOpen);
        c.Add("view.transfers", "Show transfers", "View", null, ShowTransfers);
        c.Add("view.tunnels", "Show tunnels", "View", null, () => ShowPanel(1));
        c.Add("view.activity", "Show activity and logs", "View", null, () => ShowPanel(2));
        c.Add("view.theme.light", "Theme: Light", "View", null, () => Hub.Settings.Update(s => s.Theme = ThemeMode.Light), () => Hub.Settings.Current.Theme != ThemeMode.Light);
        c.Add("view.theme.dark", "Theme: Dark", "View", null, () => Hub.Settings.Update(s => s.Theme = ThemeMode.Dark), () => Hub.Settings.Current.Theme != ThemeMode.Dark);
        c.Add("view.theme.system", "Theme: Follow Windows", "View", null, () => Hub.Settings.Update(s => s.Theme = ThemeMode.System), () => Hub.Settings.Current.Theme != ThemeMode.System);
        foreach (var scheme in Enum.GetValues<AppColorScheme>())
        {
            var sc = scheme;
            c.Add($"view.scheme.{sc}", $"Color scheme: {AppSettingRow.Label(sc)}", "View", null,
                () => Hub.Settings.Update(s => s.ColorScheme = sc), () => Hub.Settings.Current.ColorScheme != sc);
        }
        c.Add("view.fullscreen", "Full screen", "View", "F11", ToggleFullScreen);
        c.Add("open.start", "Start page", "Open", null, OpenStartTab);
        c.Add("ui.simple", "Switch to Simple UI", "View", null, SwitchToSimpleUi, () => IsAdvancedUi);
        c.Add("ui.advanced", "Switch to Advanced UI", "View", null, SwitchToAdvancedUi, () => IsSimpleUi);
        c.Add("open.settings", "Settings", "Open", "Ctrl+OemComma", () => OpenSettings(null));
        c.Add("open.vault", "Vault: credentials, keys and known hosts", "Open", null, () => OpenVault("credentials", null));
        c.Add("open.keys", "SSH keys", "Open", null, () => OpenVault("keys", null));
        c.Add("open.hosts", "Known hosts", "Open", null, () => OpenVault("hosts", null));
        c.Add("open.tftp", "TFTP server & client (serve a folder, GET/PUT files)", "Open", null, OpenTftp);
        c.Add("tftp.toggle", "TFTP server: start or stop", "Tools", null, () => Hub.Fire(ToggleTftpAsync));
        c.Add("open.smbcopy", "SMB copy & sync (SHA-256 verify, retry, mirror)", "Open", null, OpenSmbCopy);
        c.Add("open.snippets", "Snippets", "Open", null, () => OpenSingleton(() => new SnippetsViewModel(this, Hub)));
        c.Add("open.powershell", "PowerShell sessions", "Open", null, () => OpenPowerShell());
        c.Add("powershell.new", "New PowerShell session", "Tools", null, () => OpenPowerShell(null, newSession: true));
        c.Add("open.services", "Services (this PC or a remote PC)", "Open", null, () => OpenServices());
        c.Add("open.aduserstatus", "AD-UserStatus: Active Directory account inspector (lockout, password, sessions)", "Open", null, () => OpenAdUserStatus());
        c.Add("open.ping", "Ping monitor: continuous ping to multiple hosts", "Open", null, () => OpenPing());
        c.Add("open.nettools", "Network tools: ping, traceroute, TCP port check, DNS lookup and Wake-on-LAN", "Open", null, () => OpenNetworkTools());
        c.Add("open.shortcuts", "Links and Shortcuts", "Open", null, () => OpenShortcuts());
        c.Add("open.browser", "Browser (built-in Chromium, with saved SessionCTRL logins)", "Open", null, () => OpenBrowserTab());
        c.Add("open.editor", "Text editor: code, text and config files (syntax highlighting, Hebrew/RTL)", "Open", null, () => OpenTextEditor());
        c.Add("editor.new", "Text editor: new file", "Text editor", "Ctrl+Alt+N", () => NewTextFile());
        c.Add("editor.open", "Text editor: open local file…", "Text editor", "Ctrl+O", () => Hub.Fire(OpenFileInEditorAsync));
        c.Add("editor.save", "Text editor: save the active file", "Text editor", null, () => { if (SelectedTab is TextEditorViewModel ed) Hub.Fire(ed.SaveActiveAsync); }, () => SelectedTab is TextEditorViewModel { HasSelection: true });
        c.Add("browser.newtab", "New browser tab", "Browser", "Ctrl+Alt+T", () => OpenBrowserTab());
        c.Add("browser.filllogin", "Fill saved login on the current browser page", "Browser", null,
            () => { if (SelectedTab is BrowserTabViewModel { CanFillCredentials: true } b && b.MatchingCredentials.FirstOrDefault() is { } first) b.FillCredentialCommand.Execute(first); },
            () => SelectedTab is BrowserTabViewModel { CanFillCredentials: true }, "Fills the first matching saved login into the page's top-level form. Nothing is submitted automatically.");
        c.Add("browser.external", "Open current browser page in the default browser", "Browser", null,
            () => { if (SelectedTab is BrowserTabViewModel b) b.OpenExternalCommand.Execute(null); },
            () => SelectedTab is BrowserTabViewModel { CanOpenExternal: true });
        c.Add("open.logs", "Application logs (errors, warnings, remote Windows transports)", "Open", null, () => OpenLogs());
        c.Add("open.usb", "USB bootable media (Rufus-style): create bootable USB from ISO/DD image or format a USB drive", "Open", null, () => OpenUsbBootable());
        c.Add("open.archive", "Archive manager: create, open, extract, split and test archives (ZIP, 7z, RAR, TAR, GZ)", "Open", null, () => OpenArchiveManager());
        c.Add("archive.open", "Archive manager: open an archive…", "Archives", null, () => Hub.Fire(OpenArchiveFromDialogAsync));
        c.Add("archive.new", "Archive manager: new archive…", "Archives", null, () => { var tab = OpenArchiveManager(); tab.NewArchiveCommand.Execute(null); });
        c.Add("archive.test", "Archive manager: test the open archive", "Archives", null, () => OpenArchiveManager().TestArchiveCommand.Execute(null), () => SelectedTab is ArchiveManagerViewModel { HasArchive: true });
        c.Add("files.sync", "Folder sync / mirror jobs…", "Files", null, () => OpenFolderSync(SelectedTab?.Session, SelectedTab is FilesTabViewModel f ? f.LocalPath : null, SelectedTab is FilesTabViewModel fb ? fb.RemotePath : null));
        c.Add("shortcuts.new", "New link or shortcut", "Links and Shortcuts", null, () => OpenShortcuts().NewCommand.Execute(null));
        c.Add("app.lock", "Lock SessionCTRL", "General", "Ctrl+Shift+L", Lock);
        c.Add("app.exit", "Exit SessionCTRL", "General", null, RequestExit);
    }

    [RelayCommand]
    private void Lock() => Hub.Fire(async () =>
    {
        // Locking without a way to unlock would strand the user, so require Windows Hello first.
        var (ok, message) = await AppLockService.GetAvailabilityAsync();
        if (!ok) { Notify.Warning("SessionCTRL can't be locked", message); return; }
        Hub.Lock.LockNow();
    });
    [RelayCommand] private void ShowPalette() => PaletteRequested?.Invoke(this, EventArgs.Empty);
    [RelayCommand] private void ToggleExplorer() => ExplorerVisible = !ExplorerVisible;
    [RelayCommand] private void ToggleDetails() => DetailsOpen = !DetailsOpen;
    [RelayCommand] private void ToggleBottomPanel() => BottomPanelOpen = !BottomPanelOpen;
    [RelayCommand] private void OpenSimpleHome() { if (IsSimpleUi) SelectedTab = null; }
    [RelayCommand] private void UseAdvancedUi() => SwitchToAdvancedUi();
    [RelayCommand] private void UseSimpleUi() => SwitchToSimpleUi();

    /// <summary>Switches the whole window to the calm Simple UI. Open tabs stay open and are reachable from the tab strip.</summary>
    public void SwitchToSimpleUi() => SetUiMode(InterfaceMode.Simple);
    /// <summary>Switches the whole window to the complete Advanced UI.</summary>
    public void SwitchToAdvancedUi() => SetUiMode(InterfaceMode.Advanced);

    private void SetUiMode(InterfaceMode mode)
    {
        if (Hub.Settings.Current.UiMode != mode)
            Hub.Settings.Update(s => s.UiMode = mode);
        SyncUiMode();
    }

    /// <summary>Keeps the shell, layout and persisted setting in sync without recreating tabs or touching the user's data.</summary>
    private void SyncUiMode()
    {
        var mode = Hub.Settings.Current.UiMode;
        if (UiMode == mode) return;
        var previous = UiMode;
        UiMode = mode;
        OnPropertyChanged(nameof(IsSimpleUi));
        OnPropertyChanged(nameof(IsAdvancedUi));
        OnPropertyChanged(nameof(ShowSimpleHome));
        OnPropertyChanged(nameof(ShowAdvancedEmpty));
        OnPropertyChanged(nameof(ShowDetailsPanel));
        OnPropertyChanged(nameof(ShowBottomPanel));
        if (mode == InterfaceMode.Simple)
        {
            // Land on the calm Simple Home; everything stays open behind the scenes in the tab strip.
            if (previous == InterfaceMode.Advanced) SelectedTab = null;
        }
        else if (SelectedTab == null)
        {
            if (Tabs.Count == 0) OpenSingleton(() => new WelcomeViewModel(this, Hub));
            else SelectedTab = _lastSelectedTab != null && Tabs.Contains(_lastSelectedTab) ? _lastSelectedTab : Tabs[0];
        }
    }
    [RelayCommand] private void ShowPanel(int index) { BottomTab = index; BottomPanelOpen = true; if (index == 2) Activity.Reload(); else if (index == 1) Tunnels.Refresh(); }
    [RelayCommand] private void OpenSettingsTab() => OpenSettings(null);
    [RelayCommand] private void OpenVaultTab() => OpenVault("credentials", null);
    [RelayCommand] public void OpenTftp() => OpenSingleton(() => new TftpViewModel(Hub));
    [RelayCommand] public void OpenSmbCopy() => OpenSingleton(() => new SmbCopyViewModel(Hub));
    public UsbBootableViewModel OpenUsbBootable() => OpenSingleton(() => new UsbBootableViewModel(Hub));
    /// <summary>Opens (or focuses) the application log viewer tab.</summary>
    public LogsViewModel OpenLogs() => OpenSingleton(() => new LogsViewModel(Hub));

    /// <summary>Opens (or focuses) the Archive Manager tab (ZIP, 7z, RAR, TAR, GZ, split volumes, File Explorer integration).</summary>
    public ArchiveManagerViewModel OpenArchiveManager() => OpenSingleton(() => new ArchiveManagerViewModel(this, Hub));

    [RelayCommand] private void OpenArchiveManagerTab() => OpenArchiveManager();

    private async Task OpenArchiveFromDialogAsync()
    {
        var files = FilePicker.Open("Open archive", ArchiveFormats.OpenFilter, multi: false);
        if (files.Length == 0) return;
        await OpenArchiveManager().LoadArchiveAsync(files[0]);
    }

    private readonly List<string> _pendingArchiveCreateSources = new();
    private System.Windows.Threading.DispatcherTimer? _archiveCreateTimer;
    private readonly List<string> _pendingArchiveAddToSources = new();
    private System.Windows.Threading.DispatcherTimer? _archiveAddToTimer;

    /// <summary>
    /// Runs an archive action requested from the command line or the File Explorer context menu. Create requests
    /// arriving in quick succession (Explorer starts one process per selected item) are merged into one Create dialog.
    /// </summary>
    public void HandleArchiveCommand(ArchiveCommandRequest request)
    {
        Hub.OnUi(() => Hub.Fire(async () =>
        {
            var tab = OpenArchiveManager();
            switch (request.Kind)
            {
                case ArchiveCommandKind.Create:
                    foreach (var s in request.SourcePaths)
                        if (!_pendingArchiveCreateSources.Contains(s, StringComparer.OrdinalIgnoreCase))
                            _pendingArchiveCreateSources.Add(s);
                    if (_archiveCreateTimer == null)
                    {
                        _archiveCreateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
                        _archiveCreateTimer.Tick += (_, _) =>
                        {
                            _archiveCreateTimer!.Stop();
                            var sources = _pendingArchiveCreateSources.ToList();
                            _pendingArchiveCreateSources.Clear();
                            if (sources.Count > 0) OpenArchiveManager().OpenCreateDialog(sources);
                        };
                    }
                    _archiveCreateTimer.Stop();
                    _archiveCreateTimer.Start();
                    break;
                case ArchiveCommandKind.AddToArchive:
                    // Same coalescing as Create: selecting several archives fires one launch each; after the short
                    // quiet window the selected archive files open one "Add to another archive" dialog together.
                    foreach (var s in request.SourcePaths)
                        if (!_pendingArchiveAddToSources.Contains(s, StringComparer.OrdinalIgnoreCase))
                            _pendingArchiveAddToSources.Add(s);
                    if (_archiveAddToTimer == null)
                    {
                        _archiveAddToTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
                        _archiveAddToTimer.Tick += (_, _) =>
                        {
                            _archiveAddToTimer!.Stop();
                            var sources = _pendingArchiveAddToSources.ToList();
                            _pendingArchiveAddToSources.Clear();
                            if (sources.Count > 0) _ = OpenArchiveManager().OpenAddToAnotherArchiveDialogAsync(sources);
                        };
                    }
                    _archiveAddToTimer.Stop();
                    _archiveAddToTimer.Start();
                    break;
                case ArchiveCommandKind.Open:
                    await tab.LoadArchiveAsync(request.ArchivePath);
                    break;
                case ArchiveCommandKind.ExtractPrompt:
                    await tab.LoadArchiveAsync(request.ArchivePath);
                    if (tab.HasArchive) tab.ExtractAllCommand.Execute(null);
                    break;
                case ArchiveCommandKind.ExtractHere:
                    await tab.QuickExtractFromPathAsync(request.ArchivePath, intoFolder: false);
                    break;
                case ArchiveCommandKind.ExtractToFolder:
                    await tab.QuickExtractFromPathAsync(request.ArchivePath, intoFolder: true);
                    break;
            }
        }, "Archive command failed"));
    }

    private async Task ToggleTftpAsync()
    {
        if (Hub.Tftp.IsRunning) { await Hub.Tftp.StopAsync(); Notify.Info("TFTP server stopped"); return; }
        try { await Hub.Tftp.StartAsync(); Notify.Success("TFTP server is running", Hub.Tftp.StatusText, "Open", OpenTftp); }
        catch (SessionCTRL.Infrastructure.Tftp.TftpStartException ex) { Notify.Error("TFTP server did not start", ex.Message, "Open TFTP server", OpenTftp); }
    }

    [RelayCommand] private void OpenSnippetsTab() => OpenSingleton(() => new SnippetsViewModel(this, Hub));
    [RelayCommand] private void OpenPowerShellTab() => OpenPowerShell();
    [RelayCommand] private void OpenServicesTab() => OpenServices();
    [RelayCommand] private void OpenAdUserStatusTab() => OpenAdUserStatus();
    [RelayCommand] public void OpenPingTab() => OpenPing();
    [RelayCommand] public void OpenNetworkToolsTab() => OpenNetworkTools();
    public NetworkToolsViewModel OpenNetworkTools() => OpenSingleton(() => new NetworkToolsViewModel(Hub));
    [RelayCommand] private void OpenFolderSyncTool() => OpenFolderSync(SelectedTab?.Session);
    [RelayCommand] private void OpenShortcutsTab() => OpenShortcuts();
    [RelayCommand] private void OpenLogsTab() => OpenLogs();

    /// <summary>Opens (or focuses) the PowerShell section, optionally starting a new session and running a command.</summary>
    public PowerShellViewModel OpenPowerShell(string? command = null, bool newSession = false)
    {
        var tab = Tabs.OfType<PowerShellViewModel>().FirstOrDefault();
        if (tab == null)
        {
            tab = new PowerShellViewModel(this, Hub);
            AddTab(tab);
        }
        else SelectedTab = tab;
        if (newSession || !string.IsNullOrWhiteSpace(command)) tab.NewSession(initialCommand: command);
        return tab;
    }

    /// <summary>
    /// Opens a PowerShell tab connected to a saved Windows computer over WinRM (elevated uses the saved credential,
    /// non-elevated uses the current Windows user). The tab/header show that it is a remote session and its name.
    /// </summary>
    public PowerShellSessionViewModel? OpenRemotePowerShell(Session session, bool elevated)
    {
        var tab = Tabs.OfType<PowerShellViewModel>().FirstOrDefault();
        if (tab == null)
        {
            tab = new PowerShellViewModel(this, Hub, createInitialSession: false);
            AddTab(tab);
        }
        else SelectedTab = tab;
        var created = tab.NewRemoteSession(session, elevated);
        if (created == null && tab.Sessions.Count == 0) tab.NewSession();
        return created;
    }

    public ServicesViewModel OpenServices(Session? target = null)
    {
        var tab = OpenSingleton(() => new ServicesViewModel(Hub));
        if (target != null) tab.SelectSession(target);
        return tab;
    }

    /// <summary>Opens (or focuses) the integrated AD-UserStatus feature (Active Directory account inspector).</summary>
    public AdUserStatusViewModel OpenAdUserStatus() => OpenSingleton(() => new AdUserStatusViewModel(Hub));

    /// <summary>Opens (or focuses) the Ping monitor tab; optionally starts monitoring <paramref name="host"/> right away.</summary>
    public PingViewModel OpenPing(string? host = null)
    {
        var tab = OpenSingleton(() => new PingViewModel(this, Hub));
        if (!string.IsNullOrWhiteSpace(host)) tab.AddHosts(host, reportErrors: false);
        return tab;
    }

    public ShortcutsViewModel OpenShortcuts() => OpenSingleton(() => new ShortcutsViewModel(this, Hub));

    /// <summary>
    /// Opens the built-in Chromium browser as a new SessionCTRL tab (inserted next to the selected tab).
    /// With no URL a blank new tab opens and the address bar receives focus.
    /// </summary>
    public BrowserTabViewModel OpenBrowserTab(string? url = null, bool activate = true)
    {
        var tab = new BrowserTabViewModel(this, Hub, url);
        tab.PageChanged += OnBrowserPageChanged;
        var at = SelectedTab != null ? Tabs.IndexOf(SelectedTab) + 1 : Tabs.Count;
        at = Math.Max(at, PinnedPrefixCount());
        Tabs.Insert(Math.Clamp(at, 0, Tabs.Count), tab);
        if (activate) SelectedTab = tab;
        SaveWorkspace();
        return tab;
    }

    private void OnBrowserPageChanged(object? sender, EventArgs e) => SaveWorkspace();

    [RelayCommand] private void OpenStartTab() => OpenSingleton(() => new WelcomeViewModel(this, Hub));
    [RelayCommand] private void Import() => Hub.Fire(ImportAsync);
    [RelayCommand] private void ImportPutty() => Hub.Fire(ImportPuttyAsync);
    [RelayCommand] private void ImportMobaXterm() => Hub.Fire(ImportMobaXtermAsync);
    [RelayCommand] private void Export() => Hub.Fire(ExportAsync);
    [RelayCommand] private void ExportAll() => Hub.Fire(ExportAllAsync);
    [RelayCommand] private void NewSessionOf(ConnectionProtocol? protocol) => NewSession(protocol);
    [RelayCommand] private void NewFolder() => Hub.Fire(NewFolderAsync);
    [RelayCommand] private void ToggleBroadcast() => Broadcast.Toggle();
    [RelayCommand] private void SelectTab(TabViewModel? tab) { if (tab != null) SelectedTab = tab; }
    [RelayCommand] private void CloseTab(TabViewModel? tab) { if (tab != null) Hub.Fire(() => CloseTabAsync(tab)); }
    [RelayCommand] private void CloseOtherTabs(TabViewModel? tab) => Hub.Fire(async () => { foreach (var t in Tabs.Where(t => t != tab).ToList()) if (!await CloseTabAsync(t)) break; });
    [RelayCommand] private void RunSnippet(Snippet? s) { if (s != null) Hub.Fire(() => RunSnippetAsync(s), "Snippet failed"); }
    [RelayCommand] private void NewFromTemplate(Session? template) { if (template != null) NewSession(null, template); }
    [RelayCommand] private void ShowNotification(Toast? t) { if (t?.Action != null) { t.Action(); Notify.DismissCommand.Execute(t); } }

    public void FocusQuickConnect() => FocusQuickConnectRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Set by the window: the tab of the detached window that has focus, if any.</summary>
    public Func<TabViewModel?>? ActiveDetachedTab { get; set; }

    /// <summary>The tab currently shown in a session full screen window, if any.</summary>
    public TabViewModel? SessionFullScreenTab => DetachedTabs.FirstOrDefault(t => t.IsSessionFullScreen);

    /// <summary>
    /// F11: leaves a session full screen if one is showing; a remote desktop goes full screen at the monitor's
    /// resolution; anything else toggles the main window's full screen.
    /// </summary>
    private void ToggleFullScreen()
    {
        if (SessionFullScreenTab is { } fs) { ExitSessionFullScreen(fs); return; }
        if (ActiveDetachedTab?.Invoke() is { } detached) { ShowSessionFullScreen(detached, null); return; }
        if (!IsFullScreen && SelectedTab is RdpTabViewModel rdp) { ShowSessionFullScreen(rdp, null); return; }
        SetFullScreen(!IsFullScreen);
    }

    /// <summary>Shows a session alone, borderless, covering one monitor (null: the monitor that shows it now).</summary>
    public void ShowSessionFullScreen(TabViewModel tab, MonitorInfo? monitor)
    {
        if (!tab.CanSessionFullScreen) return;
        if (IsFullScreen) SetFullScreen(false);
        SessionFullScreenRequested?.Invoke(this, new SessionFullScreenRequest(tab, monitor ?? new MonitorInfo(0, "", default, false, 1), monitor == null));
    }

    /// <summary>
    /// Shows an RDP (or other session) tab as one wide desktop spanning every connected display, extended style.
    /// Only available when two or more displays are connected.
    /// </summary>
    public void ShowSessionFullScreenAllDisplays(TabViewModel tab)
    {
        if (!tab.CanSessionFullScreen || FullScreenArea.AllDisplays() == null) return;
        if (IsFullScreen) SetFullScreen(false);
        SessionFullScreenRequested?.Invoke(this, new SessionFullScreenRequest(tab, null, false, AllDisplays: true));
    }

    public void ExitSessionFullScreen(TabViewModel tab) => SessionFullScreenRequested?.Invoke(this, new SessionFullScreenRequest(tab, null, false));

    public void SetFullScreen(bool on)
    {
        IsFullScreen = on;
        FullScreenRequested?.Invoke(this, on);
    }

    /// <summary>The terminal the user is working in: a focused detached window's, else the selected tab.</summary>
    private TerminalTabViewModel? ActiveTerminal() => ActiveDetachedTab?.Invoke() as TerminalTabViewModel ?? SelectedTab as TerminalTabViewModel;

    private void CycleTab(int delta)
    {
        if (Tabs.Count == 0) return;
        var i = SelectedTab == null ? 0 : Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(i + delta + Tabs.Count) % Tabs.Count];
    }

    private void GoToTab(int n)
    {
        if (Tabs.Count == 0) return;
        SelectedTab = n == 9 ? Tabs[^1] : Tabs[Math.Min(n, Tabs.Count) - 1];
    }

    // =================================================================== quick connect

    [RelayCommand]
    private void QuickConnect() => QuickConnectCore(save: false);

    [RelayCommand]
    private void QuickConnectAndSave() => QuickConnectCore(save: true);

    private void QuickConnectCore(bool save)
    {
        var text = QuickConnectText.Trim();
        if (text.Length == 0) { QuickConnectError = "Type a host, e.g. admin@server:2222 or rdp://desktop01."; return; }

        // A saved session or link/shortcut name wins over parsing.
        var byName = Hub.Store.Sessions.FirstOrDefault(s => string.Equals(s.Name, text, StringComparison.CurrentCultureIgnoreCase));
        if (byName != null && !save)
        {
            QuickConnectText = "";
            CloseQuickSuggestions();
            Connect(byName);
            return;
        }
        var byShortcut = Hub.Store.Shortcuts.FirstOrDefault(s => string.Equals(s.Name, text, StringComparison.CurrentCultureIgnoreCase));
        if (byShortcut != null && !save)
        {
            QuickConnectText = "";
            CloseQuickSuggestions();
            OpenShortcut(byShortcut);
            return;
        }

        var r = QuickConnectParser.Parse(text, Hub.Settings.Current.DefaultProtocol);
        if (r.Target == null) { QuickConnectError = r.Error; return; }
        var session = r.Target.ToSession();
        var issues = Core.SessionValidator.Validate(session);
        if (issues.Count > 0) { QuickConnectError = issues[0].Message; return; }

        // Reuse an existing saved session for the same endpoint instead of duplicating it.
        var existing = Hub.Store.Sessions.FirstOrDefault(s => s.Protocol == session.Protocol && string.Equals(s.Host, session.Host, StringComparison.OrdinalIgnoreCase)
            && s.EffectivePort == session.EffectivePort && (session.Settings.Username == null || string.Equals(Hub.Settings.Resolve(s).Username, session.Settings.Username, StringComparison.Ordinal)));
        if (existing != null && save)
        {
            Notify.Info("Already saved", $"“{existing.Name}” connects to the same address.");
            session = existing;
        }
        else if (save)
        {
            session.FolderId = Explorer.SelectedFolderId;
            Hub.Store.SaveSession(session);
            Hub.Audit.Record(AuditKind.SessionChanged, $"Saved quick-connect session {session.Name}", session);
            Explorer.RevealSession(session.Id);
        }
        else if (existing != null) session = existing;

        RememberQuickConnect(text);
        QuickConnectText = "";
        CloseQuickSuggestions();
        Connect(session, adHoc: existing == null && !save);
    }

    // =================================================================== sessions

    public void Connect(Session session, bool forceTerminal = false, bool adHoc = false)
    {
        if (session.IsTemplate) { NewSession(null, session); return; }
        TabViewModel tab = session.Protocol switch
        {
            ConnectionProtocol.Rdp => new RdpTabViewModel(this, Hub, session),
            ConnectionProtocol.Sftp when !forceTerminal => new FilesTabViewModel(this, Hub, session),
            _ => new TerminalTabViewModel(this, Hub, session),
        };
        AddTab(tab);
        StartTab(tab);
        if (adHoc) Notify.Info("Not saved", $"{session.Name} is a one-time connection.", "Save session", () =>
        {
            if (Hub.Store.GetSession(session.Id) != null) return;
            Hub.Store.SaveSession(session);
            Explorer.RevealSession(session.Id);
        });
    }

    private void StartTab(TabViewModel tab)
    {
        switch (tab)
        {
            case TerminalTabViewModel t: Hub.Fire(t.ConnectAsync, "Connection failed"); break;
            case RdpTabViewModel r: Hub.Fire(r.ConnectAsync, "Remote Desktop failed"); break;
            case FilesTabViewModel f: Hub.Fire(f.ConnectAsync, "File browser failed"); break;
        }
    }

    public void ConnectSelected()
    {
        foreach (var s in Explorer.SelectedSessions.Take(10)) Connect(s);
    }

    /// <summary>
    /// Sends a Wake-on-LAN magic packet for the session's PC, waits (up to two minutes) for its port to start
    /// answering and then connects. Works for any session type (RDP, SFTP, SSH).
    /// </summary>
    public void WakeAndConnect(Session session) => Hub.Fire(async () =>
    {
        var stored = Hub.Store.GetSession(session.Id) ?? session;
        if (!Core.Networking.WakeOnLan.TryParseMac(stored.MacAddress, out var macBytes))
        {
            Notify.Warning("No MAC address for Wake PC", $"Add a Wake-on-LAN MAC address to “{stored.Name}” in Edit session, then try again.", "Edit session", () => EditSession(stored.Id));
            return;
        }
        var mac = Core.Networking.WakeOnLan.FormatMac(macBytes);
        int sent;
        try { sent = await Hub.WakeOnLan.SendAsync(mac); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or FormatException)
        {
            Notify.Error("Wake-on-LAN failed", ex.Message);
            return;
        }
        if (sent == 0)
        {
            Notify.Warning("Wake-on-LAN packet not sent", "Windows did not accept the magic packet send. Check that a network adapter is connected and try again.");
            return;
        }
        Hub.Audit.Record(AuditKind.WakeOnLan, $"Sent Wake-on-LAN magic packet to {mac} for {stored.Name}", stored);
        Hub.Log.Info("wol", $"{stored.Name}: magic packet for {mac} sent to {sent} broadcast endpoint(s); waiting for {stored.Host}:{stored.EffectivePort}");
        Notify.Info("Wake PC", $"Magic packet sent to {mac}. Waiting for {stored.Host} to come online (up to 2 minutes)…");
        if (!await WaitForHostAsync(stored.Host, stored.EffectivePort, TimeSpan.FromMinutes(2)))
        {
            Notify.Warning("PC did not come online", $"{stored.Host}:{stored.EffectivePort} did not answer within 2 minutes after the magic packet. Check the MAC address, that Wake-on-LAN is enabled in the PC's BIOS and network adapter, and that both PCs are on the same network.");
            Hub.Audit.Record(AuditKind.WakeOnLan, $"Wake-on-LAN timed out waiting for {stored.Host}:{stored.EffectivePort}", stored);
            return;
        }
        Hub.Log.Info("wol", $"{stored.Name}: {stored.Host}:{stored.EffectivePort} answered after Wake-on-LAN; connecting");
        Connect(stored);
    }, "Wake PC failed");

    private static async Task<bool> WaitForHostAsync(string host, int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
                if (tcp.Connected) return true;
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or ObjectDisposedException) { }
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    /// <summary>Double-click / Enter on an explorer session.</summary>
    public void ActivateSession(Session session)
    {
        switch (Hub.Settings.Current.DoubleClick)
        {
            case DoubleClickAction.Edit: EditSession(session.Id); break;
            case DoubleClickAction.OpenFiles when session.Protocol != ConnectionProtocol.Rdp: OpenFiles(session); break;
            default: Connect(session); break;
        }
    }

    public void OpenFiles(Session session)
    {
        if (session.Protocol == ConnectionProtocol.Rdp)
        {
            Notify.Info("Not available for Remote Desktop", "Turn on drive redirection in the session settings to share files with the remote computer.");
            return;
        }
        var latest = Hub.Store.GetSession(session.Id) ?? session;
        var tab = new FilesTabViewModel(this, Hub, latest);
        AddTab(tab);
        StartTab(tab);
    }

    /// <summary>Opens a remote file in the built-in text editor tab (the workspace reuses one editor tab and one document per file).</summary>
    public TextEditorViewModel OpenRemoteEditor(Session session, string remotePath)
    {
        var latest = Hub.Store.GetSession(session.Id) ?? session;
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        Hub.Fire(() => tab.OpenRemoteAsync(latest, remotePath));
        return tab;
    }

    /// <summary>Opens (or focuses) the Text editor workspace tab; with no open files it starts a new empty file.</summary>
    public TextEditorViewModel OpenTextEditor()
    {
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        if (!tab.HasDocuments) tab.NewDocument();
        return tab;
    }

    /// <summary>Opens (or focuses) the Text editor and adds a new empty file.</summary>
    public TextEditorViewModel NewTextFile()
    {
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        tab.NewDocument();
        return tab;
    }

    /// <summary>Opens one local file in the Text editor workspace tab (used by File Explorer command lines and Open with).</summary>
    public TextEditorViewModel OpenInTextEditor(string localPath)
    {
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        Hub.Fire(() => tab.OpenLocalAsync(localPath));
        return tab;
    }

    /// <summary>Opens local files in the Text editor workspace tab (drag and drop, command line, shortcuts).</summary>
    public TextEditorViewModel OpenInTextEditor(IEnumerable<string> localPaths)
    {
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        var list = localPaths.ToList();
        Hub.Fire(async () => { foreach (var path in list) await tab.OpenLocalAsync(path); });
        return tab;
    }

    private async Task OpenFileInEditorAsync()
    {
        var files = FilePicker.Open("Open text file", TextEditorViewModel.OpenFilter, multi: true);
        if (files.Length == 0) return;
        var tab = OpenSingleton(() => new TextEditorViewModel(this, Hub));
        foreach (var f in files) await tab.OpenLocalAsync(f);
    }

    /// <summary>Opens existing file paths passed on the command line (for example Windows "Open with" or a shortcut) in the Text editor.</summary>
    public void OpenCommandLineFiles(string[] args)
    {
        var files = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--data-dir") { i++; continue; }
            if (a.StartsWith("-", StringComparison.Ordinal)) continue;
            if (File.Exists(a)) files.Add(a);
        }
        if (files.Count > 0) OpenInTextEditor(files);
    }

    private Window? _syncWindow;

    /// <summary>Opens the folder sync / mirror jobs window. Works from the home screen too: the session is picked in the window when none is given.</summary>
    public void OpenFolderSync(Session? session = null, string? localFolder = null, string? remoteFolder = null)
    {
        if (_syncWindow is { IsLoaded: true }) { _syncWindow.Activate(); return; }
        var source = session ?? SelectedTab?.Session;
        var latest = (source != null ? Hub.Store.GetSession(source.Id) ?? source : null)
            ?? Hub.Store.Sessions.OrderByDescending(s => s.LastConnectedUtc ?? DateTimeOffset.MinValue).FirstOrDefault();
        if (localFolder == null && SelectedTab is FilesTabViewModel f) localFolder = f.LocalPath;
        if (remoteFolder == null && SelectedTab is FilesTabViewModel fb) remoteFolder = fb.RemotePath;
        var vm = new SyncViewModel(Hub, latest, localFolder, remoteFolder);
        var owner = Application.Current?.MainWindow is { IsLoaded: true } mw ? mw : null;
        var win = new SyncWindow { DataContext = vm, Owner = owner };
        vm.CloseRequested += (_, _) => win.Close();
        win.Closed += (_, _) => { if (ReferenceEquals(_syncWindow, win)) _syncWindow = null; };
        _syncWindow = win;
        win.Show();
    }

    public void NewSession(ConnectionProtocol? protocol, Session? template = null)
    {
        Session s;
        if (template != null)
        {
            s = template.Duplicate(template.Name.Replace(" template", "", StringComparison.OrdinalIgnoreCase));
            s.Name = "";
        }
        else
        {
            s = new Session { Protocol = protocol ?? Hub.Settings.Current.DefaultProtocol };
        }
        s.FolderId = Explorer.SelectedFolderId ?? s.FolderId;
        AddTab(new SessionEditorViewModel(this, Hub, s, isNew: true, quickCreate: true));
    }

    public void EditSession(Guid id)
    {
        var existing = Tabs.OfType<SessionEditorViewModel>().FirstOrDefault(e => e.SessionId == id);
        if (existing != null) { SelectedTab = existing; return; }
        var s = Hub.Store.GetSession(id);
        if (s == null)
        {
            // An unsaved quick-connect tab: open its settings as a new session so it can be saved.
            var adHoc = Tabs.Concat(DetachedTabs).Select(t => t.Session).FirstOrDefault(x => x?.Id == id);
            if (adHoc != null) { AddTab(new SessionEditorViewModel(this, Hub, adHoc.Clone(), isNew: true)); return; }
            Notify.Warning("Session not found", "It may have been deleted.");
            return;
        }
        AddTab(new SessionEditorViewModel(this, Hub, s, isNew: false));
    }

    public void EditFolder(Guid id)
    {
        var existing = Tabs.OfType<FolderEditorViewModel>().FirstOrDefault(e => e.FolderId == id);
        if (existing != null) { SelectedTab = existing; return; }
        var f = Hub.Store.GetFolder(id);
        if (f != null) AddTab(new FolderEditorViewModel(this, Hub, f, isNew: false));
    }

    public void EditSelected()
    {
        switch (Explorer.SelectedNode)
        {
            case SessionNode s: EditSession(s.Session.Id); break;
            case FolderNode f: EditFolder(f.Folder.Id); break;
        }
    }

    private async Task NewFolderAsync()
    {
        var parent = Explorer.SelectedFolderId;
        var parentName = parent is { } p ? Hub.Store.GetFolder(p)?.Name : null;
        var name = await Hub.Dialogs.ShowAsync(new InputDialog
        {
            Title = "New folder",
            Message = parentName != null ? $"Created inside “{parentName}”." : "Created at the top level.",
            Label = "Folder name",
            PrimaryText = "Create",
            Validate = n => string.IsNullOrWhiteSpace(n) ? "Enter a name." : n.Trim().Length > 120 ? "Use 120 characters or fewer." : null,
        });
        if (name == null) return;
        var folder = new Folder { Name = name.Trim(), ParentId = parent, SortOrder = Hub.Store.Folders.Count(f => f.ParentId == parent) };
        Hub.Store.SaveFolder(folder);
        Explorer.Reselect(folder.Id);
    }

    public async Task RenameSelectedAsync()
    {
        switch (Explorer.SelectedNode)
        {
            case FolderNode fn:
            {
                var name = await Hub.Dialogs.ShowAsync(new InputDialog { Title = "Rename folder", Label = "Name", PrimaryText = "Rename", Text = fn.Folder.Name, Validate = n => string.IsNullOrWhiteSpace(n) ? "Enter a name." : null });
                if (name == null || Hub.Store.GetFolder(fn.Folder.Id) is not { } f) return;
                f.Name = name.Trim();
                Hub.Store.SaveFolder(f);
                break;
            }
            case SessionNode sn:
            {
                var name = await Hub.Dialogs.ShowAsync(new InputDialog { Title = "Rename session", Label = "Name", PrimaryText = "Rename", Text = sn.Session.Name, Validate = n => string.IsNullOrWhiteSpace(n) ? "Enter a name." : null });
                if (name == null || Hub.Store.GetSession(sn.Session.Id) is not { } s) return;
                s.Name = name.Trim();
                Hub.Store.SaveSession(s);
                break;
            }
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (Explorer.SelectedNode is FolderNode fn && Explorer.SelectedSessions.Count <= 1)
        {
            var ids = new HashSet<Guid>(Hub.Store.GetDescendantFolderIds(fn.Folder.Id));
            var sessions = Hub.Store.Sessions.Count(s => s.FolderId is { } f && ids.Contains(f));
            var subfolders = ids.Count - 1;
            if (sessions == 0 && subfolders == 0)
            {
                if (!await Hub.Dialogs.ConfirmAsync($"Delete folder “{fn.Folder.Name}”?", "The folder is empty.", "Delete", danger: true)) return;
                Hub.Store.DeleteFolder(fn.Folder.Id, keepContents: true);
                return;
            }
            var r = await Hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = $"Delete folder “{fn.Folder.Name}”?",
                Message = $"It contains {sessions} session(s) and {subfolders} subfolder(s).",
                PrimaryText = "Delete folder and contents",
                SecondaryText = "Delete folder, keep contents",
                IsDanger = true,
            });
            if (r?.Confirmed != true) return;
            Hub.Store.DeleteFolder(fn.Folder.Id, keepContents: r.Secondary);
            Hub.Audit.Record(AuditKind.SessionChanged, $"Deleted folder {fn.Folder.Name}{(r.Secondary ? " (contents kept)" : $" with {sessions} session(s)")}");
            return;
        }

        var selected = Explorer.SelectedSessions;
        if (selected.Count == 0) return;
        var active = selected.Count(s => Hub.Registry.GetSessionState(s.Id) is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting);
        var dlg = new ConfirmDialog
        {
            Title = selected.Count == 1 ? $"Delete session “{selected[0].Name}”?" : $"Delete {selected.Count} sessions?",
            Message = (active > 0 ? $"{active} of them are connected; open tabs stay connected until closed. " : "") + "Credential profiles are kept.",
            Items = selected.Count > 1 ? selected.Take(12).Select(s => s.Name).ToList() : null,
            PrimaryText = "Delete",
            IsDanger = true,
        };
        if ((await Hub.Dialogs.ShowAsync(dlg))?.Confirmed != true) return;
        Hub.Store.DeleteSessions(selected.Select(s => s.Id).ToList());
        Hub.Audit.Record(AuditKind.SessionChanged, $"Deleted {selected.Count} session(s): {string.Join(", ", selected.Take(10).Select(s => s.Name))}");
        Explorer.ClearMultiSelection();
    }

    private void DuplicateSelectedSession()
    {
        if (Explorer.SelectedSessions.FirstOrDefault() is not { } s) return;
        var copy = s.Duplicate();
        Hub.Store.SaveSession(copy);
        Explorer.RevealSession(copy.Id);
        EditSession(copy.Id);
    }

    public void SaveAsTemplate(Session s)
    {
        var t = s.Duplicate(s.Name + " template");
        t.IsTemplate = true;
        t.Host = s.Host;
        Hub.Store.SaveSession(t);
        Notify.Success("Template saved", "Use it from New session › From template.");
    }

    public void DeleteTemplate(Session t) => Hub.Fire(async () =>
    {
        if (await Hub.Dialogs.ConfirmAsync($"Delete template “{t.Name}”?", "Sessions created from it are not affected.", "Delete", danger: true))
            Hub.Store.DeleteSessions(new[] { t.Id });
    });

    public void ToggleFavorite(Session s)
    {
        if (Hub.Store.GetSession(s.Id) is not { } latest) return;
        latest.IsFavorite = !latest.IsFavorite;
        Hub.Store.SaveSession(latest);
    }

    private async Task BulkEditAsync()
    {
        var sessions = Explorer.SelectedSessions;
        if (sessions.Count < 2) return;
        if (await Hub.Dialogs.ShowAsync(new BulkEditDialog(Hub, sessions)))
            Notify.Success($"Updated {sessions.Count} sessions");
    }

    /// <summary>Drag-and-drop: moves sessions into a folder (null = top level).</summary>
    public void MoveSessions(IEnumerable<Guid> ids, Guid? folderId)
    {
        var changed = new List<Session>();
        foreach (var id in ids)
            if (Hub.Store.GetSession(id) is { } s && s.FolderId != folderId) { s.FolderId = folderId; changed.Add(s); }
        if (changed.Count > 0) Hub.Store.SaveSessions(changed);
    }

    /// <summary>
    /// Drops sessions into a folder (or the root) and, when dropped on a session row, places them before or
    /// after that anchor. Reordering switches the explorer to Manual sort with the current visual order so the
    /// drop position is kept exactly; dropping on a folder or empty root area appends to the destination.
    /// </summary>
    public void DropSessions(IReadOnlyCollection<Guid> ids, Guid? folderId, Guid? anchorSessionId = null, bool afterAnchor = false)
    {
        var draggedIds = ids.Where(id => id != anchorSessionId).Distinct().ToHashSet();
        var dragged = draggedIds.Select(id => Hub.Store.GetSession(id)).Where(s => s != null).Select(s => s!).ToList();
        if (dragged.Count == 0) return;
        var mode = Hub.Settings.Current.SortMode;
        var destination = Hub.Store.Sessions.Where(s => s.FolderId == folderId);
        var ordered = SessionOrdering.PlaceDrop(destination, draggedIds, dragged, folderId, anchorSessionId, afterAnchor, mode);
        if (ordered.Count == 0) return;
        Hub.Store.SaveSessions(ordered);
        if (anchorSessionId != null && mode != SessionSortMode.Manual)
            Hub.Settings.Update(s => s.SortMode = SessionSortMode.Manual);
    }

    public void MoveFolder(Guid folderId, Guid? newParent)
    {
        if (Hub.Store.GetFolder(folderId) is not { } f || f.ParentId == newParent || folderId == newParent) return;
        f.ParentId = newParent;
        try { Hub.Store.SaveFolder(f); }
        catch (InvalidOperationException ex) { Notify.Warning("Folder not moved", ex.Message); }
    }

    private void RefreshTemplates()
    {
        Templates.Clear();
        foreach (var t in Hub.Store.Templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)) Templates.Add(t);
        OnPropertyChanged(nameof(HasTemplates));
    }

    private void RefreshSnippets()
    {
        Snippets.Clear();
        foreach (var s in Hub.Store.Snippets) Snippets.Add(s);
        OnPropertyChanged(nameof(HasSnippets));
    }

    // =================================================================== import / export

    private async Task ImportAsync()
    {
        var files = FilePicker.Open("Import sessions",
            "All supported|*.json;*.rdp;*.xml;*.mxtsessions;*.moba;*.ini;config;*.conf;*.txt|SessionCTRL export (*.json)|*.json|Remote Desktop files (*.rdp)|*.rdp|mRemoteNG export (*.xml)|*.xml|MobaXterm sessions (*.mxtsessions;*.moba;*.ini)|*.mxtsessions;*.moba;*.ini|OpenSSH config|config;*.conf;*.txt|All files (*.*)|*.*", multi: true,
            initialDir: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"));
        if (files.Length == 0) return;
        await ImportFilesAsync(files, forceMobaXterm: false);
    }

    private async Task ImportMobaXtermAsync()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MobaXterm");
        var files = FilePicker.Open("Import MobaXterm sessions",
            "MobaXterm sessions (*.mxtsessions;*.moba;*.ini)|*.mxtsessions;*.moba;*.ini|All files (*.*)|*.*", multi: true,
            initialDir: Directory.Exists(dir) ? dir : null);
        if (files.Length == 0) return;
        await ImportFilesAsync(files, forceMobaXterm: true);
    }

    private async Task ImportPuttyAsync()
    {
        var folder = Explorer.SelectedFolderId;
        ImportReport report;
        try { report = Hub.ImportExport.ImportPuttyRegistry(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Notify.Error("PuTTY import failed", ex.Message);
            return;
        }
        if (report.Sessions == 0 && report.Warnings.Count == 0)
        {
            Notify.Info("No PuTTY sessions found", @"No saved PuTTY sessions were found under HKCU\Software\SimonTatham\PuTTY\Sessions.");
            return;
        }
        await ShowImportReportAsync(report);
    }

    private async Task ImportFilesAsync(IReadOnlyList<string> files, bool forceMobaXterm)
    {
        var folder = Explorer.SelectedFolderId;
        ImportReport? report = null;
        void Add(ImportReport part) { if (report == null) report = part; else MergeReport(report, part); }
        try
        {
            var rdp = files.Where(f => f.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase)).ToList();
            if (rdp.Count > 0) Add(Hub.ImportExport.ImportRdpFiles(rdp, folder));
            foreach (var file in files.Except(rdp))
            {
                var info = new FileInfo(file);
                if (!info.Exists) continue;
                if (info.Length > NativeFormat.MaxImportBytes) { Notify.Error("File too large", $"{info.Name} is larger than {NativeFormat.MaxImportBytes / 1024 / 1024} MB."); continue; }
                var bytes = await File.ReadAllBytesAsync(file);
                var ext = info.Extension.ToLowerInvariant();
                if (forceMobaXterm || ext is ".mxtsessions" or ".moba")
                {
                    Add(Hub.ImportExport.ImportMobaXtermText(MobaXtermImport.DecodeBytes(bytes), folder));
                    continue;
                }
                if (ext == ".xml")
                {
                    Add(Hub.ImportExport.ImportMRemoteNgXml(DecodeImportText(bytes), folder));
                    continue;
                }
                var text = DecodeImportText(bytes);
                var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                if (MobaXtermImport.LooksLikeMobaXterm(text))
                {
                    Add(Hub.ImportExport.ImportMobaXtermText(MobaXtermImport.DecodeBytes(bytes), folder));
                }
                else if (trimmed.StartsWith('{'))
                {
                    // Links and Shortcuts exports (sessionctrl-shortcuts) are recognised here too, so "Import sessions…" accepts them.
                    if (ShortcutExportFormat.LooksLikeShortcutsExport(text))
                    {
                        Add(Hub.ImportExport.ImportShortcuts(ShortcutExportFormat.Deserialize(text)));
                        continue;
                    }
                    string? pass = null;
                    if (NativeFormat.IsEncrypted(text))
                    {
                        var r = await Hub.Dialogs.ShowAsync(new SecretDialog { Title = "Encrypted export", Message = $"Enter the passphrase used to protect “{info.Name}”.", SecretLabel = "Passphrase" });
                        if (r == null) continue;
                        pass = r.Secret;
                    }
                    var doc = await Task.Run(() => NativeFormat.Deserialize(text, pass));
                    Add(Hub.ImportExport.Import(doc, folder));
                }
                else if (trimmed.StartsWith('<') && MRemoteNgImport.LooksLikeMRemoteNg(text))
                {
                    Add(Hub.ImportExport.ImportMRemoteNgXml(text, folder));
                }
                else
                {
                    Add(Hub.ImportExport.ImportOpenSshConfig(text, folder, Path.GetDirectoryName(file)));
                }
            }
        }
        catch (Exception ex) when (ex is ExportFormatException or FormatException or System.Xml.XmlException or InvalidDataException)
        {
            Notify.Error("Import failed", ex.Message);
            return;
        }
        if (report != null) await ShowImportReportAsync(report);
    }

    /// <summary>Decodes imported text: UTF-8/UTF-16 BOM first, then strict UTF-8, then Latin-1 (older Windows-1252 exports).</summary>
    private static string DecodeImportText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return System.Text.Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return System.Text.Encoding.Latin1.GetString(bytes); }
    }

    private static void MergeReport(ImportReport into, ImportReport part)
    {
        into.Folders += part.Folders;
        into.Sessions += part.Sessions;
        into.Credentials += part.Credentials;
        into.Keys += part.Keys;
        into.Snippets += part.Snippets;
        into.KnownHosts += part.KnownHosts;
        into.Shortcuts += part.Shortcuts;
        into.ShortcutsSkipped += part.ShortcutsSkipped;
        into.Warnings.AddRange(part.Warnings);
    }

    private async Task ShowImportReportAsync(ImportReport report)
    {
        if (report.Warnings.Count > 0)
        {
            await Hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "Import finished with warnings",
                Message = report.Summary,
                Items = report.Warnings.Take(30).ToList(),
                PrimaryText = "OK",
                CancelText = "Close",
            });
        }
        else Notify.Success("Import finished", report.Summary);
    }

    private async Task ExportAsync()
    {
        var sessions = Explorer.SelectedSessions;
        var folderId = Explorer.SelectedNode is FolderNode fn ? fn.Folder.Id : (Guid?)null;
        var scoped = sessions.Count > 1 || folderId != null;
        var count = folderId is { } f
            ? Hub.Store.Sessions.Count(s => s.FolderId is { } sf && Hub.Store.GetDescendantFolderIds(f).Contains(sf))
            : scoped ? sessions.Count : Hub.Store.Sessions.Count;
        var choice = await Hub.Dialogs.ShowAsync(new ExportDialog(count, scoped));
        if (choice == null) return;
        var path = FilePicker.Save("Export sessions", "SessionCTRL export (*.json)|*.json", $"sessionctrl-export-{DateTime.Now:yyyyMMdd}.json");
        if (path == null) return;
        var options = new ExportOptions(folderId != null ? new[] { folderId.Value } : null, scoped && folderId == null ? sessions.Select(s => s.Id).ToList() : null, choice.IncludeSecrets, choice.Passphrase, !scoped);
        var json = await Task.Run(() => Hub.ImportExport.Export(options));
        await File.WriteAllTextAsync(path, json);
        Notify.Success("Export finished", choice.IncludeSecrets ? "Secrets are included and encrypted with your passphrase." : "No passwords or keys were included.");
    }

    /// <summary>
    /// Sidebar "Export all": writes the entire sessions directory (every folder and sub-folder with its sessions,
    /// the folder hierarchy included) to one file for another PC, either without credentials (no passwords or keys)
    /// or with credentials (encrypted with a passphrase).
    /// </summary>
    private async Task ExportAllAsync()
    {
        var folders = Hub.Store.Folders.Count;
        var sessions = Hub.Store.Sessions.Count + Hub.Store.Templates.Count;
        if (sessions == 0 && folders == 0)
        {
            Notify.Info("Nothing to export", "Your sessions library is empty. Create sessions or folders first.");
            return;
        }
        var choice = await Hub.Dialogs.ShowAsync(new ExportAllDialog(folders, sessions, Hub.Store.Credentials.Count, Hub.Store.Keys.Count));
        if (choice == null) return;
        var path = FilePicker.Save("Export all sessions & folders", "SessionCTRL export (*.json)|*.json", $"sessionctrl-export-all-{DateTime.Now:yyyyMMdd}.json");
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            // FolderIds and SessionIds are null: everything is exported, so every folder's ParentId and every session's
            // FolderId travel with the file and the import recreates the same tree on the other PC.
            var options = new ExportOptions(null, null, choice.IncludeSecrets, choice.Passphrase, IncludeSnippetsAndKnownHosts: true);
            var json = await Task.Run(() => Hub.ImportExport.Export(options));
            await File.WriteAllTextAsync(path, json, new System.Text.UTF8Encoding(false));
            var what = $"{folders} folder{(folders == 1 ? "" : "s")} and {sessions} session{(sessions == 1 ? "" : "s")} exported with the folder hierarchy kept";
            Notify.Success("Export finished",
                choice.IncludeSecrets
                    ? $"{what}; passwords, passphrases and private keys are included and encrypted with your passphrase."
                    : $"{what}, without credentials (no passwords, passphrases or private keys).",
                "Open folder", () => RevealInExplorer(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            Notify.Error("Export failed", ex.Message);
        }
    }

    private static void RevealInExplorer(string filePath)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    public async Task ExportRdpAsync(Session s)
    {
        var path = FilePicker.Save("Export Remote Desktop file", "Remote Desktop file (*.rdp)|*.rdp", SafeFileName(s.Name) + ".rdp");
        if (path == null) return;
        await File.WriteAllTextAsync(path, Hub.ImportExport.ExportRdp(s), new System.Text.UnicodeEncoding(false, true));
        Notify.Success("Exported", "The .rdp file contains no password.");
    }

    public async Task ExportOpenSshAsync(IReadOnlyList<Session> sessions)
    {
        var ssh = sessions.Where(s => s.Protocol != ConnectionProtocol.Rdp).ToList();
        if (ssh.Count == 0) ssh = Hub.Store.Sessions.Where(s => s.Protocol != ConnectionProtocol.Rdp).ToList();
        var path = FilePicker.Save("Export OpenSSH config", "OpenSSH config|*.*", "config");
        if (path == null) return;
        await File.WriteAllTextAsync(path, Hub.ImportExport.ExportOpenSshConfig(ssh));
        Notify.Success($"Exported {ssh.Count} host(s)", "Passwords and private keys are never written to OpenSSH config.");
    }

    private static string SafeFileName(string name)
    {
        var s = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return s.Length == 0 ? "session" : s;
    }

    // =================================================================== tabs

    public void AddTab(TabViewModel tab)
    {
        if (tab is BrowserTabViewModel browser) browser.PageChanged += OnBrowserPageChanged;
        var at = SelectedTab != null ? Tabs.IndexOf(SelectedTab) + 1 : Tabs.Count;
        at = Math.Max(at, PinnedPrefixCount());
        Tabs.Insert(Math.Clamp(at, 0, Tabs.Count), tab);
        SelectedTab = tab;
        SaveWorkspace();
    }

    private int PinnedPrefixCount() => Tabs.TakeWhile(t => t.IsPinned).Count();

    /// <summary>Pins or unpins a tab, keeping pinned tabs grouped at the left of the tab strip.</summary>
    public void TogglePinTab(TabViewModel tab)
    {
        if (!Tabs.Contains(tab)) return;
        var wasSelected = ReferenceEquals(SelectedTab, tab);
        var index = Tabs.IndexOf(tab);
        var wasPinned = tab.IsPinned;
        Tabs.RemoveAt(index);
        tab.IsPinned = !wasPinned;
        var insert = Math.Clamp(wasPinned ? PinnedPrefixCount() : Math.Min(PinnedPrefixCount(), Tabs.Count), 0, Tabs.Count);
        Tabs.Insert(insert, tab);
        if (wasSelected) SelectedTab = tab;
        SaveWorkspace();
    }

    /// <summary>Moves a tab by drag-and-drop while keeping pinned tabs in the left group.</summary>
    public void MoveTab(TabViewModel tab, int to)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0) return;
        var pinned = PinnedPrefixCount();
        if (tab.IsPinned) to = Math.Clamp(to, 0, Math.Max(0, pinned - 1));
        else to = Math.Clamp(to, Math.Min(pinned, Tabs.Count - 1), Tabs.Count - 1);
        if (to == from) return;
        Tabs.Move(from, to);
        SelectedTab = tab;
        SaveWorkspace();
    }

    public async Task<bool> CloseTabAsync(TabViewModel tab)
    {
        var snapshot = CaptureClosedTab(tab, Math.Max(0, Tabs.IndexOf(tab)));
        if (!await tab.CloseAsync()) return false;
        RemoveTab(tab);
        if (snapshot != null) RecordClosedTab(snapshot);
        return true;
    }

    private ClosedTabSnapshot? CaptureClosedTab(TabViewModel tab, int index)
    {
        if (tab is BrowserTabViewModel browser)
            return new ClosedTabSnapshot("browser", Guid.Empty, null, browser.RestoreUrl ?? "", null, null, tab.Title, index);
        if (tab is TextEditorViewModel editor)
            return new ClosedTabSnapshot("editor", Guid.Empty, null, null, null, editor.RestorePaths.ToList(), tab.Title, index);
        if (tab is TerminalTabViewModel { Session: { } ts })
            return new ClosedTabSnapshot("ssh", ts.Id, ts.Clone(), null, null, null, tab.Title, index);
        if (tab is RdpTabViewModel { Session: { } rs })
            return new ClosedTabSnapshot("rdp", rs.Id, rs.Clone(), null, null, null, tab.Title, index);
        if (tab is FilesTabViewModel { Session: { } fs })
            return new ClosedTabSnapshot("files", fs.Id, fs.Clone(), null, null, null, tab.Title, index);
        if (tab is SessionEditorViewModel se)
            return new ClosedTabSnapshot(se.IsNew ? "session-editor-new" : "session-editor", se.SessionId, null, null, null, null, tab.Title, index);
        if (tab is FolderEditorViewModel fe)
            return fe.IsNew ? null : new ClosedTabSnapshot("folder-editor", fe.FolderId, null, null, null, null, tab.Title, index);
        var tool = ToolKeyFor(tab);
        return tool == null ? null : new ClosedTabSnapshot("tool", Guid.Empty, null, null, tool, null, tab.Title, index);
    }

    private static string? ToolKeyFor(TabViewModel tab) => tab switch
    {
        WelcomeViewModel => "start",
        PowerShellViewModel => "powershell",
        ServicesViewModel => "services",
        AdUserStatusViewModel => "aduser",
        PingViewModel => "ping",
        NetworkToolsViewModel => "nettools",
        UsbBootableViewModel => "usb",
        ShortcutsViewModel => "shortcuts",
        LogsViewModel => "logs",
        ArchiveManagerViewModel => "archive",
        TftpViewModel => "tftp",
        SmbCopyViewModel => "smbcopy",
        SnippetsViewModel => "snippets",
        SettingsViewModel => "settings",
        VaultViewModel => "vault",
        _ => null,
    };

    private void RecordClosedTab(ClosedTabSnapshot snapshot)
    {
        _closedTabs.Add(snapshot);
        if (_closedTabs.Count > MaxClosedTabHistory) _closedTabs.RemoveAt(0);
        OnPropertyChanged(nameof(CanReopenClosedTab));
        OnPropertyChanged(nameof(LastClosedTabTitle));
    }

    private void AddReopenedTab(TabViewModel tab, int index)
    {
        if (tab is BrowserTabViewModel browser) browser.PageChanged += OnBrowserPageChanged;
        Tabs.Insert(Math.Clamp(Math.Max(index, PinnedPrefixCount()), 0, Tabs.Count), tab);
        SelectedTab = tab;
        SaveWorkspace();
    }

    /// <summary>Reopens the most recently closed tab (Ctrl+Shift+T, the tab menu and the all-tabs menu).</summary>
    public void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0) return;
        var snapshot = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        OnPropertyChanged(nameof(CanReopenClosedTab));
        OnPropertyChanged(nameof(LastClosedTabTitle));
        switch (snapshot.Kind)
        {
            case "browser":
                AddReopenedTab(new BrowserTabViewModel(this, Hub, string.IsNullOrWhiteSpace(snapshot.Url) ? null : snapshot.Url), snapshot.Index);
                return;
            case "editor":
            {
                var editor = new TextEditorViewModel(this, Hub);
                AddReopenedTab(editor, snapshot.Index);
                if (snapshot.Files is { Count: > 0 }) editor.RestoreFiles(snapshot.Files);
                else editor.NewDocument();
                return;
            }
            case "ssh":
            case "rdp":
            case "files":
            {
                var session = Hub.Store.GetSession(snapshot.SessionId) ?? snapshot.SessionSnapshot;
                if (session == null || session.IsTemplate)
                {
                    Notify.Warning("Tab could not be reopened", "The session for that tab no longer exists.");
                    return;
                }
                TabViewModel tab = snapshot.Kind switch
                {
                    "rdp" when session.Protocol == ConnectionProtocol.Rdp => new RdpTabViewModel(this, Hub, session),
                    "files" when session.Protocol != ConnectionProtocol.Rdp => new FilesTabViewModel(this, Hub, session),
                    "ssh" when session.Protocol != ConnectionProtocol.Rdp => new TerminalTabViewModel(this, Hub, session),
                    _ => session.Protocol == ConnectionProtocol.Rdp
                        ? new RdpTabViewModel(this, Hub, session)
                        : new TerminalTabViewModel(this, Hub, session),
                };
                AddReopenedTab(tab, snapshot.Index);
                StartTab(tab);
                return;
            }
            case "session-editor":
                if (Hub.Store.GetSession(snapshot.SessionId) != null) EditSession(snapshot.SessionId);
                else Notify.Warning("Tab could not be reopened", "The session edited in that tab no longer exists.");
                return;
            case "session-editor-new":
                NewSession(null);
                return;
            case "folder-editor":
                if (Hub.Store.GetFolder(snapshot.SessionId) != null) EditFolder(snapshot.SessionId);
                else Notify.Warning("Tab could not be reopened", "The folder edited in that tab no longer exists.");
                return;
            case "tool":
                OpenToolTab(snapshot.ToolKey);
                return;
        }
    }

    private void OpenToolTab(string? toolKey)
    {
        switch (toolKey)
        {
            case "start": OpenSingleton(() => new WelcomeViewModel(this, Hub)); break;
            case "powershell": OpenPowerShell(); break;
            case "services": OpenServices(); break;
            case "aduser": OpenAdUserStatus(); break;
            case "ping": OpenPing(); break;
            case "nettools": OpenNetworkTools(); break;
            case "usb": OpenUsbBootable(); break;
            case "shortcuts": OpenShortcuts(); break;
            case "logs": OpenLogs(); break;
            case "archive": OpenArchiveManager(); break;
            case "tftp": OpenTftp(); break;
            case "smbcopy": OpenSmbCopy(); break;
            case "snippets": OpenSingleton(() => new SnippetsViewModel(this, Hub)); break;
            case "settings": OpenSettings(null); break;
            case "vault": OpenVault("credentials", null); break;
            default: Notify.Info("This tab cannot be reopened"); break;
        }
    }

    /// <summary>Removes a tab that has already cleaned up (e.g. an editor after saving).</summary>
    public void CloseTabSilently(TabViewModel tab) => RemoveTab(tab);

    private void RemoveTab(TabViewModel tab)
    {
        var i = Tabs.IndexOf(tab);
        if (i < 0) { DetachedTabs.Remove(tab); return; }
        if (tab is BrowserTabViewModel browser)
        {
            browser.PageChanged -= OnBrowserPageChanged;
            browser.Dispose();
        }
        Tabs.RemoveAt(i);
        _tabStates.Remove(tab);
        if (SelectedTab == tab || SelectedTab == null) SelectedTab = Tabs.Count == 0 ? null : Tabs[Math.Min(i, Tabs.Count - 1)];
        if (_lastTerminal == tab) _lastTerminal = null;
        if (tab is TerminalTabViewModel) Broadcast.OnTabClosed();
        Tunnels.Refresh();
        SaveWorkspace();
    }

    private async Task CloseAllAsync()
    {
        foreach (var t in Tabs.ToList())
            if (!await CloseTabAsync(t)) break;
    }

    private readonly Dictionary<TabViewModel, ConnectionState> _tabStates = new();

    /// <summary>
    /// Called by connection tabs whenever their status changes. Background sessions (not the selected tab and not
    /// the focused detached window) raise a toast — and a sound when enabled — when they drop, disconnect, fail,
    /// reconnect or return after a failure.
    /// </summary>
    public void OnTabStatusChanged(TabViewModel tab)
    {
        if (tab == SelectedTab) UpdateDetails();
        Tunnels.Refresh();
        var state = tab.Status?.State ?? ConnectionState.Idle;
        _tabStates.TryGetValue(tab, out var previous);
        _tabStates[tab] = state;
        if (previous == state) return;
        var background = NotificationRules.IsBackground(tab == SelectedTab, ReferenceEquals(tab, ActiveDetachedTab?.Invoke()));
        if (!background) return;
        var dropped = previous is ConnectionState.Connected or ConnectionState.Reconnecting;
        switch (state)
        {
            case ConnectionState.Failed:
                if (dropped)
                    NotifyWithSound(ToastKind.Error, $"{tab.Title} dropped", tab.Status?.Message ?? "The connection was lost.", "Show", () => ActivateTab(tab));
                else
                    NotifyWithSound(ToastKind.Error, $"{tab.Title}: connection failed", tab.Status?.Message, "Show", () => ActivateTab(tab));
                break;
            case ConnectionState.Reconnecting when previous == ConnectionState.Connected:
                NotifyWithSound(ToastKind.Warning, $"{tab.Title} connection lost", "Reconnecting to the session…", "Show", () => ActivateTab(tab));
                break;
            case ConnectionState.Disconnected when previous is ConnectionState.Connected or ConnectionState.Reconnecting or ConnectionState.Connecting:
                NotifyWithSound(ToastKind.Warning, $"{tab.Title} disconnected", tab.Status?.Message ?? "The session was disconnected.", "Show", () => ActivateTab(tab));
                break;
            case ConnectionState.Connected when previous is ConnectionState.Reconnecting or ConnectionState.Failed or ConnectionState.Disconnected:
                NotifyWithSound(ToastKind.Success, $"{tab.Title} reconnected", "The session is connected again.", "Show", () => ActivateTab(tab));
                break;
        }
    }

    private void NotifyWithSound(ToastKind kind, string title, string? message = null, string? actionText = null, Action? action = null)
    {
        Notify.Show(kind, title, message, actionText, action);
        if (Hub.Settings.Current.NotificationSounds) SoundAlerts.Play(kind);
    }

    /// <summary>A background file transfer that ran for a while (15 s or more) reports its outcome with a toast and optional sound.</summary>
    private void OnLongTransferFinished(TransferJob job)
    {
        if (job.IsDirectory || job.State is not (TransferState.Completed or TransferState.Failed or TransferState.Cancelled)) return;
        var elapsed = (job.CompletedUtc ?? DateTimeOffset.UtcNow) - job.CreatedUtc;
        if (!NotificationRules.IsLongTransfer(elapsed)) return;
        var verb = job.Direction == TransferDirection.Upload ? "upload" : "download";
        var duration = NotificationRules.FormatDuration(elapsed);
        if (job.State == TransferState.Completed)
            NotifyWithSound(ToastKind.Success, $"Long {verb} finished", $"{job.FileName} — {TransferJob.FormatBytes(job.Size)} in {duration} ({job.SessionName}).", "Show transfers", ShowTransfers);
        else if (job.State == TransferState.Failed)
            NotifyWithSound(ToastKind.Error, $"Long {verb} failed", $"{job.FileName} ({job.SessionName}): {job.Error}", "Show transfers", ShowTransfers);
        else
            NotifyWithSound(ToastKind.Info, $"Long {verb} cancelled", $"{job.FileName} stopped after {duration}.");
    }

    public void Duplicate(TabViewModel tab)
    {
        // Browser tabs duplicate the page they currently show; connection tabs reopen the same session.
        if (tab is BrowserTabViewModel browser)
        {
            var url = !string.IsNullOrWhiteSpace(browser.CurrentUrl) ? browser.CurrentUrl : browser.RestoreUrl;
            OpenBrowserTab(string.IsNullOrWhiteSpace(url) || browser.IsNewTab ? null : url);
            return;
        }
        if (tab.Session is not { } s) return;
        var latest = Hub.Store.GetSession(s.Id) ?? s;
        switch (tab)
        {
            case FilesTabViewModel: OpenFiles(latest); break;
            case TerminalTabViewModel: Connect(latest, forceTerminal: true); break;
            default: Connect(latest); break;
        }
    }

    private void ReconnectSelected() => ReconnectTab(SelectedTab);

    /// <summary>Reconnects a session tab (used by Ctrl+Shift+R and by the quick Reconnect button on tab titles).</summary>
    public void ReconnectTab(TabViewModel? tab)
    {
        switch (tab)
        {
            case TerminalTabViewModel t: t.ReconnectCommand.Execute(null); break;
            case RdpTabViewModel r when r.CanReconnect: r.ReconnectCommand.Execute(null); break;
            case FilesTabViewModel f when f.CanReconnect: f.ReconnectCommand.Execute(null); break;
        }
    }

    /// <summary>Detaches a session tab into its own window (the session keeps running).</summary>
    public void MoveToNewWindow(TabViewModel tab, bool returnOnFullScreenExit = false, DetachedWindowState? placement = null)
    {
        if (!Tabs.Contains(tab) || !tab.CanDetach) return;
        var i = Tabs.IndexOf(tab);
        Tabs.RemoveAt(i);
        tab.IsDetached = true;
        DetachedTabs.Add(tab);
        if (SelectedTab == tab) SelectedTab = Tabs.Count == 0 ? null : Tabs[Math.Min(i, Tabs.Count - 1)];
        DetachRequested?.Invoke(this, new DetachRequest(tab, returnOnFullScreenExit ? i : null, placement));
        SaveWorkspace();
    }

    /// <summary>Moves a detached tab back into the tab strip (at <paramref name="index"/> when given).</summary>
    public void DockBack(TabViewModel tab, int? index = null)
    {
        if (!DetachedTabs.Remove(tab)) return;
        tab.IsDetached = false;
        tab.IsMultiMonitorFullScreen = false;
        tab.IsSessionFullScreen = false;
        var pinned = PinnedPrefixCount();
        var at = Math.Clamp(index ?? Tabs.Count, 0, Tabs.Count);
        at = tab.IsPinned ? Math.Min(at, pinned) : Math.Max(at, pinned);
        Tabs.Insert(at, tab);
        SelectedTab = tab;
        SaveWorkspace();
    }

    public async Task<bool> CloseDetachedAsync(TabViewModel tab)
    {
        var snapshot = CaptureClosedTab(tab, Tabs.Count);
        if (!await tab.CloseAsync()) return false;
        if (tab is BrowserTabViewModel browser) browser.PageChanged -= OnBrowserPageChanged;
        DetachedTabs.Remove(tab);
        _tabStates.Remove(tab);
        if (tab is TerminalTabViewModel) Broadcast.OnTabClosed();
        if (snapshot != null) RecordClosedTab(snapshot);
        Tunnels.Refresh();
        SaveWorkspace();
        return true;
    }

    // =================================================================== active sessions, tray and quick actions

    /// <summary>Brings a tab to the front: selects it in the main window or activates its detached window.</summary>
    public void ActivateTab(TabViewModel tab)
    {
        if (Tabs.Contains(tab)) SelectedTab = tab;
        ActivateTabRequested?.Invoke(this, tab);
    }

    /// <summary>Disconnects one connection tab (the tab stays open and can reconnect).</summary>
    public void DisconnectTab(TabViewModel tab)
    {
        switch (tab)
        {
            case TerminalTabViewModel t: t.DisconnectCommand.Execute(null); break;
            case RdpTabViewModel r: r.DisconnectCommand.Execute(null); break;
            case FilesTabViewModel f: f.DisconnectCommand.Execute(null); break;
        }
    }

    /// <summary>Disconnects every active connection (main tab strip and detached windows). The tabs stay open.</summary>
    public int DisconnectAll()
    {
        var count = 0;
        foreach (var t in Tabs.Concat(DetachedTabs).ToList())
        {
            if (!t.IsConnectionTab || t.Status is not { IsActive: true }) continue;
            DisconnectTab(t);
            count++;
        }
        if (count > 0) Notify.Info("Disconnected all sessions", $"{count} connection{(count == 1 ? "" : "s")} closed. Tabs stay open so you can reconnect.");
        return count;
    }

    private TrayMenuModel BuildTrayMenu()
    {
        var items = new List<TrayMenuEntry>();
        var active = Tabs.Concat(DetachedTabs).Where(t => t.IsConnectionTab && t.Status is { IsActive: true }).Take(12).ToList();
        items.Add(new TrayMenuEntry("Active sessions", Enabled: false));
        if (active.Count == 0) items.Add(new TrayMenuEntry("(none connected)", Enabled: false));
        else
            foreach (var t in active)
            {
                var tab = t;
                var label = $"{tab.Title} — {tab.Status?.Label ?? "Active"}{(tab.IsDetached ? " · detached" : "")}";
                items.Add(new TrayMenuEntry(label, () => ActivateTab(tab)));
            }
        items.Add(new TrayMenuEntry("", IsSeparator: true));
        items.Add(new TrayMenuEntry("Recent sessions", Enabled: false));
        var recents = Hub.Store.Sessions.Where(s => !s.IsTemplate && s.LastConnectedUtc != null)
            .OrderByDescending(s => s.LastConnectedUtc).Take(8).ToList();
        if (recents.Count == 0) items.Add(new TrayMenuEntry("(none yet)", Enabled: false));
        else
            foreach (var s in recents)
            {
                var session = s;
                items.Add(new TrayMenuEntry($"{session.Name} — {session.Host}", () =>
                {
                    RestoreRequested?.Invoke(this, EventArgs.Empty);
                    if (Hub.Store.GetSession(session.Id) is { } latest) Connect(latest);
                }));
            }
        items.Add(new TrayMenuEntry("", IsSeparator: true));
        var tftpRunning = Hub.Tftp.IsRunning;
        items.Add(new TrayMenuEntry(tftpRunning ? "Stop TFTP server" : "Start TFTP server", ToggleTftpFromTray, Enabled: !Hub.Tftp.IsBusy, Checked: tftpRunning));
        items.Add(new TrayMenuEntry("Connect to…", () =>
        {
            RestoreRequested?.Invoke(this, EventArgs.Empty);
            FocusQuickConnect();
        }));
        items.Add(new TrayMenuEntry("Disconnect all", () => DisconnectAll(), Enabled: Tabs.Concat(DetachedTabs).Any(t => t.IsConnectionTab && t.Status is { IsActive: true })));
        items.Add(new TrayMenuEntry("", IsSeparator: true));
        items.Add(new TrayMenuEntry("Open SessionCTRL", () => RestoreRequested?.Invoke(this, EventArgs.Empty), Bold: true));
        items.Add(new TrayMenuEntry("Exit", RequestExit));
        return new TrayMenuModel(items);
    }

    private void ToggleTftpFromTray() => Hub.Fire(async () =>
    {
        if (Hub.Tftp.IsRunning) { await Hub.Tftp.StopAsync(); return; }
        try { await Hub.Tftp.StartAsync(); }
        catch (Infrastructure.Tftp.TftpStartException ex)
        {
            Notify.Error("TFTP server did not start", ex.Message, "Open TFTP server", () => OpenTftp());
        }
    });

    private T OpenSingleton<T>(Func<T> create) where T : TabViewModel
    {
        var existing = Tabs.OfType<T>().FirstOrDefault();
        if (existing != null) { SelectedTab = existing; return existing; }
        var tab = create();
        AddTab(tab);
        return tab;
    }

    public void OpenSettings(string? section)
    {
        var tab = OpenSingleton(() => new SettingsViewModel(this, Hub));
        if (section != null) tab.ShowSection(section);
    }

    public void OpenVault(string section, string? filter)
    {
        var tab = OpenSingleton(() => new VaultViewModel(Hub, this));
        tab.ShowSection(section, filter);
    }

    public void ShowTransfers() => ShowPanel(0);

    // =================================================================== terminal helpers

    public void PasteIntoPane(TerminalPaneViewModel pane) => Hub.Fire(() => PasteAsync(pane), "Paste failed");

    private async Task PasteAsync(TerminalPaneViewModel pane)
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.COMException) { Notify.Warning("The clipboard is busy", "Try pasting again."); return; }
        if (text.Length == 0) return;
        if (text.Length > 1024 * 1024) { Notify.Warning("Clipboard text too large", "Pasting more than 1 MB into a terminal is blocked."); return; }

        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var tab = pane.Tab;
        if (tab.IsBroadcastTarget && Broadcast.IsActive)
        {
            if (!await Broadcast.ConfirmPasteAsync(text)) return;
        }
        else if (lines.Length > 1 && Hub.Settings.Current.WarnMultilinePaste)
        {
            var r = await Hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = $"Paste {lines.Length} lines into {tab.Title}?",
                Message = "Each line may run as a separate command.",
                Items = lines.Take(8).Select(l => l.Length > 120 ? l[..120] + "…" : l).Concat(lines.Length > 8 ? new[] { $"… and {lines.Length - 8} more line(s)" } : Array.Empty<string>()).ToList(),
                PrimaryText = "Paste",
                CheckboxText = "Don't warn me about multi-line paste again",
            });
            if (r?.Confirmed != true) return;
            if (r.Checked) Hub.Settings.Update(s => s.WarnMultilinePaste = false);
        }
        pane.Surface?.Paste(text);
    }

    public async Task RunSnippetAsync(Snippet snippet, TerminalTabViewModel? explicitTab = null)
    {
        var tab = explicitTab ?? SelectedTab as TerminalTabViewModel ?? _lastTerminal ?? Tabs.OfType<TerminalTabViewModel>().FirstOrDefault();
        if (tab == null) { Notify.Info("Open an SSH session first", "Snippets are sent to the active terminal."); return; }
        if (tab.Connection.Status.State != ConnectionState.Connected) { Notify.Warning($"{tab.Title} is not connected"); return; }

        var prompts = SnippetExpander.GetPrompts(snippet.Body);
        IReadOnlyDictionary<string, string>? values = null;
        if (prompts.Count > 0)
        {
            var dlg = new MultiPromptDialog { Title = snippet.Name, Message = $"Values for {tab.Title}. Hidden values are never saved or logged." };
            foreach (var p in prompts) dlg.Fields.Add(new PromptField { Label = p.Label, IsSecret = p.IsSecret, Token = p.Token });
            values = await Hub.Dialogs.ShowAsync(dlg);
            if (values == null) return;
        }
        var resolved = Hub.Settings.Resolve(tab.SessionModel);
        var user = resolved.Username ?? Hub.Store.GetCredential(resolved.CredentialId)?.Username;
        var vars = SnippetExpander.BuildVariables(tab.SessionModel.Host, tab.SessionModel.EffectivePort, user, tab.SessionModel.Name);
        var text = SnippetExpander.Expand(snippet.Body, vars, values);
        if (tab.IsBroadcastTarget && Broadcast.IsActive && !await Broadcast.ConfirmPasteAsync(text)) return;
        SelectedTab = tab;
        tab.SendSnippetText(text, snippet.AppendNewline);
    }

    // =================================================================== details panel

    public void UpdateDetails()
    {
        Details.Clear();
        DetailsNotes = null;
        Session? session = SelectedTab?.Session ?? (Explorer.SelectedNode as SessionNode)?.Session;
        if (SelectedTab is { IsConnectionTab: true } && SelectedTab.Session != null) session = SelectedTab.Session;
        else if (Explorer.SelectedNode is SessionNode sn) session = sn.Session;
        else if (Explorer.SelectedNode is FolderNode fnode && SelectedTab is not { IsConnectionTab: true })
        {
            DetailsTitle = fnode.Folder.Name;
            DetailsSubtitle = "Folder";
            DetailsIcon = "Icon.Folder";
            var ids = new HashSet<Guid>(Hub.Store.GetDescendantFolderIds(fnode.Folder.Id));
            Details.Add(new("Sessions", Hub.Store.Sessions.Count(s => s.FolderId is { } f && ids.Contains(f)).ToString()));
            Details.Add(new("Subfolders", (ids.Count - 1).ToString()));
            var overrides = Core.Models.SettingsBag.Properties.Count(p => p.GetValue(fnode.Folder.Defaults) != null);
            Details.Add(new("Default overrides", overrides == 0 ? "None" : overrides.ToString()));
            DetailsNotes = fnode.Folder.Notes;
            return;
        }
        if (session == null) { DetailsTitle = null; DetailsSubtitle = null; DetailsIcon = null; return; }
        session = Hub.Store.GetSession(session.Id) ?? session;
        var resolved = Hub.Settings.Resolve(session);
        DetailsTitle = session.Name;
        DetailsSubtitle = ProtocolName(session.Protocol);
        DetailsIcon = session.Protocol switch { ConnectionProtocol.Rdp => "Icon.Desktop", ConnectionProtocol.Sftp => "Icon.Files", _ => "Icon.Terminal" };
        Details.Add(new("Address", session.Port is { } p ? $"{session.Host}:{p}" : session.Host));
        var cred = EffectiveCredentialFor(session, resolved);
        var user = resolved.Username ?? cred?.Username;
        if (user != null) Details.Add(new("User", resolved.Domain is { Length: > 0 } d ? $"{d}\\{user}" : user));
        if (cred != null) Details.Add(new("Credential", $"{cred.Name} ({CredentialDialog.KindLabel(cred.Kind)})"));
        if (resolved.JumpHostSessionId is { } j && j != Guid.Empty) Details.Add(new("Jump host", Hub.Store.GetSession(j)?.Name ?? "(missing)"));
        if (session.Tags.Count > 0) Details.Add(new("Tags", string.Join(", ", session.Tags)));
        Details.Add(new("Last connected", session.LastConnectedUtc?.ToLocalTime().ToString("g") ?? "Never"));
        Details.Add(new("Connections", session.ConnectCount.ToString()));
        var handle = SelectedTab?.Session?.Id == session.Id ? Hub.Registry.Handles.FirstOrDefault(h => h.Session.Id == session.Id && h.Status.IsActive) : null;
        if (handle != null)
        {
            Details.Add(new("Status", handle.Status.Label));
            if (handle.ConnectedSince is { } since) Details.Add(new("Connected since", since.ToLocalTime().ToString("T")));
            if (handle.Route != null) Details.Add(new("Route", handle.Route));
            foreach (var kv in handle.Details) if (kv.Key != "Route") Details.Add(new(kv.Key, kv.Value));
        }
        if (session.PortForwards.Count > 0) Details.Add(new("Port forwards", string.Join("\n", session.PortForwards.Select(f => f.Describe()))));
        DetailsNotes = session.Notes;
    }

    // =================================================================== workspace

    public WorkspaceState Workspace { get; private set; } = new();

    /// <summary>Set by the main window: returns the live position/size of a detached window when the workspace is saved.</summary>
    public Func<TabViewModel, DetachedWindowState?>? CaptureDetachedWindow { get; set; }

    private TabViewModel? CreateRestoredTab(WorkspaceTab wt)
    {
        if (string.Equals(wt.Kind, "browser", StringComparison.OrdinalIgnoreCase))
        {
            // Only web URLs are restored; anything else (tampered or stale) becomes a blank browser new tab.
            var browser = new BrowserTabViewModel(this, Hub, wt.Url);
            browser.PageChanged += OnBrowserPageChanged;
            return browser;
        }
        if (string.Equals(wt.Kind, "editor", StringComparison.OrdinalIgnoreCase))
            return new TextEditorViewModel(this, Hub);
        var s = Hub.Store.GetSession(wt.SessionId);
        if (s == null || s.IsTemplate) return null;
        TabViewModel? tab = wt.Kind switch
        {
            "rdp" when s.Protocol == ConnectionProtocol.Rdp => new RdpTabViewModel(this, Hub, s),
            "files" when s.Protocol != ConnectionProtocol.Rdp => new FilesTabViewModel(this, Hub, s),
            "ssh" when s.Protocol != ConnectionProtocol.Rdp => new TerminalTabViewModel(this, Hub, s),
            _ => null,
        };
        return tab;
    }

    private void StartRestoredTab(TabViewModel tab, bool connect)
    {
        if (connect) StartTab(tab);
        else if (tab is TerminalTabViewModel t) t.Primary.EmitNotice("[SessionCTRL] Restored from your last session. Press Reconnect (Ctrl+Shift+R) to connect.");
    }

    public void RestoreWorkspace()
    {
        Explorer.Rebuild();
        Workspace = Hub.Settings.LoadWorkspace();
        ExplorerWidth = Math.Clamp(Workspace.ExplorerWidth, 200, 700);
        BottomPanelHeight = Math.Clamp(Workspace.BottomPanelHeight, 120, 800);
        BottomPanelOpen = Workspace.BottomPanelOpen;
        DetailsOpen = Workspace.DetailsPanelOpen;

        var detachedStates = (Workspace.DetachedWindows ?? new()).Where(d => d?.Tabs is { Count: > 0 }).ToList();
        if (Hub.Settings.Current.Startup == StartupBehavior.RestoreWorkspace && (Workspace.Tabs.Count > 0 || detachedStates.Count > 0))
        {
            var connect = Hub.Settings.Current.ReconnectRestoredTabs;
            foreach (var wt in Workspace.Tabs.Take(30))
            {
                if (CreateRestoredTab(wt) is not { } tab) continue;
                tab.IsPinned = wt.Pinned;
                Tabs.Add(tab);
                StartRestoredTab(tab, connect);
                if (tab is TextEditorViewModel editor && wt.Files is { Count: > 0 }) editor.RestoreFiles(wt.Files);
            }
            if (Tabs.Count > 0) SelectedTab = Tabs[Math.Clamp(Workspace.SelectedIndex, 0, Tabs.Count - 1)];

            // Detached windows come back with their own tabs, position and size (only when restoring the workspace).
            var restored = 0;
            foreach (var saved in detachedStates)
            {
                var first = true;
                foreach (var wt in saved.Tabs.Take(10))
                {
                    if (restored >= 20) break;
                    if (CreateRestoredTab(wt) is not { } tab) continue;
                    tab.IsPinned = wt.Pinned;
                    tab.IsDetached = true;
                    DetachedTabs.Add(tab);
                    DetachRequested?.Invoke(this, new DetachRequest(tab, null, first ? saved : null));
                    first = false;
                    restored++;
                    StartRestoredTab(tab, connect);
                }
            }
        }
        // Simple UI shows its own calm home instead of the classic Start tab.
        if (Tabs.Count == 0 && IsAdvancedUi) OpenSingleton(() => new WelcomeViewModel(this, Hub));
    }

    public void SaveWorkspace()
    {
        var main = new List<(TabViewModel Tab, WorkspaceTab Saved)>();
        foreach (var t in Tabs)
        {
            if (t is BrowserTabViewModel browser)
                main.Add((t, new WorkspaceTab { Kind = browser.WorkspaceKind!, Url = browser.RestoreUrl, Pinned = t.IsPinned }));
            else if (t is TextEditorViewModel editor && editor.RestorePaths.Count > 0)
                main.Add((t, new WorkspaceTab { Kind = "editor", Files = editor.RestorePaths.ToList(), Pinned = t.IsPinned }));
            else if (t.WorkspaceKind != null && t.Session != null)
                main.Add((t, new WorkspaceTab { SessionId = t.Session.Id, Kind = t.WorkspaceKind!, Pinned = t.IsPinned }));
        }
        Workspace.Tabs = main.Select(x => x.Saved).ToList();
        Workspace.SelectedIndex = SelectedTab is { } sel && main.Any(x => ReferenceEquals(x.Tab, sel)) ? main.FindIndex(x => ReferenceEquals(x.Tab, sel)) : 0;
        var detached = new List<DetachedWindowState>();
        foreach (var t in DetachedTabs)
        {
            WorkspaceTab? saved = t switch
            {
                BrowserTabViewModel browser => new WorkspaceTab { Kind = browser.WorkspaceKind!, Url = browser.RestoreUrl, Pinned = t.IsPinned },
                _ when t.WorkspaceKind != null && t.Session != null => new WorkspaceTab { SessionId = t.Session!.Id, Kind = t.WorkspaceKind!, Pinned = t.IsPinned },
                _ => null,
            };
            if (saved == null) continue;
            var live = CaptureDetachedWindow?.Invoke(t);
            detached.Add(new DetachedWindowState
            {
                Tabs = new List<WorkspaceTab> { saved },
                Left = live?.Left ?? double.NaN, Top = live?.Top ?? double.NaN,
                Width = live?.Width ?? 1000, Height = live?.Height ?? 660,
                Maximized = live?.Maximized ?? false,
            });
        }
        Workspace.DetachedWindows = detached;
        Workspace.ExplorerWidth = ExplorerWidth;
        Workspace.BottomPanelHeight = BottomPanelHeight;
        Workspace.BottomPanelOpen = BottomPanelOpen;
        Workspace.DetailsPanelOpen = DetailsOpen;
        try { Hub.Settings.SaveWorkspace(Workspace); }
        catch (Exception ex) { Hub.Log.Warn("workspace", "Could not save the workspace: " + ex.Message); }
    }

    partial void OnBottomPanelOpenChanged(bool value) { OnPropertyChanged(nameof(ShowBottomPanel)); SaveWorkspace(); }
    partial void OnDetailsOpenChanged(bool value) { OnPropertyChanged(nameof(ShowDetailsPanel)); SaveWorkspace(); }

    /// <summary>Asks before the window closes when connections or transfers are active. Returns false to cancel.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        foreach (var editor in Tabs.Concat(DetachedTabs).OfType<TextEditorViewModel>().Where(e => e.HasUnsavedChanges).ToList())
            if (!await editor.ConfirmDiscardAllAsync()) return false;
        var active = Tabs.Concat(DetachedTabs).Count(t => t.IsActive);
        var transfers = Hub.Transfers.ActiveCount;
        if ((active > 0 && Hub.Settings.Current.ConfirmCloseActive) || transfers > 0)
        {
            var parts = new List<string>();
            if (active > 0) parts.Add($"{active} active connection(s) will be closed");
            if (transfers > 0) parts.Add($"{transfers} transfer(s) will be paused and can be resumed next time");
            if (!await Hub.Dialogs.ConfirmAsync("Exit SessionCTRL?", string.Join("; ", parts) + ".", "Exit")) return false;
        }
        SaveWorkspace();
        return true;
    }

    /// <summary>Disposes all tabs without prompting (after <see cref="ConfirmExitAsync"/>).</summary>
    public async Task ShutdownAsync()
    {
        try { await Hub.Tftp.StopAsync(); } catch (Exception ex) { Hub.Log.Warn("shutdown", ex.Message); }
        foreach (var t in Tabs.Concat(DetachedTabs).ToList())
        {
            try
            {
                switch (t)
                {
                    case TerminalTabViewModel term:
                        foreach (var p in term.Panes) p.Dispose();
                        await term.Connection.DisposeAsync();
                        break;
                    case RdpTabViewModel rdp: rdp.Controller.Dispose(); break;
                    case FilesTabViewModel: break;
                    case PowerShellViewModel ps: ps.Dispose(); break;
                    case PingViewModel ping: ping.Dispose(); break;
                    case BrowserTabViewModel browser: browser.Dispose(); break;
                    case TextEditorViewModel editor: editor.Dispose(); break;
                }
            }
            catch (Exception ex) { Hub.Log.Warn("shutdown", ex.Message); }
        }
    }

    public void RestartApp() => RestartRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>Detach a tab; <see cref="ReturnIndex"/> is set when the window only exists for full screen and docks back on exit.
/// <see cref="Placement"/> is set when restoring a detached window from the saved workspace.</summary>
public sealed record DetachRequest(TabViewModel Tab, int? ReturnIndex, DetachedWindowState? Placement = null);

/// <summary>Enter full screen on <see cref="Monitor"/> (or the current one when <see cref="CurrentMonitor"/>), or leave it when Monitor is null.</summary>
public sealed record SessionFullScreenRequest(TabViewModel Tab, MonitorInfo? Monitor, bool CurrentMonitor, bool AllDisplays = false);
