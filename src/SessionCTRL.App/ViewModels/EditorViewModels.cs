using System.Collections.ObjectModel;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Security;
using SessionCTRL.Core.Vault;
using SessionCTRL.Infrastructure.Ssh;

namespace SessionCTRL.App.ViewModels;

public sealed record FolderChoice(Guid? Id, string Path)
{
    public override string ToString() => Path;
}

public static class FolderChoices
{
    public static List<FolderChoice> Build(Hub hub, Guid? exclude = null)
    {
        var folders = hub.Store.Folders;
        var excluded = exclude is { } ex ? new HashSet<Guid>(hub.Store.GetDescendantFolderIds(ex).Append(ex)) : new HashSet<Guid>();
        var list = new List<FolderChoice> { new(null, "(Top level)") };
        void Walk(Guid? parent, string prefix)
        {
            foreach (var f in folders.Where(f => f.ParentId == parent).OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (excluded.Contains(f.Id)) continue;
                var path = prefix.Length == 0 ? f.Name : prefix + " / " + f.Name;
                list.Add(new FolderChoice(f.Id, path));
                Walk(f.Id, path);
            }
        }
        Walk(null, "");
        return list;
    }
}

public sealed record ProtocolChoice(ConnectionProtocol Value, string Label, string IconKey)
{
    public static IReadOnlyList<ProtocolChoice> All { get; } = new[]
    {
        new ProtocolChoice(ConnectionProtocol.Ssh, "SSH terminal", "Icon.Terminal"),
        new ProtocolChoice(ConnectionProtocol.Rdp, "Remote Desktop (RDP)", "Icon.Desktop"),
        new ProtocolChoice(ConnectionProtocol.Sftp, "File transfer (SFTP/SCP)", "Icon.Files"),
    };
    public override string ToString() => Label;
}

/// <summary>Device type choice for the Sessions panel badge (Auto uses the SSH banner, manual overrides it).</summary>
public sealed record DeviceChoice(SessionDeviceKind Value, string Label)
{
    public static IReadOnlyList<DeviceChoice> All { get; } = new[]
    {
        new DeviceChoice(SessionDeviceKind.Auto, "Auto-detect (SSH banner / RDP)"),
        new DeviceChoice(SessionDeviceKind.CiscoRouter, "Cisco router"),
        new DeviceChoice(SessionDeviceKind.CiscoSwitch, "Cisco switch"),
        new DeviceChoice(SessionDeviceKind.Windows, "Windows machine"),
        new DeviceChoice(SessionDeviceKind.Linux, "Linux machine"),
        new DeviceChoice(SessionDeviceKind.None, "No device icon"),
    };
    public override string ToString() => Label;
}

