using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows.Data;
using ADUserStatus.Core.Models;
using ADUserStatus.Core.Services;
using ADUserStatus.Infrastructure;
using SessionCTRL.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static ADUserStatus.Infrastructure.Loc;

namespace SessionCTRL.App.ViewModels;

/// <summary>One line of the "Users with issues" grid. Texts are computed on read so a language switch only needs a view refresh.</summary>
public sealed class IssueRow
{
    public IssueRow(UserIssue issue) => Issue = issue;

    public UserIssue Issue { get; }
    public IssueKind Kind => Issue.Kind;
    public int Severity => (int)Issue.Kind;
    public string Sam => Issue.SamAccountName;
    public string? DisplayName => Issue.DisplayName;
    public string? Department => Issue.Department;
    public DateTime? Since => Issue.Since;
    public string? Computer => Issue.Session?.Computer;

    public string KindText => T(Kind switch
    {
        IssueKind.LockedOut => "Issue.Locked",
        IssueKind.ExpiredPassword => Issue.MustChangePassword ? "Issue.MustChange" : "Issue.Expired",
        IssueKind.IdleSession => "Issue.Idle",
        _ => "Issue.Disabled",
    });

    public Tone Tone => Kind switch
    {
        IssueKind.LockedOut => Tone.Bad,
        IssueKind.ExpiredPassword => Tone.Warn,
        IssueKind.IdleSession => Tone.Accent,
        _ => Tone.Neutral,
    };

    public string Details => Kind switch
    {
        IssueKind.LockedOut => Issue.LockoutEndsAt is { } end
            ? F("Issue.LockedDetail", Issue.BadPasswordCount, Fmt.Relative(end))
            : F("Issue.LockedManual", Issue.BadPasswordCount),
        IssueKind.ExpiredPassword => Issue.MustChangePassword
            ? T("Pwd.MustChange")
            : F("Row.ExpiredDaysAgo", Since is { } e ? (int)Math.Truncate((DateTime.Now - e).TotalDays) : 0),
        IssueKind.IdleSession => F("Issue.IdleDetail", Issue.Session?.Computer, FromEnglish(Issue.Session?.State),
            Issue.Session?.IdleTime is { } idle ? Fmt.Span(idle) : "—", FromEnglish(Issue.Session?.KindDisplay)),
        _ => F("Issue.DisabledDetail", Fmt.DateRel(Issue.LastLogon)),
    };

    public string SinceText => Fmt.DateRel(Since);

    public bool CanUnlock => Kind == IssueKind.LockedOut;
    public bool CanEnable => Kind == IssueKind.Disabled;
    public bool CanSignOff => Kind == IssueKind.IdleSession && Issue.Session != null;
}

public enum IssueSort { Severity, IssueType, User, NewestFirst, OldestFirst, Department }

