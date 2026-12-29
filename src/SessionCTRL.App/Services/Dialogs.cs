using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.ViewModels;
using SessionCTRL.App.Views;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Search;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.Services;

public abstract partial class DialogBase : ObservableObject
{
    public string Title { get; init; } = "";
    public double Width { get; init; } = 460;
    internal event Action? CloseRequested;
    internal abstract void Cancel();
    protected void RequestClose() => CloseRequested?.Invoke();
}

public abstract partial class DialogBase<T> : DialogBase
{
    private readonly TaskCompletionSource<T?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<T?> Result => _tcs.Task;

    protected void Complete(T? value)
    {
        if (_tcs.TrySetResult(value)) RequestClose();
    }

    internal override void Cancel() => Complete(default);

    [RelayCommand]
    protected void Dismiss() => Complete(default);
}

/// <summary>
/// Shows in-app dialogs as owned, borderless sheets. They sit above embedded terminals/remote desktops
/// (which are native windows) and never block other tabs.
/// </summary>
public sealed class DialogService
{
    public Window? Owner { get; set; }

    public Task<T?> ShowAsync<T>(DialogBase<T> vm)
    {
        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess()) return dispatcher.Invoke(() => ShowAsync(vm));
        var owner = Owner is { IsLoaded: true } o ? o : Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        var window = new DialogWindow { DataContext = vm, Width = vm.Width };
        if (owner is { IsLoaded: true } && owner != window) window.Owner = owner;
        vm.CloseRequested += () => window.Dispatcher.BeginInvoke(window.Close);
        window.Closed += (_, _) => vm.Cancel();
        if (owner?.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
        return vm.Result;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string primary = "OK", bool danger = false, string? detail = null)
        => (await ShowAsync(new ConfirmDialog { Title = title, Message = message, PrimaryText = primary, IsDanger = danger, Detail = detail }))?.Confirmed == true;

    /// <summary>Single-button information dialog used for clear explanations when an action is unavailable or fails.</summary>
    public async Task ShowMessageAsync(string title, string message, string? detail = null)
        => await ShowAsync(new ConfirmDialog { Title = title, Message = message, Detail = detail, PrimaryText = "OK", CancelText = "" });
}

public sealed record ConfirmResult(bool Confirmed, bool Checked, bool Secondary);

public sealed partial class ConfirmDialog : DialogBase<ConfirmResult>
{
    public string Message { get; init; } = "";
    public string? Detail { get; init; }
    public string PrimaryText { get; init; } = "OK";
    public string? SecondaryText { get; init; }
    public string CancelText { get; init; } = "Cancel";
    public bool IsDanger { get; init; }
    public string? CheckboxText { get; init; }
    public IReadOnlyList<string>? Items { get; init; }
    [ObservableProperty] private bool _checked;

    [RelayCommand] private void Primary() => Complete(new ConfirmResult(true, Checked, false));
    [RelayCommand] private void Secondary() => Complete(new ConfirmResult(true, Checked, true));
}

public sealed partial class InputDialog : DialogBase<string>
{
    public string Message { get; init; } = "";
    public string Label { get; init; } = "";
    public string PrimaryText { get; init; } = "OK";
    public Func<string, string?>? Validate { get; init; }
    public bool Multiline { get; init; }
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string? _error;

    partial void OnTextChanged(string value) => Error = null;

    [RelayCommand]
    private void Accept()
    {
        var err = Validate?.Invoke(Text);
        if (err != null) { Error = err; return; }
        Complete(Text);
    }
}

/// <summary>Password / passphrase prompt. The secret goes straight from the PasswordBox to the result.</summary>
public sealed partial class SecretDialog : DialogBase<SecretPromptResult>
{
    public string Message { get; init; } = "";
    public bool AskUsername { get; init; }
    public bool OfferSave { get; init; }
    public string SecretLabel { get; init; } = "Password";
    public bool RequireConfirmation { get; init; }
    /// <summary>Set for sign-in prompts so the user can pick a saved credential profile or create one now.</summary>
    public Hub? Hub { get; init; }
    public bool OfferCredentialProfiles { get; init; }
    public string? Host { get; init; }
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _save;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _credentialSearch = "";
    [ObservableProperty] private CredentialPickerItem? _selectedCredential;
    [ObservableProperty] private string? _credentialNotice;

    private readonly List<CredentialPickerItem> _allCredentials = new();
    private bool _applyingCredential;
    private bool _settingUsername;
    private bool _prepared;
    private Guid? _appliedCredentialId;
    private string? _appliedSecret;