/// <summary>Choice shown in the quick-create Credential profile picker. Id null means "inherit the folder/global default".</summary>
public sealed record QuickCredentialOption(Guid? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Create or edit a session in a tab. Changes are applied only on Save.</summary>
public sealed partial class SessionEditorViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly Session _original;
    private bool _dirty;
    private CancellationTokenSource? _testCts;
    private string _quickPassword = "";
    private bool _syncingQuickCredential;
    private bool _settingQuickCredentialText;
    private readonly List<QuickCredentialOption> _allQuickCredentials = new();

    public SessionEditorViewModel(MainViewModel main, Hub hub, Session session, bool isNew, bool quickCreate = false)
    {
        _main = main;
        _hub = hub;
        _original = session.Clone();
        IsNew = isNew;
        IsQuickCreate = isNew && quickCreate;
        _isAdvanced = !IsQuickCreate;
        SessionId = session.Id;
        Folders = FolderChoices.Build(hub);
        _name = session.Name;
        _host = session.Host;
        _port = session.Port?.ToString() ?? "";
        _macAddress = session.MacAddress ?? "";
        _device = DeviceChoice.All.FirstOrDefault(d => d.Value == session.DeviceKind) ?? DeviceChoice.All[0];
        _protocol = ProtocolChoice.All.First(p => p.Value == session.Protocol);
        _folder = Folders.FirstOrDefault(f => f.Id == session.FolderId) ?? Folders[0];
        _tagsText = string.Join(", ", session.Tags);
        _isFavorite = session.IsFavorite;
        _isTemplate = session.IsTemplate;
        _notes = session.Notes ?? "";
        _colorTag = session.ColorTag;
        foreach (var pf in session.PortForwards) PortForwards.Add(pf.Clone());
        Editor = new SettingsEditorModel(hub, session.Settings, session.FolderId, session.Protocol, selfSessionId: session.Id);
        Editor.Changed += (_, _) =>
        {
            MarkDirty();
            OnPropertyChanged(nameof(QuickUsername));
            if (IsQuickCreate) SyncQuickCredentialFromEditor();
        };
        PortForwards.CollectionChanged += (_, _) => { MarkDirty(); OnPropertyChanged(nameof(HasPortForwards)); };
        if (IsQuickCreate)
        {
            RebuildQuickCredentials();
            SyncQuickCredentialFromEditor();
        }
        UpdateTitle();
        hub.Store.Changed += OnStoreChanged;
    }

    public Guid SessionId { get; }
    public bool IsNew { get; }
    /// <summary>True for a new-session tab opened from any creation entry point, so it starts as a minimal Quick create form.</summary>
    public bool IsQuickCreate { get; }
    /// <summary>False while the minimal quick-create fields are shown; true shows the complete editor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMinimalCreation), nameof(ShowFullEditor), nameof(ShowBackToQuickCreate))]
    private bool _isAdvanced;
    public bool IsMinimalCreation => IsQuickCreate && !IsAdvanced;
    public bool ShowFullEditor => !IsMinimalCreation;
    public bool ShowBackToQuickCreate => IsQuickCreate && IsAdvanced;
    public override string IconKey => "Icon.Edit";
    public IReadOnlyList<ProtocolChoice> Protocols => ProtocolChoice.All;
    public IReadOnlyList<DeviceChoice> Devices => DeviceChoice.All;
    public List<FolderChoice> Folders { get; private set; }
    public SettingsEditorModel Editor { get; }
    public ObservableCollection<PortForwardRule> PortForwards { get; } = new();
    public IReadOnlyList<string?> Colors { get; } = new string?[] { null, "#E5534B", "#E0823D", "#D4A72C", "#3FA266", "#2F9AA3", "#4C7FE0", "#9A6BE0", "#C95FA8" };

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _macAddress;
    [ObservableProperty] private DeviceChoice _device;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSsh), nameof(IsRdp), nameof(PortPlaceholder), nameof(CanTestLogin), nameof(QuickCreateHint))] private ProtocolChoice _protocol;
    [ObservableProperty] private FolderChoice _folder;
    [ObservableProperty] private string _tagsText;
    [ObservableProperty] private bool _isFavorite;
    [ObservableProperty] private bool _isTemplate;
    [ObservableProperty] private string _notes;
    [ObservableProperty] private string? _colorTag;
    [ObservableProperty] private string? _nameError;
    [ObservableProperty] private string? _hostError;
    [ObservableProperty] private string? _portError;
    [ObservableProperty] private string? _macError;
    [ObservableProperty] private string? _formError;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool _testSucceeded;
    [ObservableProperty] private QuickCredentialOption? _quickCredential;
    [ObservableProperty] private string? _quickCredentialError;
    [ObservableProperty] private string _quickCredentialSearch = "";
    [ObservableProperty] private bool _isQuickCredentialPopupOpen;
    [ObservableProperty] private PortForwardRule? _selectedForward;

    /// <summary>Saved credential choices matching the text typed into the credential profile field.</summary>
    public ObservableCollection<QuickCredentialOption> QuickCredentials { get; } = new();
    public bool HasNoQuickCredentialMatches => QuickCredentials.Count == 0;

    /// <summary>Quick-create User name, bound to the same Connection > Username setting row as the full editor.</summary>
    public string QuickUsername
    {
        get => Editor[nameof(SettingsBag.Username)]?.TextValue ?? "";
        set
        {
            var row = Editor[nameof(SettingsBag.Username)];
            if (row == null) return;
            row.TextValue = value ?? "";
            QuickCredentialError = null;
        }
    }

    public bool IsSsh => Protocol.Value == ConnectionProtocol.Ssh;
    public string DetectedDeviceText => DeviceIdentification.DetectedText(_hub.Store.GetSession(SessionId)?.DetectedDevice ?? DetectedDeviceKind.None);
    public bool HasDetectedDevice => DetectedDeviceText.Length > 0;
    public bool IsRdp => Protocol.Value == ConnectionProtocol.Rdp;
    public bool HasPortForwards => PortForwards.Count > 0;
    public string PortPlaceholder => Session.DefaultPort(Protocol.Value).ToString();
    public bool CanTestLogin => Protocol.Value != ConnectionProtocol.Rdp;
    public bool IsDirty => _dirty;

    /// <summary>One-line explanation under the quick-create fields: default port, credentials and where the other options live.</summary>
    public string QuickCreateHint => Protocol.Value switch
    {
        ConnectionProtocol.Rdp => "Uses Remote Desktop on port 3389. Pick a saved credential profile or type a user name and password; everything else is under Advanced settings.",
        ConnectionProtocol.Sftp => "Uses SFTP with automatic SCP fallback on port 22. Pick a saved credential profile or type a user name and password; everything else is under Advanced settings.",
        _ => "Uses SSH on port 22. Pick a saved credential profile or type a user name and password; keys, jump host, proxy, port forwarding, terminal options and all other settings are under Advanced settings.",
    };

    [RelayCommand]
    private void ToggleAdvanced() => IsAdvanced = !IsAdvanced;

    partial void OnIsAdvancedChanged(bool value) => UpdateTitle();

    partial void OnNameChanged(string value) { NameError = null; MarkDirty(); }
    partial void OnHostChanged(string value) { HostError = null; MarkDirty(); if (IsQuickCreate && string.IsNullOrWhiteSpace(Name)) UpdateTitle(); }
    partial void OnPortChanged(string value) { PortError = null; MarkDirty(); if (IsQuickCreate && string.IsNullOrWhiteSpace(Name)) UpdateTitle(); }
    partial void OnMacAddressChanged(string value) { MacError = null; MarkDirty(); }
    partial void OnDeviceChanged(DeviceChoice value) => MarkDirty();
    partial void OnProtocolChanged(ProtocolChoice value) { Editor.SetContext(Folder.Id, value.Value); MarkDirty(); if (IsQuickCreate && string.IsNullOrWhiteSpace(Name)) UpdateTitle(); }
    partial void OnFolderChanged(FolderChoice value)
    {
        Editor.SetContext(value?.Id, Protocol.Value);
        MarkDirty();
        if (IsQuickCreate)
        {
            RebuildQuickCredentials();
            SyncQuickCredentialFromEditor();
        }
    }
    partial void OnTagsTextChanged(string value) => MarkDirty();
    partial void OnIsFavoriteChanged(bool value) => MarkDirty();
    partial void OnIsTemplateChanged(bool value) => MarkDirty();
    partial void OnNotesChanged(string value) => MarkDirty();
    partial void OnColorTagChanged(string? value) => MarkDirty();

    partial void OnQuickCredentialChanged(QuickCredentialOption? value)
    {
        if (value == null) return;
        SetQuickCredentialSearchSilently(value.Label);
        if (_syncingQuickCredential || !IsQuickCreate) return;
        var row = Editor[nameof(SettingsBag.CredentialId)];
        if (row == null) return;
        QuickCredentialError = null;
        row.OwnValue = value.Id is { } id && id != Guid.Empty ? id : null;
    }

    partial void OnQuickCredentialSearchChanged(string value)
    {
        if (_settingQuickCredentialText) return;
        RefreshQuickCredentials(value);
        IsQuickCredentialPopupOpen = true;
    }

    private void SetQuickCredentialSearchSilently(string text)
    {
        if (string.Equals(QuickCredentialSearch, text, StringComparison.Ordinal)) return;
        _settingQuickCredentialText = true;
        try { QuickCredentialSearch = text; }
        finally { _settingQuickCredentialText = false; }
    }

    private void RefreshQuickCredentials(string query)
    {
        var trimmed = (query ?? "").Trim();
        QuickCredentials.Clear();
        foreach (var option in _allQuickCredentials)
            if (QuickCredentialMatches(option, trimmed))
                QuickCredentials.Add(option);
        OnPropertyChanged(nameof(HasNoQuickCredentialMatches));
    }

    private static bool QuickCredentialMatches(QuickCredentialOption option, string query)
    {
        if (query.Length == 0) return true;
        foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!option.Label.Contains(word, StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }

    /// <summary>Selects a profile from the searchable quick-create field and restores the complete list for the next open.</summary>
    public void SelectQuickCredential(QuickCredentialOption? option)
    {
        if (option == null) return;
        IsQuickCredentialPopupOpen = false;
        if (!ReferenceEquals(QuickCredential, option)) QuickCredential = option;
        else SetQuickCredentialSearchSilently(option.Label);
        RefreshQuickCredentials("");
    }

    /// <summary>Opens the drop-down from the arrow: show every profile, or the current typed filter if the user is searching.</summary>
    public void OpenQuickCredentialList()
    {
        var selectedLabel = QuickCredential?.Label ?? "";
        if (string.IsNullOrWhiteSpace(QuickCredentialSearch) || string.Equals(QuickCredentialSearch, selectedLabel, StringComparison.Ordinal))
        {
            SetQuickCredentialSearchSilently(selectedLabel);
            RefreshQuickCredentials("");
        }
        else
        {
            RefreshQuickCredentials(QuickCredentialSearch);
        }
        IsQuickCredentialPopupOpen = true;
    }

    /// <summary>Closes the search list and puts the currently selected profile label back in the field.</summary>
    public void RestoreQuickCredentialText()
    {
        IsQuickCredentialPopupOpen = false;
        SetQuickCredentialSearchSilently(QuickCredential?.Label ?? "");
        RefreshQuickCredentials("");
    }

    /// <summary>Rebuilds the quick-create credential profile picker from the vault and the inherited default.</summary>
    private void RebuildQuickCredentials()
    {
        var row = Editor[nameof(SettingsBag.CredentialId)];
        var inheritedId = row?.InheritedValue as Guid?;
        var inherited = inheritedId is { } ig && ig != Guid.Empty ? _hub.Store.GetCredential(ig) : null;
        var defaultLabel = inherited != null
            ? $"Default - {inherited.Name} ({SettingsEditorModel.DescribeKind(inherited.Kind)})"
            : "Default - no saved profile (ask at connect)";
        _allQuickCredentials.Clear();
        _allQuickCredentials.Add(new QuickCredentialOption(null, defaultLabel));
        foreach (var c in _hub.Store.Credentials.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var extra = SettingsEditorModel.DescribeKind(c.Kind);
            if (!string.IsNullOrWhiteSpace(c.Username)) extra += " - " + c.Username;
            _allQuickCredentials.Add(new QuickCredentialOption(c.Id, $"{c.Name} - {extra}"));
        }
        RefreshQuickCredentials(IsQuickCredentialPopupOpen ? QuickCredentialSearch : "");
    }

    /// <summary>Keeps the quick-create picker in step with the shared Credential profile setting row.</summary>
    private void SyncQuickCredentialFromEditor()
    {
        var row = Editor[nameof(SettingsBag.CredentialId)];
        var ownId = row?.OwnValue as Guid?;
        if (ownId is { } empty && empty == Guid.Empty) ownId = null;
        var match = _allQuickCredentials.FirstOrDefault(o => o.Id == ownId) ?? _allQuickCredentials.FirstOrDefault();
        if (ReferenceEquals(QuickCredential, match)) return;
        _syncingQuickCredential = true;
        try { QuickCredential = match; }
        finally { _syncingQuickCredential = false; }
    }

    /// <summary>Receives the PasswordBox content from the view; the value never enters a binding or the change log.</summary>
    public void SetQuickPassword(string password)
    {
        password ??= "";
        if (_quickPassword == password) return;
        _quickPassword = password;
        QuickCredentialError = null;
        if (IsQuickCreate)
        {
            _dirty = true;
            UpdateTitle();
        }
    }

    public bool HasQuickPassword => _quickPassword.Length > 0;

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    /// <summary>Resolves the user name and domain a typed quick-create password should be saved with.</summary>
    private (string? Username, string? Domain) ResolveQuickCredentialIdentity(Session s)
    {
        var resolved = _hub.Settings.Resolve(s);
        var effId = Editor[nameof(SettingsBag.CredentialId)]?.Effective as Guid?;
        var profile = effId is { } g && g != Guid.Empty ? _hub.Store.GetCredential(g) : null;
        return (FirstNonEmpty(s.Settings.Username, resolved.Username, profile?.Username),
                FirstNonEmpty(profile?.Domain, resolved.Domain));
    }

    /// <summary>
    /// Saves a typed quick-create password as a new encrypted credential profile for this session and links it
    /// to the session. The profile picked in the picker (if any) is left unchanged.
    /// </summary>
    private bool ApplyQuickCredentials(Session s)
    {
        if (!IsQuickCreate || _quickPassword.Length == 0) return true;
        var (username, domain) = ResolveQuickCredentialIdentity(s);
        if (string.IsNullOrWhiteSpace(username))
        {
            QuickCredentialError = "Enter a user name to save this password.";
            return false;
        }
        try
        {
            var name = SessionQuickCreate.CredentialName(username, s.Host, s.Name, _hub.Store.Credentials.Select(c => c.Name));
            var saved = _hub.Credentials.Save(new CredentialProfile
            {
                Name = name,
                Kind = CredentialKind.Password,
                Username = username,
                Domain = domain,
            }, _quickPassword);
            _hub.Audit.Record(AuditKind.Security, $"Created credential {saved.Name}", s);
            s.Settings.CredentialId = saved.Id;
            _quickPassword = "";
            return true;
        }
        catch (Infrastructure.Security.VaultUnavailableException ex)
        {
            QuickCredentialError = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            QuickCredentialError = "The password could not be saved: " + Core.Security.Redactor.Redact(ex.Message);
            return false;
        }
    }

    private void MarkDirty()
    {
        _dirty = true;
        UpdateTitle();
    }

    private int? NormalizedPortOrNull()
    {
        if (!int.TryParse(Port.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port)) return null;
        return port is >= 1 and <= 65535 ? port : null;
    }

    private string PreviewName()
    {
        if (!string.IsNullOrWhiteSpace(Name)) return Name.Trim();
        if (IsQuickCreate) return SessionQuickCreate.DefaultName(Host, NormalizedPortOrNull(), Protocol.Value);
        return "New session";
    }

    private void UpdateTitle()
    {
        var n = PreviewName();
        var untitledNew = IsNew && IsQuickCreate && n == SessionQuickCreate.DefaultSessionName;
        Title = (untitledNew ? "" : IsNew ? "New: " : "Edit: ") + n + (_dirty ? " •" : "");
        Subtitle = IsMinimalCreation ? "Quick create" : "Session settings";
    }

    private void OnStoreChanged(object? sender, Infrastructure.Storage.DataChangedEventArgs e)
    {
        Hub.OnUi(() =>
        {
            if (e.Kind == Infrastructure.Storage.DataKind.Folders)
            {
                var current = Folder?.Id;
                Folders = FolderChoices.Build(_hub);
                OnPropertyChanged(nameof(Folders));
                Folder = Folders.FirstOrDefault(f => f.Id == current) ?? Folders[0];
                Editor.RefreshInherited();
                if (IsQuickCreate) { RebuildQuickCredentials(); SyncQuickCredentialFromEditor(); }
            }
            else if (e.Kind is Infrastructure.Storage.DataKind.Credentials or Infrastructure.Storage.DataKind.Sessions)
            {
                Editor.RefreshOptions();
                OnPropertyChanged(nameof(DetectedDeviceText));
                OnPropertyChanged(nameof(HasDetectedDevice));
                if (IsQuickCreate) { RebuildQuickCredentials(); SyncQuickCredentialFromEditor(); }
            }
        });
    }

    /// <summary>Builds the session from the form. Returns null and sets errors when invalid.</summary>
    private Session? BuildSession(bool forTest = false)
    {
        NameError = HostError = PortError = MacError = FormError = null;
        var s = _original.Clone();
        var typedName = Name.Trim();
        if (typedName.Length == 0 && IsQuickCreate)
            typedName = SessionQuickCreate.DefaultName(Host, NormalizedPortOrNull(), Protocol.Value);
        s.Name = string.IsNullOrWhiteSpace(Name) && forTest ? Host.Trim() : typedName;
        s.Host = Host.Trim();
        s.Protocol = Protocol.Value;
        s.FolderId = Folder?.Id;
        var macText = MacAddress.Trim();
        if (macText.Length == 0) s.MacAddress = null;
        else if (Core.Networking.WakeOnLan.TryParseMac(macText, out var macBytes)) s.MacAddress = Core.Networking.WakeOnLan.FormatMac(macBytes);
        else { MacError = "Enter a MAC address like AA:BB:CC:DD:EE:FF (or leave it empty)."; return null; }
        s.DeviceKind = Device.Value;
        s.Tags = TagsText.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.TrimStart('#')).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        s.IsFavorite = IsFavorite;
        s.IsTemplate = IsTemplate;
        s.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes;
        s.ColorTag = ColorTag;
        s.PortForwards = PortForwards.Select(p => p.Clone()).ToList();
        if (Port.Trim().Length == 0) s.Port = null;
        else if (int.TryParse(Port.Trim(), out var p)) s.Port = p == Session.DefaultPort(s.Protocol) ? null : p;
        else { PortError = "Enter a number between 1 and 65535."; return null; }

        if (Editor.HasErrors) { FormError = "Fix the highlighted settings first."; return null; }
        s.Settings = Editor.ToBag();
        if (s.Protocol == ConnectionProtocol.Rdp) s.PortForwards.Clear();

        var issues = SessionValidator.Validate(s);
        foreach (var i in issues)
        {
            switch (i.Field)
            {
                case "Name": NameError ??= i.Message; break;
                case "Host": HostError ??= i.Message; break;
                case "Port": PortError ??= i.Message; break;
                case "MacAddress": MacError ??= i.Message; break;
                default:
                    if (Editor[i.Field] is { } row) row.Error = i.Message;
                    else FormError ??= i.Message;
                    break;
            }
        }
        if (s.Settings.JumpHostSessionId is { } jump && jump != Guid.Empty && CreatesJumpCycle(s.Id, jump))
            Editor[nameof(SettingsBag.JumpHostSessionId)]!.Error = "This jump host already routes through this session.";
        if (issues.Count > 0 && FormError == null && (NameError ?? HostError ?? PortError ?? MacError) == null) FormError = "Some settings are not valid.";
        if (NameError != null || HostError != null || PortError != null || MacError != null || FormError != null || Editor.HasErrors) return null;
        return s;
    }

    private bool CreatesJumpCycle(Guid self, Guid jump)
    {
        var seen = new HashSet<Guid> { self };
        Guid? cur = jump;
        for (var i = 0; i < 10 && cur is { } c && c != Guid.Empty; i++)
        {
            if (!seen.Add(c)) return true;
            var next = _hub.Store.GetSession(c);
            if (next == null) return false;
            cur = _hub.Settings.Resolve(next).JumpHostSessionId;
        }
        return false;
    }

    [RelayCommand]
    private void Save() => SaveCore(connect: false);

    [RelayCommand]
    private void SaveAndConnect() => SaveCore(connect: true);

    private void SaveCore(bool connect)
    {
        QuickCredentialError = null;
        var s = BuildSession();
        if (s == null) return;
        if (!ApplyQuickCredentials(s)) return;
        if (IsNew && _hub.Store.GetSession(s.Id) == null) s.SortOrder = _hub.Store.Sessions.Count(x => x.FolderId == s.FolderId);
        _hub.Store.SaveSession(s);
        _hub.Audit.Record(AuditKind.SessionChanged, IsNew ? $"Created session {s.Name}" : $"Updated session {s.Name}", s);
        _dirty = false;
        _main.CloseTabSilently(this);
        _main.Explorer.RevealSession(s.Id);
        _hub.Notify.Success(IsNew ? "Session created" : "Session saved", s.Name);
        foreach (var t in _main.Tabs.Where(t => t.Session?.Id == s.Id)) _hub.Registry.Handles.FirstOrDefault(h => h.Session.Id == s.Id)?.UpdateSession(s);
        if (connect && !s.IsTemplate) _main.Connect(s);
    }

    [RelayCommand]
    private async Task TestConnection()
    {
        QuickCredentialError = null;
        var s = BuildSession(forTest: true);
        if (s == null) return;
        // A typed quick-create password is tested from memory; nothing is written to the vault or store.
        CredentialProfile? previewCredential = null;
        string? previewPassword = null;
        if (IsQuickCreate && _quickPassword.Length > 0)
        {
            var (previewUser, previewDomain) = ResolveQuickCredentialIdentity(s);
            if (string.IsNullOrWhiteSpace(previewUser))
            {
                QuickCredentialError = "Enter a user name to test this password.";
                return;
            }
            previewCredential = new CredentialProfile { Name = "Preview", Kind = CredentialKind.Password, Username = previewUser, Domain = previewDomain };
            previewPassword = _quickPassword;
        }
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        IsTesting = true;
        TestResult = null;
        try
        {
            if (s.Protocol == ConnectionProtocol.Rdp)
            {
                var timeout = _hub.Settings.Resolve(s).ConnectTimeoutSeconds ?? 15;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_testCts.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(timeout));
                using var tcp = new TcpClient();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await tcp.ConnectAsync(s.Host, s.EffectivePort, cts.Token);
                TestSucceeded = true;
                TestResult = $"Port {s.EffectivePort} on {s.Host} is reachable ({sw.ElapsedMilliseconds} ms). Sign-in and certificate are checked when you connect.";
            }
            else
            {
                using var link = await _hub.Connector.ConnectSshAsync(s, _testCts.Token, previewCredential, previewPassword);
                TestSucceeded = true;
                TestResult = $"Signed in successfully via {link.Route}. Server: {link.ServerVersion}; cipher {link.Cipher}.";
            }
        }
        catch (ConnectionFailedException ex)
        {
            TestSucceeded = false;
            TestResult = ex.Message;
        }
        catch (OperationCanceledException)
        {
            TestSucceeded = false;
            TestResult = "Timed out or cancelled.";
        }
        catch (SocketException ex)
        {
            TestSucceeded = false;
            TestResult = ex.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => $"Connection refused on port {s.EffectivePort}. Check that Remote Desktop is enabled and the port is correct.",
                SocketError.HostNotFound or SocketError.NoData => $"The host name “{s.Host}” could not be resolved.",
                SocketError.TimedOut => "The server did not answer in time. Check the firewall and network.",
                _ => ex.Message,
            };
        }
        catch (Exception ex)
        {
            TestSucceeded = false;
            TestResult = Core.Security.Redactor.Redact(ex.Message);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void CancelTest() => _testCts?.Cancel();

    [RelayCommand]
    private async Task AddForward()
    {
        var rule = await _hub.Dialogs.ShowAsync(new PortForwardDialog(null));
        if (rule != null) PortForwards.Add(rule);
    }

    [RelayCommand]
    private async Task EditForward(PortForwardRule? rule)
    {
        rule ??= SelectedForward;
        if (rule == null) return;
        var edited = await _hub.Dialogs.ShowAsync(new PortForwardDialog(rule));
        if (edited == null) return;
        var i = PortForwards.IndexOf(rule);
        if (i >= 0) PortForwards[i] = edited;
    }

    [RelayCommand]
    private void RemoveForward(PortForwardRule? rule)
    {
        rule ??= SelectedForward;
        if (rule != null) PortForwards.Remove(rule);
    }

    [RelayCommand]
    private async Task NewCredential()
    {
        var created = await CredentialDialog.CreateAsync(_hub, null, Protocol.Value == ConnectionProtocol.Rdp ? CredentialKind.Password : null);
        if (created == null) return;
        Editor.RefreshOptions();
        var row = Editor[nameof(SettingsBag.CredentialId)]!;
        row.OwnValue = created.Id;
    }

    [RelayCommand]
    private void PickColor(string? color) => ColorTag = color;

    [RelayCommand]
    private async Task Cancel()
    {
        if (await CloseAsync()) _main.CloseTabSilently(this);
    }

    public override async Task<bool> CloseAsync()
    {
        if (_dirty)
        {
            var r = await _hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "Discard changes?",
                Message = $"Your changes to “{(string.IsNullOrWhiteSpace(Name) ? "the new session" : Name)}” have not been saved.",
                PrimaryText = "Discard",
                IsDanger = true,
            });
            if (r?.Confirmed != true) return false;
        }
        _testCts?.Cancel();
        _hub.Store.Changed -= OnStoreChanged;
        return true;
    }
}

