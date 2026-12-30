using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

/// <summary>One friendly card on the Simple UI home: a saved connection without folders, tags or advanced chrome.</summary>
public sealed class SimpleConnectionCard
{
    public SimpleConnectionCard(Session session) => Session = session;

    public Session Session { get; }
    public Guid Id => Session.Id;
    public string Name => string.IsNullOrWhiteSpace(Session.Name)
        ? (string.IsNullOrWhiteSpace(Session.Host) ? "Untitled connection" : Session.Host)
        : Session.Name;
    public string HostLabel => Session.Port is { } p ? $"{Session.Host}:{p}" : Session.Host;
    public string ProtocolLabel => Session.Protocol switch
    {
        ConnectionProtocol.Rdp => "Remote Desktop",
        ConnectionProtocol.Sftp => "File Transfer",
        _ => "SSH Terminal",
    };
    public bool IsFavorite => Session.IsFavorite;
    public string? Notes => string.IsNullOrWhiteSpace(Session.Notes) ? null : Session.Notes;
    public string ToolTip => $"{ProtocolLabel} - {HostLabel}";

    private string SearchBlob => string.Join(' ', Name, HostLabel, ProtocolLabel, Session.Notes ?? "", string.Join(' ', Session.Tags));

    public bool Matches(string query)
    {
        foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!SearchBlob.Contains(word, StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }
}

/// <summary>
/// View model for the Simple UI home: a calm launcher with four friendly actions and the saved connections.
/// All advanced sessions, tools, vault, logs and panels stay in Advanced UI; open tabs remain untouched when
/// switching modes so nothing is lost.
/// </summary>
public sealed partial class SimpleHomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly List<SimpleConnectionCard> _all = new();

    public SimpleHomeViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        hub.Store.Changed += (_, e) =>
        {
            if (e.Kind is DataKind.Sessions or DataKind.Folders) Hub.OnUi(Refresh);
        };
        Refresh();
    }

    public ObservableCollection<SimpleConnectionCard> Connections { get; } = new();

    [ObservableProperty] private string _searchText = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public bool IsEmpty => _all.Count == 0;
    public bool HasConnections => _all.Count > 0;
    public bool HasVisibleConnections => Connections.Count > 0;
    public bool NoMatches => _all.Count > 0 && Connections.Count == 0;
    public string CountText => _all.Count == 1 ? "1 saved connection" : $"{_all.Count} saved connections";

    public void Refresh()
    {
        _all.Clear();
        foreach (var session in _hub.Store.Sessions)
            if (!string.IsNullOrWhiteSpace(session.Host))
                _all.Add(new SimpleConnectionCard(session));

        _all.Sort(CompareCards);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasConnections));
        OnPropertyChanged(nameof(CountText));
        ApplyFilter();
    }

    private static int CompareCards(SimpleConnectionCard a, SimpleConnectionCard b)
    {
        var favorite = b.IsFavorite.CompareTo(a.IsFavorite);
        if (favorite != 0) return favorite;
        var recent = (b.Session.LastConnectedUtc ?? DateTimeOffset.MinValue).CompareTo(a.Session.LastConnectedUtc ?? DateTimeOffset.MinValue);
        if (recent != 0) return recent;
        return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        Connections.Clear();
        foreach (var card in _all)
            if (query.Length == 0 || card.Matches(query))
                Connections.Add(card);
        OnPropertyChanged(nameof(HasVisibleConnections));
        OnPropertyChanged(nameof(NoMatches));
    }

    [RelayCommand] private void NewRdp() => _main.NewSession(ConnectionProtocol.Rdp);
    [RelayCommand] private void NewSsh() => _main.NewSession(ConnectionProtocol.Ssh);
    [RelayCommand] private void NewSftp() => _main.NewSession(ConnectionProtocol.Sftp);
    [RelayCommand] private void OpenShortcuts() => _main.OpenShortcuts();
    [RelayCommand] private void OpenBrowser() => _main.OpenBrowserTab();
    [RelayCommand] private void OpenSettings() => _main.OpenSettings(null);
    [RelayCommand] private void OpenAdvanced() => _main.SwitchToAdvancedUi();
    [RelayCommand] private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void Connect(SimpleConnectionCard? card)
    {
        if (card != null && _hub.Store.GetSession(card.Id) is { } session)
            _main.Connect(session);
    }

    [RelayCommand]
    private void Edit(SimpleConnectionCard? card)
    {
        if (card != null) _main.EditSession(card.Id);
    }

    [RelayCommand]
    private void Delete(SimpleConnectionCard? card) => _hub.Fire(async () =>
    {
        if (card == null || _hub.Store.GetSession(card.Id) is not { } session) return;
        var active = _hub.Registry.GetSessionState(session.Id) is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.Reconnecting;
        var dialog = new ConfirmDialog
        {
            Title = "Delete connection: " + session.Name,
            Message = (active ? "It is connected; open tabs stay connected until closed. " : "") + "The saved connection is removed. Credential profiles are kept.",
            PrimaryText = "Delete",
            IsDanger = true,
        };
        if ((await _hub.Dialogs.ShowAsync(dialog))?.Confirmed != true) return;
        _hub.Store.DeleteSessions(new[] { session.Id });
        _hub.Audit.Record(AuditKind.SessionChanged, $"Deleted {session.Name} from Simple UI");
    });
}