    public ObservableCollection<CredentialPickerItem> CredentialChoices { get; } = new();
    public bool HasCredentialMatches => CredentialChoices.Count > 0;
    public bool NoCredentialMatches => OfferCredentialProfiles && _prepared && CredentialChoices.Count == 0;
    public bool ShowUsername => AskUsername || OfferCredentialProfiles;
    public bool ShowSaveOption => OfferSave && _appliedCredentialId == null;
    internal bool HasAppliedCredential => _appliedCredentialId != null;
    public bool FocusCredentialSearchOnLoad => OfferCredentialProfiles && _allCredentials.Count > 0;
    /// <summary>Raised with the saved password when a credential profile is applied so the dialog's PasswordBox can show it masked.</summary>
    public event EventHandler<string>? CredentialApplied;

    /// <summary>Loads saved Password credentials with a stored secret; called once when the dialog opens.</summary>
    public void PrepareForShow()
    {
        if (_prepared || !OfferCredentialProfiles || Hub == null) return;
        _prepared = true;
        _allCredentials.Clear();
        foreach (var c in Hub.Store.Credentials)
        {
            if (c.Kind != CredentialKind.Password) continue;
            bool has;
            try { has = Hub.Credentials.HasPassword(c); } catch (Exception) { has = false; }
            if (!has) continue;
            _allCredentials.Add(CredentialPicker.Create(c.Id, c.Name, c.Username, c.Url, c.Folder, c.Notes, c.Tags,
                c.IsFavorite, c.LastUsedUtc, Host, Username));
        }
        OnPropertyChanged(nameof(FocusCredentialSearchOnLoad));
        ApplyCredentialFilter();
    }

    partial void OnCredentialSearchChanged(string value) => ApplyCredentialFilter();

    partial void OnSelectedCredentialChanged(CredentialPickerItem? value)
    {
        if (_applyingCredential || value == null) return;
        ApplyCredentialChoice(value);
    }

    partial void OnUsernameChanged(string value)
    {
        if (_settingUsername) return;
        ClearAppliedCredential();
    }

    private void ClearAppliedCredential()
    {
        if (_appliedCredentialId == null && _appliedSecret == null) return;
        _appliedCredentialId = null;
        _appliedSecret = null;
        CredentialNotice = null;
        OnPropertyChanged(nameof(ShowSaveOption));
    }

    internal void NotifySecretEdited(string secret)
    {
        if (_appliedCredentialId != null && secret != _appliedSecret) ClearAppliedCredential();
    }

    private void ApplyCredentialFilter()
    {
        if (!OfferCredentialProfiles) return;
        var ordered = CredentialPicker.FilterAndSort(_allCredentials, CredentialSearch);
        _applyingCredential = true;
        try
        {
            var selected = SelectedCredential;
            CredentialChoices.Clear();
            foreach (var c in ordered) CredentialChoices.Add(c);
            SelectedCredential = selected != null && CredentialChoices.Contains(selected) ? selected : null;
        }
        finally { _applyingCredential = false; }
        OnPropertyChanged(nameof(HasCredentialMatches));
        OnPropertyChanged(nameof(NoCredentialMatches));
    }

    private void ApplyCredentialChoice(CredentialPickerItem choice)
    {
        if (Hub == null) return;
        var profile = Hub.Store.GetCredential(choice.Id);
        if (profile == null) { CredentialNotice = "That credential profile no longer exists."; return; }
        string? password;
        try { password = Hub.Credentials.GetPassword(profile); }
        catch (Exception ex) { Error = "Could not read the saved password: " + ex.Message; return; }
        if (string.IsNullOrEmpty(password)) { CredentialNotice = "That credential profile has no saved password."; return; }
        _settingUsername = true;
        try { if (!string.IsNullOrWhiteSpace(profile.Username)) Username = profile.Username!; }
        finally { _settingUsername = false; }
        _appliedCredentialId = profile.Id;
        _appliedSecret = password;
        Error = null;
        Save = false;
        OnPropertyChanged(nameof(ShowSaveOption));
        CredentialNotice = $"Using saved credential \"{profile.Name}\"" + (string.IsNullOrWhiteSpace(profile.Username) ? "." : $" ({profile.Username}).");
        if (!ReferenceEquals(SelectedCredential, choice))
        {
            _applyingCredential = true;
            try { SelectedCredential = choice; }
            finally { _applyingCredential = false; }
        }
        CredentialApplied?.Invoke(this, password);
    }

