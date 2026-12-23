using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Data;
using ADUserStatus.Core;
using ADUserStatus.Core.Models;
using ADUserStatus.Core.Services;
using ADUserStatus.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static ADUserStatus.Infrastructure.Loc;

namespace SessionCTRL.App.ViewModels;

public sealed record ScopeOption(ScanScope Scope, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class LookupViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _svc;
    private readonly IDialogService _dialogs;
    private readonly Action<string, Tone> _notify;
    private CancellationTokenSource? _typeahead;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _loadCts;
    private DomainInfo? _domain;

    // Texts that must re-render when the language changes are kept as generators.
    private Func<string?>? _notFoundF, _eventsNoteF, _scanStatusF;

    public LookupViewModel(AppServices svc, IDialogService dialogs, Action<string, Tone> notify)
    {
        _svc = svc;
        _dialogs = dialogs;
        _notify = notify;
        _scopes = BuildScopes();
        _selectedScope = _scopes.First(s => s.Scope == svc.Settings.DefaultScope);
        CustomComputers = svc.Settings.CustomComputers;
        IncludeLockoutSources = svc.Settings.IncludeLockoutSources;
        svc.Reconnected += OnReconnected;
        Loc.I.Changed += OnLanguageChanged;
    }

    private void OnReconnected() => _domain = null;

    public void Dispose()
    {
        Loc.I.Changed -= OnLanguageChanged;
        _svc.Reconnected -= OnReconnected;
        _typeahead?.Cancel();
        _scanCts?.Cancel();
        _loadCts?.Cancel();
    }

    private void OnLanguageChanged()
    {
        var scope = SelectedScope.Scope;
        Scopes = BuildScopes();
        SelectedScope = Scopes.First(s => s.Scope == scope);
        NotFoundText = _notFoundF?.Invoke();
        EventsNote = _eventsNoteF?.Invoke();
        ScanStatusText = _scanStatusF?.Invoke();
        BuildRows();
        // re-render grid cells (dates, translated states)
        LockoutEvents = LockoutEvents.ToList();
        DcInfo = DcInfo.ToList();
        CollectionViewSource.GetDefaultView(Sessions).Refresh();
        CollectionViewSource.GetDefaultView(ScanErrors).Refresh();
    }

    private void SetNotFound(Func<string?>? f) { _notFoundF = f; NotFoundText = f?.Invoke(); }
    private void SetEventsNote(Func<string?>? f) { _eventsNoteF = f; EventsNote = f?.Invoke(); }
    private void SetScanStatus(Func<string?>? f) { _scanStatusF = f; ScanStatusText = f?.Invoke(); }

    // ------------------------------------------------------------------ search

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _showSuggestions;
    public ObservableCollection<UserSearchResult> Suggestions { get; } = new();

    partial void OnSearchTextChanged(string value) => _ = TypeaheadAsync(value);

    private async Task TypeaheadAsync(string text)
    {
        _typeahead?.Cancel();
        var cts = _typeahead = new CancellationTokenSource();
        if (text.Trim().Length < 2 || text == Status?.SamAccountName) { ShowSuggestions = false; return; }
        try
        {
            await Task.Delay(350, cts.Token);
            var results = await _svc.Directory.SearchUsersAsync(text, 12, cts.Token);
            if (cts.IsCancellationRequested) return;
            Suggestions.Clear();
            foreach (var r in results) Suggestions.Add(r);
            ShowSuggestions = Suggestions.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch { ShowSuggestions = false; /* typeahead failures are silent; explicit search reports errors */ }
    }

    public void PickSuggestion(UserSearchResult value)
    {
        ShowSuggestions = false;
        _ = LoadAsync(value.SamAccountName);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        _typeahead?.Cancel();
        ShowSuggestions = false;
        if (string.IsNullOrWhiteSpace(SearchText)) return;
        await LoadAsync(SearchText);
    }

    [RelayCommand]
    private void CloseSuggestions() => ShowSuggestions = false;

    // ------------------------------------------------------------------ account status

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus), nameof(Initials))]
    [NotifyCanExecuteChangedFor(nameof(UnlockCommand), nameof(EnableCommand), nameof(ResetPasswordCommand), nameof(RefreshCommand), nameof(ScanCommand))]
    private AccountStatus? _status;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isDcLoading;
    [ObservableProperty] private bool _isEventsLoading;
    [ObservableProperty] private string? _notFoundText;
    [ObservableProperty] private string? _eventsNote;
    [ObservableProperty] private string? _lastLockoutSource;
    [ObservableProperty] private IReadOnlyList<StatusChip> _chips = Array.Empty<StatusChip>();
    [ObservableProperty] private IReadOnlyList<InfoRow> _accountRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<InfoRow> _lockoutRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<InfoRow> _passwordRows = Array.Empty<InfoRow>();
    [ObservableProperty] private IReadOnlyList<LockoutEvent> _lockoutEvents = Array.Empty<LockoutEvent>();
    [ObservableProperty] private IReadOnlyList<DcAccountInfo> _dcInfo = Array.Empty<DcAccountInfo>();
    [ObservableProperty] private string? _disabledBy;
    [ObservableProperty] private int _selectedTab;

    public bool HasStatus => Status != null;

    public string Initials
    {
        get
        {
            var name = Status?.DisplayName ?? Status?.SamAccountName ?? "";
            var parts = name.Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length switch { 0 => "?", 1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(), _ => $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant() };
        }
    }

    /// <summary>Called from other pages (e.g. Users with issues) to show a user.</summary>
    public Task OpenUserAsync(string sam)
    {
        _typeahead?.Cancel();
        ShowSuggestions = false;
        SelectedTab = 0;
        return LoadAsync(sam);
    }

    private async Task LoadAsync(string sam, bool keepSessions = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        SetNotFound(null);
        try
        {
            _domain ??= await _svc.Directory.GetDomainInfoAsync(ct);
            var s = await _svc.Directory.GetAccountStatusAsync(sam, ct);
            if (ct.IsCancellationRequested) return;
            if (s is null)
            {
                Status = null;
                var name = AdUtil.NormalizeLogonName(sam);
                var domain = _domain.Name;
                SetNotFound(() => F("Lookup.NotFound", name, domain));
                return;
            }
            var sameUser = Status?.SamAccountName.Equals(s.SamAccountName, StringComparison.OrdinalIgnoreCase) == true;
            if (!sameUser || !keepSessions) { Sessions.Clear(); ScanErrors.Clear(); SetScanStatus(null); }
            if (!sameUser) { DisabledBy = null; LastLockoutSource = null; LockoutEvents = Array.Empty<LockoutEvent>(); }
            Status = s;
            _typeahead?.Cancel();
            SearchText = s.SamAccountName;
            ShowSuggestions = false;
            BuildRows();
            _ = LoadDcInfoAsync(s.SamAccountName, ct);
            _ = LoadEventsAsync(s, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await _dialogs.ErrorAsync(T("Lookup.ReadFailed"), ex.Message);
        }
        finally { if (_loadCts == cts) IsLoading = false; }
    }

    private async Task LoadDcInfoAsync(string sam, CancellationToken ct)
    {
        IsDcLoading = true;
        try
        {
            var dcs = await _svc.Directory.GetPerDcInfoAsync(sam, ct);
            if (!ct.IsCancellationRequested) { DcInfo = dcs; BuildRows(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _notify(F("Lookup.PerDcFailed", ex.Message), Tone.Warn); }
        finally { IsDcLoading = false; }
    }

    private async Task LoadEventsAsync(AccountStatus s, CancellationToken ct)
    {
        IsEventsLoading = true;
        SetEventsNote(null);
        try
        {
            var days = Math.Max(1, _svc.Settings.EventLookBackDays);
            var ev = await _svc.Directory.GetSecurityEventsAsync(s, TimeSpan.FromDays(days), ct);
            if (ct.IsCancellationRequested) return;
            LockoutEvents = ev.Lockouts;
            DisabledBy = ev.DisabledBy;
            LastLockoutSource = ev.Lockouts.FirstOrDefault()?.CallerComputer;
            var errors = ev.Errors.ToList();
            var count = ev.Lockouts.Count;
            SetEventsNote(() => errors.Count > 0
                ? string.Join("\n", errors) + "\n" + T("Events.NeedRights")
                : count == 0 ? F("Events.None", days) : null);
            BuildRows();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { var m = ex.Message; SetEventsNote(() => m); }
        finally { IsEventsLoading = false; }
    }

    private void BuildRows()
    {
        var s = Status;
        if (s is null) return;
        var d = _domain;
        const string dash = "—";

        var chips = new List<StatusChip>
        {
            s.IsEnabled ? new(T("State.Enabled"), Tone.Good, Glyphs.Check) : new(T("State.Disabled"), Tone.Bad, Glyphs.Cancel),
            s.IsLockedOut ? new(T("State.LockedOut"), Tone.Bad, Glyphs.Lock) : new(T("State.NotLocked"), Tone.Good, Glyphs.Unlock),
        };
        if (s.MustChangePasswordAtNextLogon) chips.Add(new(T("Chip.MustChange"), Tone.Warn, Glyphs.Key));
        else if (s.IsPasswordExpired) chips.Add(new(T("Chip.PwdExpired"), Tone.Bad, Glyphs.Key));
        else if (s.PasswordNeverExpires) chips.Add(new(T("Chip.PwdNeverExpires"), Tone.Neutral, Glyphs.Info));
        else if (s.DaysUntilPasswordExpires is <= 7) chips.Add(new(F("Chip.PwdExpiresIn", s.DaysUntilPasswordExpires), Tone.Warn, Glyphs.Warning));
        else chips.Add(new(T("Chip.PwdValid"), Tone.Good, Glyphs.Key));
        if (s.IsAccountExpired) chips.Add(new(T("Chip.AccountExpired"), Tone.Bad, Glyphs.Calendar));
        Chips = chips;

        var lastLogon = new[] { s.LastLogon, s.LastLogonTimestamp }.Concat(DcInfo.Select(x => x.LastLogon)).Max();
        var reading = T("Row.ReadingLog");

        AccountRows = new List<InfoRow>
        {
            new(T("Common.Status"), s.IsEnabled ? T("State.Enabled") : T("State.Disabled"), s.IsEnabled ? Tone.Good : Tone.Bad),
            new(T("Row.DisabledOn"), s.IsEnabled ? dash : s.DisabledAt is { } da ? Fmt.DateRel(da) : T("Common.Unknown"), s.IsEnabled ? Tone.Normal : Tone.Bad,
                T("Row.DisabledOnHint")),
            new(T("Row.DisabledBy"), s.IsEnabled ? dash : DisabledBy ?? (IsEventsLoading ? reading : T("Row.NotInLog"))),
            new(T("Row.AccountExpires"), s.AccountExpires is { } ae ? Fmt.DateRel(ae) : T("Common.Never"), s.IsAccountExpired ? Tone.Bad : Tone.Normal),
            new(T("Row.LastLogon"), Fmt.DateRel(lastLogon)),
            new(T("Row.Created"), Fmt.Date(s.WhenCreated)),
            new(T("Row.LastModified"), Fmt.DateRel(s.WhenChanged)),
        };

        var lockRows = new List<InfoRow>
        {
            new(T("Common.Status"), s.IsLockedOut ? T("State.LockedOut") : T("State.NotLocked"), s.IsLockedOut ? Tone.Bad : Tone.Good),
            new(T("Row.LockedAt"), s.IsLockedOut ? Fmt.DateRel(s.LockoutTime) : dash, s.IsLockedOut ? Tone.Bad : Tone.Normal),
            new(T("Row.AutoUnlock"), !s.IsLockedOut ? dash : s.LockoutEndsAt is { } le ? Fmt.DateRel(le)
                : d?.LockoutDuration == TimeSpan.MaxValue ? T("Row.OnlyAdmin") : dash),
            new(T("Row.LockoutSource"), LastLockoutSource ?? (IsEventsLoading ? reading : dash),
                LastLockoutSource != null && s.IsLockedOut ? Tone.Bad : Tone.Normal, T("Row.LockoutSourceHint")),
            new(T("Row.BadPwdCount"), BadPwdText(s), s.BadPasswordCount > 0 ? Tone.Warn : Tone.Normal),
            new(T("Row.LastBadPwd"), Fmt.DateRel(DcInfo.Select(x => x.LastBadPasswordAttempt).Append(s.LastBadPasswordAttempt).Max())),
        };
        if (d != null)
            lockRows.Add(new(T("Row.DomainPolicy"), d.LockoutThreshold == 0 ? T("Row.LockoutDisabled")
                : F("Row.PolicyValue", d.LockoutThreshold, Fmt.Duration(d.LockoutDuration))));
        LockoutRows = lockRows;

        string pwdStatus; Tone pwdTone;
        if (s.MustChangePasswordAtNextLogon) { pwdStatus = T("Pwd.MustChange"); pwdTone = Tone.Warn; }
        else if (s.IsPasswordExpired) { pwdStatus = T("Pwd.Expired"); pwdTone = Tone.Bad; }
        else if (s.PasswordNeverExpires) { pwdStatus = T("Pwd.NeverExpires"); pwdTone = Tone.Neutral; }
        else { pwdStatus = T("Pwd.Valid"); pwdTone = s.DaysUntilPasswordExpires <= 7 ? Tone.Warn : Tone.Good; }

        PasswordRows = new List<InfoRow>
        {
            new(T("Common.Status"), pwdStatus, pwdTone),
            new(T("Row.LastSet"), s.PasswordLastSet is null ? (s.MustChangePasswordAtNextLogon ? T("Row.ResetMustChange") : T("Common.Never")) : Fmt.DateRel(s.PasswordLastSet)),
            new(s.IsPasswordExpired && !s.MustChangePasswordAtNextLogon ? T("Row.ExpiredOn") : T("Row.ExpiresOn"),
                s.PasswordNeverExpires ? T("Common.Never") : Fmt.DateRel(s.PasswordExpiresAt), s.IsPasswordExpired ? Tone.Bad : Tone.Normal),
            new(T("Row.DaysRemaining"), s.PasswordNeverExpires || s.DaysUntilPasswordExpires is null ? dash
                : s.DaysUntilPasswordExpires < 0 ? F("Row.ExpiredDaysAgo", -s.DaysUntilPasswordExpires) : F("Row.Days", s.DaysUntilPasswordExpires),
                pwdTone == Tone.Good ? Tone.Normal : pwdTone),
            new(T("Row.NeverExpires"), s.PasswordNeverExpires ? T("Common.Yes") : T("Common.No")),
            new(T("Row.UserCanChange"), s.PasswordCannotChange ? T("Common.No") : T("Common.Yes")),
            new(T("Row.MaxPwdAge"), d is null || d.MaxPasswordAge == TimeSpan.Zero || d.MaxPasswordAge == TimeSpan.MaxValue
                ? dash : F("Row.MaxPwdAgeValue", (int)d.MaxPasswordAge.TotalDays)),
        };
    }

    private string BadPwdText(AccountStatus s)
    {
        var pdc = DcInfo.FirstOrDefault(x => x.IsPdcEmulator && x.Reachable);
        var count = pdc?.BadPasswordCount ?? s.BadPasswordCount;
        var t = _domain?.LockoutThreshold ?? 0;
        return t > 0 ? F("Row.BadPwdOf", count, t) : count.ToString();
    }

    // ------------------------------------------------------------------ actions

    private bool CanUnlock() => Status is { IsLockedOut: true } || Status?.BadPasswordCount > 0;
    private bool CanEnable() => Status is { IsEnabled: false };
    private bool CanAct() => Status != null;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task RefreshAsync() => Status is null ? Task.CompletedTask : LoadAsync(Status.SamAccountName, keepSessions: true);

    [RelayCommand(CanExecute = nameof(CanUnlock))]
    private async Task UnlockAsync()
    {
        var s = Status!;
        if (!await _dialogs.ConfirmAsync(T("Confirm.UnlockTitle"), F("Confirm.UnlockText", s.DisplayName ?? s.SamAccountName, s.SamAccountName) + "\n\n" +
                (LastLockoutSource is { } src ? F("Confirm.UnlockTip", src) : ""),
                T("Action.Unlock"), danger: false)) return;
        await RunActionAsync("Unlock", s.SamAccountName, () => _svc.Directory.UnlockAsync(s.SamAccountName), F("Done.Unlocked", s.SamAccountName));
    }

    [RelayCommand(CanExecute = nameof(CanEnable))]
    private async Task EnableAsync()
    {
        var s = Status!;
        if (!await _dialogs.ConfirmAsync(T("Confirm.EnableTitle"), F("Confirm.EnableText", s.DisplayName ?? s.SamAccountName, s.SamAccountName) +
                (s.DisabledAt is { } d ? "\n\n" + F("Confirm.DisabledSince", Fmt.Date(d)) : ""), T("Action.Enable"), danger: false)) return;
        await RunActionAsync("Enable", s.SamAccountName, () => _svc.Directory.EnableAsync(s.SamAccountName), F("Done.Enabled", s.SamAccountName));
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ResetPasswordAsync()
    {
        var s = Status!;
        var r = await _dialogs.ResetPasswordAsync(s.DisplayName ?? s.SamAccountName, s.SamAccountName, s.IsLockedOut);
        if (r is null) return;
        var text = F("Done.Reset", s.SamAccountName) +
                   (r.MustChange ? " " + T("Done.ResetMustChange") : "") +
                   (r.Unlock ? " " + T("Done.ResetUnlocked") : "");
        await RunActionAsync("Reset password", s.SamAccountName,
            () => _svc.Directory.ResetPasswordAsync(s.SamAccountName, r.Password, r.MustChange, r.Unlock),
            text, $"mustChange={r.MustChange}, unlock={r.Unlock}");
    }

    /// <param name="action">English action name – stored in the audit log as-is, translated for display.</param>
    private async Task RunActionAsync(string action, string target, Func<Task> op, string successText, string? details = null)
    {
        IsLoading = true;
        try
        {
            await op();
            _svc.Audit.Write(action, target, true, details);
            _notify(successText, Tone.Good);
        }
        catch (Exception ex)
        {
            _svc.Audit.Write(action, target, false, ex.Message);
            await _dialogs.ErrorAsync(F("Error.ActionFailed", FromEnglish(action)), ex.Message + (ex is UnauthorizedAccessException || ex.Message.Contains("Access", StringComparison.OrdinalIgnoreCase)
                ? "\n\n" + T("Error.NoPermission") : ""));
        }
        finally { IsLoading = false; }
        await LoadAsync(target, keepSessions: true);
    }

    // ------------------------------------------------------------------ sessions

    private static IReadOnlyList<ScopeOption> BuildScopes() => new[]
    {
        new ScopeOption(ScanScope.ServersInDomain, T("Scope.Servers")),
        new ScopeOption(ScanScope.AllComputersInDomain, T("Scope.All")),
        new ScopeOption(ScanScope.CustomList, T("Scope.Custom")),
    };

    [ObservableProperty] private IReadOnlyList<ScopeOption> _scopes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomScope))]
    private ScopeOption _selectedScope;

    [ObservableProperty] private string _customComputers = "";
    [ObservableProperty] private bool _includeLockoutSources = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CancelScanCommand))]
    private bool _isScanning;

    [ObservableProperty] private int _scanDone;
    [ObservableProperty] private int _scanTotal = 1;
    [ObservableProperty] private string? _scanStatusText;

    public bool IsCustomScope => SelectedScope?.Scope == ScanScope.CustomList;
    public ObservableCollection<UserSession> Sessions { get; } = new();
    public ObservableCollection<ScanError> ScanErrors { get; } = new();

    private bool CanScan() => Status != null && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        var sam = Status!.SamAccountName;
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        IsScanning = true;
        Sessions.Clear();
        ScanErrors.Clear();
        ScanDone = 0;
        ScanTotal = 1;
        SetScanStatus(() => T("Scan.Collecting"));
        _svc.Settings.DefaultScope = SelectedScope.Scope;
        _svc.Settings.CustomComputers = CustomComputers;
        _svc.Settings.IncludeLockoutSources = IncludeLockoutSources;
        _svc.Settings.Save();
        try
        {
            var targets = new List<string>();
            if (SelectedScope.Scope == ScanScope.CustomList)
                targets.AddRange(CustomComputers.Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            else
                targets.AddRange(await _svc.Directory.GetComputersAsync(SelectedScope.Scope, ct));
            if (IncludeLockoutSources)
                targets.AddRange(LockoutEvents.Select(e => e.CallerComputer).Where(c => !string.IsNullOrWhiteSpace(c) && !c.StartsWith("(")));
            targets = targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (targets.Count == 0) { SetScanStatus(() => T("Scan.NoComputers")); return; }

            if (targets.Count > 1500 && !await _dialogs.ConfirmAsync(T("Scan.LargeTitle"), F("Scan.LargeText", targets.Count), T("Scan.Scan"), false))
            { SetScanStatus(null); return; }

            ScanTotal = targets.Count;
            var progress = new Progress<ScanProgress>(p =>
            {
                ScanDone = p.Completed;
                SetScanStatus(() => F("Scan.Progress", p.Completed, p.Total, p.SessionsFound));
            });
            var result = await _svc.Sessions.FindSessionsAsync(sam, targets, progress, ct);
            foreach (var s in UserSession.DisplayOrder(result.Sessions)) Sessions.Add(s);
            foreach (var e in result.Errors) ScanErrors.Add(e);
            ScanDone = ScanTotal;
            var computers = result.Sessions.Select(x => x.Computer).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            SetScanStatus(() => F("Scan.Done", result.Sessions.Count, computers, result.ComputersScanned, result.Duration.TotalSeconds) +
                                (result.Errors.Count > 0 ? F("Scan.DoneErrors", result.Errors.Count) : ""));
        }
        catch (OperationCanceledException) { SetScanStatus(() => T("Scan.Cancelled")); }
        catch (Exception ex) { SetScanStatus(null); await _dialogs.ErrorAsync(T("Scan.Failed"), ex.Message); }
        finally { IsScanning = false; }
    }

    private bool CanCancelScan() => IsScanning;

    [RelayCommand(CanExecute = nameof(CanCancelScan))]
    private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private async Task LogoffAsync(UserSession? session)
    {
        if (session is null) return;
        if (!await _dialogs.ConfirmAsync(T("Logoff.Title"),
                F("Logoff.Text", session.UserName, session.Computer, FromEnglish(session.KindDisplay), session.SessionId, FromEnglish(session.State)),
                T("Sessions.SignOff"), danger: true)) return;
        await LogoffManyAsync(new[] { session });
    }

    [RelayCommand]
    private async Task LogoffSelectedAsync(IList? selected)
    {
        var list = selected?.OfType<UserSession>().ToList() ?? new();
        if (list.Count == 0) list = Sessions.ToList();
        if (list.Count == 0) return;
        if (!await _dialogs.ConfirmAsync(T("Logoff.ManyTitle"),
                F("Logoff.ManyText", Status?.SamAccountName, list.Count, list.Select(s => s.Computer).Distinct().Count()) + "\n\n" +
                string.Join("\n", list.Take(12).Select(s => $"•  {s.Computer}  ({FromEnglish(s.KindDisplay)}, {FromEnglish(s.State)})")) +
                (list.Count > 12 ? "\n" + F("Logoff.More", list.Count - 12) : "") + "\n\n" + T("Logoff.ManyLoss"),
                T("Logoff.All"), danger: true)) return;
        await LogoffManyAsync(list);
    }

    private async Task LogoffManyAsync(IReadOnlyList<UserSession> sessions)
    {
        var ok = 0;
        var failures = new List<string>();
        foreach (var s in sessions)
        {
            var target = $"{s.UserName}@{s.Computer}#{(s.Kind == SessionKind.FileShare ? "smb:" + s.ClientName : s.SessionId)}";
            try
            {
                await _svc.Sessions.LogoffAsync(s);
                _svc.Audit.Write(s.Kind == SessionKind.FileShare ? "Close SMB session" : "Sign off session", target, true, s.KindDisplay);
                Sessions.Remove(s);
                ok++;
            }
            catch (Exception ex)
            {
                _svc.Audit.Write("Sign off session", target, false, ex.Message);
                failures.Add($"{s.Computer}: {ex.Message}");
            }
        }
        if (failures.Count == 0) _notify(F("Logoff.Done", ok), Tone.Good);
        else await _dialogs.ErrorAsync(T("Logoff.SomeFailed"), F("Logoff.SomeFailedText", ok, failures.Count) + "\n\n" + string.Join("\n", failures));
    }
}
