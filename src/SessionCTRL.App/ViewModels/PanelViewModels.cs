using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

/// <summary>Bottom-panel view of the persistent transfer queue.</summary>
public sealed partial class TransfersPanelViewModel : ObservableObject
{
    private readonly Hub _hub;

    public TransfersPanelViewModel(Hub hub)
    {
        _hub = hub;
        foreach (var j in hub.Transfers.Jobs) Add(j);
        hub.Transfers.JobAdded += (_, j) => Hub.OnUi(() => Add(j));
        hub.Transfers.JobRemoved += (_, j) => Hub.OnUi(() => { Jobs.Remove(j); Refresh(); });
        hub.Transfers.JobFinished += (_, j) => Hub.OnUi(() => OnFinished(j));
    }

    public ObservableCollection<TransferJob> Jobs { get; } = new();
    [ObservableProperty] private TransferJob? _selected;
    [ObservableProperty] private int _activeCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private bool _showFinished = true;

    public bool IsEmpty => Jobs.Count == 0;
    public string StatusText => Summary.Length > 0 ? "Transfers: " + Summary.ToLowerInvariant() : "Transfers";
    public string Summary => ActiveCount > 0 ? $"{ActiveCount} active" : FailedCount > 0 ? $"{FailedCount} failed" : Jobs.Count > 0 ? "All done" : "";

