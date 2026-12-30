using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Vault;
using VaultTags = SessionCTRL.Core.Vault.TagList;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public sealed record VaultHealthFilterOption(string Key, string Label, string ToolTip)
{
    public override string ToString() => Label;
}
public sealed record VaultSortOption(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row in the password vault list with computed health metadata (never keeps the plaintext password).</summary>
public sealed partial class CredentialRow : ObservableObject
{
    public override string ToString() => Name ?? "";

    public CredentialRow(CredentialProfile p, bool hasPassword, int usage, CredentialHealthResult? health)
    {
        Profile = p;
        HasPassword = hasPassword;
        Usage = usage;
        Health = health;
    }

    public CredentialProfile Profile { get; }
    public bool HasPassword { get; }
    public int Usage { get; }
    public CredentialHealthResult? Health { get; }
    public string Name => Profile.Name;
    public string KindText => CredentialDialog.KindLabel(Profile.Kind);
    public string User => string.IsNullOrEmpty(Profile.Domain) ? Profile.Username ?? "" : $"{Profile.Domain}\\{Profile.Username}";
    public string Username => Profile.Username ?? "";
    public string Url => Profile.Url ?? "";
    public string Folder => Profile.Folder ?? "";
    public string FolderText => string.IsNullOrWhiteSpace(Profile.Folder) ? "No folder" : Profile.Folder!;
    public string TagsText => VaultTags.Format(Profile.Tags);
    public bool HasUrl => !string.IsNullOrWhiteSpace(Profile.Url);
    public bool HasFolder => !string.IsNullOrWhiteSpace(Profile.Folder);
    public bool HasPasswordStored => HasPassword;
    public bool IsFavorite => Profile.IsFavorite;
    public string FavoriteGlyph => Profile.IsFavorite ? "★" : "☆";
    public string FavoriteLabel => Profile.IsFavorite ? "Remove from favorites" : "Add to favorites";
    public int UsageCount => Usage;
    public string UsageText => Usage == 0 ? "Not used" : Usage == 1 ? "1 session" : $"{Usage} sessions";
    public string SecretText => Profile.Kind switch
    {
        CredentialKind.Password => HasPassword ? "Password saved" : "No password saved",
        CredentialKind.PrivateKey => "Key in vault",
        CredentialKind.Agent => "Keys in agent",
        _ => "Asked on connect",
    };
    public string HealthLabel => Health?.Label ?? (Profile.Kind == CredentialKind.Password ? "No password" : KindText);
    public string StrengthText => Health?.StrengthLabel ?? KindText;
    public string HealthDetail => Health?.Detail ?? "Password health applies to saved Password credentials.";
    public string ChangedText => (Profile.PasswordChangedUtc ?? Profile.UpdatedUtc).ToLocalTime().ToString("d");
    public string PasswordAgeText => Health == null ? "" : Health.Flags.HasFlag(PasswordHealthFlags.Missing) ? "No password saved" : Health.AgeDays == 0 ? "Changed today" : $"Changed {Health.AgeDays} days ago";
    public string ChangedFullText => Profile.PasswordChangedUtc is { } pc ? pc.ToLocalTime().ToString("g") : "Never / no password";
    public string CreatedFullText => Profile.CreatedUtc.ToLocalTime().ToString("g");
    public string LastUsedText => Profile.LastUsedUtc is { } lu ? lu.ToLocalTime().ToString("g") : "Never";
    public string NotesText => string.IsNullOrWhiteSpace(Profile.Notes) ? "" : Profile.Notes!;
    public string StrengthWithBits => Health == null ? KindText : $"{Health.StrengthLabel} · {Health.EntropyBits:0} bits";
}

public sealed record KeePassImportRequest(string Path, string? KeyFile, bool CreateSessions, string Password);
public sealed record KeePassSyncRequest(string Path, string? KeyFile, string Password, bool CreateIfMissing, bool ImportNew);

/// <summary>Dialog for importing credentials (and optionally sessions) from a KeePass .kdbx database.</summary>
public sealed partial class KeePassImportDialog : DialogBase<KeePassImportRequest>
{
    private readonly Hub _hub;

    public KeePassImportDialog(Hub hub)
    {
        _hub = hub;
        Title = "Import from KeePass";
        Width = 580;
    }

    [ObservableProperty] private string _databasePath = "";
    [ObservableProperty] private string? _keyFilePath;
    [ObservableProperty] private bool _createSessions;
    [ObservableProperty] private string? _error;

    [RelayCommand]
    private void BrowseDatabase()
    {
        var files = FilePicker.Open("Choose a KeePass database", "KeePass databases (*.kdbx)|*.kdbx|All files (*.*)|*.*",
            initialDir: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (files.Length == 0) return;
        DatabasePath = files[0];
        Error = null;
    }

    [RelayCommand]
    private void BrowseKeyFile()
    {
        var files = FilePicker.Open("Choose a KeePass key file (optional)", "Key files (*.key;*.keyx)|*.key;*.keyx|All files (*.*)|*.*",
            initialDir: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (files.Length > 0) KeyFilePath = files[0];
    }

    [RelayCommand]
    private void ClearKeyFile() => KeyFilePath = "";

    partial void OnDatabasePathChanged(string value) => Error = null;

    internal void Accept(string password)
    {
        Error = null;
        var path = (DatabasePath ?? "").Trim().Trim('"');
        if (path.Length == 0 || !File.Exists(path)) { Error = "Choose an existing KeePass database file (.kdbx)."; return; }
        var key = (KeyFilePath ?? "").Trim().Trim('"');
        if (key.Length > 0 && !File.Exists(key)) { Error = "The key file was not found."; return; }
        Complete(new KeePassImportRequest(path, key.Length > 0 ? key : null, CreateSessions, password));
    }
}

/// <summary>Dialog for syncing SessionCTRL password credentials into a KeePass .kdbx database (and optionally pulling new entries back).</summary>
public sealed partial class KeePassSyncDialog : DialogBase<KeePassSyncRequest>
{
    private readonly Hub _hub;

    public KeePassSyncDialog(Hub hub, int passwordCount)
    {
        _hub = hub;
        CredentialCount = passwordCount;
        Title = "Sync to KeePass";
        Width = 620;
    }

    public int CredentialCount { get; }
    public string Summary => $"{CredentialCount} password credential{(CredentialCount == 1 ? "" : "s")} in SessionCTRL. New entries are added to the KeePass database and existing linked entries are updated (name, user name, saved password, URL, notes, folder group, tags and favorite).";
    public string DatabaseHint => "Existing database: SessionCTRL updates matching entries and leaves unrelated KeePass entries untouched. The original file is backed up as <name>.sessionctrl.bak before saving. New KeePass entries are never deleted.";

    [ObservableProperty] private string _databasePath = "";
    [ObservableProperty] private string? _keyFilePath;
    [ObservableProperty] private bool _createIfMissing;
    [ObservableProperty] private bool _importNew = true;
    [ObservableProperty] private string? _error;

    [RelayCommand]
    private void BrowseDatabase()
    {
        var files = FilePicker.Open("Choose a KeePass database", "KeePass databases (*.kdbx)|*.kdbx|All files (*.*)|*.*",
            initialDir: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (files.Length == 0) return;
        DatabasePath = files[0];
        Error = null;
    }

    [RelayCommand]
    private void NewDatabase()
    {
        var path = FilePicker.Save("Choose where to create the KeePass database", "KeePass databases (*.kdbx)|*.kdbx", "passwords.kdbx");
        if (string.IsNullOrWhiteSpace(path)) return;
        DatabasePath = path;
        CreateIfMissing = true;
        Error = null;
    }

    [RelayCommand]
    private void BrowseKeyFile()
    {
        var files = FilePicker.Open("Choose a KeePass key file (optional)", "Key files (*.key;*.keyx)|*.key;*.keyx|All files (*.*)|*.*",
            initialDir: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (files.Length > 0) KeyFilePath = files[0];
    }

    [RelayCommand]
    private void ClearKeyFile() => KeyFilePath = "";

    partial void OnDatabasePathChanged(string value) => Error = null;

    internal void Accept(string password)
    {
        Error = null;
        var path = (DatabasePath ?? "").Trim().Trim('"');
        if (path.Length == 0) { Error = "Choose an existing KeePass database file (.kdbx) or create a new one."; return; }
        var exists = File.Exists(path);
        if (!exists && !CreateIfMissing) { Error = "The file does not exist. Enable \"Create a new KeePass database if missing\" or choose another file."; return; }
        var key = (KeyFilePath ?? "").Trim().Trim('"');
        if (key.Length > 0 && !File.Exists(key)) { Error = "The key file was not found."; return; }
        if (!exists && string.IsNullOrWhiteSpace(password)) { Error = "Enter a master password for the new KeePass database."; return; }
        Complete(new KeePassSyncRequest(path, key.Length > 0 ? key : null, password, CreateIfMissing, ImportNew));
    }
}

/// <summary>Credentials, SSH keys, known hosts and the SSH agent with a full password-manager experience in the vault tab.</summary>
public sealed partial class VaultViewModel : TabViewModel
{
    private const string AllFolders = "All folders";
    private const string AllTags = "All tags";
    private readonly Hub _hub;
    private readonly MainViewModel? _main;
    private readonly List<CredentialRow> _all = new();
    private bool _bulkUpdating;
    private bool _loadingFilterLists;

    public VaultViewModel(Hub hub, MainViewModel? main = null)
    {
        _hub = hub;
        _main = main;
        Title = "Vault";
        HealthFilters = new ObservableCollection<VaultHealthFilterOption>();
        _selectedHealthFilter = new VaultHealthFilterOption("all", "All", "Show all credentials");
        SortOptions = new[]
        {
            new VaultSortOption("name", "Sort: Name (A-Z)"),
            new VaultSortOption("folder", "Sort: Folder"),
            new VaultSortOption("type", "Sort: Type"),
            new VaultSortOption("recent", "Sort: Recently used"),
            new VaultSortOption("changed", "Sort: Recently changed"),
            new VaultSortOption("weak", "Sort: Weakest first"),
            new VaultSortOption("favorite", "Sort: Favorites first"),
        };
        _selectedSort = SortOptions[0];
        Folders = new ObservableCollection<string> { AllFolders };
        _selectedFolderFilter = AllFolders;
        Tags = new ObservableCollection<string> { AllTags };
        _selectedTagFilter = AllTags;
        hub.Store.Changed += (_, e) => Hub.OnUi(() =>
        {
            if (_bulkUpdating) return;
            if (e.Kind is DataKind.Credentials or DataKind.Sessions) LoadCredentials();
            if (e.Kind is DataKind.Keys or DataKind.Credentials) LoadKeys();
            if (e.Kind == DataKind.KnownHosts) LoadHosts();
        });
        LoadCredentials();
        LoadKeys();
        LoadHosts();
    }

    public override string IconKey => "Icon.Shield";
    public static readonly string[] SectionNames = { "credentials", "keys", "hosts", "agent" };

    [ObservableProperty] private int _sectionIndex;
    public ObservableCollection<CredentialRow> Credentials { get; } = new();
    public ObservableCollection<CredentialRow> SelectedCredentials { get; } = new();
    public ObservableCollection<string> Folders { get; }
    public ObservableCollection<string> Tags { get; }
    public ObservableCollection<VaultHealthFilterOption> HealthFilters { get; }
    public IReadOnlyList<VaultSortOption> SortOptions { get; }
    public ObservableCollection<KeyRow> Keys { get; } = new();
    public ObservableCollection<KnownHostRow> Hosts { get; } = new();
    public ObservableCollection<AgentIdentity> AgentKeys { get; } = new();

    [ObservableProperty] private CredentialRow? _selectedCredential;
    [ObservableProperty] private KeyRow? _selectedKey;
    [ObservableProperty] private KnownHostRow? _selectedHost;
    [ObservableProperty] private string _hostFilter = "";
    [ObservableProperty] private string _credentialFilter = "";
    [ObservableProperty] private string? _agentStatus;
    [ObservableProperty] private bool _agentAvailable;

    [ObservableProperty] private string _selectedFolderFilter;
    [ObservableProperty] private string _selectedTagFilter;
    [ObservableProperty] private VaultHealthFilterOption _selectedHealthFilter;
    [ObservableProperty] private VaultSortOption _selectedSort;
    [ObservableProperty] private bool _isPasswordRevealed;
    [ObservableProperty] private string _revealedPassword = "";
    [ObservableProperty] private string? _credentialStatus;
    [ObservableProperty] private VaultHealthReport? _healthReport;

    public string VaultInfo => $"Secrets are encrypted with AES-256-GCM. The vault key is protected by DPAPI for your Windows account and kept in {_hub.Vault.KeyStoreDescription}.";
    public bool VaultReady => _hub.Vault.Status == Infrastructure.Security.VaultStatus.Ready;
    public bool CredentialsEmpty => _all.Count == 0;
    public bool NoMatches => _all.Count > 0 && Credentials.Count == 0;
    public bool HasSelectedCredential => SelectedCredential != null;
    public bool HasAnySelection => SelectedCredentials.Count > 0 || SelectedCredential != null;
    public bool HasBulkSelection => SelectedCredentials.Count > 0;
    public int SelectedCount => SelectedCredentials.Count;
    public string BulkLabel => $"{SelectedCredentials.Count} selected";
    public bool KeysEmpty => Keys.Count == 0;
    public bool HostsEmpty => Hosts.Count == 0 && HostFilter.Length == 0;
    public string HealthScore => HealthReport?.Score.ToString() ?? "—";
    public string HealthScoreLabel => HealthReport?.ScoreLabel ?? "No passwords";
    public string HealthSummary => HealthReport?.Summary ?? "Add a password credential to see password health.";

    public string SelectedUsernameText => SelectedCredential?.User ?? "";
    public string SelectedUrlText => SelectedCredential?.Url ?? "";
    public string SelectedFolderText => SelectedCredential?.FolderText ?? "";
    public string SelectedTagsText => string.IsNullOrEmpty(SelectedCredential?.TagsText) ? "No tags" : SelectedCredential!.TagsText;
    public string SelectedNotesText => string.IsNullOrEmpty(SelectedCredential?.NotesText) ? "No notes" : SelectedCredential!.NotesText;
    public string SelectedUsageText => SelectedCredential?.UsageText ?? "";
    public string SelectedHealthLabel => SelectedCredential?.HealthLabel ?? "";
    public string SelectedHealthDetail => SelectedCredential?.HealthDetail ?? "";
    public string SelectedStrengthText => SelectedCredential?.StrengthWithBits ?? "";
    public string SelectedAgeText => SelectedCredential?.PasswordAgeText ?? "";
    public string SelectedChangedText => SelectedCredential?.ChangedFullText ?? "";
    public string SelectedCreatedText => SelectedCredential?.CreatedFullText ?? "";
    public string SelectedLastUsedText => SelectedCredential?.LastUsedText ?? "";
    public string SelectedFavoriteGlyph => SelectedCredential?.FavoriteGlyph ?? "☆";
    public string SelectedKindText => SelectedCredential?.KindText ?? "";
    public bool SelectedHasUrl => !string.IsNullOrWhiteSpace(SelectedCredential?.Url);
    public bool SelectedHasPassword => SelectedCredential?.HasPassword == true;
    public bool SelectedCanReveal => SelectedCredential?.Profile.Kind == CredentialKind.Password;
    public string RevealButtonText => IsPasswordRevealed ? "Hide" : "Reveal";
    public string PasswordDisplay => IsPasswordRevealed && !string.IsNullOrEmpty(RevealedPassword)
        ? RevealedPassword
        : SelectedCredential == null ? "" : SelectedCredential.Profile.Kind == CredentialKind.Password ? (SelectedCredential.HasPassword ? "••••••••••••" : "(no password saved)") : SelectedCredential.SecretText;

    partial void OnHostFilterChanged(string value) => LoadHosts();
    partial void OnCredentialFilterChanged(string value) { if (!_loadingFilterLists) ApplyCredentialView(SelectedCredential?.Profile.Id); }
    partial void OnSelectedFolderFilterChanged(string value) { if (!_loadingFilterLists) ApplyCredentialView(SelectedCredential?.Profile.Id); }
    partial void OnSelectedTagFilterChanged(string value) { if (!_loadingFilterLists) ApplyCredentialView(SelectedCredential?.Profile.Id); }
    partial void OnSelectedHealthFilterChanged(VaultHealthFilterOption value) { if (!_loadingFilterLists) ApplyCredentialView(SelectedCredential?.Profile.Id); }
    partial void OnSelectedSortChanged(VaultSortOption value) { if (!_loadingFilterLists) ApplyCredentialView(SelectedCredential?.Profile.Id); }
    partial void OnSectionIndexChanged(int value) { if (value == 3) RefreshAgent(); }
    partial void OnHealthReportChanged(VaultHealthReport? value)
    {
        OnPropertyChanged(nameof(HealthScore));
        OnPropertyChanged(nameof(HealthScoreLabel));
        OnPropertyChanged(nameof(HealthSummary));
    }

    partial void OnSelectedCredentialChanged(CredentialRow? value)
    {
        RevealedPassword = "";
        IsPasswordRevealed = false;
        RaiseSelectedDetails();
        OnPropertyChanged(nameof(HasSelectedCredential));
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(PasswordDisplay));
    }

    partial void OnRevealedPasswordChanged(string value) => OnPropertyChanged(nameof(PasswordDisplay));

    partial void OnIsPasswordRevealedChanged(bool value)
    {
        if (value && SelectedCredential is { Profile.Kind: CredentialKind.Password } row)
        {
            var password = _hub.Credentials.GetPassword(row.Profile);
            RevealedPassword = string.IsNullOrEmpty(password) ? "" : password!;
            if (!string.IsNullOrEmpty(password)) _hub.Audit.Record(AuditKind.Security, $"Revealed password for credential {row.Name}");
            OnPropertyChanged(nameof(PasswordDisplay));
        }
        else if (!value) RevealedPassword = "";
        OnPropertyChanged(nameof(RevealButtonText));
    }

    private void RaiseSelectedDetails()
    {
        foreach (var name in new[]
                 {
                     nameof(SelectedUsernameText), nameof(SelectedUrlText), nameof(SelectedFolderText), nameof(SelectedTagsText), nameof(SelectedNotesText),
                     nameof(SelectedUsageText), nameof(SelectedHealthLabel), nameof(SelectedHealthDetail), nameof(SelectedStrengthText), nameof(SelectedAgeText),
                     nameof(SelectedChangedText), nameof(SelectedCreatedText), nameof(SelectedLastUsedText), nameof(SelectedFavoriteGlyph), nameof(SelectedKindText),
                     nameof(SelectedHasUrl), nameof(SelectedHasPassword), nameof(SelectedCanReveal), nameof(RevealButtonText), nameof(PasswordDisplay),
                 }) OnPropertyChanged(name);
    }

    public void ShowSection(string section, string? filter)
    {
        var i = Array.IndexOf(SectionNames, section);
        if (i >= 0) SectionIndex = i;
        if (section == "hosts" && filter != null) HostFilter = filter;
    }

    // ------------------------------------------------------------------ credential loading / health / filters

    private void LoadCredentials()
    {
        var keepId = SelectedCredential?.Profile.Id;
        var selectedIds = SelectedCredentials.Select(r => r.Profile.Id).ToHashSet();
        var profiles = _hub.Store.Credentials;
        var inputs = new List<CredentialHealthInput>();
        var hasPassword = new Dictionary<Guid, bool>();
        foreach (var p in profiles)
        {
            var has = p.Kind == CredentialKind.Password && _hub.Credentials.HasPassword(p);
            hasPassword[p.Id] = has;
            var password = has ? _hub.Credentials.GetPassword(p) : null;
            inputs.Add(new CredentialHealthInput(p.Id, p.Name, p.Kind, has, password, p.PasswordChangedUtc ?? p.CreatedUtc));
        }
        var report = VaultInsights.Analyze(inputs, DateTimeOffset.UtcNow);
        HealthReport = report;
        _all.Clear();
        foreach (var p in profiles)
        {
            report.Items.TryGetValue(p.Id, out var health);
            _all.Add(new CredentialRow(p, hasPassword[p.Id], _hub.Store.CountCredentialUsage(p.Id), health));
        }
        LoadKeys();
        _loadingFilterLists = true;
        try
        {
            RebuildFilterLists();
            ApplyCredentialView(keepId);
        }
        finally { _loadingFilterLists = false; }
        if (selectedIds.Count > 0)
        {
            SelectedCredentials.Clear();
            foreach (var row in _all.Where(r => selectedIds.Contains(r.Profile.Id))) SelectedCredentials.Add(row);
            if (SelectedCredentials.Count > 0) SelectedCredential = SelectedCredentials[0];
            RaiseSelectionState();
        }
        OnPropertyChanged(nameof(CredentialsEmpty));
        OnPropertyChanged(nameof(NoMatches));
        OnPropertyChanged(nameof(VaultReady));
    }

    private void RebuildFilterLists()
    {
        var report = HealthReport;
        var healthKey = SelectedHealthFilter?.Key ?? "all";
        HealthFilters.Clear();
        HealthFilters.Add(new VaultHealthFilterOption("all", $"All ({_all.Count})", "Show all credentials"));
        HealthFilters.Add(new VaultHealthFilterOption("favorites", $"Favorites ({_all.Count(r => r.Profile.IsFavorite)})", "Show favorite credentials only"));
        HealthFilters.Add(new VaultHealthFilterOption("weak", $"Weak ({report?.Weak ?? 0})", "Passwords with low entropy (about 50 bits or fewer)"));
        HealthFilters.Add(new VaultHealthFilterOption("reused", $"Reused ({report?.Reused ?? 0})", "The same password is used on more than one credential"));
        HealthFilters.Add(new VaultHealthFilterOption("old", $"Old ({report?.Old ?? 0})", "Passwords not changed for 180 days or more"));
        HealthFilters.Add(new VaultHealthFilterOption("missing", $"No password ({report?.Missing ?? 0})", "Password credentials without a saved password"));
        SelectedHealthFilter = HealthFilters.FirstOrDefault(h => h.Key == healthKey) ?? HealthFilters[0];

        var folderKey = SelectedFolderFilter ?? AllFolders;
        Folders.Clear();
        Folders.Add(AllFolders);
        foreach (var folder in _all.Select(r => r.Profile.Folder).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim())
                     .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)) Folders.Add(folder);
        SelectedFolderFilter = Folders.Contains(folderKey) ? folderKey : AllFolders;

        var tagKey = SelectedTagFilter ?? AllTags;
        Tags.Clear();
        Tags.Add(AllTags);
        foreach (var tag in _all.SelectMany(r => r.Profile.Tags ?? new List<string>()).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                     .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase)) Tags.Add(tag);
        SelectedTagFilter = Tags.Contains(tagKey) ? tagKey : AllTags;
    }

    private void ApplyCredentialView(Guid? keepId = null)
    {
        var query = CredentialFilter;
        var folder = SelectedFolderFilter ?? AllFolders;
        var tag = SelectedTagFilter ?? AllTags;
        var health = SelectedHealthFilter?.Key ?? "all";
        IEnumerable<CredentialRow> filtered = _all;
        if (!string.IsNullOrWhiteSpace(query)) filtered = filtered.Where(r => VaultInsights.MatchesQuery(r.Profile, query));
        if (folder != AllFolders) filtered = filtered.Where(r => string.Equals(r.Profile.Folder ?? "", folder, StringComparison.CurrentCultureIgnoreCase));
        if (tag != AllTags) filtered = filtered.Where(r => VaultTags.ContainsTag(r.Profile.Tags, tag));
        filtered = health switch
        {
            "favorites" => filtered.Where(r => r.Profile.IsFavorite),
            "weak" => filtered.Where(r => r.Health?.Flags.HasFlag(PasswordHealthFlags.Weak) == true),
            "reused" => filtered.Where(r => r.Health?.Flags.HasFlag(PasswordHealthFlags.Reused) == true),
            "old" => filtered.Where(r => r.Health?.Flags.HasFlag(PasswordHealthFlags.Old) == true),
            "missing" => filtered.Where(r => r.Profile.Kind == CredentialKind.Password && r.Health?.Flags.HasFlag(PasswordHealthFlags.Missing) == true),
            _ => filtered,
        };
        var list = filtered.ToList();
        var sortKey = SelectedSort?.Key ?? "name";
        list.Sort((a, b) =>
        {
            int cmp;
            switch (sortKey)
            {
                case "folder":
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Folder, b.Folder);
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                case "type":
                    cmp = string.CompareOrdinal(a.Profile.Kind.ToString(), b.Profile.Kind.ToString());
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                case "recent":
                    cmp = (b.Profile.LastUsedUtc ?? DateTimeOffset.MinValue).CompareTo(a.Profile.LastUsedUtc ?? DateTimeOffset.MinValue);
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                case "changed":
                    cmp = (b.Profile.PasswordChangedUtc ?? b.Profile.UpdatedUtc).CompareTo(a.Profile.PasswordChangedUtc ?? a.Profile.UpdatedUtc);
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                case "weak":
                    cmp = (a.Health?.Severity ?? 9).CompareTo(b.Health?.Severity ?? 9);
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                case "favorite":
                    cmp = b.Profile.IsFavorite.CompareTo(a.Profile.IsFavorite);
                    return cmp != 0 ? cmp : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                default:
                    return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            }
        });
        Credentials.Clear();
        foreach (var row in list) Credentials.Add(row);
        var restore = keepId is { } id ? list.FirstOrDefault(r => r.Profile.Id == id) : null;
        SelectedCredential = restore ?? (SelectedCredential != null && list.Contains(SelectedCredential) ? SelectedCredential : null);
        OnPropertyChanged(nameof(CredentialsEmpty));
        OnPropertyChanged(nameof(NoMatches));
    }

    [RelayCommand]
    private void ClearVaultFilters()
    {
        _loadingFilterLists = true;
        try
        {
            CredentialFilter = "";
            SelectedFolderFilter = AllFolders;
            SelectedTagFilter = AllTags;
            SelectedHealthFilter = HealthFilters.FirstOrDefault(h => h.Key == "all") ?? HealthFilters[0];
            SelectedSort = SortOptions[0];
        }
        finally { _loadingFilterLists = false; }
        ApplyCredentialView(SelectedCredential?.Profile.Id);
    }

    // ------------------------------------------------------------------ selection & details actions

    /// <summary>Called by the view when the list selection changes (single or multi-select).</summary>
    public void SetSelectedCredentials(IEnumerable<CredentialRow> rows)
    {
        var list = rows.Distinct().ToList();
        SelectedCredentials.Clear();
        foreach (var r in list) SelectedCredentials.Add(r);
        SelectedCredential = list.FirstOrDefault();
        RaiseSelectionState();
    }

    private void RaiseSelectionState()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(BulkLabel));
    }

    private List<CredentialRow> TargetRows(CredentialRow? row = null)
    {
        if (row != null) return new List<CredentialRow> { row };
        if (SelectedCredentials.Count > 0) return SelectedCredentials.ToList();
        if (SelectedCredential != null) return new List<CredentialRow> { SelectedCredential };
        return new List<CredentialRow>();
    }

    private void SetStatus(string? message)
    {
        CredentialStatus = message;
    }

    [RelayCommand]
    private void CopyPassword(CredentialRow? row = null)
    {
        var target = row ?? SelectedCredential;
        if (target == null) return;
        if (target.Profile.Kind != CredentialKind.Password)
        {
            _hub.Notify.Info("No password to copy", $"{target.Name} is a {target.KindText} credential.");
            return;
        }
        var password = _hub.Credentials.GetPassword(target.Profile);
        if (string.IsNullOrEmpty(password)) { _hub.Notify.Info("No saved password", $"{target.Name} has no stored password."); return; }
        if (!SecretClipboard.Copy(password, () => _hub.Notify.Info("Clipboard cleared", "The copied password was removed from the clipboard after 30 seconds.")))
        {
            _hub.Notify.Warning("The clipboard is busy", "Try copying again.");
            return;
        }
        _hub.Audit.Record(AuditKind.Security, $"Copied password for credential {target.Name}");
        _hub.Credentials.MarkUsed(target.Profile.Id);
        SetStatus($"Password copied for {target.Name} — clipboard clears in {SecretClipboard.ClearSeconds} s.");
        _hub.Notify.Info("Password copied", $"The clipboard will be cleared in {SecretClipboard.ClearSeconds} seconds.");
    }

    [RelayCommand]
    private void CopyUsername(CredentialRow? row = null)
    {
        var target = row ?? SelectedCredential;
        if (target == null) return;
        if (string.IsNullOrWhiteSpace(target.User)) { SetStatus($"{target.Name} has no user name."); return; }
        try
        {
            Clipboard.SetText(target.User);
            _hub.Credentials.MarkUsed(target.Profile.Id);
            SetStatus($"User name copied for {target.Name}.");
            _hub.Notify.Info("User name copied", target.User);
        }
        catch (System.Runtime.InteropServices.COMException) { _hub.Notify.Warning("The clipboard is busy", "Try copying again."); }
    }

    [RelayCommand]
    private void CopyUrl(CredentialRow? row = null)
    {
        var target = row ?? SelectedCredential;
        if (target == null) return;
        if (string.IsNullOrWhiteSpace(target.Url)) { SetStatus($"{target.Name} has no URL."); return; }
        try
        {
            Clipboard.SetText(target.Url);
            _hub.Credentials.MarkUsed(target.Profile.Id);
            SetStatus($"URL copied for {target.Name}.");
            _hub.Notify.Info("URL copied", target.Url);
        }
        catch (System.Runtime.InteropServices.COMException) { _hub.Notify.Warning("The clipboard is busy", "Try copying again."); }
    }

    [RelayCommand]
    private void OpenUrl(CredentialRow? row = null) => OpenUrlCore(row, external: false);

    [RelayCommand]
    private void OpenUrlExternal(CredentialRow? row = null) => OpenUrlCore(row, external: true);

    /// <summary>Opens the credential URL in SessionCTRL's built-in browser by default, or in the default external browser on request.</summary>
    private void OpenUrlCore(CredentialRow? row, bool external)
    {
        var target = row ?? SelectedCredential;
        if (target == null || string.IsNullOrWhiteSpace(target.Url)) return;
        var url = target.Url.Trim();
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _hub.Notify.Warning("Cannot open URL", "Only http:// and https:// addresses can be opened.");
            return;
        }
        if (!external && _main != null)
        {
            try
            {
                _main.OpenBrowserTab(uri.AbsoluteUri);
                _hub.Credentials.MarkUsed(target.Profile.Id);
                SetStatus($"Opened {uri.Host} in the SessionCTRL browser.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _hub.Notify.Error("Could not open URL", ex.Message);
            }
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            _hub.Credentials.MarkUsed(target.Profile.Id);
            SetStatus($"Opened {uri.Host} in the default browser.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _hub.Notify.Error("Could not open URL", ex.Message);
        }
    }

    [RelayCommand]
    private void ToggleRevealPassword()
    {
        if (SelectedCredential == null || SelectedCredential.Profile.Kind != CredentialKind.Password) return;
        IsPasswordRevealed = !IsPasswordRevealed;
    }

    [RelayCommand]
    private void ToggleFavorite(CredentialRow? row = null)
    {
        var target = row ?? SelectedCredential;
        if (target == null) return;
        var copy = target.Profile.Clone();
        copy.IsFavorite = !copy.IsFavorite;
        _hub.Credentials.Save(copy, null);
        SetStatus(copy.IsFavorite ? $"Pinned {target.Name} to favorites." : $"Removed {target.Name} from favorites.");
    }

    [RelayCommand]
    private async Task MoveSelectedToFolder()
    {
        var rows = TargetRows();
        if (rows.Count == 0) return;
        var initial = rows.Count == 1 ? rows[0].Profile.Folder ?? "" : "";
        var folder = await _hub.Dialogs.ShowAsync(new InputDialog
        {
            Title = rows.Count == 1 ? $"Move \"{rows[0].Name}\" to folder" : $"Move {rows.Count} credentials to folder",
            Message = "Enter a folder/category name, or leave empty to remove the folder. Use / for nested folders such as Work/Production.",
            Label = "Folder", PrimaryText = "Move", Text = initial,
            Validate = t => t.Trim().Length > 200 ? "Use 200 characters or fewer." : null,
        });
        if (folder == null) return;
        var normalized = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        await BulkUpdate(rows, p => p.Folder = normalized);
        _hub.Audit.Record(AuditKind.Security, $"Moved {rows.Count} credential(s) to folder {(normalized ?? "(none)")}");
        SetStatus(rows.Count == 1 ? $"Moved {rows[0].Name} to {normalized ?? "no folder"}." : $"Moved {rows.Count} credentials to {normalized ?? "no folder"}.");
        _hub.Notify.Success("Folder updated", rows.Count == 1 ? rows[0].Name : $"{rows.Count} credentials");
    }

    [RelayCommand]
    private async Task AddTagsToSelected()
    {
        var rows = TargetRows();
        if (rows.Count == 0) return;
        var tags = await _hub.Dialogs.ShowAsync(new InputDialog
        {
            Title = rows.Count == 1 ? $"Add tags to \"{rows[0].Name}\"" : $"Add tags to {rows.Count} credentials",
            Message = "Enter one or more tags separated by commas. Existing tags are kept.",
            Label = "Tags", PrimaryText = "Add tags",
            Validate = t => VaultTags.Parse(t).Count == 0 ? "Enter at least one tag." : null,
        });
        if (tags == null) return;
        var added = VaultTags.Parse(tags);
        await BulkUpdate(rows, p => p.Tags = VaultTags.Parse(string.Join(",", (p.Tags ?? new List<string>()).Concat(added))));
        _hub.Audit.Record(AuditKind.Security, $"Added tags [{string.Join(", ", added)}] to {rows.Count} credential(s)");
        SetStatus($"Added tags to {(rows.Count == 1 ? rows[0].Name : rows.Count + " credentials")}.");
        _hub.Notify.Success("Tags added", rows.Count == 1 ? rows[0].Name : $"{rows.Count} credentials");
    }

    [RelayCommand]
    private async Task FavoriteSelected()
    {
        var rows = TargetRows();
        if (rows.Count == 0) return;
        await BulkUpdate(rows, p => p.IsFavorite = true);
        SetStatus(rows.Count == 1 ? $"Pinned {rows[0].Name} to favorites." : $"Pinned {rows.Count} credentials to favorites.");
    }

    [RelayCommand]
    private async Task UnfavoriteSelected()
    {
        var rows = TargetRows();
        if (rows.Count == 0) return;
        await BulkUpdate(rows, p => p.IsFavorite = false);
        SetStatus(rows.Count == 1 ? $"Removed {rows[0].Name} from favorites." : $"Removed {rows.Count} credentials from favorites.");
    }

    private async Task BulkUpdate(IReadOnlyList<CredentialRow> rows, Action<CredentialProfile> change)
    {
        _bulkUpdating = true;
        try
        {
            foreach (var row in rows)
            {
                var copy = row.Profile.Clone();
                change(copy);
                _hub.Credentials.Save(copy, null);
            }
        }
        finally
        {
            _bulkUpdating = false;
            LoadCredentials();
        }
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ create / edit / delete

    [RelayCommand]
    private async Task NewCredential() => await CredentialDialog.CreateAsync(_hub, null, null);

    [RelayCommand]
    private async Task OpenGenerator()
    {
        var generated = await _hub.Dialogs.ShowAsync(new PasswordGeneratorDialog(_hub));
        if (generated != null) await CredentialDialog.CreateAsync(_hub, null, CredentialKind.Password, generated);
    }

    [RelayCommand]
    private async Task EditCredential(CredentialRow? row)
    {
        row ??= SelectedCredential;
        if (row != null) await CredentialDialog.CreateAsync(_hub, row.Profile, null);
    }

    [RelayCommand]
    private async Task DeleteCredential(CredentialRow? row)
    {
        row ??= SelectedCredential;
        if (row == null) return;
        var msg = row.Usage > 0
            ? $"{row.UsageText} use this credential. They will ask for credentials when connecting until you choose another profile."
            : "The saved password is removed from the vault.";
        if (!await _hub.Dialogs.ConfirmAsync($"Delete credential \"{row.Name}\"?", msg, "Delete", danger: true)) return;
        _hub.Credentials.Delete(row.Profile.Id);
        _hub.Audit.Record(AuditKind.Security, $"Deleted credential {row.Name}");
        SetStatus($"Deleted {row.Name}.");
    }

    [RelayCommand]
    private async Task DeleteSelected()
    {
        var rows = TargetRows();
        if (rows.Count == 0) return;
        var names = rows.Select(r => r.Name).ToList();
        var detail = rows.Count > 1 ? string.Join(", ", names.Take(10)) + (names.Count > 10 ? $" … and {names.Count - 10} more" : "") : null;
        var msg = rows.Count == 1 ? (rows[0].Usage > 0 ? rows[0].UsageText + ". Other sessions using this profile will ask for credentials when connecting until you choose another profile." : "The saved password is removed from the vault.") : $"The {rows.Count} selected credentials and their saved passwords will be removed from the vault. Sessions using them will ask for credentials until you choose another profile.";
        var confirm = await _hub.Dialogs.ShowAsync(new ConfirmDialog
        {
            Title = rows.Count == 1 ? $"Delete credential \"{rows[0].Name}\"?" : $"Delete {rows.Count} credentials?",
            Message = msg, Detail = detail, PrimaryText = rows.Count == 1 ? "Delete" : $"Delete {rows.Count}", IsDanger = true,
        });
        if (confirm?.Confirmed != true) return;
        _bulkUpdating = true;
        try { foreach (var row in rows) _hub.Credentials.Delete(row.Profile.Id); }
        finally
        {
            _bulkUpdating = false;
            LoadCredentials();
        }
        _hub.Audit.Record(AuditKind.Security, rows.Count == 1 ? $"Deleted credential {names[0]}" : $"Deleted {rows.Count} credentials: {string.Join(", ", names.Take(20))}");
        SetStatus(rows.Count == 1 ? $"Deleted {names[0]}." : $"Deleted {rows.Count} credentials.");
        _hub.Notify.Success("Credentials deleted", rows.Count == 1 ? names[0] : $"{rows.Count} credentials removed");
    }

    // ------------------------------------------------------------------ import / export

    [RelayCommand]
    private async Task ImportKeePass()
    {
        var request = await _hub.Dialogs.ShowAsync(new KeePassImportDialog(_hub));
        if (request == null) return;
        try
        {
            _hub.Notify.Info("Reading KeePass database…", "Decrypting the database can take a few seconds.");
            var entries = await Task.Run(() => KeePassReader.Read(request.Path, request.Password, request.KeyFile));
            if (entries.Count == 0)
            {
                _hub.Notify.Warning("No entries found", "The KeePass database contains no entries outside the recycle bin.");
                return;
            }
            var report = _hub.ImportExport.ImportKeePassEntries(entries, null, request.CreateSessions);
            var message = report.Summary + (report.Warnings.Count > 0 ? " " + string.Join(" ", report.Warnings.Take(3)) : "");
            if (report.Credentials == 0 && report.Warnings.Count > 0) _hub.Notify.Warning("Nothing new was imported", message);
            else _hub.Notify.Success("KeePass import finished", message, "Show credentials", () => SectionIndex = 0);
            SetStatus("KeePass import finished: " + message);
            LoadCredentials();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            _hub.Log.Warn("keepass", "KeePass import failed: " + message);
            _hub.Notify.Error("KeePass import failed", "Could not open the database. Check the master password, the optional key file and that the file is a KeePass .kdbx database. (" + message + ")");
        }
    }

    private List<KeePassSyncItem> BuildKeePassSyncItems()
    {
        var list = new List<KeePassSyncItem>();
        foreach (var p in _hub.Store.Credentials.Where(c => c.Kind == CredentialKind.Password))
        {
            var password = _hub.Credentials.HasPassword(p) ? _hub.Credentials.GetPassword(p) : null;
            if (string.IsNullOrEmpty(password)) password = null;
            list.Add(new KeePassSyncItem(p.Id, p.Name, p.Username, password, p.Url, p.Notes, p.Folder,
                (p.Tags ?? new List<string>()).ToList(), p.IsFavorite, p.KeePassUuid));
        }
        return list;
    }

    [RelayCommand]
    private async Task SyncKeePass()
    {
        var count = _hub.Store.Credentials.Count(c => c.Kind == CredentialKind.Password);
        var request = await _hub.Dialogs.ShowAsync(new KeePassSyncDialog(_hub, count));
        if (request == null) return;
        try
        {
            var items = BuildKeePassSyncItems();
            _hub.Notify.Info("Syncing with KeePass…", "Updating the database; a backup of the previous file is kept beside it.");
            var result = await Task.Run(() => KeePassSync.Sync(request.Path, request.Password, request.KeyFile, items, request.CreateIfMissing, request.ImportNew));
            foreach (var link in result.Links) _hub.Credentials.SetKeePassUuid(link.Key, link.Value);
            var imported = 0;
            var warnings = new List<string>();
            if (request.ImportNew && result.NewEntries.Count > 0)
            {
                var report = _hub.ImportExport.ImportKeePassEntries(result.NewEntries, null, createSessions: false);
                imported = report.Credentials;
                warnings.AddRange(report.Warnings);
            }
            var name = Path.GetFileName(request.Path);
            var parts = new List<string>();
            if (result.DatabaseCreated) parts.Add("created database");
            if (result.Added > 0) parts.Add($"{result.Added} added");
            if (result.Updated > 0) parts.Add($"{result.Updated} updated");
            if (result.Unchanged > 0) parts.Add($"{result.Unchanged} unchanged");
            if (result.GroupsCreated > 0) parts.Add($"{result.GroupsCreated} new folder group(s)");
            if (imported > 0) parts.Add($"{imported} imported from KeePass");
            if (warnings.Count > 0) parts.Add(warnings[0]);
            var summary = $"{name}: " + (parts.Count > 0 ? string.Join(", ", parts) : "nothing to change") + ".";
            _hub.Audit.Record(AuditKind.Security, $"Synced vault with KeePass database {name}: added {result.Added}, updated {result.Updated}, unchanged {result.Unchanged}, imported {imported}");
            LoadCredentials();
            SetStatus("KeePass sync finished: " + summary);
            _hub.Notify.Success("KeePass sync finished", summary);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            _hub.Log.Warn("keepass", "KeePass sync failed: " + message);
            string detail;
            if (ex is IOException) detail = "Could not write the KeePass database. Close KeePass / KeePassXC if it is open, check that the file is writable and try again. (" + message + ")";
            else if (ex is FileNotFoundException or DirectoryNotFoundException) detail = "The KeePass database or key file was not found. Choose the right .kdbx file or enable creating a new database. (" + message + ")";
            else detail = "Could not sync the KeePass database. Check the master password, the optional key file and that the file is a valid KeePass .kdbx database. (" + message + ")";
            _hub.Notify.Error("KeePass sync failed", detail);
            SetStatus("KeePass sync failed: " + message);
        }
    }

    [RelayCommand]
    private async Task ImportVaultFile()
    {
        var files = FilePicker.Open("Import vault entries (CSV, JSON or encrypted backup)",
            "Vault import (*.csv;*.json)|*.csv;*.json|CSV file (*.csv)|*.csv|JSON vault export or backup (*.json)|*.json|All files (*.*)|*.*",
            initialDir: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (files.Length == 0) return;
        try
        {
            var info = new FileInfo(files[0]);
            if (info.Length > 10 * 1024 * 1024) { _hub.Notify.Error("File too large", "Vault import files must be 10 MB or smaller."); return; }
            var text = await File.ReadAllTextAsync(info.FullName);
            IReadOnlyList<VaultExportEntry> entries;
            if (VaultTransfer.IsEncryptedJson(text))
            {
                var prompt = await _hub.Dialogs.ShowAsync(new SecretDialog
                {
                    Title = "Encrypted vault export", Message = $"Enter the passphrase that protects “{info.Name}”.", SecretLabel = "Passphrase",
                });
                if (prompt == null) return;
                entries = VaultTransfer.DecryptJson(text, prompt.Secret);
            }
            else if (info.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) || !text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('{') && !text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('['))
            {
                entries = VaultTransfer.ParseCsv(text);
            }
            else entries = VaultTransfer.ParsePlainJson(text);
            var (imported, skipped) = _hub.Credentials.ImportEntries(entries);
            _hub.Audit.Record(AuditKind.Import, $"Imported {imported} credential(s) from {info.Name} (skipped {skipped} duplicates)");
            LoadCredentials();
            SetStatus($"Imported {imported} credential(s) from {info.Name}{(skipped > 0 ? $", skipped {skipped} duplicate(s)" : "")}.");
            _hub.Notify.Success("Vault import finished", $"Imported {imported} credential(s){(skipped > 0 ? $"; {skipped} duplicate(s) skipped" : "")}.");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            _hub.Notify.Error("Vault import failed", message);
            SetStatus("Vault import failed: " + message);
        }
    }

    private List<VaultExportEntry> BuildExportEntries(IReadOnlyList<CredentialRow> rows)
    {
        var list = new List<VaultExportEntry>();
        foreach (var row in rows.Where(r => r.Profile.Kind == CredentialKind.Password))
            list.Add(new VaultExportEntry(row.Profile.Name, row.Profile.Username ?? "", _hub.Credentials.GetPassword(row.Profile) ?? "", row.Profile.Url ?? "",
                row.Profile.Notes ?? "", row.Profile.Folder ?? "", row.Profile.Tags ?? new List<string>(), row.Profile.IsFavorite));
        return list;
    }

    private List<CredentialRow> ExportTargets()
        => SelectedCredentials.Count > 0 ? SelectedCredentials.ToList() : _all.Where(r => r.Profile.Kind == CredentialKind.Password).ToList();

    [RelayCommand]
    private async Task ExportEncryptedJson()
    {
        var entries = BuildExportEntries(ExportTargets());
        if (entries.Count == 0) { _hub.Notify.Info("Nothing to export", "Add a password credential first."); return; }
        var prompt = await _hub.Dialogs.ShowAsync(new SecretDialog
        {
            Title = "Encrypt vault export", Message = $"Export {entries.Count} credential(s) to an encrypted JSON backup. Choose a passphrase of at least 8 characters; you will need it to restore the backup.",
            SecretLabel = "Passphrase", RequireConfirmation = true,
        });
        if (prompt == null) return;
        if (prompt.Secret.Length < 8) { _hub.Notify.Warning("Passphrase too short", "Use a passphrase of at least 8 characters for the encrypted vault export."); return; }
        var path = FilePicker.Save("Export encrypted vault JSON", "SessionCTRL encrypted vault (*.json)|*.json", $"sessionctrl-vault-{DateTime.Now:yyyyMMdd}.json");
        if (path == null) return;
        try
        {
            var json = VaultTransfer.EncryptJson(entries, prompt.Secret);
            await File.WriteAllTextAsync(path, json);
            _hub.Audit.Record(AuditKind.Export, $"Exported {entries.Count} credential(s) to an encrypted JSON vault backup");
            SetStatus($"Exported {entries.Count} credential(s) to encrypted backup {Path.GetFileName(path)}.");
            _hub.Notify.Success("Encrypted vault export saved", $"{entries.Count} credential(s). Keep the passphrase safe; it cannot be recovered.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _hub.Notify.Error("Vault export failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExportPlainCsv()
    {
        var targets = ExportTargets();
        var entries = BuildExportEntries(targets);
        if (entries.Count == 0) { _hub.Notify.Info("Nothing to export", "Add a password credential first."); return; }
        var confirm = await _hub.Dialogs.ShowAsync(new ConfirmDialog
        {
            Title = "Export readable CSV with passwords?",
            Message = $"This CSV will contain {entries.Count} credential(s) with passwords in PLAIN TEXT. Anyone who can read the file can read the passwords. Use the encrypted JSON export unless another password manager specifically needs CSV.",
            PrimaryText = "Export plaintext CSV", IsDanger = true,
        });
        if (confirm?.Confirmed != true) return;
        var path = FilePicker.Save("Export vault CSV (plaintext)", "CSV file (*.csv)|*.csv", $"sessionctrl-vault-{DateTime.Now:yyyyMMdd}.csv");
        if (path == null) return;
        try
        {
            await File.WriteAllTextAsync(path, VaultTransfer.ToCsv(entries), new System.Text.UTF8Encoding(true));
            _hub.Audit.Record(AuditKind.Export, $"Exported {entries.Count} credential(s) to a plaintext CSV vault export");
            SetStatus($"Exported {entries.Count} credential(s) to plaintext CSV {Path.GetFileName(path)}. Delete it when you are done.");
            _hub.Notify.Warning("Plaintext CSV saved", $"{entries.Count} password(s) are readable in {Path.GetFileName(path)}. Store it securely and delete it after use.", "Reveal in Explorer", () => RevealInExplorer(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hub.Notify.Error("Vault export failed", ex.Message);
        }
    }

    private static void RevealInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch (Exception) { }
    }

    // ------------------------------------------------------------------ keys / known hosts / agent

    private void LoadKeys()
    {
        Keys.Clear();
        foreach (var k in _hub.Store.Keys) Keys.Add(new KeyRow(k, _hub.Credentials.CountKeyUsage(k.Id)));
        OnPropertyChanged(nameof(KeysEmpty));
    }

    private void LoadHosts()
    {
        Hosts.Clear();
        foreach (var h in _hub.Store.KnownHosts)
        {
            if (HostFilter.Length > 0 && !(h.Endpoint + " " + h.FingerprintSha256 + " " + h.Comment).Contains(HostFilter, StringComparison.OrdinalIgnoreCase)) continue;
            Hosts.Add(new KnownHostRow(h));
        }
        OnPropertyChanged(nameof(HostsEmpty));
    }

    [RelayCommand]
    private async Task ImportKey()
    {
        var files = FilePicker.Open("Import SSH private key", "Private keys (*.pem;*.key;*.ppk;id_*)|*.pem;*.key;*.ppk;id_*|All files (*.*)|*.*",
            initialDir: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"));
        if (files.Length == 0) return;
        var file = files[0];
        var info = new FileInfo(file);
        if (info.Length > SshKeyTools.MaxKeyFileBytes) { _hub.Notify.Error("Not a key file", "The file is too large to be an SSH private key."); return; }
        var bytes = await File.ReadAllBytesAsync(file);
        try
        {
            string? passphrase = null;
            if (SshKeyTools.NeedsPassphrase(bytes))
            {
                var r = await _hub.Dialogs.ShowAsync(new SecretDialog { Title = "Passphrase", Message = $"\"{Path.GetFileName(file)}\" is encrypted. Enter its passphrase. It is stored in the vault so you are not asked again.", SecretLabel = "Passphrase" });
                if (r == null) return;
                passphrase = r.Secret;
            }
            string? cert = null;
            var certPath = file.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) ? null : file + "-cert.pub";
            if (certPath != null && File.Exists(certPath) && new FileInfo(certPath).Length < 64 * 1024) cert = (await File.ReadAllTextAsync(certPath)).Trim();
            var name = Path.GetFileNameWithoutExtension(file);
            var entry = _hub.Credentials.ImportKey(name, bytes, passphrase, cert);
            _hub.Audit.Record(AuditKind.Security, $"Imported SSH key {entry.Name} ({entry.FingerprintSha256})");
            _hub.Notify.Success("Key imported", $"{entry.Name} — {entry.Algorithm}{(cert != null ? " with certificate" : "")}", "Create credential", () => _hub.Fire(() => CreateCredentialForKey(entry)));
        }
        catch (KeyPassphraseRequiredException) { _hub.Notify.Error("Wrong passphrase", "The key could not be decrypted."); }
        catch (Exception ex) when (ex is InvalidDataException or Renci.SshNet.Common.SshException or FormatException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            _hub.Notify.Error("The key could not be imported", Core.Security.Redactor.Redact(ex.Message));
        }
        finally { Array.Clear(bytes); }
    }

    [RelayCommand]
    private async Task GenerateKey()
    {
        var dlg = new GenerateKeyDialog();
        var r = await _hub.Dialogs.ShowAsync(dlg);
        if (r == null) return;
        var entry = await Task.Run(() => _hub.Credentials.GenerateKey(r.Value.Name, r.Value.Algorithm));
        _hub.Audit.Record(AuditKind.Security, $"Generated SSH key {entry.Name} ({entry.FingerprintSha256})");
        Clipboard.SetText(entry.PublicKey);
        _hub.Notify.Success("Key generated", "The public key was copied. Add it to ~/.ssh/authorized_keys on your servers.", "Create credential", () => _hub.Fire(() => CreateCredentialForKey(entry)));
    }

    private async Task CreateCredentialForKey(SshKeyEntry key)
    {
        var dlg = new CredentialDialog(_hub, new CredentialProfile { Id = Guid.Empty, Name = key.Name, Kind = CredentialKind.PrivateKey, KeyId = key.Id }, CredentialKind.PrivateKey);
        await _hub.Dialogs.ShowAsync(dlg);
    }

    [RelayCommand]
    private void CopyPublicKey(KeyRow? row)
    {
        row ??= SelectedKey;
        if (row == null) return;
        Clipboard.SetText(row.Key.PublicKey);
        _hub.Notify.Info("Public key copied", row.Key.FingerprintSha256);
    }

    [RelayCommand]
    private async Task SavePublicKey(KeyRow? row)
    {
        row ??= SelectedKey;
        if (row == null) return;
        var path = FilePicker.Save("Save public key", "Public key (*.pub)|*.pub", row.Name + ".pub");
        if (path != null) await File.WriteAllTextAsync(path, row.Key.PublicKey + "\n");
    }

    [RelayCommand]
    private async Task AttachCertificate(KeyRow? row)
    {
        row ??= SelectedKey;
        if (row == null) return;
        var files = FilePicker.Open("Attach OpenSSH certificate", "Certificates (*-cert.pub)|*-cert.pub|All files (*.*)|*.*");
        if (files.Length == 0) return;
        try
        {
            if (new FileInfo(files[0]).Length > 64 * 1024) throw new InvalidDataException("The file is too large to be a certificate.");
            _hub.Credentials.SetCertificate(row.Key.Id, (await File.ReadAllTextAsync(files[0])).Trim());
            _hub.Notify.Success("Certificate attached", row.Name);
        }
        catch (InvalidDataException ex) { _hub.Notify.Error("Certificate not attached", ex.Message); }
    }

    [RelayCommand]
    private void RemoveCertificate(KeyRow? row)
    {
        row ??= SelectedKey;
        if (row?.HasCertificate == true) _hub.Credentials.SetCertificate(row.Key.Id, null);
    }

    [RelayCommand]
    private async Task DeleteKey(KeyRow? row)
    {
        row ??= SelectedKey;
        if (row == null) return;
        var msg = row.Usage > 0 ? $"{row.Usage} credential profile(s) use this key and will stop working." : "The private key is removed from the vault. Make sure you have another way to sign in to servers that trust it.";
        if (!await _hub.Dialogs.ConfirmAsync($"Delete key \"{row.Name}\"?", msg, "Delete key", danger: true)) return;
        _hub.Credentials.DeleteKey(row.Key.Id);
        _hub.Audit.Record(AuditKind.Security, $"Deleted SSH key {row.Name} ({row.Fingerprint})");
    }

    [RelayCommand]
    private async Task DeleteHosts()
    {
        var rows = Hosts.Where(h => h.IsChecked).ToList();
        if (rows.Count == 0 && SelectedHost != null) rows.Add(SelectedHost);
        if (rows.Count == 0) return;
        var dlg = new ConfirmDialog
        {
            Title = rows.Count == 1 ? $"Forget {rows[0].Endpoint}?" : $"Forget {rows.Count} host keys?",
            Message = "You will be asked to verify these servers again on the next connection.",
            Items = rows.Take(10).Select(r => $"{r.Endpoint}  {r.Algorithm}  {r.Fingerprint}").ToList(),
            PrimaryText = "Forget",
            IsDanger = true,
        };
        if ((await _hub.Dialogs.ShowAsync(dlg))?.Confirmed != true) return;
        _hub.Store.DeleteKnownHosts(rows.Select(r => r.Host.Id).ToList());
        _hub.Audit.Record(AuditKind.Security, $"Removed {rows.Count} known host key(s): {string.Join(", ", rows.Select(r => r.Endpoint))}");
    }

    [RelayCommand]
    private async Task EditHostComment(KnownHostRow? row)
    {
        row ??= SelectedHost;
        if (row == null) return;
        var text = await _hub.Dialogs.ShowAsync(new InputDialog { Title = $"Note for {row.Endpoint}", Label = "Note", PrimaryText = "Save", Text = row.Comment ?? "", Validate = t => t.Length > 200 ? "Use 200 characters or fewer." : null });
        if (text == null) return;
        var h = row.Host;
        h.Comment = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        _hub.Store.SaveKnownHost(h);
    }

    [RelayCommand]
    private void CopyFingerprint(KnownHostRow? row)
    {
        row ??= SelectedHost;
        if (row != null) Clipboard.SetText(row.Fingerprint);
    }

    [RelayCommand]
    private async Task ImportKnownHosts()
    {
        var files = FilePicker.Open("Import OpenSSH known_hosts", "known_hosts|known_hosts*|All files (*.*)|*.*",
            initialDir: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"));
        if (files.Length == 0) return;
        if (new FileInfo(files[0]).Length > 10 * 1024 * 1024) { _hub.Notify.Error("File too large", "known_hosts files larger than 10 MB are not imported."); return; }
        var (imported, skipped) = _hub.HostKeys.ImportOpenSshKnownHosts(await File.ReadAllTextAsync(files[0]));
        _hub.Audit.Record(AuditKind.Import, $"Imported {imported} known host key(s), skipped {skipped}");
        _hub.Notify.Success($"Imported {imported} host key(s)", skipped > 0 ? $"{skipped} entries were skipped (hashed, conflicting, revoked or unsupported)." : null);
    }

    [RelayCommand]
    private async Task ExportKnownHosts()
    {
        var path = FilePicker.Save("Export known hosts", "known_hosts|*.*", "known_hosts");
        if (path != null) await File.WriteAllTextAsync(path, _hub.HostKeys.ExportOpenSshKnownHosts());
    }

    [RelayCommand]
    private void RefreshAgent()
    {
        AgentKeys.Clear();
        var agent = _hub.Connector.Agent;
        AgentAvailable = agent.IsAvailable;
        if (!AgentAvailable)
        {
            AgentStatus = "The Windows OpenSSH agent is not running. Start the \"OpenSSH Authentication Agent\" service (Services app, or: Get-Service ssh-agent | Set-Service -StartupType Automatic -PassThru | Start-Service) and add keys with ssh-add.";
            return;
        }
        try
        {
            foreach (var id in agent.ListIdentities()) AgentKeys.Add(id);
            AgentStatus = AgentKeys.Count == 0 ? "The agent is running but holds no keys. Add one with: ssh-add <path-to-key>" : $"The agent holds {AgentKeys.Count} key(s). Credential profiles of type \"SSH agent\" use them.";
        }
        catch (Exception ex)
        {
            AgentStatus = "The agent did not respond: " + ex.Message;
        }
    }
}

public sealed class KeyRow
{
    public override string ToString() => Name ?? "";

    public KeyRow(SshKeyEntry k, int usage) { Key = k; Usage = usage; }
    public SshKeyEntry Key { get; }
    public string Name => Key.Name;
    public string Type => Key.Bits > 0 ? $"{Key.Algorithm} — {Key.Bits} bits" : Key.Algorithm;
    public string Fingerprint => Key.FingerprintSha256;
    public bool HasCertificate => Key.Certificate != null;
    public bool HasPassphrase => Key.PassphraseSecretId != null;
    public int Usage { get; }
    public string Created => Key.CreatedUtc.ToLocalTime().ToString("d");
}

public sealed partial class KnownHostRow : ObservableObject
{
    public override string ToString() => Endpoint ?? "";

    public KnownHostRow(KnownHost h) { Host = h; }
    public KnownHost Host { get; }
    public string Endpoint => Host.Endpoint;
    public string Algorithm => Host.Algorithm;
    public string Fingerprint => Host.FingerprintSha256;
    public string Added => Host.AddedUtc.ToLocalTime().ToString("g");
    public string LastSeen => Host.LastSeenUtc?.ToLocalTime().ToString("g") ?? "never";
    public string? Comment => Host.Comment;
    [ObservableProperty] private bool _isChecked;
}

public sealed partial class GenerateKeyDialog : DialogBase<(string Name, KeyAlgorithmChoice Algorithm)?>
{
    public GenerateKeyDialog()
    {
        Title = "Generate SSH key";
        Width = 460;
    }

    public IReadOnlyList<SettingOption> Algorithms { get; } = new[]
    {
        new SettingOption(KeyAlgorithmChoice.Ed25519, "Ed25519 (recommended)"),
        new SettingOption(KeyAlgorithmChoice.EcdsaP256, "ECDSA P-256"),
        new SettingOption(KeyAlgorithmChoice.EcdsaP384, "ECDSA P-384"),
        new SettingOption(KeyAlgorithmChoice.Rsa3072, "RSA 3072"),
        new SettingOption(KeyAlgorithmChoice.Rsa4096, "RSA 4096"),
    };

    [ObservableProperty] private string _name = $"{Environment.UserName}@{Environment.MachineName}".ToLowerInvariant();
    [ObservableProperty] private SettingOption? _algorithm;
    [ObservableProperty] private string? _error;

    partial void OnNameChanged(string value) => Error = null;

    [RelayCommand]
    private void Generate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100) { Error = "Enter a name of up to 100 characters."; return; }
        Complete((Name.Trim(), (KeyAlgorithmChoice)(Algorithm ?? Algorithms[0]).Value!));
    }
}
