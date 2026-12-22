using System.Collections.ObjectModel;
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

/// <summary>One persistent local PowerShell process shown in the PowerShell section.</summary>
public sealed partial class PowerShellSessionViewModel : ObservableObject, IDisposable
{
    private const int MaxOutput = 260_000;
    private readonly Hub _hub;
    private readonly List<string> _history = new();
    private int _historyIndex;
    private LocalPowerShellProcess? _process;
    private bool _disposed;

    public PowerShellSessionViewModel(Hub hub, string title, string? workingDirectory = null)
    {
        _hub = hub;
        Title = title;
        WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Start();
    }

    public string Title { get; }
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private string _statusText = "Starting…";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _shellName;

    public string Prompt => $">";
    public bool HasOutput => Output.Length > 0;
    partial void OnOutputChanged(string value) => OnPropertyChanged(nameof(HasOutput));

    private void Start()
    {
        try
        {
            _process = new LocalPowerShellProcess(WorkingDirectory);
            _process.OutputReceived += line => Services.Hub.OnUi(() => AppendLine(line));
            _process.Exited += () => Services.Hub.OnUi(OnExited);
            ShellName = _process.ShellName;
            IsRunning = true;
            StatusText = "Ready";
            AppendNotice($"{_process.ShellName} · PID {_process.ProcessId} · {WorkingDirectory}");
            AppendNotice("Type a command and press Enter, or run a quick command or saved script from the left.");
        }
        catch (Exception ex)
        {
            IsRunning = false;
            StatusText = "Could not start";
            AppendNotice("Could not start PowerShell: " + ex.Message);
            _hub.Log.Error("powershell", "Could not start local PowerShell", ex);
        }
    }

    private void OnExited()
    {
        IsRunning = false;
        IsBusy = false;
        StatusText = "Stopped";
        AppendNotice("PowerShell session ended. Press Restart to start a new process.");
        OnPropertyChanged(nameof(IsRunning));
    }

    public void AppendNotice(string text) => AppendLine("\x0001" + text);

    private void AppendLine(string line)
    {
        var notice = line.StartsWith('\x0001');
        if (notice) line = line[1..];
        var text = Output.Length > 0 && !Output.EndsWith('\n') ? Output + "\n" : Output;
        text += line + "\n";
        if (text.Length > MaxOutput) text = text[^MaxOutput..];
        // Set through the property so binding updates; trim excess only when needed.
        Output = text;
    }

    private void AppendPrompt(string script)
    {
        var first = script.Replace("\r", "").Split('\n')[0];
        if (first.Length > 160) first = first[..160] + "…";
        AppendLine($"PS {WorkingDirectory}> {first}");
    }

    public async Task SendAsync(string script)
    {
        script = script.TrimEnd();
        if (script.Length == 0) return;
        if (!IsRunning || _process is not { IsRunning: true })
        {
            AppendNotice("The session is stopped. Press Restart, then run the command again.");
            return;
        }
        if (IsBusy)
        {
            AppendNotice("A command is still running. Wait for it to finish or press Stop.");
            return;
        }
        _history.Add(script);
        _historyIndex = _history.Count;
        AppendPrompt(script);
        IsBusy = true;
        StatusText = "Running…";
        try
        {
            var ok = await _process.RunAsync(script);
            if (!ok && !_process.IsRunning) OnExited();
        }
        catch (Exception ex)
        {
            AppendNotice("Command failed: " + ex.Message);
        }
        finally
        {
            if (!_disposed)
            {
                IsBusy = false;
                if (IsRunning) StatusText = "Ready";
            }
        }
    }

    public void PreviousCommand()
    {
        if (_history.Count == 0) return;
        _historyIndex = Math.Max(0, _historyIndex - 1);
        Input = _history[_historyIndex];
    }

    public void NextCommand()
    {
        if (_history.Count == 0) return;
        if (_historyIndex < _history.Count - 1) Input = _history[++_historyIndex];
        else { _historyIndex = _history.Count; Input = ""; }
    }

    public void Stop()
    {
        if (_process == null) return;
        AppendNotice("Stopping PowerShell…");
        _process.Stop();
    }

    public void Restart()
    {
        DisposeProcess();
        AppendNotice("Restarting…");
        Start();
    }