    private void Add(TransferJob j)
    {
        if (Jobs.Contains(j)) return;
        Jobs.Insert(0, j);
        j.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TransferJob.State)) Hub.OnUi(Refresh); };
        Refresh();
    }

    private void Refresh()
    {
        ActiveCount = Jobs.Count(j => j.IsActive);
        FailedCount = Jobs.Count(j => j.State == TransferState.Failed);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnFinished(TransferJob j)
    {
        Refresh();
        if (j.State == TransferState.Failed)
            _hub.Notify.Error($"Transfer failed: {j.FileName}", j.Error, "Show transfers", () => ShowRequested?.Invoke(this, EventArgs.Empty));
        else if (j.State == TransferState.Completed && j.IsDirectory)
            _hub.Notify.Success($"{(j.Direction == TransferDirection.Upload ? "Uploaded" : "Downloaded")} {j.FileName}");
    }

    public event EventHandler? ShowRequested;

    [RelayCommand] private void Pause(TransferJob? j) { if (j != null) _hub.Transfers.Pause(j); }
    [RelayCommand] private void Resume(TransferJob? j) { if (j != null) _hub.Transfers.Resume(j); }
    [RelayCommand] private void Retry(TransferJob? j) { if (j != null) _hub.Transfers.Retry(j); }
    [RelayCommand] private void Cancel(TransferJob? j) { if (j != null) _hub.Transfers.Cancel(j); }
    [RelayCommand] private void PauseAll() => _hub.Transfers.PauseAll();
    [RelayCommand] private void ResumeAll() => _hub.Transfers.ResumeAll();

    [RelayCommand]
    private async Task CancelAll()
    {
        if (ActiveCount == 0 && !Jobs.Any(j => j.State == TransferState.Paused)) return;
        if (await _hub.Dialogs.ConfirmAsync("Cancel all transfers?", "Queued, running and paused transfers are cancelled. Partially written files are removed.", "Cancel transfers", danger: true))
            _hub.Transfers.CancelAll();
    }

    [RelayCommand] private void ClearFinished() => _hub.Transfers.ClearFinished();

    [RelayCommand]
    private void RevealLocal(TransferJob? j)
    {
        if (j == null) return;
        var path = j.LocalPath;
        if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void CopyError(TransferJob? j)
    {
        if (j?.Error is { } e) System.Windows.Clipboard.SetText($"{j.Source} → {j.Destination}: {e}");
    }
}

public sealed class TunnelRow
{
    public override string ToString() => Description ?? "";

    public TunnelRow(Tunnel tunnel, TerminalTabViewModel tab) { Tunnel = tunnel; Tab = tab; }
    public Tunnel Tunnel { get; }
    public TerminalTabViewModel Tab { get; }
    public string Session => Tab.Title;
    public string Kind => Tunnel.Rule.Kind.ToString();
    public string Description => Tunnel.Description;
    public string StateText => Tunnel.State switch
    {
        TunnelState.Running => Tunnel.ActiveBindPort > 0 && Tunnel.ActiveBindPort != Tunnel.Rule.BindPort ? $"Running on port {Tunnel.ActiveBindPort}" : "Running",
        TunnelState.Failed => "Failed",
        _ => Tab.Connection.Status.State == Core.Connections.ConnectionState.Connected ? "Stopped" : "Waiting for connection",
    };
    public bool IsRunning => Tunnel.State == TunnelState.Running;
    public bool IsFailed => Tunnel.State == TunnelState.Failed;
    public string? Error => Tunnel.Error;
    public bool CanStart => !IsRunning && Tab.Connection.Status.State == Core.Connections.ConnectionState.Connected;
    public string? Connections => Tunnel.RequestCount > 0 ? $"{Tunnel.RequestCount} connection(s)" : null;
}

/// <summary>All port forwards across open SSH tabs.</summary>
public sealed partial class TunnelsPanelViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;

    public TunnelsPanelViewModel(MainViewModel main, Hub hub) { _main = main; _hub = hub; }

    public ObservableCollection<TunnelRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public int RunningCount => Rows.Count(r => r.IsRunning);
    public bool HasTerminals => _main.Tabs.OfType<TerminalTabViewModel>().Any();

    public void Refresh()
    {
        Rows.Clear();
        foreach (var tab in _main.Tabs.OfType<TerminalTabViewModel>())
            foreach (var t in tab.Connection.Tunnels.Tunnels)
                Rows.Add(new TunnelRow(t, tab));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasTerminals));
    }

    [RelayCommand]
    private void Start(TunnelRow? r)
    {
        if (r == null) return;
        r.Tab.Connection.Tunnels.Start(r.Tunnel);
        Refresh();
    }

    [RelayCommand]
    private void Stop(TunnelRow? r)
    {
        if (r == null) return;
        r.Tab.Connection.Tunnels.Stop(r.Tunnel);
        Refresh();
    }

    [RelayCommand]
    private async Task Remove(TunnelRow? r)
    {
        if (r == null) return;
        if (r.IsRunning && !await _hub.Dialogs.ConfirmAsync("Remove running tunnel?", $"{r.Description} is in use. Removing it closes its connections. The saved session is not changed.", "Remove")) return;
        r.Tab.Connection.Tunnels.Remove(r.Tunnel);
        Refresh();
    }

    [RelayCommand]
    private async Task Add()
    {
        var tab = _main.SelectedTab as TerminalTabViewModel ?? _main.Tabs.OfType<TerminalTabViewModel>().FirstOrDefault();
        if (tab == null) { _hub.Notify.Info("Open an SSH session first", "Tunnels run over an SSH connection."); return; }
        var dlg = new PortForwardDialog(null) { Title = $"New tunnel on {tab.Title}", ShowSaveOption = true };
        var rule = await _hub.Dialogs.ShowAsync(dlg);
        if (rule == null) return;
        var t = tab.Connection.Tunnels.Add(rule, tab.Title);
        if (tab.Connection.Status.State == Core.Connections.ConnectionState.Connected) tab.Connection.Tunnels.Start(t);
        if (dlg.SaveToSession && _hub.Store.GetSession(tab.SessionModel.Id) is { } s)
        {
            s.PortForwards.Add(rule);
            _hub.Store.SaveSession(s);
        }
        Refresh();
    }

    [RelayCommand]
    private void CopyAddress(TunnelRow? r)
    {
        if (r == null || r.Tunnel.Rule.Kind == PortForwardKind.Remote) return;
        var host = string.IsNullOrEmpty(r.Tunnel.Rule.BindHost) || r.Tunnel.Rule.BindHost is "0.0.0.0" or "*" ? "127.0.0.1" : r.Tunnel.Rule.BindHost;
        var port = r.Tunnel.ActiveBindPort > 0 ? r.Tunnel.ActiveBindPort : r.Tunnel.Rule.BindPort;
        System.Windows.Clipboard.SetText($"{host}:{port}");
        _hub.Notify.Info("Address copied", $"{host}:{port}");
    }
}

