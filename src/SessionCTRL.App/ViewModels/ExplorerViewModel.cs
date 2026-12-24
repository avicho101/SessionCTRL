using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Search;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public abstract partial class ExplorerNode : ObservableObject
{
    public override string ToString() => Name ?? "";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isMultiSelected;
    partial void OnIsExpandedChanged(bool value) => ExpandedChanged(value);
    protected virtual void ExpandedChanged(bool value) { }
    public int Depth { get; init; }
    public abstract string Name { get; }
    public abstract Guid Id { get; }
    public ObservableCollection<ExplorerNode> Children { get; } = new();
}

public sealed partial class FolderNode : ExplorerNode
{
    private readonly DataStore _store;

    public FolderNode(Folder folder, DataStore store, int depth)
    {
        Folder = folder;
        _store = store;
        Depth = depth;
        IsExpanded = folder.IsExpanded;
    }

    public Folder Folder { get; }
    public override string Name => Folder.Name;
    public override Guid Id => Folder.Id;
    public bool HasDefaults => !Folder.Defaults.IsEmpty;
    [ObservableProperty] private int _sessionCount;

    protected override void ExpandedChanged(bool value)
    {
        if (Folder.IsExpanded != value)
        {
            Folder.IsExpanded = value;
            _store.SetFolderExpanded(Folder.Id, value);
        }
    }
}

public sealed partial class SessionNode : ExplorerNode
{
    public SessionNode(Session session, int depth, string? folderPath = null)
    {
        Session = session;
        Depth = depth;
        FolderPath = folderPath;
    }

    public Session Session { get; }
    public override string Name => Session.Name;
    public override Guid Id => Session.Id;
    public string? FolderPath { get; }
    public string HostLabel => Session.Port is { } p ? $"{Session.Host}:{p}" : Session.Host;
    public bool IsCiscoDevice => DeviceIdentification.IsCisco(Session.DeviceKind, Session.DetectedDevice);
    public string? DeviceIconKey => DeviceIdentification.IconKey(Session.DeviceKind, Session.DetectedDevice, Session.Protocol);
    public bool HasDeviceIcon => DeviceIconKey != null;
    public string DeviceIconBrushKey => DeviceIdentification.BrushKey(Session.DeviceKind, Session.DetectedDevice, Session.Protocol);
    public string DeviceLabel => DeviceIdentification.Label(Session.DeviceKind, Session.DetectedDevice, Session.Protocol);
    public string DeviceSummary => DeviceIdentification.Summary(Session.DeviceKind, Session.DetectedDevice, Session.Protocol);
    public string TagsText => string.Join("  ", Session.Tags.Select(t => "#" + t));
    public string ProtocolText => Session.Protocol switch
    {
        ConnectionProtocol.Rdp => "Remote Desktop (RDP)",
        ConnectionProtocol.Sftp => "SFTP / SCP",
        _ => "SSH",
    };

    /// <summary>Secondary details shown under a session row when it is selected: protocol, device, folder, tags and notes.</summary>
    public string DetailsMeta
    {
        get
        {
            var parts = new List<string> { ProtocolText };
            if (!string.IsNullOrWhiteSpace(DeviceSummary)) parts.Add(DeviceSummary);
            if (!string.IsNullOrWhiteSpace(FolderPath)) parts.Add("Folder: " + FolderPath);
            if (!string.IsNullOrWhiteSpace(TagsText)) parts.Add(TagsText);
            var notes = Session.Notes?.Trim();
            if (!string.IsNullOrEmpty(notes)) parts.Add("Notes: " + notes);
            return string.Join(", ", parts);
        }
    }
    [ObservableProperty] private ConnectionState? _state;
    [ObservableProperty] private int _score;

    public string StateText => State switch
    {
        ConnectionState.Connected => "Connected",
        ConnectionState.Connecting => "Connecting",
        ConnectionState.Reconnecting => "Reconnecting",
        ConnectionState.Failed => "Failed",
        ConnectionState.Disconnected => "Disconnected",
        _ => "",
    };