/// <summary>Edit a folder's name, notes and default settings inherited by everything inside it.</summary>
public sealed partial class FolderEditorViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly Folder _original;
    private bool _dirty;

    public FolderEditorViewModel(MainViewModel main, Hub hub, Folder folder, bool isNew)
    {
        _main = main;
        _hub = hub;
        _original = folder.Clone();
        IsNew = isNew;
        FolderId = folder.Id;
        Parents = FolderChoices.Build(hub, exclude: isNew ? null : folder.Id);
        _name = folder.Name;
        _notes = folder.Notes ?? "";
        _parent = Parents.FirstOrDefault(p => p.Id == folder.ParentId) ?? Parents[0];
        Editor = new SettingsEditorModel(hub, folder.Defaults, folder.ParentId, null);
        Editor.Changed += (_, _) => MarkDirty();
        var ids = new HashSet<Guid>(hub.Store.GetDescendantFolderIds(folder.Id).Append(folder.Id));
        AffectedSessions = hub.Store.Sessions.Count(s => s.FolderId is { } f && ids.Contains(f));
        UpdateTitle();
    }

    public Guid FolderId { get; }
    public bool IsNew { get; }
    public override string IconKey => "Icon.Folder";
    public List<FolderChoice> Parents { get; }
    public SettingsEditorModel Editor { get; }
    public int AffectedSessions { get; }
    public string AffectedText => AffectedSessions == 0 ? "No sessions inherit from this folder yet." : $"{AffectedSessions} session(s) in this folder and its subfolders inherit these defaults unless they override them.";

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _notes;
    [ObservableProperty] private FolderChoice _parent;
    [ObservableProperty] private string? _nameError;

    partial void OnNameChanged(string value) { NameError = null; MarkDirty(); }
    partial void OnNotesChanged(string value) => MarkDirty();
    partial void OnParentChanged(FolderChoice value) { Editor.SetContext(value?.Id, null); MarkDirty(); }

    private void MarkDirty() { _dirty = true; UpdateTitle(); }

    private void UpdateTitle()
    {
        Title = (IsNew ? "New folder: " : "Folder: ") + (string.IsNullOrWhiteSpace(Name) ? "Untitled" : Name.Trim()) + (_dirty ? " •" : "");
        Subtitle = "Folder defaults";
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Name)) { NameError = "Give the folder a name."; return; }
        if (Name.Trim().Length > 120) { NameError = "Use 120 characters or fewer."; return; }
        if (Editor.HasErrors) return;
        var defaults = Editor.ToBag();
        if (defaults.ProxyHost is { } ph && HostValidator.Validate(ph) is { } pe) { Editor[nameof(SettingsBag.ProxyHost)]!.Error = pe; return; }
        if (defaults.GatewayHost is { } gh && HostValidator.Validate(gh) is { } ge) { Editor[nameof(SettingsBag.GatewayHost)]!.Error = ge; return; }
        if (defaults.EnvironmentVariables is { } env && EnvironmentVariableParser.Validate(env) is { } ee) { Editor[nameof(SettingsBag.EnvironmentVariables)]!.Error = ee; return; }
        var f = _original.Clone();
        f.Name = Name.Trim();
        f.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes;
        f.ParentId = Parent?.Id;
        f.Defaults = defaults;
        if (IsNew) f.SortOrder = _hub.Store.Folders.Count(x => x.ParentId == f.ParentId);
        _hub.Store.SaveFolder(f);
        _hub.Audit.Record(AuditKind.SessionChanged, IsNew ? $"Created folder {f.Name}" : $"Updated folder {f.Name}");
        _dirty = false;
        _main.CloseTabSilently(this);
        _main.Explorer.Reselect(f.Id);
    }

    [RelayCommand]
    private async Task Cancel()
    {
        if (await CloseAsync()) _main.CloseTabSilently(this);
    }

    public override async Task<bool> CloseAsync()
    {
        if (_dirty && !await _hub.Dialogs.ConfirmAsync("Discard changes?", "Your folder changes have not been saved.", "Discard", danger: true)) return false;
        return true;
    }
}