    [RelayCommand]
    private async Task NewCredentialAsync()
    {
        if (Hub == null) return;
        Error = null;
        var host = Host?.Trim();
        var user = Username.Trim();
        var suggestedName = !string.IsNullOrWhiteSpace(user) && !string.IsNullOrWhiteSpace(host) ? $"{user}@{host}"
            : !string.IsNullOrWhiteSpace(host) ? host : null;
        var created = await CredentialDialog.CreateAsync(Hub, null, CredentialKind.Password,
            initialName: suggestedName, initialUsername: string.IsNullOrWhiteSpace(user) ? null : user);
        if (created == null) return;
        _prepared = false;
        PrepareForShow();
        CredentialSearch = "";
        ApplyCredentialFilter();
        var choice = _allCredentials.FirstOrDefault(c => c.Id == created.Id);
        if (choice != null)
        {
            _applyingCredential = true;
            try { SelectedCredential = choice; }
            finally { _applyingCredential = false; }
            ApplyCredentialChoice(choice);
        }
    }

    internal void Accept(string secret, string? confirmation)
    {
        if (_appliedCredentialId != null && string.IsNullOrEmpty(secret) && !string.IsNullOrEmpty(_appliedSecret))
            secret = _appliedSecret!;
        if (_appliedCredentialId != null && secret != _appliedSecret) ClearAppliedCredential();
        if (AskUsername && string.IsNullOrWhiteSpace(Username)) { Error = "Enter a user name."; return; }
        if (RequireConfirmation && secret != confirmation) { Error = "The two entries do not match."; return; }
        var credentialId = _appliedCredentialId;
        Complete(new SecretPromptResult(secret, credentialId == null && Save,
            string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(), credentialId));
    }
}

public sealed partial class HostKeyDialog : DialogBase<HostKeyDecision>
{
    public HostKeyDialog(HostKeyCheck check, string sessionName)
    {
        Check = check;
        SessionName = sessionName;
        Title = check.Verdict == HostKeyVerdict.Changed ? "Host key changed — connection blocked" : "Verify the server's identity";
        Width = 560;
    }

    public HostKeyCheck Check { get; }
    public string SessionName { get; }
    public bool IsChanged => Check.Verdict == HostKeyVerdict.Changed;
    public string Endpoint => Check.Presented.Port == 22 ? Check.Presented.Host : $"{Check.Presented.Host}:{Check.Presented.Port}";
    public string KeyDescription => $"{Check.Presented.Algorithm}{(Check.Presented.KeyBits > 0 ? $" ({Check.Presented.KeyBits} bits)" : "")}";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(TrustCommand), nameof(AcceptOnceCommand))] private bool _verified;

    private bool CanAccept() => !IsChanged || Verified;

    [RelayCommand(CanExecute = nameof(CanAccept))] private void Trust() => Complete(HostKeyDecision.AcceptAndSave);
    [RelayCommand(CanExecute = nameof(CanAccept))] private void AcceptOnce() => Complete(HostKeyDecision.AcceptOnce);
    [RelayCommand] private void Reject() => Complete(HostKeyDecision.Reject);
    internal override void Cancel() => Complete(HostKeyDecision.Reject);
}

public sealed partial class ConflictDialog : DialogBase<TransferConflictResponse>
{
    public ConflictDialog(TransferConflictRequest r)
    {
        Request = r;
        Title = "File already exists";
        Width = 520;
    }

    public TransferConflictRequest Request { get; }
    public string SourceInfo => $"{TransferJob.FormatBytes(Request.Source.Size)} · {Request.Source.ModifiedUtc?.ToLocalTime():g}";
    public string ExistingInfo => $"{TransferJob.FormatBytes(Request.Existing.Size)} · {Request.Existing.ModifiedUtc?.ToLocalTime():g}";
    public bool SourceIsNewer => ConflictResolver.IsNewer(Request.Source, Request.Existing);
    [ObservableProperty] private bool _applyToAll;

    [RelayCommand] private void Overwrite() => Complete(new(ConflictDecision.Overwrite, ApplyToAll));
    [RelayCommand] private void Skip() => Complete(new(ConflictDecision.Skip, ApplyToAll));
    [RelayCommand] private void Rename() => Complete(new(ConflictDecision.Rename, ApplyToAll));
    internal override void Cancel() => Complete(new(ConflictDecision.Skip, false));
}

public sealed partial class KeyboardInteractiveDialog : DialogBase<string>
{
    public string Instruction { get; init; } = "";
    public string Prompt { get; init; } = "";
    public bool Echo { get; init; }
    [ObservableProperty] private string _text = "";
    internal void Accept(string value) => Complete(value);
}