    partial void OnStateChanged(ConnectionState? value) => OnPropertyChanged(nameof(StateText));
}

/// <summary>Session explorer: folder tree, favorites, recents, fuzzy search and filters.</summary>
public sealed partial class ExplorerViewModel : ObservableObject
{
    private readonly Hub _hub;
    private readonly DispatcherTimer _rebuildTimer;
    private readonly Dictionary<Guid, SessionNode> _sessionNodes = new();

    public ExplorerViewModel(Hub hub)
    {
        _hub = hub;
        _rebuildTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _rebuildTimer.Tick += (_, _) => { _rebuildTimer.Stop(); Rebuild(); };
        hub.Store.Changed += (_, e) => { if (e.Kind is DataKind.Sessions or DataKind.Folders) Hub.OnUi(ScheduleRebuild); };
        hub.Registry.StatusChanged += (_, h) => Hub.OnUi(() => UpdateState(h.Session.Id));
        hub.Registry.Removed += (_, h) => Hub.OnUi(() => UpdateState(h.Session.Id));
        hub.Settings.Changed += (_, _) => Hub.OnUi(ScheduleRebuild);
    }

    public ObservableCollection<ExplorerNode> Roots { get; } = new();
    public ObservableCollection<SessionNode> Results { get; } = new();
    public ObservableCollection<SessionNode> Favorites { get; } = new();
    public ObservableCollection<SessionNode> Recent { get; } = new();
    public ObservableCollection<string> AllTags { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private ConnectionProtocol? _protocolFilter;
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private bool _connectedOnly;
    [ObservableProperty] private string? _tagFilter;
    [ObservableProperty] private ExplorerNode? _selectedNode;
    [ObservableProperty] private SessionNode? _selectedResult;
    [ObservableProperty] private int _totalSessions;
    [ObservableProperty] private bool _showFavorites = true;
    [ObservableProperty] private bool _showRecent = true;

    public bool IsFiltering => !string.IsNullOrWhiteSpace(SearchText) || ProtocolFilter != null || FavoritesOnly || ConnectedOnly || TagFilter != null;
    public bool IsEmpty => TotalSessions == 0 && _hub.Store.Folders.Count == 0;
    public bool NoResults => IsFiltering && Results.Count == 0;

    public int FolderCount => _hub.Store.Folders.Count;
    public int ConnectedCount => _hub.Store.Sessions.Count(s => _hub.Registry.GetSessionState(s.Id) is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting);
    public string OverviewText
    {
        get
        {
            if (TotalSessions == 0) return FolderCount == 0 ? "No sessions yet" : $"{FolderCount} folder{(FolderCount == 1 ? "" : "s")}";
            var parts = $"{TotalSessions} session{(TotalSessions == 1 ? "" : "s")} · {FolderCount} folder{(FolderCount == 1 ? "" : "s")}";
            return ConnectedCount > 0 ? $"{parts} · {ConnectedCount} active" : parts;
        }
    }

    public bool FilterAll { get => ProtocolFilter == null; set { if (value) ProtocolFilter = null; } }
    public bool FilterSsh { get => ProtocolFilter == ConnectionProtocol.Ssh; set => ProtocolFilter = value ? ConnectionProtocol.Ssh : null; }
    public bool FilterRdp { get => ProtocolFilter == ConnectionProtocol.Rdp; set => ProtocolFilter = value ? ConnectionProtocol.Rdp : null; }
    public bool FilterSftp { get => ProtocolFilter == ConnectionProtocol.Sftp; set => ProtocolFilter = value ? ConnectionProtocol.Sftp : null; }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnProtocolFilterChanged(ConnectionProtocol? value)
    {
        OnPropertyChanged(nameof(FilterAll)); OnPropertyChanged(nameof(FilterSsh)); OnPropertyChanged(nameof(FilterRdp)); OnPropertyChanged(nameof(FilterSftp));
        ApplyFilter();
    }
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilter();
    partial void OnConnectedOnlyChanged(bool value) => ApplyFilter();
    partial void OnTagFilterChanged(string? value) => ApplyFilter();

    public void ScheduleRebuild()
    {
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>Selected sessions for bulk actions: multi-selection if any, otherwise the selected session.</summary>
    public IReadOnlyList<Session> SelectedSessions
    {
        get
        {
            var multi = _sessionNodes.Values.Where(n => n.IsMultiSelected).Select(n => n.Session).ToList();
            if (multi.Count > 0) return multi;
            if (IsFiltering && SelectedResult != null) return new[] { SelectedResult.Session };
            return SelectedNode is SessionNode s ? new[] { s.Session } : Array.Empty<Session>();
        }
    }

    public void ClearMultiSelection()
    {
        foreach (var n in _sessionNodes.Values) n.IsMultiSelected = false;
    }

    public Guid? SelectedFolderId => SelectedNode switch
    {
        FolderNode f => f.Folder.Id,
        SessionNode s => s.Session.FolderId,
        _ => null,
    };

    public void Rebuild()
    {
        var store = _hub.Store;
        var folders = store.Folders;
        var sessions = store.Sessions;
        var settings = _hub.Settings.Current;
        var selectedId = SelectedNode?.Id;
        var multi = _sessionNodes.Values.Where(n => n.IsMultiSelected).Select(n => n.Id).ToHashSet();
        var folderPaths = new Dictionary<Guid, string>();
        string? PathOf(Guid? folderId)
        {
            if (folderId is not { } id) return null;
            if (!folderPaths.TryGetValue(id, out var path))
            {
                path = string.Join(" / ", _hub.Settings.Resolver.GetFolderChain(id).Select(f => f.Name));
                folderPaths[id] = path;
            }
            return path.Length > 0 ? path : null;
        }

        IEnumerable<Session> Sort(IEnumerable<Session> list) => settings.SortMode switch
        {
            SessionSortMode.Manual => list.OrderBy(s => s.SortOrder).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            SessionSortMode.Host => list.OrderBy(s => s.Host, StringComparer.OrdinalIgnoreCase),
            SessionSortMode.RecentlyUsed => list.OrderByDescending(s => s.LastConnectedUtc ?? DateTimeOffset.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => list.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        _sessionNodes.Clear();
        var byFolder = sessions.GroupBy(s => s.FolderId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.ToList());
        var foldersByParent = folders.GroupBy(f => f.ParentId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList());

        int Build(Guid parent, ICollection<ExplorerNode> target, int depth, HashSet<Guid> visited)
        {
            var count = 0;
            if (foldersByParent.TryGetValue(parent, out var subFolders))
            {
                foreach (var f in subFolders)
                {
                    if (!visited.Add(f.Id)) continue;
                    var node = new FolderNode(f, store, depth);
                    node.SessionCount = Build(f.Id, node.Children, depth + 1, visited);
                    count += node.SessionCount;
                    target.Add(node);
                }
            }
            if (byFolder.TryGetValue(parent, out var list))
            {
                foreach (var s in Sort(list))
                {
                    var n = new SessionNode(s, depth, PathOf(s.FolderId)) { State = _hub.Registry.GetSessionState(s.Id), IsMultiSelected = multi.Contains(s.Id) };
                    _sessionNodes[s.Id] = n;
                    target.Add(n);
                    count++;
                }
            }
            return count;
        }

        var roots = new List<ExplorerNode>();
        Build(Guid.Empty, roots, 0, new HashSet<Guid>());
        Roots.Clear();
        foreach (var r in roots) Roots.Add(r);
        TotalSessions = sessions.Count;

        Favorites.Clear();
        foreach (var s in sessions.Where(s => s.IsFavorite).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            Favorites.Add(new SessionNode(s, 0, PathOf(s.FolderId)) { State = _hub.Registry.GetSessionState(s.Id) });
        Recent.Clear();
        foreach (var s in sessions.Where(s => s.LastConnectedUtc != null).OrderByDescending(s => s.LastConnectedUtc).Take(settings.RecentCount))
            Recent.Add(new SessionNode(s, 0, PathOf(s.FolderId)) { State = _hub.Registry.GetSessionState(s.Id) });

        var tags = sessions.SelectMany(s => s.Tags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        if (!tags.SequenceEqual(AllTags))
        {
            AllTags.Clear();
            foreach (var t in tags) AllTags.Add(t);
        }
        if (TagFilter != null && !tags.Contains(TagFilter, StringComparer.OrdinalIgnoreCase)) TagFilter = null;

        if (selectedId is { } sel) Reselect(sel);
        ApplyFilter();
        OnPropertyChanged(nameof(IsEmpty));
        NotifyOverview();
    }

    private void NotifyOverview()
    {
        OnPropertyChanged(nameof(FolderCount));
        OnPropertyChanged(nameof(ConnectedCount));
        OnPropertyChanged(nameof(OverviewText));
    }

    public void ClearFilters()
    {
        SearchText = "";
        ProtocolFilter = null;
        FavoritesOnly = false;
        ConnectedOnly = false;
        TagFilter = null;
    }

    public void Reselect(Guid id)
    {
        foreach (var node in Flatten(Roots))
        {
            if (node.Id != id) continue;
            node.IsSelected = true;
            SelectedNode = node;
            return;
        }
    }

    public void RevealSession(Guid sessionId)
    {
        SearchText = "";
        ProtocolFilter = null;
        FavoritesOnly = false;
        ConnectedOnly = false;
        TagFilter = null;
        bool Expand(ICollection<ExplorerNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n is SessionNode s && s.Id == sessionId) { s.IsSelected = true; SelectedNode = s; return true; }
                if (n is FolderNode f && Expand(f.Children)) { f.IsExpanded = true; return true; }
            }
            return false;
        }
        Expand(Roots);
    }

    public static IEnumerable<ExplorerNode> Flatten(IEnumerable<ExplorerNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in Flatten(n.Children)) yield return c;
        }
    }

    private void ApplyFilter()
    {
        OnPropertyChanged(nameof(IsFiltering));
        Results.Clear();
        if (!IsFiltering) { OnPropertyChanged(nameof(NoResults)); return; }

        var query = SearchText.Trim();
        var paths = new Dictionary<Guid, string>();
        string PathOf(Guid? folderId)
        {
            if (folderId is not { } id) return "";
            if (paths.TryGetValue(id, out var p)) return p;
            p = string.Join(" / ", _hub.Settings.Resolver.GetFolderChain(id).Select(f => f.Name));
            paths[id] = p;
            return p;
        }

        var matches = new List<SessionNode>();
        foreach (var s in _hub.Store.Sessions)
        {
            if (ProtocolFilter is { } pf && s.Protocol != pf) continue;
            if (FavoritesOnly && !s.IsFavorite) continue;
            var state = _hub.Registry.GetSessionState(s.Id);
            if (ConnectedOnly && state is not (ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting)) continue;
            if (TagFilter != null && !s.Tags.Contains(TagFilter, StringComparer.OrdinalIgnoreCase)) continue;
            var score = 1;
            if (query.Length > 0)
            {
                var path = PathOf(s.FolderId);
                score = FuzzyMatcher.BestScore(query, (s.Name, 3), (s.Host, 2), (string.Join(' ', s.Tags), 2), (s.Settings.Username, 1), (path, 1), (s.Notes, 1));
                if (score < 0) continue;
            }
            matches.Add(new SessionNode(s, 0, PathOf(s.FolderId)) { State = state, Score = score });
        }
        foreach (var m in matches.OrderByDescending(m => m.Score).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Take(500))
            Results.Add(m);
        SelectedResult = Results.FirstOrDefault();
        OnPropertyChanged(nameof(NoResults));
    }

    private void UpdateState(Guid sessionId)
    {
        var state = _hub.Registry.GetSessionState(sessionId);
        if (_sessionNodes.TryGetValue(sessionId, out var n)) n.State = state;
        foreach (var x in Results.Concat(Favorites).Concat(Recent).Where(x => x.Id == sessionId)) x.State = state;
        if (ConnectedOnly) ApplyFilter();
        NotifyOverview();
    }
}