/// <summary>Apply the same change to many sessions at once. Only fields the user ticks are changed.</summary>
public sealed partial class BulkEditDialog : DialogBase<bool>
{
    private readonly Hub _hub;
    private readonly IReadOnlyList<Session> _sessions;

    public BulkEditDialog(Hub hub, IReadOnlyList<Session> sessions)
    {
        _hub = hub;
        _sessions = sessions;
        Title = $"Edit {sessions.Count} sessions";
        Width = 560;
        Folders = FolderChoices.Build(hub);
        _folder = Folders[0];
        Credentials = new List<SettingOption> { new(Guid.Empty, "None (inherit from folder)") };
        Credentials.AddRange(hub.Store.Credentials.Select(c => new SettingOption(c.Id, c.Name)));
        _credential = Credentials[0];
    }

    public IReadOnlyList<string> Names => _sessions.Select(s => s.Name).ToList();
    public List<FolderChoice> Folders { get; }
    public List<SettingOption> Credentials { get; }

    [ObservableProperty] private bool _changeFolder;
    [ObservableProperty] private FolderChoice _folder;
    [ObservableProperty] private bool _changeCredential;
    [ObservableProperty] private SettingOption _credential;
    [ObservableProperty] private bool _changeUsername;
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _addTags;
    [ObservableProperty] private string _tagsToAdd = "";
    [ObservableProperty] private bool _removeTags;
    [ObservableProperty] private string _tagsToRemove = "";
    [ObservableProperty] private bool _changeFavorite;
    [ObservableProperty] private bool _favorite = true;
    [ObservableProperty] private string? _error;