public sealed partial class PromptField : ObservableObject
{
    public string Label { get; init; } = "";
    public bool IsSecret { get; init; }
    public string Token { get; init; } = "";
    [ObservableProperty] private string _value = "";
}

public sealed partial class MultiPromptDialog : DialogBase<IReadOnlyDictionary<string, string>>
{
    public string Message { get; init; } = "";
    public ObservableCollection<PromptField> Fields { get; } = new();
    /// <summary>Secret values come straight from the PasswordBoxes and never touch a bound property.</summary>
    internal void Accept(IReadOnlyDictionary<PromptField, string> secrets)
        => Complete(Fields.ToDictionary(f => f.Token, f => f.IsSecret ? (secrets.TryGetValue(f, out var v) ? v : "") : f.Value));
}

public sealed partial class ExportDialog : DialogBase<ExportChoice>
{
    public ExportDialog(int sessionCount, bool scoped)
    {
        Title = "Export sessions";
        Width = 520;
        SessionCount = sessionCount;
        Scoped = scoped;
    }

    public int SessionCount { get; }
    public bool Scoped { get; }
    [ObservableProperty] private bool _includeSecrets;
    [ObservableProperty] private bool _encrypt;
    [ObservableProperty] private string? _error;

    partial void OnIncludeSecretsChanged(bool value) { if (value) Encrypt = true; }
    partial void OnEncryptChanged(bool value) { if (!value) IncludeSecrets = false; }

    internal void Accept(string passphrase, string confirmation)
    {
        if (Encrypt)
        {
            if (passphrase.Length < Core.ImportExport.NativeFormat.MinPassphraseLength) { Error = $"Use a passphrase of at least {Core.ImportExport.NativeFormat.MinPassphraseLength} characters."; return; }
            if (passphrase != confirmation) { Error = "The passphrases do not match."; return; }
        }
        Complete(new ExportChoice(IncludeSecrets, Encrypt ? passphrase : null));
    }
}

/// <summary>
/// "Export all sessions &amp; folders" dialog: moves the whole sessions directory to another PC, keeping the folder
/// hierarchy, with an explicit choice between exporting without credentials or with credentials (encrypted).
/// </summary>
public sealed partial class ExportAllDialog : DialogBase<ExportChoice>
{
    public ExportAllDialog(int folderCount, int sessionCount, int credentialCount, int keyCount)
    {
        Title = "Export all sessions & folders";
        Width = 580;
        FolderCount = folderCount;
        SessionCount = sessionCount;
        CredentialCount = credentialCount;
        KeyCount = keyCount;
    }

    public int FolderCount { get; }
    public int SessionCount { get; }
    public int CredentialCount { get; }
    public int KeyCount { get; }
    public string Summary => $"{FolderCount} folder{(FolderCount == 1 ? "" : "s")} · {SessionCount} session{(SessionCount == 1 ? "" : "s")} · {CredentialCount} credential profile{(CredentialCount == 1 ? "" : "s")}" + (KeyCount > 0 ? $" · {KeyCount} key{(KeyCount == 1 ? "" : "s")}" : "");

    /// <summary>False (default) exports without credentials; true exports passwords, passphrases and private keys inside the encrypted file.</summary>
    [ObservableProperty] private bool _includeCredentials;
    [ObservableProperty] private string? _error;

    /// <summary>Radio-button counterpart of <see cref="IncludeCredentials"/> (selecting "Without credentials" clears the flag).</summary>
    public bool WithoutCredentials
    {
        get => !IncludeCredentials;
        set { if (value) IncludeCredentials = false; }
    }

    partial void OnIncludeCredentialsChanged(bool value)
    {
        Error = null;
        OnPropertyChanged(nameof(WithoutCredentials));
    }

    internal void Accept(string passphrase, string confirmation)
    {
        if (IncludeCredentials)
        {
            if (passphrase.Length < Core.ImportExport.NativeFormat.MinPassphraseLength) { Error = $"Use a passphrase of at least {Core.ImportExport.NativeFormat.MinPassphraseLength} characters."; return; }
            if (passphrase != confirmation) { Error = "The passphrases do not match."; return; }
            Complete(new ExportChoice(true, passphrase));
        }
        else Complete(new ExportChoice(false, null));
    }
}

public sealed record ExportChoice(bool IncludeSecrets, string? Passphrase);

public sealed partial class BroadcastDialog : DialogBase<bool>
{
    public IReadOnlyList<string> Targets { get; init; } = Array.Empty<string>();
    public string Preview { get; init; } = "";
    [RelayCommand] private void Send() => Complete(true);
}
