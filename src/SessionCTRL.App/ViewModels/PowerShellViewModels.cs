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
using SessionCTRL.Infrastructure.PowerShell;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public sealed record QuickCommandGroup(string Name, IReadOnlyList<QuickCommand> Commands);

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
    private uint _cols = 120, _rows = 32;
    private bool _disposed;

    public PowerShellSessionViewModel(Hub hub, string title, string? workingDirectory, bool elevated)
    {
        _hub = hub;
        Title = title;
        IsElevated = elevated;
        WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (elevated)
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

    public bool IsStopped => !IsRunning;
    public bool ShowElevatedBadge => IsElevated;

    private void StartLocal()
    {
        try
        {
            var pty = new ConPtySession(WorkingDirectory, _cols, _rows);
            AttachPty(pty);
            ShellName = pty.ShellName;
            IsRunning = true;
            StatusText = "Ready";
            _hub.Log.Info("powershell", $"{Title}: started {pty.ShellName} PID {pty.ProcessId} in {WorkingDirectory}");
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
        StatusText = IsElevated ? "Waiting for elevation…" : "Starting…";
        EmitLocalNotice("\r\n\x1b[2J\x1b[3J\x1b[H\x1b[38;5;244m[SessionCTRL] Restarting PowerShell…\x1b[0m\r\n");
        lock (_gate) _replay.Clear();
        if (IsElevated) _ = StartElevatedAsync();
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

    public PowerShellViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "PowerShell";
        QuickGroups = PowerShellLibrary.Categories
            .Select(c => new QuickCommandGroup(c, PowerShellLibrary.QuickCommands.Where(q => q.Category == c).ToList()))
            .ToList();
        hub.Store.Changed += (_, e) => { if (e.Kind == DataKind.PowerShellScripts) Hub.OnUi(ReloadScripts); };
        ReloadScripts();
        NewSession();
        _ = PowerShellCompletionCatalog.LoadAsync();
    }

    public override string IconKey => "Icon.PowerShell";
    public ObservableCollection<PowerShellSessionViewModel> Sessions { get; } = new();
    public ObservableCollection<PowerShellScript> Scripts { get; } = new();
    public IReadOnlyList<QuickCommandGroup> QuickGroups { get; }
    [ObservableProperty] private PowerShellSessionViewModel? _selectedSession;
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

    public void NotifySessionsChanged()
    {
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(SessionCountLabel));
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
            foreach (var f in Directory.EnumerateFiles(temp, "run-*.ps1"))
            {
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