    private static List<string> SplitTags(string s) => s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.TrimStart('#')).Where(t => t.Length is > 0 and <= 40).ToList();

    [RelayCommand]
    private void Apply()
    {
        if (!(ChangeFolder || ChangeCredential || ChangeUsername || AddTags || RemoveTags || ChangeFavorite)) { Error = "Tick at least one change to apply."; return; }
        var add = SplitTags(TagsToAdd);
        var remove = new HashSet<string>(SplitTags(TagsToRemove), StringComparer.OrdinalIgnoreCase);
        var changed = new List<Session>();
        foreach (var orig in _sessions)
        {
            var s = _hub.Store.GetSession(orig.Id);
            if (s == null) continue;
            if (ChangeFolder) s.FolderId = Folder.Id;
            if (ChangeCredential) s.Settings.CredentialId = Credential.Value is Guid g && g == Guid.Empty ? null : (Guid?)Credential.Value;
            if (ChangeUsername) s.Settings.Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim();
            if (AddTags) foreach (var t in add) if (!s.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) s.Tags.Add(t);
            if (RemoveTags) s.Tags.RemoveAll(remove.Contains);
            if (ChangeFavorite) s.IsFavorite = Favorite;
            changed.Add(s);
        }
        _hub.Store.SaveSessions(changed);
        _hub.Audit.Record(AuditKind.SessionChanged, $"Bulk edited {changed.Count} sessions");
        Complete(true);
    }
}