public sealed record SortOption(IssueSort Sort, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class IssuesViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _svc;
    private readonly IDialogService _dialogs;
    private readonly Action<string, Tone> _notify;
    private readonly Action<string> _openUser;
    private CancellationTokenSource? _cts;
    private Func<string?>? _statusF;
    private List<Func<string>> _warnings = new();

    public IssuesViewModel(AppServices svc, IDialogService dialogs, Action<string, Tone> notify, Action<string> openUser)
    {
        _svc = svc;
        _dialogs = dialogs;
        _notify = notify;
        _openUser = openUser;
        var s = svc.Settings;
        _includeLocked = s.IssuesLocked;
        _includeExpired = s.IssuesExpired;
        _includeDisabled = s.IssuesDisabled;
        _includeIdle = s.IssuesIdle;
        _idleHours = s.IssuesIdleHours;
        _disabledWithinDays = s.IssuesDisabledWithinDays;
        _hideSystemAccounts = s.IssuesHideSystemAccounts;
        _scopes = BuildScopes();
        _selectedScope = _scopes.FirstOrDefault(x => x.Scope == s.IssuesSessionScope) ?? _scopes[0];
        _sortOptions = BuildSorts();
        _selectedSort = _sortOptions[0];

        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = Filter;
        ApplySort();

        Loc.I.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        var scope = SelectedScope.Scope;
        var sort = SelectedSort.Sort;
        Scopes = BuildScopes();
        SelectedScope = Scopes.First(x => x.Scope == scope);
        SortOptions = BuildSorts();
        SelectedSort = SortOptions.First(x => x.Sort == sort);
        StatusText = _statusF?.Invoke();
        OnPropertyChanged(nameof(WarningsText));
        View.Refresh();
    }

    public void Dispose()
    {
        Loc.I.Changed -= OnLanguageChanged;
        _cts?.Cancel();
    }

    // ------------------------------------------------------------------ options

    [ObservableProperty] private bool _includeLocked;
    [ObservableProperty] private bool _includeExpired;
    [ObservableProperty] private bool _includeDisabled;
    [ObservableProperty] private bool _includeIdle;
    [ObservableProperty] private int _idleHours;
    [ObservableProperty] private int _disabledWithinDays;
    [ObservableProperty] private bool _hideSystemAccounts;

    private static IReadOnlyList<ScopeOption> BuildScopes() => new[]
    {
        new ScopeOption(ScanScope.ServersInDomain, T("Scope.Servers")),
        new ScopeOption(ScanScope.AllComputersInDomain, T("Scope.All")),
        new ScopeOption(ScanScope.CustomList, T("Issues.ScopeCustom")),
    };

    [ObservableProperty] private IReadOnlyList<ScopeOption> _scopes;
    [ObservableProperty] private ScopeOption _selectedScope;

    // ------------------------------------------------------------------ results, filter, sort

    public ObservableCollection<IssueRow> Rows { get; } = new();
    public ICollectionView View { get; }

    [ObservableProperty] private int _lockedCount;
    [ObservableProperty] private int _expiredCount;
    [ObservableProperty] private int _disabledCount;
    [ObservableProperty] private int _idleCount;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private bool _hasResults;

    /// <summary>-1 = all kinds, otherwise (int)IssueKind. Bound to the summary tiles.</summary>
    [ObservableProperty] private int _kindFilter = -1;
    [ObservableProperty] private string _filterText = "";

    partial void OnKindFilterChanged(int value) => View.Refresh();
    partial void OnFilterTextChanged(string value) => View.Refresh();

    private bool Filter(object o)
    {
        if (o is not IssueRow r) return false;
        if (KindFilter >= 0 && (int)r.Kind != KindFilter) return false;
        var t = FilterText?.Trim();
        if (string.IsNullOrEmpty(t)) return true;
        bool Has(string? s) => s?.Contains(t, StringComparison.CurrentCultureIgnoreCase) == true;
        return Has(r.Sam) || Has(r.DisplayName) || Has(r.Department) || Has(r.Computer) || Has(r.KindText);
    }

    private static IReadOnlyList<SortOption> BuildSorts() => new[]
    {
        new SortOption(IssueSort.Severity, T("Sort.Severity")),
        new SortOption(IssueSort.IssueType, T("Sort.IssueType")),
        new SortOption(IssueSort.User, T("Sort.User")),
        new SortOption(IssueSort.NewestFirst, T("Sort.Newest")),
        new SortOption(IssueSort.OldestFirst, T("Sort.Oldest")),
        new SortOption(IssueSort.Department, T("Sort.Department")),
    };

    [ObservableProperty] private IReadOnlyList<SortOption> _sortOptions;
    [ObservableProperty] private SortOption _selectedSort;

    partial void OnSelectedSortChanged(SortOption value) => ApplySort();

    private void ApplySort()
    {
        if (View is null || SelectedSort is null) return;
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            void By(string p, ListSortDirection d = ListSortDirection.Ascending) => View.SortDescriptions.Add(new SortDescription(p, d));
            switch (SelectedSort.Sort)
            {
                case IssueSort.Severity: By(nameof(IssueRow.Severity)); By(nameof(IssueRow.Since), ListSortDirection.Descending); break;
                case IssueSort.IssueType: By(nameof(IssueRow.KindText)); By(nameof(IssueRow.Sam)); break;
                case IssueSort.User: By(nameof(IssueRow.Sam)); By(nameof(IssueRow.Severity)); break;
                case IssueSort.NewestFirst: By(nameof(IssueRow.Since), ListSortDirection.Descending); break;
                case IssueSort.OldestFirst: By(nameof(IssueRow.Since)); break;
                case IssueSort.Department: By(nameof(IssueRow.Department)); By(nameof(IssueRow.Sam)); break;
            }
        }
    }

    public string? WarningsText => _warnings.Count == 0 ? null : string.Join("\n", _warnings.Select(w => w()));

    // ------------------------------------------------------------------ scan

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CancelCommand))]
    private bool _isScanning;

    [ObservableProperty] private int _progressDone;
    [ObservableProperty] private int _progressTotal = 1;
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private string? _statusText;

    private void SetStatus(Func<string?>? f) { _statusF = f; StatusText = f?.Invoke(); }

    private bool CanScan() => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (!IncludeLocked && !IncludeExpired && !IncludeDisabled && !IncludeIdle)
        {
            await _dialogs.ErrorAsync(T("Issues.NothingSelectedTitle"), T("Issues.NothingSelected"));
            return;
        }
        SaveOptions();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsScanning = true;
        ProgressIndeterminate = true;
        Rows.Clear();
        _warnings = new List<Func<string>>();
        OnPropertyChanged(nameof(WarningsText));
        UpdateCounts();
        var issues = new List<UserIssue>();
        var started = DateTime.Now;
        try
        {
            if (IncludeLocked || IncludeExpired || IncludeDisabled)
            {
                SetStatus(() => T("Issues.ReadingDirectory"));
                var r = await _svc.Directory.FindAccountIssuesAsync(new IssueQuery
                {
                    IncludeLocked = IncludeLocked,
                    IncludeExpiredPasswords = IncludeExpired,
                    IncludeDisabled = IncludeDisabled,
                    DisabledWithinDays = Math.Max(0, DisabledWithinDays),
                    HideSystemAccounts = HideSystemAccounts,
                }, ct);
                issues.AddRange(r.Issues);
                _warnings.AddRange(r.Warnings.Select(w => (Func<string>)(() => w)));
                Publish(issues);
            }

            if (IncludeIdle)
            {
                SetStatus(() => T("Scan.Collecting"));
                var targets = SelectedScope.Scope == ScanScope.CustomList
                    ? _svc.Settings.CustomComputers.Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList()
                    : (await _svc.Directory.GetComputersAsync(SelectedScope.Scope, ct)).ToList();
                if (targets.Count == 0) _warnings.Add(() => T("Issues.NoComputers"));
                else
                {
                    ProgressIndeterminate = false;
                    ProgressTotal = targets.Count;
                    ProgressDone = 0;
                    var progress = new Progress<ScanProgress>(p =>
                    {
                        ProgressDone = p.Completed;
                        SetStatus(() => F("Issues.ScanningSessions", p.Completed, p.Total, p.SessionsFound));
                    });
                    var minIdle = TimeSpan.FromHours(Math.Max(1, IdleHours));
                    var scan = await _svc.Sessions.FindIdleSessionsAsync(targets, minIdle, progress, ct);
                    var unreachable = scan.Errors.Count;
                    if (unreachable > 0) _warnings.Add(() => F("Issues.UnreachableComputers", unreachable));

                    // add display names / departments for the session owners
                    var names = await _svc.Directory.ResolveUsersAsync(scan.Sessions.Select(s => s.UserName), ct);
                    foreach (var s in scan.Sessions)
                    {
                        names.TryGetValue(s.UserName, out var u);
                        if (HideSystemAccounts && SystemAccounts.IsSystem(s.UserName)) continue;
                        issues.Add(new UserIssue
                        {
                            Kind = IssueKind.IdleSession,
                            SamAccountName = u?.SamAccountName ?? s.UserName,
                            DisplayName = u?.DisplayName,
                            Department = u?.Department,
                            Since = s.IdleTime is { } idle ? DateTime.Now - idle : s.LogonTime,
                            Session = s,
                        });
                    }
                }
            }

            Publish(issues);
            var elapsed = (DateTime.Now - started).TotalSeconds;
            var total = issues.Count;
            var users = issues.Select(i => i.SamAccountName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            SetStatus(() => F("Issues.Done", total, users, elapsed));
        }
        catch (OperationCanceledException) { Publish(issues); SetStatus(() => T("Scan.Cancelled")); }
        catch (Exception ex)
        {
            Publish(issues);
            SetStatus(null);
            await _dialogs.ErrorAsync(T("Issues.Failed"), ex.Message);
        }
        finally
        {
            IsScanning = false;
            ProgressIndeterminate = false;
            OnPropertyChanged(nameof(WarningsText));
        }
    }

    private void Publish(IEnumerable<UserIssue> issues)
    {
        Rows.Clear();
        foreach (var i in issues) Rows.Add(new IssueRow(i));
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        LockedCount = Rows.Count(r => r.Kind == IssueKind.LockedOut);
        ExpiredCount = Rows.Count(r => r.Kind == IssueKind.ExpiredPassword);
        DisabledCount = Rows.Count(r => r.Kind == IssueKind.Disabled);
        IdleCount = Rows.Count(r => r.Kind == IssueKind.IdleSession);
        TotalCount = Rows.Count;
        HasResults = Rows.Count > 0;
    }

    private bool CanCancel() => IsScanning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    private void SaveOptions()
    {
        var s = _svc.Settings;
        s.IssuesLocked = IncludeLocked;
        s.IssuesExpired = IncludeExpired;
        s.IssuesDisabled = IncludeDisabled;
        s.IssuesIdle = IncludeIdle;
        s.IssuesIdleHours = Math.Clamp(IdleHours, 1, 24 * 90);
        s.IssuesDisabledWithinDays = Math.Clamp(DisabledWithinDays, 0, 3650);
        s.IssuesHideSystemAccounts = HideSystemAccounts;
        s.IssuesSessionScope = SelectedScope.Scope;
        s.Save();
    }

    [RelayCommand]
    private void SetKindFilter(string? kind) => KindFilter = int.TryParse(kind, out var k) ? k : -1;

    // ------------------------------------------------------------------ row actions

    [RelayCommand]
    private void Open(IssueRow? row)
    {
        if (row != null) _openUser(row.Sam);
    }

    [RelayCommand]
    private async Task UnlockAsync(IssueRow? row)
    {
        if (row is null) return;
        if (!await _dialogs.ConfirmAsync(T("Confirm.UnlockTitle"), F("Confirm.UnlockText", row.DisplayName ?? row.Sam, row.Sam), T("Action.Unlock"), false)) return;
        await RunRowAction(row, "Unlock", () => _svc.Directory.UnlockAsync(row.Sam), F("Done.Unlocked", row.Sam));
    }

    [RelayCommand]
    private async Task EnableAsync(IssueRow? row)
    {
        if (row is null) return;
        if (!await _dialogs.ConfirmAsync(T("Confirm.EnableTitle"), F("Confirm.EnableText", row.DisplayName ?? row.Sam, row.Sam), T("Action.Enable"), false)) return;
        await RunRowAction(row, "Enable", () => _svc.Directory.EnableAsync(row.Sam), F("Done.Enabled", row.Sam));
    }

    [RelayCommand]
    private async Task SignOffAsync(IssueRow? row)
    {
        var s = row?.Issue.Session;
        if (row is null || s is null) return;
        if (!await _dialogs.ConfirmAsync(T("Logoff.Title"),
                F("Logoff.Text", s.UserName, s.Computer, FromEnglish(s.KindDisplay), s.SessionId, FromEnglish(s.State)),
                T("Sessions.SignOff"), danger: true)) return;
        var target = $"{s.UserName}@{s.Computer}#{s.SessionId}";
        await RunRowAction(row, "Sign off session", () => _svc.Sessions.LogoffAsync(s), F("Logoff.Done", 1), s.KindDisplay, target);
    }

    private async Task RunRowAction(IssueRow row, string action, Func<Task> op, string done, string? details = null, string? target = null)
    {
        target ??= row.Sam;
        try
        {
            await op();
            _svc.Audit.Write(action, target, true, details);
            Rows.Remove(row);
            UpdateCounts();
            _notify(done, Tone.Good);
        }
        catch (Exception ex)
        {
            _svc.Audit.Write(action, target, false, ex.Message);
            await _dialogs.ErrorAsync(F("Error.ActionFailed", FromEnglish(action)), ex.Message);
        }
    }

    // ------------------------------------------------------------------ export

    [RelayCommand]
    private void Export()
    {
        if (Rows.Count == 0) return;
        var fileName = $"AD-UserStatus-issues-{DateTime.Now:yyyyMMdd-HHmm}.csv";
        var path = FilePicker.Save(T("Issues.Export"), T("Issues.CsvFilter"), fileName);
        if (string.IsNullOrWhiteSpace(path)) return;
        static string Q(string? v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", new[] { T("Col.Issue"), T("Col.User"), T("Col.Name"), T("Col.Department"), T("Col.Details"), T("Col.Since") }.Select(Q)));
        foreach (var r in View.Cast<IssueRow>())
            sb.AppendLine(string.Join(",", Q(r.KindText), Q(r.Sam), Q(r.DisplayName), Q(r.Department), Q(r.Details),
                Q(r.Since?.ToString("yyyy-MM-dd HH:mm"))));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        _notify(F("Issues.Exported", View.Cast<object>().Count(), path), Tone.Good);
    }
}