public sealed class ActivityRow
{
    public override string ToString() => Message ?? "";

    public DateTimeOffset Time { get; init; }
    public string Kind { get; init; } = "";
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";
    public bool IsProblem { get; init; }
    public string TimeText => Time.ToLocalTime().ToString("g");
}

/// <summary>Local audit history and the application log.</summary>
public sealed partial class ActivityPanelViewModel : ObservableObject
{
    private readonly Hub _hub;

    public ActivityPanelViewModel(Hub hub)
    {
        _hub = hub;
        hub.Audit.Added += (_, e) => Hub.OnUi(() => { if (!ShowLog) InsertAudit(e); });
        hub.Log.LineWritten += (_, l) => Hub.OnUi(() => { if (ShowLog) InsertLog(l); });
    }

    public ObservableCollection<ActivityRow> Rows { get; } = new();
    [ObservableProperty] private bool _showLog;
    [ObservableProperty] private string _filter = "";
    public bool IsEmpty => Rows.Count == 0;

    partial void OnShowLogChanged(bool value) => Reload();
    partial void OnFilterChanged(string value) => Reload();

    public void Reload()
    {
        Rows.Clear();
        if (ShowLog)
        {
            foreach (var l in _hub.Log.Recent.Reverse()) InsertLog(l, append: true);
        }
        else
        {
            foreach (var e in _hub.Audit.Recent(400, string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim())) InsertAudit(e, append: true, filtered: true);
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool Matches(string text) => Filter.Length == 0 || text.Contains(Filter, StringComparison.OrdinalIgnoreCase);

    private void InsertAudit(AuditEntry e, bool append = false, bool filtered = false)
    {
        if (!filtered && !Matches(e.Message + " " + e.SessionName)) return;
        var row = new ActivityRow
        {
            Time = e.TimestampUtc,
            Kind = e.Kind.ToString(),
            Source = e.SessionName ?? e.Host ?? "",
            Message = e.Message,
            IsProblem = e.Kind is AuditKind.ConnectFailed or AuditKind.TransferFailed or AuditKind.HostKeyRejected,
        };
        if (append) Rows.Add(row); else Rows.Insert(0, row);
        while (Rows.Count > 1000) Rows.RemoveAt(Rows.Count - 1);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void InsertLog(LogLine l, bool append = false)
    {
        if (!Matches(l.Message + " " + l.Category)) return;
        var row = new ActivityRow { Time = l.Time, Kind = l.Level.ToString(), Source = l.Category, Message = l.Message, IsProblem = l.Level >= LogLevelSetting.Warning };
        if (append) Rows.Add(row); else Rows.Insert(0, row);
        while (Rows.Count > 1000) Rows.RemoveAt(Rows.Count - 1);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void OpenLogFolder() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_hub.Paths.LogsFolder}\"") { UseShellExecute = true });

    [RelayCommand]
    private void OpenLogViewer()
    {
        var cmd = _hub.Commands.Find("open.logs");
        if (cmd?.CanExecute() == true) cmd.Execute();
    }

    [RelayCommand]
    private async Task ClearHistory()
    {
        if (!await _hub.Dialogs.ConfirmAsync("Clear activity history?", "All local audit entries are deleted. Log files are kept.", "Clear history", danger: true)) return;
        _hub.Audit.Clear();
        Reload();
    }

    [RelayCommand]
    private void CopyRow(ActivityRow? r)
    {
        if (r != null) System.Windows.Clipboard.SetText($"{r.TimeText}  {r.Kind}  {r.Source}  {r.Message}");
    }
}

/// <summary>Sends terminal input to several SSH tabs at once. Always started explicitly with a confirmation that lists the targets.</summary>
public sealed partial class BroadcastController : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;

