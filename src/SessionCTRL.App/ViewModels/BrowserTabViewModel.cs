using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Browser;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

/// <summary>A saved login offered in the browser toolbar. Contains only non-secret profile metadata, never a password.</summary>
public sealed record BrowserCredentialOption(Guid Id, string Name, string Username, string Origin, bool IsFavorite, DateTimeOffset? LastUsedUtc)
{
    public string Detail => string.IsNullOrWhiteSpace(Username) ? Origin : $"{Username} · {Origin}";
    public override string ToString() => string.IsNullOrWhiteSpace(Username) ? Name : $"{Name} — {Username}";
}

/// <summary>The native surface that hosts one browser tab's WebView2 (implemented by <c>BrowserTabView</c>).</summary>
public interface IBrowserSurface : IDisposable
{
    string? CurrentUrl { get; }
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    Task NavigateAsync(string url);
    Task<CredentialFillOutcome> FillCredentialAsync(string credentialUrl, string? username, string? password);
    void GoBack();
    void GoForward();
    void Reload();
    void Stop();
    void FocusPage();
    void FocusAddress();
}

/// <summary>
/// One built-in Chromium (WebView2) browser tab in the SessionCTRL workspace. Each browser tab is a regular
/// SessionCTRL tab with its own address bar, navigation controls and saved-login button. Saved credentials are
/// only offered when the page origin exactly matches the credential's URL, and are only filled on explicit request.
/// </summary>
public sealed partial class BrowserTabViewModel : TabViewModel
{
    private const string DefaultPlaceholderMessage =
        "Type a web address or search above and press Enter. Use the key button on the toolbar to fill a saved SessionCTRL login when the site matches your vault.";

    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly string? _initialUrl;
    private bool _disposed;

    public BrowserTabViewModel(MainViewModel main, Hub hub, string? initialUrl = null)
    {
        _main = main;
        _hub = hub;
        _initialUrl = NormalizeInitialUrl(initialUrl);
        Title = "New tab";
        Subtitle = "Built-in browser";
        if (_initialUrl != null)
        {
            AddressText = _initialUrl;
            CurrentUrl = _initialUrl;
            IsNewTab = false;
            IsSecure = BrowserRules.IsHttps(_initialUrl);
            Subtitle = BrowserRules.DisplayHost(_initialUrl);
        }
        UpdatePlaceholder();
        hub.Store.Changed += OnStoreChanged;
    }

    public override string IconKey => "Icon.Globe";
    public override string? WorkspaceKind => "browser";

    /// <summary>First page to load (from a shortcut, a new-window request or restored workspace); null for a blank new tab.</summary>
    public string? InitialUrl => _initialUrl;
    /// <summary>Page saved for workspace restoration (null for a blank new tab).</summary>
    public string? RestoreUrl => IsNewTab ? null : CurrentUrl;

    public IBrowserSurface? Surface { get; set; }
    public ObservableCollection<BrowserCredentialOption> MatchingCredentials { get; } = new();
    public Hub Hub => _hub;

    /// <summary>Raised when the displayed page changes so the workspace can be saved.</summary>
    public event EventHandler? PageChanged;

    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _currentUrl = "";
    [ObservableProperty] private bool _isNewTab = true;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private bool _canGoForward;
    [ObservableProperty] private bool _isSecure;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _showPlaceholder = true;
    [ObservableProperty] private string _placeholderTitle = "New tab";
    [ObservableProperty] private string _placeholderMessage = DefaultPlaceholderMessage;
    [ObservableProperty] private bool _isWebAvailable = true;
    [ObservableProperty] private bool _hasMatchingCredentials;
    [ObservableProperty] private string _credentialButtonText = "Saved logins";
    [ObservableProperty] private string _credentialToolTip = "No saved SessionCTRL login matches this site's exact address (scheme, host and port).";

    public bool CanFillCredentials => HasMatchingCredentials && !IsNewTab && IsWebAvailable && !IsLoading;
    public bool CanOpenExternal => !IsNewTab && BrowserRules.TryGetHttpUri(CurrentUrl, out _);

