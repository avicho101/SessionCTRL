using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App.ViewModels;

public sealed record ServicesFilterOption(string Key, string Label);

/// <summary>Where the Services tab is looking: this PC or a saved remote Windows computer.</summary>
public sealed class ServicesTarget
{
    public string Label { get; init; } = "";
    public bool IsLocal { get; init; }
    public string? Host { get; init; }
    public string ComputerName { get; init; } = "";
    public string? UserName { get; init; }
    public string? Password { get; init; }
    public Guid? SessionId { get; init; }
    public string LocationLabel => IsLocal ? $"LOCAL PC · {ComputerName}" : $"REMOTE PC · {ComputerName} ({Host})";
    public string ShortLocation => IsLocal ? $"{ComputerName} (local)" : $"{ComputerName} (remote)";
    public override string ToString() => Label;
}

/// <summary>
/// Services section: lists Windows services on this PC (local) or a saved remote Windows PC (over WinRM) with
/// search, status filters, details and Start/Stop/Restart actions. The header and tab title always state the
/// local or remote computer name.
/// </summary>
public sealed partial class ServicesViewModel : TabViewModel
{
    private readonly Hub _hub;
    private List<WindowsServiceInfo> _all = new();
    private bool _suppressReload;
    private CancellationTokenSource? _reloadCts;

    public ServicesViewModel(Hub hub)
    {
        _hub = hub;
        Filters = new[] { new ServicesFilterOption("all", "All"), new ServicesFilterOption("running", "Running"), new ServicesFilterOption("stopped", "Stopped") };
        _selectedFilter = Filters[0];
        RebuildTargets(null);
        _suppressReload = true;
        SelectedTarget = Targets[0];
        _suppressReload = false;
        Title = $"Services · {SelectedTarget.ShortLocation}";
        Subtitle = SelectedTarget.LocationLabel;
        _ = ReloadAsync();
    }

    public override string IconKey => "Icon.Services";
    public ObservableCollection<ServicesTarget> Targets { get; } = new();
    public ObservableCollection<WindowsServiceInfo> Services { get; } = new();
    public IReadOnlyList<ServicesFilterOption> Filters { get; }

    [ObservableProperty] private ServicesTarget? _selectedTarget;
    [ObservableProperty] private ServicesFilterOption _selectedFilter;
    [ObservableProperty] private WindowsServiceInfo? _selectedService;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _summary;
    [ObservableProperty] private string? _lastUpdated;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _actionMessage;

    public bool IsLocal => SelectedTarget?.IsLocal == true;
    public bool IsRemote => SelectedTarget is { IsLocal: false };
    public string LocationLabel => SelectedTarget?.LocationLabel ?? $"LOCAL PC · {Environment.MachineName}";
    public bool HasSelection => SelectedService != null;
    public bool ShowEmpty => !IsLoading && Services.Count == 0 && ErrorMessage == null;
    public bool ShowList => ErrorMessage == null;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public string EmptyMessage => string.IsNullOrWhiteSpace(Search) || SelectedFilter?.Key == "all" ? "No services to show." : "No services match the current search or filter.";
    public bool CanStartSelected => SelectedService is { IsRunning: false } && !IsBusy;
    public bool CanStopSelected => SelectedService is { IsRunning: true } && !IsBusy;
    public bool CanRestartSelected => SelectedService is { IsRunning: true } && !IsBusy;
    public string TargetKindHint => IsLocal
        ? "Showing services on this PC (local machine). Start/Stop/Restart need SessionCTRL to be run as administrator."
        : "Showing services on a remote PC over WinRM. The saved session credential is used when it has a password, otherwise your current Windows user.";

    partial void OnSelectedTargetChanged(ServicesTarget? value)
    {
        OnPropertyChanged(nameof(IsLocal)); OnPropertyChanged(nameof(IsRemote)); OnPropertyChanged(nameof(LocationLabel)); OnPropertyChanged(nameof(TargetKindHint));
        if (value == null) return;
        Title = $"Services · {value.ShortLocation}";
        Subtitle = value.LocationLabel;
        if (!_suppressReload) _ = ReloadAsync();
    }