    public BroadcastController(MainViewModel main, Hub hub) { _main = main; _hub = hub; }

    [ObservableProperty] private bool _isActive;
    public IReadOnlyList<TerminalTabViewModel> Targets => _main.Tabs.OfType<TerminalTabViewModel>().Where(t => t.IsBroadcastTarget).ToList();
    public string TargetsText => string.Join(", ", Targets.Select(t => t.Title));
    public int TargetCount => Targets.Count;

    public async Task StartAsync()
    {
        var terminals = _main.Tabs.OfType<TerminalTabViewModel>().ToList();
        if (terminals.Count < 2) { _hub.Notify.Info("Broadcast needs two or more SSH tabs", "Open more SSH sessions, then start broadcast."); return; }
        var dlg = new BroadcastSetupDialog(terminals);
        var chosen = await _hub.Dialogs.ShowAsync(dlg);
        if (chosen == null || chosen.Count < 2) return;
        foreach (var t in terminals) t.IsBroadcastTarget = chosen.Contains(t);
        IsActive = true;
        Notify();
        _hub.Audit.Record(AuditKind.Broadcast, $"Broadcast started to {chosen.Count} sessions: {string.Join(", ", chosen.Select(c => c.Title))}");
    }

    public void Stop()
    {
        if (!IsActive) return;
        IsActive = false;
        foreach (var t in _main.Tabs.OfType<TerminalTabViewModel>()) t.IsBroadcastTarget = false;
        Notify();
        _hub.Audit.Record(AuditKind.Broadcast, "Broadcast stopped");
    }

    public void Toggle() => _hub.Fire(async () => { if (IsActive) Stop(); else await StartAsync(); });

    public void OnTabClosed()
    {
        if (IsActive && Targets.Count < 2) { Stop(); _hub.Notify.Info("Broadcast stopped", "Fewer than two target sessions remain."); }
        else Notify();
    }

    public void Send(byte[] data)
    {
        foreach (var t in Targets)
            if (t.Connection.Status.State == Core.Connections.ConnectionState.Connected)
                t.ActivePane.SendRaw(data);
    }

    /// <summary>Pasting while broadcasting is confirmed separately, showing the text and targets.</summary>
    public async Task<bool> ConfirmPasteAsync(string text)
    {
        var preview = text.Length > 400 ? text[..400] + "…" : text;
        var dlg = new BroadcastDialog { Title = $"Paste to {TargetCount} sessions?", Targets = Targets.Select(t => t.Title).ToList(), Preview = preview };
        return await _hub.Dialogs.ShowAsync(dlg);
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(TargetsText));
        OnPropertyChanged(nameof(TargetCount));
    }
}

public sealed partial class BroadcastChoice : ObservableObject
{
    public override string ToString() => Name ?? "";

    public BroadcastChoice(TerminalTabViewModel tab) { Tab = tab; _isChecked = true; }
    public TerminalTabViewModel Tab { get; }
    public string Name => Tab.Title;
    public string Host => Tab.SessionModel.Host;
    public bool IsConnected => Tab.Connection.Status.State == Core.Connections.ConnectionState.Connected;
    [ObservableProperty] private bool _isChecked;
}

public sealed partial class BroadcastSetupDialog : DialogBase<IReadOnlyList<TerminalTabViewModel>>
{
    public BroadcastSetupDialog(IEnumerable<TerminalTabViewModel> tabs)
    {
        Title = "Broadcast input";
        Width = 480;
        foreach (var t in tabs) Choices.Add(new BroadcastChoice(t));
    }

    public ObservableCollection<BroadcastChoice> Choices { get; } = new();
    [ObservableProperty] private string? _error;

