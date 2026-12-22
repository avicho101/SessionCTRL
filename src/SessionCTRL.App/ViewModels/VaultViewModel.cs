using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public sealed class CredentialRow
{
    public override string ToString() => Name ?? "";

    public CredentialRow(CredentialProfile p, bool hasPassword, int usage) { Profile = p; HasPassword = hasPassword; Usage = usage; }
    public CredentialProfile Profile { get; }
    public string Name => Profile.Name;
    public string KindText => CredentialDialog.KindLabel(Profile.Kind);
    public string User => string.IsNullOrEmpty(Profile.Domain) ? Profile.Username ?? "" : $"{Profile.Domain}\\{Profile.Username}";
    public bool HasPassword { get; }
    public int Usage { get; }
    public string UsageText => Usage == 0 ? "Not used" : Usage == 1 ? "1 session" : $"{Usage} sessions";
    public string SecretText => Profile.Kind switch
    {
        CredentialKind.Password => HasPassword ? "Password saved" : "No password saved",
        CredentialKind.PrivateKey => "Key in vault",
        CredentialKind.Agent => "Keys in agent",
        _ => "Asked on connect",
    };
}

public sealed class KeyRow
{
    public override string ToString() => Name ?? "";

    public KeyRow(SshKeyEntry k, int usage) { Key = k; Usage = usage; }
    public SshKeyEntry Key { get; }
    public string Name => Key.Name;
    public string Type => Key.Bits > 0 ? $"{Key.Algorithm} · {Key.Bits} bits" : Key.Algorithm;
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

public sealed record KeePassImportRequest(string Path, string? KeyFile, bool CreateSessions, string Password);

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

/// <summary>Credentials, SSH keys, known hosts and the SSH agent.</summary>
public sealed partial class VaultViewModel : TabViewModel
{
    private readonly Hub _hub;