    partial void OnSelectedServiceChanged(WindowsServiceInfo? value)
    {
        OnPropertyChanged(nameof(HasSelection)); OnPropertyChanged(nameof(CanStartSelected)); OnPropertyChanged(nameof(CanStopSelected)); OnPropertyChanged(nameof(CanRestartSelected));
    }

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnSelectedFilterChanged(ServicesFilterOption value) { if (value != null) ApplyFilter(); }
    partial void OnIsLoadingChanged(bool value) { OnPropertyChanged(nameof(ShowEmpty)); }
    partial void OnErrorMessageChanged(string? value) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(ShowList)); OnPropertyChanged(nameof(ShowEmpty)); }
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartSelected)); OnPropertyChanged(nameof(CanStopSelected)); OnPropertyChanged(nameof(CanRestartSelected));
    }

    private void RebuildTargets(Guid? selectSessionId)
    {
        Targets.Clear();
        Targets.Add(new ServicesTarget { Label = $"This PC — {Environment.MachineName} (local)", IsLocal = true, ComputerName = Environment.MachineName });
        foreach (var s in _hub.Store.Sessions.Where(s => !s.IsTemplate).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var resolved = _hub.Settings.Resolve(s);
            var cred = _hub.Store.GetCredential(resolved.CredentialId);
            var user = RemoteCredentialFile.FormatUserName(!string.IsNullOrWhiteSpace(resolved.Username) ? resolved.Username : cred?.Username,
                !string.IsNullOrWhiteSpace(resolved.Domain) ? resolved.Domain : cred?.Domain);
            var password = cred is { Kind: CredentialKind.Password } ? _hub.Credentials.GetPassword(cred) : null;
            Targets.Add(new ServicesTarget
            {
                Label = $"{s.Name} — {s.Host} (remote)",
                IsLocal = false,
                Host = s.Host,
                ComputerName = s.Name,
                UserName = string.IsNullOrWhiteSpace(user) ? null : user,
                Password = password,
                SessionId = s.Id,
            });
        }
        if (selectSessionId is { } id)
        {
            var match = Targets.FirstOrDefault(t => t.SessionId == id);
            if (match != null) SelectedTarget = match;
        }
    }

    /// <summary>Selects a saved session's remote computer (used by the explorer context menu "Open Services").</summary>
    public void SelectSession(Session session)
    {
        var match = Targets.FirstOrDefault(t => t.SessionId == session.Id) ?? Targets.FirstOrDefault(t => !t.IsLocal && string.Equals(t.Host, session.Host, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            RebuildTargets(session.Id);
            return;
        }
        if (ReferenceEquals(SelectedTarget, match)) _ = ReloadAsync();
        else SelectedTarget = match;
    }

    [RelayCommand] public async Task Refresh()
    {
        _suppressReload = true;
        try { RebuildTargets(SelectedTarget?.SessionId); }
        finally { _suppressReload = false; }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (_reloadCts != null) { try { _reloadCts.Cancel(); } catch (Exception) { } }
        var cts = new CancellationTokenSource();
        _reloadCts = cts;
        var target = SelectedTarget;
        if (target == null) return;
        IsLoading = true;
        ErrorMessage = null;
        ActionMessage = null;
        try
        {
            var (list, error) = await _hub.WindowsServices.ListAsync(target.Host, target.UserName, target.Password, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(target, SelectedTarget)) return;
            if (error != null)
            {
                _all = new List<WindowsServiceInfo>();
                Services.Clear();
                ErrorMessage = error;
                Summary = null;
                LastUpdated = null;
                OnPropertyChanged(nameof(ShowEmpty));
                return;
            }
            var keep = SelectedService?.Name;
            _all = list.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var running = _all.Count(s => s.IsRunning);
            Summary = $"{_all.Count} services · {running} running";
            LastUpdated = "Updated " + DateTime.Now.ToString("HH:mm:ss");
            ApplyFilter(keep);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) ErrorMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_reloadCts, cts)) { IsLoading = false; _reloadCts = null; }
        }
    }

    private void ApplyFilter(string? keepName = null)
    {
        var keep = keepName ?? SelectedService?.Name;
        var key = SelectedFilter?.Key ?? "all";
        Services.Clear();
        foreach (var s in _all)
        {
            if (key == "running" && !s.IsRunning) continue;
            if (key == "stopped" && !s.IsStopped) continue;
            if (!string.IsNullOrWhiteSpace(Search))
            {
                var q = Search.Trim();
                if (!Contains(s, q) && Core.Search.FuzzyMatcher.BestScore(q, (s.Name, 3), (s.DisplayName, 3), (s.Description ?? "", 1)) <= 0) continue;
            }
            Services.Add(s);
        }
        SelectedService = keep != null ? Services.FirstOrDefault(s => string.Equals(s.Name, keep, StringComparison.OrdinalIgnoreCase)) : null;
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private static bool Contains(WindowsServiceInfo s, string q)
        => s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
           || (s.Description ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);

    [RelayCommand] private void StartSelected() => _hub.Fire(() => ChangeStateAsync(SelectedService, "start"), "Could not start service");
    [RelayCommand] private void StopSelected() => _hub.Fire(() => ChangeStateAsync(SelectedService, "stop"), "Could not stop service");
    [RelayCommand] private void RestartSelected() => _hub.Fire(() => ChangeStateAsync(SelectedService, "restart"), "Could not restart service");

    private async Task ChangeStateAsync(WindowsServiceInfo? service, string action)
    {
        var target = SelectedTarget;
        if (service == null || target == null || IsBusy) return;
        var verb = action switch { "start" => "Start", "stop" => "Stop", _ => "Restart" };
        if (action != "start")
        {
            var where = target.LocationLabel;
            var extra = action == "stop" ? " Dependent services may stop as well." : "";
            if (!await _hub.Dialogs.ConfirmAsync($"{verb} service “{service.DisplayName}”?", $"{service.Name} on {where} ({service.State}).{extra}", verb)) return;
        }
        IsBusy = true;
        ActionMessage = $"{verb}ing {service.Name}…";
        try
        {
            var (ok, status, error) = await _hub.WindowsServices.ChangeStateAsync(target.Host, target.UserName, target.Password, service.Name, action);
            if (!ok)
            {
                ActionMessage = null;
                _hub.Notify.Error($"{verb} failed for {service.Name} on {target.LocationLabel}", error);
                return;
            }
            _hub.Notify.Success($"{service.Name}: {(string.IsNullOrEmpty(status) ? action + " requested" : status)}", $"{target.LocationLabel}");
            _hub.Audit.Record(AuditKind.SessionChanged, $"{verb} service {service.Name} on {target.LocationLabel}");
        }
        finally
        {
            IsBusy = false;
            ActionMessage = null;
        }
        await ReloadAsync();
    }

    public override void Focus() { }
}