    [RelayCommand]
    private void Start()
    {
        var chosen = Choices.Where(c => c.IsChecked).Select(c => c.Tab).ToList();
        if (chosen.Count < 2) { Error = "Choose at least two sessions."; return; }
        Complete(chosen);
    }
}

/// <summary>Create or edit a single port forward.</summary>
public sealed partial class PortForwardDialog : DialogBase<PortForwardRule>
{
    public PortForwardDialog(PortForwardRule? existing)
    {
        Title = existing == null ? "New port forward" : "Edit port forward";
        Width = 500;
        var r = existing ?? new PortForwardRule { BindHost = "127.0.0.1", TargetHost = "localhost" };
        _id = r.Id;
        _kind = r.Kind;
        _bindHost = r.BindHost ?? "127.0.0.1";
        _bindPort = r.BindPort > 0 ? r.BindPort.ToString() : "";
        _targetHost = r.TargetHost ?? "";
        _targetPort = r.TargetPort > 0 ? r.TargetPort.ToString() : "";
        _autoStart = r.AutoStart;
        _description = r.Description ?? "";
    }

    private readonly Guid _id;
    public IReadOnlyList<PortForwardKind> Kinds { get; } = Enum.GetValues<PortForwardKind>();
    public bool ShowSaveOption { get; init; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsTarget), nameof(Explanation))] private PortForwardKind _kind;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Explanation), nameof(ExposesLan))] private string _bindHost;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Explanation))] private string _bindPort;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Explanation))] private string _targetHost;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Explanation))] private string _targetPort;
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _saveToSession;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string? _error;

    public bool NeedsTarget => Kind != PortForwardKind.Dynamic;
    public bool ExposesLan => BindHost.Trim() is "0.0.0.0" or "*" or "::" || (BindHost.Trim().Length > 0 && BindHost.Trim() is not ("127.0.0.1" or "localhost" or "::1"));

    public string Explanation => Kind switch
    {
        PortForwardKind.Local => $"Connections to {Show(BindHost)}:{Show(BindPort)} on this PC are forwarded through the server to {Show(TargetHost)}:{Show(TargetPort)}.",
        PortForwardKind.Remote => $"Connections to port {Show(BindPort)} on the server are forwarded back to {Show(TargetHost)}:{Show(TargetPort)} as seen from this PC.",
        _ => $"A SOCKS proxy listens on {Show(BindHost)}:{Show(BindPort)} on this PC and sends traffic through the server.",
    };

    private static string Show(string? s) => string.IsNullOrWhiteSpace(s) ? "…" : s.Trim();

    [RelayCommand]
    private void Save()
    {
        if (!int.TryParse(BindPort, out var bp) || bp < 0 || bp > 65535) { Error = "Enter a listening port between 1 and 65535 (0 picks a free port)."; return; }
        if (Kind == PortForwardKind.Remote && bp == 0) { Error = "Remote forwards need an explicit port."; return; }
        var tp = 0;
        if (NeedsTarget)
        {
            if (Core.HostValidator.Validate(TargetHost) is { } err) { Error = "Destination: " + err; return; }
            if (!int.TryParse(TargetPort, out tp) || tp < 1 || tp > 65535) { Error = "Enter a destination port between 1 and 65535."; return; }
        }
        if (BindHost.Trim().Length > 0 && Core.HostValidator.Validate(BindHost.Trim() is "*" ? "0.0.0.0" : BindHost.Trim()) is { } bErr) { Error = "Listen address: " + bErr; return; }
        Complete(new PortForwardRule
        {
            Id = _id,
            Kind = Kind,
            BindHost = BindHost.Trim().Length == 0 ? "127.0.0.1" : BindHost.Trim(),
            BindPort = bp,
            TargetHost = NeedsTarget ? TargetHost.Trim() : null,
            TargetPort = tp,
            AutoStart = AutoStart,
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        });
    }
}