    public VaultViewModel(Hub hub)
    {
        _hub = hub;
        Title = "Vault";
        hub.Store.Changed += (_, e) => Hub.OnUi(() =>
        {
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

    public string VaultInfo => $"Secrets are encrypted with AES-256-GCM. The vault key is protected by DPAPI for your Windows account and kept in {_hub.Vault.KeyStoreDescription}.";
    public bool VaultReady => _hub.Vault.Status == Infrastructure.Security.VaultStatus.Ready;
    public bool CredentialsEmpty => Credentials.Count == 0 && CredentialFilter.Length == 0;
    public bool KeysEmpty => Keys.Count == 0;
    public bool HostsEmpty => Hosts.Count == 0 && HostFilter.Length == 0;

    partial void OnHostFilterChanged(string value) => LoadHosts();
    partial void OnCredentialFilterChanged(string value) => LoadCredentials();
    partial void OnSectionIndexChanged(int value) { if (value == 3) RefreshAgent(); }

    public void ShowSection(string section, string? filter)
    {
        var i = Array.IndexOf(SectionNames, section);
        if (i >= 0) SectionIndex = i;
        if (section == "hosts" && filter != null) HostFilter = filter;
    }

    private void LoadCredentials()
    {
        Credentials.Clear();
        foreach (var c in _hub.Store.Credentials)
        {
            if (CredentialFilter.Length > 0 && !(c.Name + " " + c.Username).Contains(CredentialFilter, StringComparison.CurrentCultureIgnoreCase)) continue;
            Credentials.Add(new CredentialRow(c, _hub.Credentials.HasPassword(c), _hub.Store.CountCredentialUsage(c.Id)));
        }
        OnPropertyChanged(nameof(CredentialsEmpty));
    }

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

    // ---------------- credentials ----------------

    [RelayCommand]
    private async Task NewCredential() => await CredentialDialog.CreateAsync(_hub, null, null);

    [RelayCommand]
    private async Task EditCredential(CredentialRow? row)
    {
        row ??= SelectedCredential;
        if (row != null) await CredentialDialog.CreateAsync(_hub, row.Profile, null);
    }

    [RelayCommand]
    private void CopyPassword(CredentialRow? row)
    {
        row ??= SelectedCredential;
        if (row == null) return;
        if (!row.HasPassword) { _hub.Notify.Info("No saved password", $"{row.Name} has no stored password."); return; }
        var password = _hub.Credentials.GetPassword(row.Profile);
        if (string.IsNullOrEmpty(password)) { _hub.Notify.Warning("Could not read password", "The saved password is not available in the vault."); return; }
        if (!SecretClipboard.Copy(password, () => _hub.Notify.Info("Clipboard cleared", "The copied password was removed from the clipboard after 30 seconds.")))
        {
            _hub.Notify.Warning("The clipboard is busy", "Try copying again.");
            return;
        }
        _hub.Notify.Info("Password copied", $"The clipboard will be cleared in {SecretClipboard.ClearSeconds} seconds.");
    }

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
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Core.Security.Redactor.Redact(ex.Message);
            _hub.Log.Warn("keepass", "KeePass import failed: " + message);
            _hub.Notify.Error("KeePass import failed", "Could not open the database. Check the master password, the optional key file and that the file is a KeePass .kdbx database. (" + message + ")");
        }
    }

    [RelayCommand]
    private async Task DeleteCredential(CredentialRow? row)
    {
        row ??= SelectedCredential;
        if (row == null) return;
        var msg = row.Usage > 0
            ? $"{row.UsageText} use this credential. They will ask for credentials when connecting until you choose another profile."
            : "The saved password is removed from the vault.";
        if (!await _hub.Dialogs.ConfirmAsync($"Delete credential “{row.Name}”?", msg, "Delete", danger: true)) return;
        _hub.Credentials.Delete(row.Profile.Id);
        _hub.Audit.Record(AuditKind.Security, $"Deleted credential {row.Name}");
    }

    // ---------------- keys ----------------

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
                var r = await _hub.Dialogs.ShowAsync(new SecretDialog { Title = "Passphrase", Message = $"“{Path.GetFileName(file)}” is encrypted. Enter its passphrase. It is stored in the vault so you are not asked again.", SecretLabel = "Passphrase" });
                if (r == null) return;
                passphrase = r.Secret;
            }
            string? cert = null;
            var certPath = file.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) ? null : file + "-cert.pub";
            if (certPath != null && File.Exists(certPath) && new FileInfo(certPath).Length < 64 * 1024) cert = (await File.ReadAllTextAsync(certPath)).Trim();
            var name = Path.GetFileNameWithoutExtension(file);
            var entry = _hub.Credentials.ImportKey(name, bytes, passphrase, cert);
            _hub.Audit.Record(AuditKind.Security, $"Imported SSH key {entry.Name} ({entry.FingerprintSha256})");
            _hub.Notify.Success("Key imported", $"{entry.Name} · {entry.Algorithm}{(cert != null ? " with certificate" : "")}", "Create credential", () => _hub.Fire(() => CreateCredentialForKey(entry)));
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
        System.Windows.Clipboard.SetText(entry.PublicKey);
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
        System.Windows.Clipboard.SetText(row.Key.PublicKey);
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
        if (!await _hub.Dialogs.ConfirmAsync($"Delete key “{row.Name}”?", msg, "Delete key", danger: true)) return;
        _hub.Credentials.DeleteKey(row.Key.Id);
        _hub.Audit.Record(AuditKind.Security, $"Deleted SSH key {row.Name} ({row.Fingerprint})");
    }

    // ---------------- known hosts ----------------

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
        if (row != null) System.Windows.Clipboard.SetText(row.Fingerprint);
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

    // ---------------- agent ----------------

    [RelayCommand]
    private void RefreshAgent()
    {
        AgentKeys.Clear();
        var agent = _hub.Connector.Agent;
        AgentAvailable = agent.IsAvailable;
        if (!AgentAvailable)
        {
            AgentStatus = "The Windows OpenSSH agent is not running. Start the “OpenSSH Authentication Agent” service (Services app, or: Get-Service ssh-agent | Set-Service -StartupType Automatic -PassThru | Start-Service) and add keys with ssh-add.";
            return;
        }
        try
        {
            foreach (var id in agent.ListIdentities()) AgentKeys.Add(id);
            AgentStatus = AgentKeys.Count == 0 ? "The agent is running but holds no keys. Add one with: ssh-add <path-to-key>" : $"The agent holds {AgentKeys.Count} key(s). Credential profiles of type “SSH agent” use them.";
        }
        catch (Exception ex)
        {
            AgentStatus = "The agent did not respond: " + ex.Message;
        }
    }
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