    public async Task ChangeDirectoryAsync(string path)
    {
        if (!Directory.Exists(path)) return;
        WorkingDirectory = path;
        if (IsRunning) await SendAsync($"Set-Location -LiteralPath '{path.Replace("'", "''")}'");
    }

    public void ClearOutput() => Output = "";

    private void DisposeProcess()
    {
        var p = _process;
        _process = null;
        if (p == null) return;
        try { p.Dispose(); } catch (Exception) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeProcess();
    }
}

public sealed record QuickCommandGroup(string Name, IReadOnlyList<QuickCommand> Commands);

/// <summary>
/// The PowerShell section: several persistent local PowerShell sessions, one-click quick commands,
/// a saved script library and console output tools.
/// </summary>
public sealed partial class PowerShellViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private int _sessionCounter;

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
    }

    public override string IconKey => "Icon.PowerShell";
    public ObservableCollection<PowerShellSessionViewModel> Sessions { get; } = new();
    public ObservableCollection<PowerShellScript> Scripts { get; } = new();
    public IReadOnlyList<QuickCommandGroup> QuickGroups { get; }
    [ObservableProperty] private PowerShellSessionViewModel? _selectedSession;
    [ObservableProperty] private bool _isEditingScript;
    [ObservableProperty] private Guid? _editScriptId;
    [ObservableProperty] private string _editScriptName = "";
    [ObservableProperty] private string _editScriptDescription = "";
    [ObservableProperty] private string _editScriptBody = "";
    [ObservableProperty] private string? _scriptError;

    public bool HasSessions => Sessions.Count > 0;
    public bool HasScripts => Scripts.Count > 0;
    public string SessionCountLabel => $"{Sessions.Count} session{(Sessions.Count == 1 ? "" : "s")}";
    public string ScriptEditorTitle => EditScriptId == null ? "New PowerShell script" : "Edit PowerShell script";

    public void NotifySessionsChanged()
    {
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(SessionCountLabel));
    }

    private void ReloadScripts()
    {
        var keep = EditScriptId;
        Scripts.Clear();
        foreach (var s in _hub.Store.PowerShellScripts) Scripts.Add(s);
        OnPropertyChanged(nameof(HasScripts));
    }

    public PowerShellSessionViewModel NewSession(string? initialCommand = null, string? workingDirectory = null)
    {
        // Pick the first unused number so closing tabs does not make names jump.
        var used = Sessions.Select(s => s.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string title;
        do { title = "PowerShell " + (++_sessionCounter); } while (used.Contains(title));
        var session = new PowerShellSessionViewModel(_hub, title, workingDirectory ?? SelectedSession?.WorkingDirectory);
        Sessions.Add(session);
        SelectedSession = session;
        NotifySessionsChanged();
        if (!string.IsNullOrWhiteSpace(initialCommand)) _hub.Fire(() => session.SendAsync(initialCommand), "PowerShell command failed");
        return session;
    }

    [RelayCommand]
    private void New() => NewSession();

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
    private void ClearOutput() => SelectedSession?.ClearOutput();

    [RelayCommand]
    private void CopyOutput()
    {
        if (SelectedSession is not { Output.Length: > 0 } s) return;
        try { Clipboard.SetText(s.Output); _hub.Notify.Info("Output copied", $"{s.Output.Length:N0} characters copied to the clipboard."); }
        catch (System.Runtime.InteropServices.COMException) { _hub.Notify.Warning("The clipboard is busy", "Try copying again."); }
    }

    [RelayCommand]
    private void SaveOutput() => _hub.Fire(async () =>
    {
        if (SelectedSession is not { Output.Length: > 0 } s) { _hub.Notify.Info("Nothing to save yet", "Run a command first."); return; }
        var file = FilePicker.Save("Save PowerShell output", "Text files (*.txt)|*.txt|Log files (*.log)|*.log|All files (*.*)|*.*",
            $"powershell-{DateTime.Now:yyyy-MM-dd-HHmm}.txt");
        if (file == null) return;
        await File.WriteAllTextAsync(file, s.Output, new UTF8Encoding(false));
        _hub.Notify.Success("PowerShell output saved", Path.GetFileName(file));
    }, "Could not save PowerShell output");

    [RelayCommand]
    private void ChangeFolder()
    {
        if (SelectedSession is not { } s) return;
        var folder = FilePicker.Folder("Choose PowerShell working folder", s.WorkingDirectory);
        if (folder != null) _hub.Fire(() => s.ChangeDirectoryAsync(folder), "Could not change folder");
    }

    [RelayCommand]
    private void OpenExternal()
    {
        var cwd = SelectedSession?.WorkingDirectory;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = true,
                WorkingDirectory = Directory.Exists(cwd) ? cwd! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { _hub.Notify.Error("Could not open PowerShell", ex.Message); }
    }

    [RelayCommand]
    private void OpenElevated()
    {
        try { LocalPowerShellProcess.OpenElevated(SelectedSession?.WorkingDirectory); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC cancelled */ }
        catch (Exception ex) { _hub.Notify.Error("Could not open elevated PowerShell", ex.Message); }
    }

    [RelayCommand]
    private void RunQuickCommand(QuickCommand? command)
    {
        if (command == null) return;
        var session = SelectedSession ?? NewSession();
        session.Input = command.Command;
        _hub.Fire(() => session.SendAsync(command.Command), "PowerShell command failed");
    }

    [RelayCommand]
    private void InsertQuickCommand(QuickCommand? command)
    {
        if (command == null || SelectedSession is not { } s) return;
        s.Input = string.IsNullOrEmpty(s.Input) ? command.Command : s.Input + " | " + command.Command;
    }

    public void SubmitInput(PowerShellSessionViewModel? session = null)
    {
        var s = session ?? SelectedSession;
        if (s == null) return;
        var text = s.Input;
        if (string.IsNullOrWhiteSpace(text)) return;
        s.Input = "";
        _hub.Fire(() => s.SendAsync(text), "PowerShell command failed");
    }

    [RelayCommand]
    private void Submit() => SubmitInput();

    [RelayCommand]
    private void RunScript(PowerShellScript? script)
    {
        if (script == null) return;
        var session = SelectedSession ?? NewSession();
        _hub.Fire(() => session.SendAsync(script.Body), "PowerShell script failed");
    }

    [RelayCommand]
    private void InsertScript(PowerShellScript? script)
    {
        if (script == null || SelectedSession is not { } s) return;
        s.Input = string.IsNullOrEmpty(s.Input) ? script.Body : s.Input + "\n" + script.Body;
    }

    [RelayCommand]
    private void NewScript()
    {
        EditScriptId = null;
        EditScriptName = "";
        EditScriptDescription = "";
        EditScriptBody = "";
        ScriptError = null;
        IsEditingScript = true;
        OnPropertyChanged(nameof(ScriptEditorTitle));
    }

    [RelayCommand]
    private void SaveCurrentAsScript()
    {
        if (SelectedSession is not { } s) return;
        var body = !string.IsNullOrWhiteSpace(s.Input) ? s.Input : "";
        NewScript();
        EditScriptBody = body;
    }

    [RelayCommand]
    private void EditScript(PowerShellScript? script)
    {
        if (script == null) return;
        EditScriptId = script.Id;
        EditScriptName = script.Name;
        EditScriptDescription = script.Description ?? "";
        EditScriptBody = script.Body;
        ScriptError = null;
        IsEditingScript = true;
        OnPropertyChanged(nameof(ScriptEditorTitle));
    }

    [RelayCommand]
    private void CancelScriptEdit()
    {
        IsEditingScript = false;
        ScriptError = null;
    }

    [RelayCommand]
    private void SaveScript()
    {
        if (string.IsNullOrWhiteSpace(EditScriptName)) { ScriptError = "Give the script a name."; return; }
        if (string.IsNullOrWhiteSpace(EditScriptBody)) { ScriptError = "The script is empty."; return; }
        if (EditScriptBody.Length > 64 * 1024) { ScriptError = "Scripts are limited to 64 KB."; return; }
        var script = EditScriptId is { } id ? _hub.Store.GetPowerShellScript(id) ?? new PowerShellScript() : new PowerShellScript();
        script.Name = EditScriptName.Trim();
        script.Description = string.IsNullOrWhiteSpace(EditScriptDescription) ? null : EditScriptDescription.Trim();
        script.Body = EditScriptBody;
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
        ReloadScripts();
    }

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
