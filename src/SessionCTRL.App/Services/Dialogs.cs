using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Views;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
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
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private bool _save;
    [ObservableProperty] private string? _error;

    internal void Accept(string secret, string? confirmation)
    {
        if (AskUsername && string.IsNullOrWhiteSpace(Username)) { Error = "Enter a user name."; return; }
        if (RequireConfirmation && secret != confirmation) { Error = "The two entries do not match."; return; }
        Complete(new SecretPromptResult(secret, Save, AskUsername ? Username.Trim() : null));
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