/// <summary>Create or edit a credential profile. The password goes from the PasswordBox straight to the vault.</summary>
public sealed partial class CredentialDialog : DialogBase<CredentialProfile>
{
    private readonly Hub _hub;
    private readonly CredentialProfile _profile;

    public CredentialDialog(Hub hub, CredentialProfile? existing, CredentialKind? suggested, string? initialPassword = null,
        string? initialName = null, string? initialUsername = null)
    {
        _hub = hub;
        _profile = existing?.Clone() ?? new CredentialProfile { Kind = suggested ?? CredentialKind.Password };
        InitialPassword = initialPassword;
        IsNew = existing == null;
        Title = IsNew ? "New credential" : $"Edit credential - {existing!.Name}";
        Width = 580;
        _name = IsNew && !string.IsNullOrWhiteSpace(initialName) ? initialName.Trim() : _profile.Name;
        _username = IsNew && !string.IsNullOrWhiteSpace(initialUsername) ? initialUsername.Trim() : _profile.Username ?? "";
        _domain = _profile.Domain ?? "";
        _notes = _profile.Notes ?? "";
        _folder = _profile.Folder ?? "";
        _url = _profile.Url ?? "";
        _tagsText = TagList.Format(_profile.Tags);
        _favorite = _profile.IsFavorite;
        _kind = _profile.Kind;
        Keys = hub.Store.Keys.Select(k => new SettingOption(k.Id, $"{k.Name}  · {k.Algorithm}{(k.Certificate != null ? " + certificate" : "")}")).ToList();
        _key = Keys.FirstOrDefault(k => (Guid)k.Value! == _profile.KeyId) ?? Keys.FirstOrDefault();
        HasStoredPassword = !IsNew && hub.Credentials.HasPassword(_profile);
        UsageCount = IsNew ? 0 : hub.Store.CountCredentialUsage(_profile.Id);
        AgentAvailable = hub.Connector.Agent.IsAvailable;
    }

