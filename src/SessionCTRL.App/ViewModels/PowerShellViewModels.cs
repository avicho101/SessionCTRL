using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.PowerShell;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App.ViewModels;

public sealed partial class QuickCommandGroup : ObservableObject
{
    public QuickCommandGroup(string name, IReadOnlyList<QuickCommand> commands)
    {
        Name = name;
        Commands = commands;
    }

    public string Name { get; }
    public IReadOnlyList<QuickCommand> Commands { get; }
    [ObservableProperty] private bool _isExpanded = true;
}

/// <summary>Identifies a remote Windows computer a PowerShell session connects to over WinRM.</summary>
public sealed record RemotePowerShellInfo(string Host, string Name, bool Elevated);

/// <summary>
/// One persistent local PowerShell session rendered by the xterm.js terminal (ConPTY). It behaves like a
/// regular interactive PowerShell console: PSReadLine colours, history, Tab completion menu, Ctrl+C, etc.
/// Elevated sessions are bridged into the tab through SessionCTRL's elevated helper; no external PowerShell
/// window is opened.
/// </summary>
public sealed partial class PowerShellSessionViewModel : ObservableObject, ITerminalPane, IDisposable
{
    private readonly Hub _hub;
    private readonly ReplayBuffer _replay = new();
    private readonly List<Action<byte[]>> _subscribers = new();
    private readonly object _gate = new();
    private IPowerShellPty? _pty;
    private CancellationTokenSource? _startCts;
    private readonly RemotePowerShellInfo? _remote;
    private readonly RemoteSmbTarget? _smbTarget;
    private readonly string? _startupCommand;
    private readonly List<string> _startupFiles = new();
    private uint _cols = 120, _rows = 32;
    private bool _disposed;