    partial void OnIsNewTabChanged(bool value)
    {
        UpdatePlaceholder();
        OnPropertyChanged(nameof(CanFillCredentials));
        OnPropertyChanged(nameof(CanOpenExternal));
    }

    partial void OnIsWebAvailableChanged(bool value)
    {
        UpdatePlaceholder();
        OnPropertyChanged(nameof(CanFillCredentials));
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanFillCredentials));

    partial void OnHasMatchingCredentialsChanged(bool value) => OnPropertyChanged(nameof(CanFillCredentials));

    private void UpdatePlaceholder()
    {
        if (!IsWebAvailable)
        {
            PlaceholderTitle = "Built-in browser unavailable";
            ShowPlaceholder = true;
        }
        else if (IsNewTab)
        {
            PlaceholderTitle = "New tab";
            PlaceholderMessage = DefaultPlaceholderMessage;
            ShowPlaceholder = true;
        }
        else
        {
            ShowPlaceholder = false;
        }
    }

    private static string? NormalizeInitialUrl(string? url)
    {
        if (!BrowserRules.TryGetHttpUri(url, out var uri)) return null;
        return uri!.AbsoluteUri;
    }

    // ------------------------------------------------------------- calls from the view surface

    public void OnNavigationStarting(string? url)
    {
        if (_disposed) return;
        StatusMessage = null;
        if (BrowserRules.IsBlankUrl(url)) return;
        if (!BrowserRules.IsHttps(url) && !BrowserRules.TryGetHttpUri(url, out _)) return;
        IsNewTab = false;
        IsLoading = true;
        CurrentUrl = url!;
        AddressText = url!;
        IsSecure = BrowserRules.IsHttps(url);
        Subtitle = BrowserRules.DisplayHost(url);
        RefreshMatchingCredentials(url);
    }

    public void OnSourceChanged(string? url, string? documentTitle)
    {
        if (_disposed) return;
        var blank = BrowserRules.IsBlankUrl(url);
        if (blank)
        {
            CurrentUrl = "";
            AddressText = "";
            IsNewTab = true;
            IsSecure = false;
            IsLoading = false;
            UpdateTitle(null);
            Subtitle = "Built-in browser";
            RefreshMatchingCredentials(null);
        }
        else
        {
            var safe = BrowserRules.TryGetHttpUri(url, out var uri) ? uri!.AbsoluteUri : url!;
            IsNewTab = false;
            CurrentUrl = safe;
            AddressText = safe;
            IsSecure = BrowserRules.IsHttps(safe);
            Subtitle = BrowserRules.DisplayHost(safe);
            RefreshMatchingCredentials(safe);
            UpdateTitle(documentTitle);
        }
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void OnTitleChanged(string? documentTitle)
    {
        if (_disposed || IsNewTab) return;
        UpdateTitle(documentTitle);
    }

    public void OnHistoryChanged(bool canGoBack, bool canGoForward)
    {
        if (_disposed) return;
        CanGoBack = canGoBack;
        CanGoForward = canGoForward;
    }

    public void OnNavigationCompleted(bool success, string? errorName)
    {
        if (_disposed) return;
        IsLoading = false;
        CanGoBack = Surface?.CanGoBack ?? CanGoBack;
        CanGoForward = Surface?.CanGoForward ?? CanGoForward;
        if (!success && !string.IsNullOrEmpty(errorName) && errorName != "OperationCanceled")
            StatusMessage = $"This page could not be loaded ({errorName}). Check the address and your connection, then try again.";
        OnPropertyChanged(nameof(CanFillCredentials));
    }

    public void SetWebUnavailable(string? reason)
    {
        if (_disposed) return;
        IsWebAvailable = false;
        IsLoading = false;
        PlaceholderMessage = string.IsNullOrWhiteSpace(reason)
            ? "The Microsoft Edge WebView2 Runtime is needed for the built-in browser. Install it from Microsoft, then reopen this tab."
            : reason;
    }

    public void ReportStatus(string? message)
    {
        if (_disposed) return;
        StatusMessage = string.IsNullOrWhiteSpace(message) ? null : message;
    }

    /// <summary>Opens a page requested by the page itself (target=_blank / window.open) as a new in-app browser tab.</summary>
    public void OpenNewTab(string url)
    {
        if (_disposed) return;
        if (!BrowserRules.TryGetHttpUri(url, out var uri)) return;
        _main.OpenBrowserTab(uri!.AbsoluteUri);
    }

    private void UpdateTitle(string? documentTitle)
    {
        var clean = (documentTitle ?? "").Trim();
        if (clean.Length > 160) clean = clean[..160].TrimEnd() + "…";
        if (string.IsNullOrWhiteSpace(clean)) clean = string.IsNullOrWhiteSpace(CurrentUrl) ? "New tab" : BrowserRules.DisplayHost(CurrentUrl);
        if (string.IsNullOrWhiteSpace(clean)) clean = "New tab";
        Title = clean;
    }

    // ------------------------------------------------------------- saved credentials

    private void OnStoreChanged(object? sender, DataChangedEventArgs e)
    {
        if (_disposed || e.Kind != DataKind.Credentials) return;
        Hub.OnUi(() => RefreshMatchingCredentials(CurrentUrl));
    }

    /// <summary>Recomputes the offered saved logins for the current top-level page origin. Passwords are never read here.</summary>
    public void RefreshMatchingCredentials(string? pageUrl)
    {
        if (_disposed) return;
        var origin = BrowserRules.OriginOf(pageUrl);
        IReadOnlyList<CredentialProfile> matches = origin == null
            ? Array.Empty<CredentialProfile>()
            : BrowserRules.FindMatchingCredentials(_hub.Store.Credentials, pageUrl);
        MatchingCredentials.Clear();
        foreach (var m in matches)
            MatchingCredentials.Add(new BrowserCredentialOption(m.Id, m.Name, m.Username ?? "", origin ?? "", m.IsFavorite, m.LastUsedUtc));
        HasMatchingCredentials = MatchingCredentials.Count > 0;
        CredentialButtonText = MatchingCredentials.Count switch
        {
            0 => "Saved logins",
            1 => "Fill login (1)",
            _ => $"Fill login ({MatchingCredentials.Count})",
        };
        CredentialToolTip = origin == null
            ? "Open a sign-in page to use saved SessionCTRL credentials."
            : MatchingCredentials.Count == 0
                ? $"No saved SessionCTRL login has the exact address {origin}. Add or edit a credential in the Vault to use it here."
                : $"Choose a saved SessionCTRL login for {origin}. It fills the page only when you pick it and never submits the form.";
    }

    public async Task FillCredentialAsync(BrowserCredentialOption option)
    {
        if (_disposed || option == null) return;
        var surface = Surface;
        if (surface == null) { _hub.Notify.Warning("Saved login not filled", "The browser surface is not ready yet."); return; }
        var profile = _hub.Store.GetCredential(option.Id);
        if (profile == null)
        {
            _hub.Notify.Warning("Saved login not found", "It may have been deleted from the Vault.");
            RefreshMatchingCredentials(surface.CurrentUrl);
            return;
        }
        if (!BrowserRules.MatchesCredential(profile, surface.CurrentUrl))
        {
            _hub.Notify.Warning("Saved login not used", "This page's site no longer matches that saved credential. Nothing was filled.");
            RefreshMatchingCredentials(surface.CurrentUrl);
            return;
        }

        string? password = null;
        try
        {
            try { password = _hub.Credentials.GetPassword(profile); }
            catch (VaultUnavailableException)
            {
                _hub.Notify.Warning("Vault is unavailable", "The saved password cannot be read for this Windows account. Re-enter it in the Vault, then try again.");
                return;
            }
            if (string.IsNullOrEmpty(password) && string.IsNullOrWhiteSpace(profile.Username))
            {
                _hub.Notify.Info("Nothing to fill", "This saved credential has no user name or password.");
                return;
            }

            var result = await surface.FillCredentialAsync(profile.Url ?? "", profile.Username, password).ConfigureAwait(true);
            if (_disposed) return;
            if (!result.OriginMatched)
            {
                StatusMessage = result.Message;
                _hub.Notify.Warning("Saved login not used", result.Message);
                RefreshMatchingCredentials(surface.CurrentUrl);
                return;
            }
            if (!result.Success)
            {
                StatusMessage = result.Message;
                _hub.Notify.Info("Saved login not filled", result.Message);
                return;
            }

            _hub.Credentials.MarkUsed(profile.Id);
            var host = BrowserRules.DisplayHost(surface.CurrentUrl);
            _hub.Audit.Record(AuditKind.Security, $"Filled saved login “{profile.Name}” on {host} (not submitted)");
            _hub.Log.Info("browser", $"Filled saved credential {profile.Name} on {BrowserRules.OriginOf(surface.CurrentUrl)} (not submitted)");
            StatusMessage = result.Message;
        }
        finally
        {
            password = null;
        }
    }

    // ------------------------------------------------------------- commands

    private void NavigateTo(string url)
    {
        StatusMessage = null;
        var surface = Surface;
        if (surface == null)
        {
            StatusMessage = "The browser view is not ready yet. Try again in a moment.";
            return;
        }
        if (!BrowserRules.IsBlankUrl(url))
        {
            IsNewTab = false;
            IsLoading = true;
            CurrentUrl = url;
            AddressText = url;
            IsSecure = BrowserRules.IsHttps(url);
            Subtitle = BrowserRules.DisplayHost(url);
            RefreshMatchingCredentials(url);
        }
        _hub.Fire(() => surface.NavigateAsync(url), "Browser navigation failed");
    }

    [RelayCommand]
    private void GoToAddress()
    {
        if (!BrowserRules.TryResolveAddress(AddressText, out var target, out var error) || target == null)
        {
            StatusMessage = error ?? "Enter a web address or search.";
            _hub.Notify.Warning("Can't open that address", StatusMessage);
            return;
        }
        NavigateTo(target.AbsoluteUri);
    }

    [RelayCommand]
    private void Back() => Surface?.GoBack();

    [RelayCommand]
    private void Forward() => Surface?.GoForward();

    [RelayCommand]
    private void Reload() => Surface?.Reload();

    [RelayCommand]
    private void Stop() => Surface?.Stop();

    [RelayCommand]
    private void Home()
    {
        StatusMessage = null;
        AddressText = "";
        CurrentUrl = "";
        IsNewTab = true;
        IsLoading = false;
        RefreshMatchingCredentials(null);
        var surface = Surface;
        if (surface != null) _hub.Fire(() => surface.NavigateAsync("about:blank"), "Browser navigation failed");
    }

    [RelayCommand]
    private void NewTab() => _main.OpenBrowserTab();

    [RelayCommand]
    private void FillCredential(BrowserCredentialOption? option)
    {
        if (option == null) return;
        _hub.Fire(() => FillCredentialAsync(option), "Saved login could not be filled");
    }

    [RelayCommand]
    private void OpenExternal()
    {
        if (!BrowserRules.TryGetHttpUri(CurrentUrl, out var uri))
        {
            _hub.Notify.Info("No page to open", "Navigate to a web page first.");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri!.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _hub.Notify.Error("Could not open the default browser", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenShortcuts() => _main.OpenShortcuts();

    // ------------------------------------------------------------- lifecycle

    public override void Focus()
    {
        if (IsNewTab) Surface?.FocusAddress();
        else Surface?.FocusPage();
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
        _hub.Store.Changed -= OnStoreChanged;
        var surface = Surface;
        Surface = null;
        try { surface?.Dispose(); } catch (Exception) { }
    }
}