    public static Task<CredentialProfile?> CreateAsync(Hub hub, CredentialProfile? existing, CredentialKind? suggested, string? initialPassword = null,
        string? initialName = null, string? initialUsername = null)
        => hub.Dialogs.ShowAsync(new CredentialDialog(hub, existing, suggested, initialPassword, initialName, initialUsername));

    internal string? InitialPassword { get; }
    public bool IsNew { get; }
    public bool HasStoredPassword { get; }
    public int UsageCount { get; }
    public bool AgentAvailable { get; }
    public IReadOnlyList<CredentialKind> Kinds { get; } = Enum.GetValues<CredentialKind>();
    public List<SettingOption> Keys { get; }
    public bool HasKeys => Keys.Count > 0;

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _username;
    [ObservableProperty] private string _domain;
    [ObservableProperty] private string _notes;
    [ObservableProperty] private string _folder;
    [ObservableProperty] private string _url;
    [ObservableProperty] private string _tagsText;
    [ObservableProperty] private bool _favorite;
    [ObservableProperty] private string? _passwordStrengthText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsPassword), nameof(IsKey), nameof(IsAgent), nameof(KindHelp))] private CredentialKind _kind;
    [ObservableProperty] private SettingOption? _key;
    [ObservableProperty] private bool _clearPassword;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _generatorLengthText = "20";
    [ObservableProperty] private bool _generatorSymbols = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasGeneratedInfo))] private string? _generatedInfo;

    public bool HasGeneratedInfo => !string.IsNullOrEmpty(GeneratedInfo);
    public bool IsPassword => Kind == CredentialKind.Password;
    public bool IsKey => Kind == CredentialKind.PrivateKey;
    public bool IsAgent => Kind == CredentialKind.Agent;

    public string KindHelp => Kind switch
    {
        CredentialKind.Password => "The password is encrypted with a key protected by Windows (DPAPI) and stored in Windows Credential Manager. It is never written to the database, logs or exports in plain text.",
        CredentialKind.PrivateKey => "Uses an SSH key from the key manager. Import or generate keys under Vault › SSH keys.",
        CredentialKind.Agent => AgentAvailable ? "Uses keys loaded in the Windows OpenSSH agent. SessionCTRL never sees the private keys." : "The Windows OpenSSH agent is not running. Start the “OpenSSH Authentication Agent” service and add keys with ssh-add.",
        _ => "Only the user name is saved. SessionCTRL asks for the password every time you connect.",
    };

    public static string KindLabel(CredentialKind k) => k switch
    {
        CredentialKind.Password => "Password",
        CredentialKind.PrivateKey => "SSH key",
        CredentialKind.Agent => "SSH agent",
        _ => "Ask on connect",
    };

    /// <summary>Called by the view's Generate button: builds a strong random password for the PasswordBox and describes it.</summary>
    internal string GenerateStrongPassword()
    {
        var length = int.TryParse(GeneratorLengthText, out var parsed) ? parsed : 20;
        length = Math.Clamp(length, PasswordGenerator.MinLength, PasswordGenerator.MaxLength);
        GeneratorLengthText = length.ToString();
        var password = PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = length, Symbols = GeneratorSymbols });
        var description = PasswordGenerator.Describe(password) + (GeneratorSymbols ? "" : " (symbols off)");
        GeneratedInfo = description;
        PasswordStrengthText = description;
        ClearPassword = false;
        Error = null;
        return password;
    }

    /// <summary>Updates the live strength line while the password box changes.</summary>
    internal void UpdatePasswordStrength(string password)
        => PasswordStrengthText = string.IsNullOrEmpty(password) ? null : PasswordGenerator.Describe(password);

    internal void CopyPasswordForEditor(string password)
    {
        if (string.IsNullOrEmpty(password)) { GeneratedInfo = null; Error = "Enter or generate a password first."; return; }
        if (!SecretClipboard.Copy(password)) { Error = "The clipboard is busy. Try copying again."; return; }
        Error = null;
        _hub.Notify.Info("Password copied", $"The clipboard will be cleared in {SecretClipboard.ClearSeconds} seconds.");
    }

    /// <summary>Called by the view with the PasswordBox content (empty = keep the stored password).</summary>
    internal void Accept(string password)
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(Name)) { Error = "Give the credential a name."; return; }
        if (IsKey && Key == null) { Error = "Choose an SSH key, or import one first under Vault › SSH keys."; return; }
        _profile.Name = Name.Trim();
        _profile.Kind = Kind;
        _profile.Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim();
        _profile.Domain = string.IsNullOrWhiteSpace(Domain) ? null : Domain.Trim();
        _profile.Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes;
        _profile.Folder = string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim();
        _profile.Url = string.IsNullOrWhiteSpace(Url) ? null : Url.Trim();
        _profile.Tags = TagList.Parse(TagsText);
        _profile.IsFavorite = Favorite;
        _profile.KeyId = IsKey ? (Guid?)Key!.Value : null;
        string? newPassword = null;
        if (IsPassword)
        {
            if (ClearPassword) newPassword = "";
            else if (password.Length > 0) newPassword = password;
        }
        else if (_profile.PasswordSecretId != null) newPassword = "";
        try
        {
            var saved = _hub.Credentials.Save(_profile, newPassword);
            _hub.Audit.Record(AuditKind.Security, IsNew ? $"Created credential {saved.Name}" : $"Updated credential {saved.Name}{(newPassword is { Length: > 0 } ? " (password changed)" : "")}");
            Complete(saved);
        }
        catch (Infrastructure.Security.VaultUnavailableException ex)
        {
            Error = ex.Message;
        }
    }
}
