using System.Globalization;
using ADUserStatus.Core;
using ADUserStatus.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using static ADUserStatus.Infrastructure.Loc;

namespace SessionCTRL.App.ViewModels;

/// <summary>
/// The AD-UserStatus feature brought into SessionCTRL as a workspace tab: account lookup, domain-wide
/// users-with-issues scan, administrative audit log and connection settings. English/Hebrew can be
/// switched live from the header and is remembered in the feature settings. Self-test/demo modes are not included.
/// </summary>
public sealed partial class AdUserStatusViewModel : TabViewModel, IDisposable
{
    private readonly Hub _hub;
    private readonly AppServices _svc;
    private Func<string> _connectionStateF = () => T("Conn.Connecting");
    private bool _disposed;

    public AdUserStatusViewModel(Hub hub)
    {
        _hub = hub;
        Title = "AD-UserStatus";
        AppPaths.Configure(hub.Paths.DataRoot);
        _svc = new AppServices();

        // Language: saved choice > Windows display language; --lang is handled by the app host. Instant live switch.
        Loc.I.Set(_svc.Settings.Language
                  ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "he" or "iw" ? "he" : "en"));

        var dialogs = new AdDialogService(hub);
        Lookup = new LookupViewModel(_svc, dialogs, Notify);
        Issues = new IssuesViewModel(_svc, dialogs, Notify, OpenUser);
        Audit = new AuditViewModel(_svc);
        Settings = new AdSettingsViewModel(_svc, Notify);
        _connectionState = _connectionStateF();
        Subtitle = T("App.Subtitle");
        ConnectionText = _svc.Directory.ConnectionDescription;
        _svc.Reconnected += OnReconnected;
        Loc.I.Changed += OnLanguageChanged;
        _ = CheckConnectionAsync();
    }

    public override string IconKey => "Icon.AdUser";

    public LookupViewModel Lookup { get; }
    public IssuesViewModel Issues { get; }
    public AuditViewModel Audit { get; }
    public AdSettingsViewModel Settings { get; }

    [ObservableProperty] private int _page;
    [ObservableProperty] private Tone _connectionTone = Tone.Neutral;
    [ObservableProperty] private string _connectionState;
    [ObservableProperty] private string _connectionText;

    partial void OnPageChanged(int value) { if (value == 2) Audit.Reload(); }

    private void OpenUser(string sam)
    {
        Page = 0;
        _ = Lookup.OpenUserAsync(sam);
    }

    private void OnLanguageChanged()
    {
        Subtitle = T("App.Subtitle");
        ConnectionState = _connectionStateF();
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(Subtitle));
    }

    private void OnReconnected()
    {
        ConnectionText = _svc.Directory.ConnectionDescription;
        OnPropertyChanged(nameof(ConnectionText));
        _connectionStateF = () => T("Conn.Connecting");
        ConnectionState = _connectionStateF();
        ConnectionTone = Tone.Neutral;
        _ = CheckConnectionAsync();
    }

    private async Task CheckConnectionAsync()
    {
        try
        {
            var d = await _svc.Directory.GetDomainInfoAsync();
            var n = d.DomainControllers.Count;
            _connectionStateF = () => F("Conn.Connected", n);
            ConnectionState = _connectionStateF();
            ConnectionTone = Tone.Good;
            ConnectionText = _svc.Directory.ConnectionDescription;
            OnPropertyChanged(nameof(ConnectionText));
        }
        catch (Exception ex)
        {
            _connectionStateF = () => T("Conn.NotConnected");
            ConnectionState = _connectionStateF();
            ConnectionTone = Tone.Bad;
            Notify(F("Conn.CannotReach", ex.Message), Tone.Bad);
        }
    }

    [RelayCommand]
    private Task ReconnectAsync() => CheckConnectionAsync();

    /// <summary>Header language button: switches English / Hebrew immediately and remembers the choice.</summary>
    [RelayCommand]
    private void ToggleLanguage()
    {
        Loc.I.Toggle();
        _svc.Settings.Language = Loc.I.Lang;
        _svc.Settings.Save();
        Notify(T("Lang.Switched"), Tone.Accent);
    }

    /// <summary>Routes AD-UserStatus messages to SessionCTRL's notification toasts.</summary>
    public void Notify(string text, Tone tone)
    {
        switch (tone)
        {
            case Tone.Good: _hub.Notify.Success("AD-UserStatus", text); break;
            case Tone.Warn: _hub.Notify.Warning("AD-UserStatus", text); break;
            case Tone.Bad: _hub.Notify.Error("AD-UserStatus", text); break;
            default: _hub.Notify.Info("AD-UserStatus", text); break;
        }
    }

    public override Task<bool> CloseAsync()
    {
        Dispose();
        return Task.FromResult(true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.I.Changed -= OnLanguageChanged;
        _svc.Reconnected -= OnReconnected;
        Lookup.Dispose();
        Issues.Dispose();
        Audit.Dispose();
        Settings.Dispose();
    }
}
