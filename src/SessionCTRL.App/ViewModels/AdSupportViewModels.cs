using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using ADUserStatus.Core;
using ADUserStatus.Core.Services;
using ADUserStatus.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using static ADUserStatus.Infrastructure.Loc;

namespace SessionCTRL.App.ViewModels;

// ====================================================================== audit

public sealed partial class AuditViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _svc;

    public AuditViewModel(AppServices svc)
    {
        _svc = svc;
        svc.Audit.Written += OnAuditWritten;
        Loc.I.Changed += OnLanguageChanged;
        Reload();
    }

    private void OnAuditWritten(AuditEntry _) => Application.Current?.Dispatcher.BeginInvoke(Reload);
    private void OnLanguageChanged() => CollectionViewSource.GetDefaultView(Entries).Refresh();

    public ObservableCollection<AuditEntry> Entries { get; } = new();
    public string FilePath => _svc.Audit.FilePath;
    public bool IsEmpty => Entries.Count == 0;

    public void Reload()
    {
        var keep = Entries.Count;
        Entries.Clear();
        foreach (var e in _svc.Audit.ReadAll().Take(2000)) Entries.Add(e);
        if (keep != Entries.Count) OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (File.Exists(FilePath)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{FilePath}\"") { UseShellExecute = true });
        else Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.GetDirectoryName(FilePath)}\"") { UseShellExecute = true });
    }

    public void Dispose()
    {
        _svc.Audit.Written -= OnAuditWritten;
        Loc.I.Changed -= OnLanguageChanged;
    }
}

// ====================================================================== settings

public sealed partial class AdSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _svc;
    private readonly Action<string, Tone> _notify;

    public AdSettingsViewModel(AppServices svc, Action<string, Tone> notify)
    {
        _svc = svc;
        _notify = notify;
        var s = svc.Settings;
        _server = s.Server ?? "";
        _userName = s.UserName ?? "";
        _eventLookBackDays = s.EventLookBackDays;
        _scanParallelism = s.ScanParallelism;
        _includeFileShareSessions = s.IncludeFileShareSessions;
        _staleComputerDays = s.StaleComputerDays;
        Loc.I.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(IsHebrew));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(RunningAs));
    }

    public string RunningAs => $"{Environment.UserDomainName}\\{Environment.UserName}";

    // Language radio buttons - applied immediately, like the top-bar toggle.
    public bool IsHebrew
    {
        get => Loc.I.IsHebrew;
        set { if (value) SetLanguage("he"); }
    }

    public bool IsEnglish
    {
        get => !Loc.I.IsHebrew;
        set { if (value) SetLanguage("en"); }
    }

    private void SetLanguage(string lang)
    {
        if (Loc.I.Lang == lang) return;
        Loc.I.Set(lang);
        _svc.Settings.Language = lang;
        _svc.Settings.Save();
    }

    [ObservableProperty] private string _server;
    [ObservableProperty] private string _userName;
    [ObservableProperty] private int _eventLookBackDays;
    [ObservableProperty] private int _scanParallelism;
    [ObservableProperty] private bool _includeFileShareSessions;
    [ObservableProperty] private int _staleComputerDays;

    /// <summary>Set from the PasswordBox in code-behind (not bindable by design).</summary>
    public string? Password { get; set; }

    [RelayCommand]
    private void Save()
    {
        var s = _svc.Settings;
        s.Server = string.IsNullOrWhiteSpace(Server) ? null : Server.Trim();
        s.UserName = string.IsNullOrWhiteSpace(UserName) ? null : UserName.Trim();
        s.EventLookBackDays = Math.Clamp(EventLookBackDays, 1, 90);
        s.ScanParallelism = Math.Clamp(ScanParallelism, 1, 128);
        s.IncludeFileShareSessions = IncludeFileShareSessions;
        s.StaleComputerDays = Math.Clamp(StaleComputerDays, 1, 3650);
        s.Language = Loc.I.Lang;
        s.Save();
        _svc.Password = string.IsNullOrEmpty(s.UserName) ? null : Password;
        _svc.Rebuild();
        _notify(T("Settings.Saved"), Tone.Good);
    }

    public void Dispose() => Loc.I.Changed -= OnLanguageChanged;
}

// ====================================================================== reset password dialog

/// <summary>Themed in-app replacement for the standalone AD-UserStatus reset-password window.</summary>
public sealed partial class AdResetPasswordDialog : DialogBase<ResetPasswordRequest>
{
    public AdResetPasswordDialog(string displayName, string sam, bool isLocked)
    {
        UserLine = $"{displayName}  \u00b7  {sam}";
        UnlockLabel = Loc.T(isLocked ? "Reset.UnlockLocked" : "Reset.UnlockReset");
        Title = Loc.T("Action.ResetPassword");
        Width = 560;
        Password = AdUtil.GeneratePassword();
    }

    public string UserLine { get; }
    public string UnlockLabel { get; }

    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _mustChange = true;
    [ObservableProperty] private bool _unlock = true;
    [ObservableProperty] private bool _strengthValid;
    [ObservableProperty] private string _strengthText = "";
    [ObservableProperty] private string? _status;

    partial void OnPasswordChanged(string value)
    {
        var ok = AdUtil.MeetsComplexity(value, 8);
        StrengthValid = ok;
        StrengthText = value.Length == 0 ? Loc.T("Reset.Empty") : ok ? Loc.F("Reset.Ok", value.Length) : Loc.T("Reset.Weak");
        Status = null;
        AcceptCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Generate() => Password = AdUtil.GeneratePassword();

    [RelayCommand]
    private void Copy()
    {
        if (SecretClipboard.Copy(Password)) Status = Loc.T("Reset.Copied");
    }

    private bool CanAccept() => AdUtil.MeetsComplexity(Password, 8);

    [RelayCommand(CanExecute = nameof(CanAccept))]
    private void Accept() => Complete(new ResetPasswordRequest(Password, MustChange, Unlock));
}
