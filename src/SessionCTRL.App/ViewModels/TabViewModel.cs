using CommunityToolkit.Mvvm.ComponentModel;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;

namespace SessionCTRL.App.ViewModels;

/// <summary>Coarse category used to group and filter workspace tabs.</summary>
public enum TabCategory
{
    Rdp,
    SshScp,
    Web,
    Tools,
}

/// <summary>Base for every document tab in the workspace.</summary>
public abstract partial class TabViewModel : ObservableObject
{
    public override string ToString() => Title ?? "";

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string? _subtitle;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private ConnectionStatus? _status;
    [ObservableProperty] private bool _hasActivity;
    /// <summary>True when this tab matches the active tab-strip category filter (the tab strip hides the others).</summary>
    [ObservableProperty] private bool _isVisibleInTabStrip = true;
    /// <summary>True while the tab is shown in SessionCTRL's full screen window (on any monitor).</summary>
    [ObservableProperty] private bool _isSessionFullScreen;
    /// <summary>True while the tab lives in its own window instead of the main tab strip.</summary>
    [ObservableProperty] private bool _isDetached;
    /// <summary>Pinned tabs are kept at the left of the tab strip, show a pin marker and hide the close button.</summary>
    [ObservableProperty] private bool _isPinned;

    private bool _isMultiMonitorFullScreen;

    /// <summary>True while the tab's full screen window spans every connected display (extended desktop).</summary>
    public bool IsMultiMonitorFullScreen
    {
        get => _isMultiMonitorFullScreen;
        set
        {
            if (_isMultiMonitorFullScreen == value) return;
            _isMultiMonitorFullScreen = value;
            OnPropertyChanged();
            OnFullScreenModeChanged();
        }
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Resource key of the tab icon.</summary>
    public abstract string IconKey { get; }

    /// <summary>Workspace restoration kind ("ssh", "rdp", "files"), or null when the tab is not restored.</summary>
    public virtual string? WorkspaceKind => null;

    public virtual Session? Session => null;

    public virtual bool IsConnectionTab => false;

    /// <summary>True when the tab can be moved into its own window. Browser tabs qualify as well as session tabs.</summary>
    public virtual bool CanDetach => IsConnectionTab;

    /// <summary>True when the tab can be shown alone in the borderless full screen window.</summary>
    public virtual bool CanSessionFullScreen => IsConnectionTab;

    /// <summary>Category of the tab for the tab-strip category filter and the open-tabs menu.</summary>
    public virtual TabCategory Category => TabCategory.Tools;

    public string CategoryLabel => Category switch
    {
        TabCategory.Rdp => "RDP sessions",
        TabCategory.SshScp => "SSH / SCP sessions",
        TabCategory.Web => "Web pages",
        _ => "Tools",
    };

    public bool IsActive => Status?.IsActive == true;

    public ConnectionState? State => Status?.State;

    partial void OnStatusChanged(ConnectionStatus? value)
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(ShowQuickReconnect));
    }

    /// <summary>True when this is a session tab whose connection is stopped or failed, so the tab strip can offer a quick Reconnect button.</summary>
    public bool ShowQuickReconnect => IsConnectionTab && Status is { State: ConnectionState.Disconnected or ConnectionState.Failed or ConnectionState.Idle };

    partial void OnIsSelectedChanged(bool value)
    {
        if (value) HasActivity = false;
        OnSelectedChanged(value);
    }

    protected virtual void OnSelectedChanged(bool selected) { }

    partial void OnIsSessionFullScreenChanged(bool value) => OnFullScreenChanged(value);

    protected virtual void OnFullScreenChanged(bool on) { }

    /// <summary>Called when the full screen layout changes while the tab stays full screen (one display ↔ all displays).</summary>
    protected virtual void OnFullScreenModeChanged() { }

    /// <summary>Raised by a tab that wants to enter (true) or leave (false) full screen on its own, e.g. Ctrl+Alt+Break in a remote desktop.</summary>
    public event EventHandler<bool>? FullScreenToggleRequested;
    public event EventHandler? MinimizeRequested;
    protected void RequestFullScreen(bool on) => FullScreenToggleRequested?.Invoke(this, on);
    protected void RequestMinimize() => MinimizeRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Asks the tab whether it can close (e.g. unsaved changes). The tab disposes its resources when this returns true.</summary>
    public virtual Task<bool> CloseAsync() => Task.FromResult(true);

    /// <summary>Called by keyboard focus routing when the tab becomes visible.</summary>
    public virtual void Focus() { }
}