    public PowerShellSessionViewModel(Hub hub, string title, string? workingDirectory, bool elevated,
        RemotePowerShellInfo? remote = null, string? startupCommand = null, IEnumerable<string>? startupFiles = null,
        RemoteSmbTarget? smbTarget = null)
    {
        _hub = hub;
        Title = title;
        _remote = remote;
        _smbTarget = smbTarget;
        _startupCommand = startupCommand;
        if (startupFiles != null) _startupFiles.AddRange(startupFiles);
        IsElevated = elevated && remote == null;
        WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (_smbTarget != null)
        {
            StatusText = "Remote · connecting…";
            ShellName = "Windows PowerShell (remote)";
            _ = StartRemoteSmbAsync();
        }
        else if (IsElevated)
        {
            StatusText = "Waiting for elevation…";
            ShellName = "PowerShell";
            _ = StartElevatedAsync();
        }
        else StartLocal();
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Title { get; }
    public bool IsElevated { get; }
    public bool IsRemote => _remote != null;
    public bool IsSmbRemote => _smbTarget != null;
    public bool IsRemoteElevated => _remote?.Elevated == true;
    public string RemoteHost => _remote?.Host ?? "";
    public string RemoteName => _remote?.Name ?? "";
    public string ComputerName => IsRemote ? _remote!.Name : Environment.MachineName;

    /// <summary>Unambiguous location shown in the tab title, header and session list: local PC vs remote PC and its name.</summary>
    public string LocationLabel => IsRemote ? $"REMOTE PC · {_remote!.Name} ({_remote.Host})" : $"LOCAL PC · {Environment.MachineName}";
    public string ShortLocation => IsRemote ? $"{_remote!.Name} (remote)" : $"{Environment.MachineName} (local)";
    public string RowSubtitle => $"{LocationLabel} · {StatusText}";
    public string? AccessLabel => IsRemote
        ? (_remote!.Elevated ? "Elevated (saved credential)" : "Non-elevated (current user)")
        : (IsElevated ? "Elevated" : null);
    public bool ShowAccessBadge => AccessLabel != null;
    public bool AccessIsElevated => _remote != null ? _remote.Elevated : IsElevated;
    public bool ShowElevatedBadge => ShowAccessBadge && AccessIsElevated;
    public bool ShowNonElevatedBadge => IsRemote && !IsRemoteElevated;
    public ITerminalSurface? Surface { get; set; }
    public Session? TerminalSession => null;
    public string? TerminalSchemeName => "SessionCTRL Mist";
    public bool ShouldFocus => IsFocused;

    [ObservableProperty] private string? _remoteTitle;
    [ObservableProperty] private bool _isFocused;
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private string _shellName = "PowerShell";
    [ObservableProperty] private string _statusText = "Starting…";
    [ObservableProperty] private bool _isRunning;

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(IsStopped));
    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(RowSubtitle));

    public bool IsStopped => !IsRunning;

    private void StartLocal()
    {
        try
        {
            var pty = new ConPtySession(WorkingDirectory, _cols, _rows);
            AttachPty(pty);
            ShellName = pty.ShellName;
            IsRunning = true;
            StatusText = IsRemote ? "Remote · connecting…" : "Ready";
            _hub.Log.Info("powershell", $"{Title}: started {pty.ShellName} PID {pty.ProcessId} in {WorkingDirectory}" + (IsRemote ? $" (remote target {_remote!.Name} / {_remote.Host})" : ""));
            _ = InitializeShellAsync(pty);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            IsRunning = false;
            StatusText = "Could not start";
            _hub.Log.Error("powershell", $"{Title}: could not start interactive PowerShell", ex);
            _hub.Notify.Error("Could not start PowerShell", ex.Message);
        }
    }

    /// <summary>
    /// Opens an interactive console on the remote computer over SMB (SessionCTRL remote agent service). No local
    /// PowerShell process is started for this session: if the remote agent cannot be reached the console shows
    /// the failure and nothing can be typed into it, so commands can never silently run on the local computer.
    /// </summary>
    private async Task StartRemoteSmbAsync()
    {
        _startCts?.Cancel();
        var cts = new CancellationTokenSource();
        _startCts = cts;
        var target = _smbTarget!;
        try
        {
            var pty = await RemoteSmbPty.ConnectAsync(target, _cols, _rows, cts.Token,
                step => Services.Hub.OnUi(() => { if (!_disposed && !IsRunning) StatusText = "Remote · " + step; }));
            if (_disposed || cts.IsCancellationRequested) { pty.Dispose(); return; }
            AttachPty(pty);
            ShellName = pty.ShellName;
            IsRunning = true;
            StatusText = "Remote · Ready";
            _hub.Log.Info("powershell", $"{Title}: connected to remote {target.DisplayName} ({target.Host}) via SMB agent service");
            _ = InitializeShellAsync(pty);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) StatusText = "Remote · connection cancelled";
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            IsRunning = false;
            StatusText = "Remote · connection failed";
            _hub.Log.Error("powershell", $"{Title}: remote agent connection to {target.DisplayName} ({target.Host}) failed", ex);
            EmitLocalNotice("\r\n\x1b[1;31m[SessionCTRL] Could not open a remote PowerShell session on " + target.DisplayName + " (" + target.Host + "):\x1b[0m\r\n" +
                "\x1b[38;5;244m" + ex.Message + "\x1b[0m\r\n" +
                "\x1b[38;5;244mNo local shell was started. Check that this computer is reachable over SMB (TCP 445) and that the saved credential is an administrator on the target, then press Restart to try again.\x1b[0m\r\n");
            _hub.Notify.Error("Remote PowerShell connection failed", $"{target.DisplayName} ({target.Host}): {ex.Message}");
        }
    }

    private async Task StartElevatedAsync()
    {
        _startCts?.Cancel();
        var cts = new CancellationTokenSource();
        _startCts = cts;
        try
        {
            var pty = await ElevatedPowerShellPty.StartAsync(WorkingDirectory, _cols, _rows, cts.Token);
            if (_disposed) { pty.Dispose(); return; }
            AttachPty(pty);
            ShellName = "PowerShell";
            IsRunning = true;
            StatusText = "Elevated · Ready";
            _hub.Log.Info("powershell", $"{Title}: elevated embedded PowerShell helper PID {pty.ProcessId} in {WorkingDirectory}");
            _ = InitializeShellAsync(pty);
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;
            StatusText = "Elevation cancelled";
            _hub.Notify.Info("Elevation cancelled", $"“{Title}” was not started. Press Restart to try again.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (_disposed) return;
            StatusText = "Elevation failed";
            _hub.Log.Warn("powershell", $"{Title}: elevation failed: {ex.Message}");
            _hub.Notify.Error("Could not start elevated PowerShell", ex.Message);
        }
    }

    private void AttachPty(IPowerShellPty pty)
    {
        _pty = pty;
        pty.OutputReceived += data => { if (ReferenceEquals(_pty, pty) && !_disposed) OnPtyOutput(data); };
        pty.Exited += code =>
        {
            if (!ReferenceEquals(_pty, pty) || _disposed) return;
            Services.Hub.OnUi(() => OnPtyExited(code));
        };
    }

    /// <summary>Configures PSReadLine for the interactive console (Tab completion menu, inline predictions, history).</summary>
    private async Task InitializeShellAsync(IPowerShellPty pty)
    {
        try { await Task.Delay(1100).ConfigureAwait(false); } catch (Exception) { }
        if (_disposed || !ReferenceEquals(_pty, pty) || !pty.IsRunning) return;
        const string setup =
            "$ProgressPreference='SilentlyContinue'; $OutputEncoding=[Console]::OutputEncoding; " +
            "if (Get-Command Set-PSReadLineOption -ErrorAction SilentlyContinue) { " +
            "try { Set-PSReadLineOption -PredictionSource HistoryAndPlugin -PredictionViewStyle InlineView } catch {}; " +
            "try { Set-PSReadLineOption -MaximumHistoryCount 2000 } catch {}; " +
            "try { Set-PSReadLineKeyHandler -Key Tab -Function MenuComplete } catch {} }; Clear-Host";
        try { pty.Write(Encoding.UTF8.GetBytes(setup + "\r")); } catch (Exception) { }
        if (!string.IsNullOrEmpty(_startupCommand))
        {
            try { await Task.Delay(350).ConfigureAwait(false); } catch (Exception) { }
            if (_disposed || !ReferenceEquals(_pty, pty) || !pty.IsRunning) return;
            try { pty.Write(Encoding.UTF8.GetBytes(_startupCommand + "\r")); } catch (Exception) { }
            Services.Hub.OnUi(() => { if (!_disposed && IsRunning) StatusText = IsRemote ? "Remote · connecting (WinRM)…" : "Ready"; });
        }
    }

    private void OnPtyOutput(byte[] data)
    {
        Action<byte[]>[] subs;
        lock (_gate)
        {
            _replay.Add(data);
            subs = _subscribers.ToArray();
        }
        foreach (var s in subs)
        {
            try { s(data); } catch (Exception) { }
        }
    }

    private void OnPtyExited(int code)
    {
        if (_disposed) return;
        IsRunning = false;
        StatusText = "Stopped";
        var notice = Encoding.UTF8.GetBytes($"\r\n\x1b[38;5;244m[SessionCTRL] PowerShell session ended (exit code {code}). Press Restart to start a new process.\x1b[0m\r\n");
        OnPtyOutput(notice);
    }

    private void EmitLocalNotice(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Action<byte[]>[] subs;
        lock (_gate)
        {
            _replay.Add(bytes);
            subs = _subscribers.ToArray();
        }
        foreach (var s in subs) { try { s(bytes); } catch (Exception) { } }
    }

    // ---------------------------------------------------------------- ITerminalPane

    public byte[] Subscribe(Action<byte[]> handler)
    {
        lock (_gate)
        {
            _subscribers.Add(handler);
            return _replay.Snapshot();
        }
    }

    public void Unsubscribe(Action<byte[]> handler) { lock (_gate) _subscribers.Remove(handler); }

    public void Resize(uint cols, uint rows)
    {
        _cols = Math.Clamp(cols, 2, 1000);
        _rows = Math.Clamp(rows, 2, 500);
        _pty?.Resize(_cols, _rows);
    }

    public void Input(string text) => WriteRaw(Encoding.UTF8.GetBytes(text));
    public void InputBinary(byte[] data) => WriteRaw(data);

    public void RequestPaste()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.COMException) { return; }
        if (text.Length > 0) Input(text);
    }

    public void Focused() => IsFocused = true;
    public void Bell() { }

    // Dropping local files on a local PowerShell console is not an SFTP upload.
    public bool CanAcceptDroppedFiles => false;
    public void SetFileDragOver(bool active) { }
    public void UploadDroppedFiles(IReadOnlyList<string> paths) { }

    // ---------------------------------------------------------------- commands from the view model

    public void WriteRaw(byte[] data)
    {
        if (_disposed || !IsRunning) return;
        try { _pty?.Write(data); } catch (Exception) { }
    }

    public void WriteText(string text) => WriteRaw(Encoding.UTF8.GetBytes(text));

    /// <summary>Types a command in the console and presses Enter.</summary>
    public void SendLine(string command) => WriteText(command + "\r");

    /// <summary>Sends Ctrl+C to the console (does not close the session).</summary>
    public void Stop() => WriteRaw(new byte[] { 3 });

    public void Restart()
    {
        if (_disposed) return;
        DisposePty();
        IsRunning = false;
        StatusText = IsElevated ? "Waiting for elevation…" : IsRemote ? "Remote · connecting…" : "Starting…";
        EmitLocalNotice("\r\n\x1b[2J\x1b[3J\x1b[H\x1b[38;5;244m[SessionCTRL] Restarting PowerShell…\x1b[0m\r\n");
        lock (_gate) _replay.Clear();
        if (IsElevated) _ = StartElevatedAsync();
        else if (_smbTarget != null) _ = StartRemoteSmbAsync();
        else StartLocal();
    }

    public void ChangeDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        WorkingDirectory = path;
        if (IsRunning) SendLine($"Set-Location -LiteralPath '{path.Replace("'", "''")}'");
    }

    private void DisposePty()
    {
        var pty = _pty;
        _pty = null;
        if (pty == null) return;
        try { pty.Dispose(); } catch (Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _startCts?.Cancel(); } catch (Exception) { }
        DisposePty();
        lock (_gate) { _subscribers.Clear(); _replay.Clear(); }
        foreach (var f in _startupFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// The PowerShell section: persistent interactive PowerShell consoles (xterm.js + ConPTY / PSReadLine), an
/// ISE-style script editor with word completion, quick commands, saved scripts and embedded elevated sessions.
/// </summary>
public sealed partial class PowerShellViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private int _sessionCounter;
    private int _runCounter;

    public PowerShellViewModel(MainViewModel main, Hub hub, bool createInitialSession = true)
    {
        _main = main;
        _hub = hub;
        Title = "PowerShell";
        QuickGroups = PowerShellLibrary.Categories
            .Select(c => new QuickCommandGroup(c, PowerShellLibrary.QuickCommands.Where(q => q.Category == c).ToList()))
            .ToList();
        hub.Store.Changed += (_, e) => { if (e.Kind == DataKind.PowerShellScripts) Hub.OnUi(ReloadScripts); };
        QuickCommandsVisible = hub.Store.GetState(QuickCommandsStateKey) != "0";
        ReloadScripts();
        if (createInitialSession) NewSession();
        _ = PowerShellCompletionCatalog.LoadAsync();
    }

    private const string QuickCommandsStateKey = "ui.powershell.quickcommands";

    partial void OnQuickCommandsVisibleChanged(bool value)
    {
        try { _hub.Store.SetState(QuickCommandsStateKey, value ? "1" : "0"); } catch (Exception) { }
    }

    /// <summary>Shows or hides the whole Quick commands section (persisted across tabs and restarts).</summary>
    [RelayCommand]
    private void ToggleQuickCommands() => QuickCommandsVisible = !QuickCommandsVisible;

    public override string IconKey => "Icon.PowerShell";
    public ObservableCollection<PowerShellSessionViewModel> Sessions { get; } = new();
    public ObservableCollection<PowerShellScript> Scripts { get; } = new();
    public IReadOnlyList<QuickCommandGroup> QuickGroups { get; }
    [ObservableProperty] private PowerShellSessionViewModel? _selectedSession;
    [ObservableProperty] private bool _quickCommandsExpanded = true;
    [ObservableProperty] private bool _quickCommandsVisible = true;
    [ObservableProperty] private string _scriptText = "";
    [ObservableProperty] private bool _isEditingScript;
    [ObservableProperty] private Guid? _editScriptId;
    [ObservableProperty] private string _editScriptName = "";
    [ObservableProperty] private string _editScriptDescription = "";
    [ObservableProperty] private string? _scriptError;

    public bool HasSessions => Sessions.Count > 0;
    public bool HasScripts => Scripts.Count > 0;
    public string SessionCountLabel => $"{Sessions.Count} session{(Sessions.Count == 1 ? "" : "s")}";
    public string ScriptEditorTitle => EditScriptId == null ? "New saved script" : "Editing saved script";
    public string EditorScriptLabel => IsEditingScript ? (string.IsNullOrWhiteSpace(EditScriptName) ? "Unsaved script" : EditScriptName) : "Untitled script";

    partial void OnEditScriptNameChanged(string value) => OnPropertyChanged(nameof(EditorScriptLabel));
    partial void OnIsEditingScriptChanged(bool value) => OnPropertyChanged(nameof(EditorScriptLabel));

    partial void OnSelectedSessionChanged(PowerShellSessionViewModel? value)
    {
        // Keep the tab title and tooltip explicit about where the active console runs (local PC or remote PC name).
        var s = value ?? Sessions.FirstOrDefault();
        Title = s == null ? "PowerShell" : $"PowerShell · {s.ShortLocation}";
        Subtitle = s == null ? null : s.LocationLabel + (s.AccessLabel is { Length: > 0 } a ? " · " + a : "");
    }

    public void NotifySessionsChanged()
    {
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(SessionCountLabel));
        var s = SelectedSession ?? Sessions.FirstOrDefault();
        Title = s == null ? "PowerShell" : $"PowerShell · {s.ShortLocation}";
    }

    private void ReloadScripts()
    {
        Scripts.Clear();
        foreach (var s in _hub.Store.PowerShellScripts) Scripts.Add(s);
        OnPropertyChanged(nameof(HasScripts));
    }

    public PowerShellSessionViewModel NewSession(bool elevated = false, string? initialCommand = null)
    {
        var used = Sessions.Select(s => s.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string title;
        do { title = (elevated ? "Admin PowerShell " : "PowerShell ") + (++_sessionCounter); } while (used.Contains(title));
        var session = new PowerShellSessionViewModel(_hub, title, SelectedSession?.WorkingDirectory, elevated);
        Sessions.Add(session);
        SelectedSession = session;
        NotifySessionsChanged();
        if (!string.IsNullOrWhiteSpace(initialCommand))
        {
            _hub.Fire(async () =>
            {
                var tries = 0;
                while (!session.IsRunning && tries++ < 120) await Task.Delay(100);
                if (session.IsRunning) session.SendLine(initialCommand);
            }, "PowerShell command failed");
        }
        return session;
    }

    [RelayCommand]
    private void New() => NewSession();

    [RelayCommand]
    private void NewElevated() => NewSession(elevated: true);

    /// <summary>
    /// Opens a new PowerShell session that connects to a saved Windows computer over WinRM. Elevated uses the
    /// session's saved credential (must include a password); non-elevated uses the current Windows user.
    /// </summary>
    public PowerShellSessionViewModel? NewRemoteSession(Session target, bool elevated)
    {
        var resolved = _hub.Settings.Resolve(target);
        var cred = _hub.Store.GetCredential(resolved.CredentialId);
        var user = !string.IsNullOrWhiteSpace(resolved.Username) ? resolved.Username : cred?.Username;
        var domain = !string.IsNullOrWhiteSpace(resolved.Domain) ? resolved.Domain : cred?.Domain;
        string? password = cred is { Kind: CredentialKind.Password } ? _hub.Credentials.GetPassword(cred) : null;
        var formattedUser = RemoteCredentialFile.FormatUserName(user, domain);

        if (elevated && (string.IsNullOrWhiteSpace(formattedUser) || string.IsNullOrEmpty(password)))
        {
            _hub.Notify.Warning("No saved credential for elevated remote PowerShell",
                $"Edit “{target.Name}” and add a username/password credential (Password kind) to open an elevated remote PowerShell on {target.Host}.",
                "Edit session", () => _main.EditSession(target.Id));
            return null;
        }

        RemoteSmbTarget? smbTarget = null;
        string? scriptPath = null;
        if (elevated)
        {
            // Elevated remote consoles use the SessionCTRL remote agent over SMB (no WinRM needed): the agent is
            // copied to the remote computer and started temporarily as a LocalSystem service. No local PowerShell
            // process is involved, so every command runs on the remote computer (or nothing runs at all).
            smbTarget = new RemoteSmbTarget(target.Host, target.Name, user ?? "", domain ?? "", password!);
        }
        else
        {
            try
            {
                var temp = Path.Combine(_hub.Paths.DataRoot, "temp");
                Directory.CreateDirectory(temp);
                CleanupOldRunFiles(temp);
                var scriptText = RemoteWindowsScripts.BuildRemotePowerShellScript(target.Host, target.Name, elevated: false, null);
                scriptPath = Path.Combine(temp, $"remote-{Guid.NewGuid():N}.ps1");
                File.WriteAllText(scriptPath, scriptText + "\r\n", new UTF8Encoding(true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                _hub.Notify.Error("Could not prepare remote PowerShell", ex.Message);
                return null;
            }
        }

        var baseTitle = (elevated ? "Remote Admin · " : "Remote · ") + target.Name;
        var used = Sessions.Select(s => s.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var title = baseTitle;
        for (var n = 2; used.Contains(title); n++) title = $"{baseTitle} {n}";
        var startupCommand = scriptPath == null ? null : $". '{scriptPath.Replace("'", "''")}'";
        var files = new List<string>();
        if (scriptPath != null) files.Add(scriptPath);
        var session = new PowerShellSessionViewModel(_hub, title, SelectedSession?.WorkingDirectory,
            elevated: false, remote: new RemotePowerShellInfo(target.Host, target.Name, elevated), startupCommand: startupCommand, startupFiles: files, smbTarget: smbTarget);
        Sessions.Add(session);
        SelectedSession = session;
        NotifySessionsChanged();
        _hub.Audit.Record(AuditKind.Connect, $"Opened {(elevated ? "elevated (SMB agent)" : "non-elevated (WinRM)")} remote PowerShell on {target.Name} ({target.Host})", target);
        return session;
    }

    [RelayCommand]
    private void CloseSession(PowerShellSessionViewModel? session)
    {
        var s = session ?? SelectedSession;
        if (s == null) return;
        var wasSelected = SelectedSession == s;
        s.Dispose();
        Sessions.Remove(s);
        if (wasSelected) SelectedSession = Sessions.LastOrDefault();
        if (Sessions.Count == 0) NewSession();
        NotifySessionsChanged();
    }

    [RelayCommand]
    private void RestartSession() => SelectedSession?.Restart();

    [RelayCommand]
    private void StopSession() => SelectedSession?.Stop();

    [RelayCommand]
    private void ChangeFolder()
    {
        if (SelectedSession is not { } s) return;
        var folder = FilePicker.Folder("Choose PowerShell working folder", s.WorkingDirectory);
        if (folder != null) s.ChangeDirectory(folder);
    }

    [RelayCommand]
    private void CopyOutput() => _hub.Fire(async () =>
    {
        var surface = SelectedSession?.Surface;
        var text = surface == null ? null : await surface.GetBufferTextAsync();
        if (string.IsNullOrEmpty(text)) { _hub.Notify.Info("Nothing to copy yet", "Run a command first."); return; }
        try { Clipboard.SetText(text); _hub.Notify.Info("Console text copied", $"{text.Length:N0} characters copied to the clipboard."); }
        catch (System.Runtime.InteropServices.COMException) { _hub.Notify.Warning("The clipboard is busy", "Try copying again."); }
    }, "Could not copy console text");

    [RelayCommand]
    private void SaveOutput() => _hub.Fire(async () =>
    {
        var surface = SelectedSession?.Surface;
        var text = surface == null ? null : await surface.GetBufferTextAsync();
        if (string.IsNullOrEmpty(text)) { _hub.Notify.Info("Nothing to save yet", "Run a command first."); return; }
        var file = FilePicker.Save("Save PowerShell output", "Text files (*.txt)|*.txt|Log files (*.log)|*.log|All files (*.*)|*.*",
            $"powershell-{DateTime.Now:yyyy-MM-dd-HHmm}.txt");
        if (file == null) return;
        await File.WriteAllTextAsync(file, text, new UTF8Encoding(false));
        _hub.Notify.Success("PowerShell output saved", Path.GetFileName(file));
    }, "Could not save PowerShell output");

    [RelayCommand]
    private void ClearOutput()
    {
        SelectedSession?.Surface?.ClearScreen();
        SelectedSession?.Surface?.FocusTerminal();
    }

    // ---------------------------------------------------------------- quick commands & scripts

    [RelayCommand]
    private void RunQuickCommand(QuickCommand? command)
    {
        if (command == null) return;
        var session = SelectedSession ?? NewSession();
        if (!session.IsRunning) { _hub.Notify.Warning($"{session.Title} is not running", "Press Restart first."); return; }
        session.SendLine(command.Command);
        session.Surface?.FocusTerminal();
    }

    [RelayCommand]
    private void InsertQuickCommand(QuickCommand? command)
    {
        if (command == null) return;
        var sep = string.IsNullOrWhiteSpace(ScriptText) || ScriptText.EndsWith('\n') ? "" : "\n";
        ScriptText = ScriptText + sep + command.Command + "\n";
    }

    [RelayCommand]
    private void RunScript(PowerShellScript? script)
    {
        if (script != null) RunEditorText(script.Body, script.Name);
    }

    [RelayCommand]
    private void InsertScript(PowerShellScript? script)
    {
        if (script == null) return;
        var sep = string.IsNullOrWhiteSpace(ScriptText) || ScriptText.EndsWith('\n') ? "" : "\n";
        ScriptText = ScriptText + sep + script.Body.TrimEnd() + "\n";
    }

    /// <summary>
    /// Runs a script in the active console session in the current scope (dot-sourced from a temporary .ps1
    /// file, so variables/functions/location persist and multi-line scripts work).
    /// </summary>
    public void RunEditorText(string text, string? label = null)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0) { _hub.Notify.Info("Nothing to run", "Type a command in the script editor first."); return; }
        var session = SelectedSession ?? NewSession();
        if (!session.IsRunning) { _hub.Notify.Warning($"{session.Title} is not running", "Press Restart, then run the script again."); return; }
        try
        {
            var temp = Path.Combine(_hub.Paths.DataRoot, "temp");
            Directory.CreateDirectory(temp);
            CleanupOldRunFiles(temp);
            var file = Path.Combine(temp, $"run-{session.Id:N}-{++_runCounter}.ps1");
            File.WriteAllText(file, text + "\r\n", new UTF8Encoding(true));
            session.SendLine($". '{file.Replace("'", "''")}'");
            session.Surface?.FocusTerminal();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hub.Notify.Error("Could not run the script", ex.Message);
        }
    }

    private void CleanupOldRunFiles(string temp)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(temp, "*.ps1").Concat(Directory.EnumerateFiles(temp, "*.bin")))
            {
                var name = Path.GetFileName(f);
                if (!name.StartsWith("run-", StringComparison.Ordinal) && !name.StartsWith("remote-", StringComparison.Ordinal) && !name.StartsWith("cred-", StringComparison.Ordinal)) continue;
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(1)) File.Delete(f);
            }
        }
        catch (Exception) { }
    }

    [RelayCommand]
    private void RunWholeScript()
    {
        if (SelectedSession is { IsRunning: true } session) session.Surface?.FocusTerminal();
        RunEditorText(ScriptText);
    }

    [RelayCommand]
    private void NewScript()
    {
        EditScriptId = null;
        EditScriptName = "";
        EditScriptDescription = "";
        ScriptText = "";
        ScriptError = null;
        IsEditingScript = true;
        OnPropertyChanged(nameof(ScriptEditorTitle));
    }

    [RelayCommand]
    private void SaveCurrentAsScript()
    {
        EditScriptId = null;
        EditScriptName = "";
        EditScriptDescription = "";
        ScriptError = null;
        IsEditingScript = true;
        OnPropertyChanged(nameof(ScriptEditorTitle));
    }

    [RelayCommand]
    private void EditScript(PowerShellScript? script)
    {
        if (script == null) return;
        EditScriptId = script.Id;
        EditScriptName = script.Name;
        EditScriptDescription = script.Description ?? "";
        ScriptText = script.Body;
        ScriptError = null;
        IsEditingScript = true;
        OnPropertyChanged(nameof(ScriptEditorTitle));
    }

    [RelayCommand]
    private void CancelScriptEdit()
    {
        IsEditingScript = false;
        ScriptError = null;
        EditScriptId = null;
    }

    [RelayCommand]
    private void SaveScript()
    {
        if (string.IsNullOrWhiteSpace(EditScriptName)) { ScriptError = "Give the script a name."; return; }
        if (string.IsNullOrWhiteSpace(ScriptText)) { ScriptError = "The script is empty."; return; }
        if (ScriptText.Length > 64 * 1024) { ScriptError = "Scripts are limited to 64 KB."; return; }
        var script = EditScriptId is { } id ? _hub.Store.GetPowerShellScript(id) ?? new PowerShellScript() : new PowerShellScript();
        script.Name = EditScriptName.Trim();
        script.Description = string.IsNullOrWhiteSpace(EditScriptDescription) ? null : EditScriptDescription.Trim();
        script.Body = ScriptText;
        _hub.Store.SavePowerShellScript(script);
        EditScriptId = script.Id;
        IsEditingScript = false;
        ScriptError = null;
        _hub.Notify.Success("PowerShell script saved", script.Name);
        ReloadScripts();
    }

    [RelayCommand]
    private async Task DeleteScript()
    {
        if (EditScriptId is not { } id) return;
        var name = EditScriptName;
        if (!await _hub.Dialogs.ConfirmAsync("Delete PowerShell script?", $"“{name}” will be deleted.", "Delete", danger: true)) return;
        _hub.Store.DeletePowerShellScript(id);
        IsEditingScript = false;
        EditScriptId = null;
        ScriptError = null;
        ReloadScripts();
    }

    public Task<IReadOnlyList<PowerShellCompletion>> GetCompletionsAsync() => PowerShellCompletionCatalog.LoadAsync();

    public override void Focus() => SelectedSession?.Surface?.FocusTerminal();

    public override Task<bool> CloseAsync()
    {
        DisposeSessions();
        return Task.FromResult(true);
    }

    private void DisposeSessions()
    {
        foreach (var s in Sessions.ToList()) s.Dispose();
        Sessions.Clear();
    }

    public void Dispose() => DisposeSessions();
}
