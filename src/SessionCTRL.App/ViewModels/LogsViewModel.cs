using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Security;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.App.ViewModels;

/// <summary>One log file offered in the log viewer picker.</summary>
public sealed record LogFileItem(string Path, string Name, long Size, DateTime Modified)
{
    public string Label => $"{Name}  ({FormatSize(Size)})";
    public string ToolTip => $"{Path}\nModified {Modified:g} · {FormatSize(Size)}";

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.##} MB",
    };
}

public sealed record LogLevelOption(string Key, string Label);

/// <summary>One displayed application log line.</summary>
public sealed class LogRow
{
    public LogRow(LogLine line) { Line = line; }
    public LogLine Line { get; }
    public string RawLine => AppLogText.Format(Line);
    public string TimeText => Line.Time == DateTimeOffset.MinValue ? "" : Line.Time.ToLocalTime().ToString("HH:mm:ss.fff");
    public string DateText => Line.Time == DateTimeOffset.MinValue ? "" : Line.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
    public string Level => Line.Level.ToString();
    public string LevelTag => Line.Level switch { LogLevelSetting.Error => "ERROR", LogLevelSetting.Warning => "WARN", LogLevelSetting.Information => "INFO", _ => "DEBUG" };
    public string Category => Line.Category;
    public string Message => Line.Message;
    public bool IsError => Line.Level == LogLevelSetting.Error;
    public bool IsWarning => Line.Level == LogLevelSetting.Warning;
    public bool IsDebug => Line.Level == LogLevelSetting.Debug;
}

/// <summary>
/// Application log viewer tab: browse the redacted daily log files, follow the current log live, filter by text
/// or level, copy visible lines and save them to a text file. Secrets are redacted before anything reaches the log.
/// </summary>
public sealed partial class LogsViewModel : TabViewModel
{
    private readonly Hub _hub;
    private const int MaxLines = 5000;
    private List<LogLine> _allLines = new();
    private int _totalLines;
    private int _loadGeneration;
    private bool _closed;

    public LogsViewModel(Hub hub)
    {
        _hub = hub;
        Title = "Application logs";
        Subtitle = "Redacted application log";
        Levels = new[]
        {
            new LogLevelOption("all", "All levels"),
            new LogLevelOption("errors", "Errors only"),
            new LogLevelOption("warn", "Warnings and errors"),
            new LogLevelOption("info", "Info and above"),
            new LogLevelOption("debug", "Debug and above"),
        };
        _selectedLevel = Levels[0];
        _autoScroll = true;
        hub.Log.LineWritten += OnLineWritten;
        RefreshFiles();
    }

    public override string IconKey => "Icon.Notes";
    public ObservableCollection<LogRow> Rows { get; } = new();
    public ObservableCollection<LogFileItem> Files { get; } = new();
    public IReadOnlyList<LogLevelOption> Levels { get; }
    public string LogFolder => _hub.Paths.LogsFolder;
    public string RetentionNote => "Application logs are redacted before they are written. They are kept in the data folder for 14 days; daily files roll over at midnight.";

    [ObservableProperty] private LogFileItem? _selectedFile;
    [ObservableProperty] private LogLevelOption _selectedLevel;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _emptyText = "No application logs yet.";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _autoScroll;

    public bool IsEmpty => Rows.Count == 0;
    partial void OnSelectedFileChanged(LogFileItem? value) => LoadSelectedFile();
    partial void OnSelectedLevelChanged(LogLevelOption value) { if (value != null) ApplyFilter(); }
    partial void OnFilterChanged(string value) => ApplyFilter();

    [RelayCommand]
    public void Refresh()
    {
        RefreshFiles();
    }

    private void RefreshFiles()
    {
        var desired = SelectedFile?.Path;
        var items = new List<LogFileItem>();
        try
        {
            if (Directory.Exists(_hub.Paths.LogsFolder))
            {
                foreach (var path in Directory.EnumerateFiles(_hub.Paths.LogsFolder, "sessionctrl-*.log"))
                {
                    try
                    {
                        var info = new FileInfo(path);
                        items.Add(new LogFileItem(path, info.Name, info.Length, info.LastWriteTime));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        items.Sort((a, b) => string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase));
        Files.Clear();
        foreach (var item in items) Files.Add(item);
        var match = Files.FirstOrDefault(f => string.Equals(f.Path, desired, StringComparison.OrdinalIgnoreCase))
                    ?? Files.FirstOrDefault(f => string.Equals(f.Path, _hub.Log.CurrentFile, StringComparison.OrdinalIgnoreCase))
                    ?? Files.FirstOrDefault();
        if (match == null)
        {
            SelectedFile = null;
            _allLines = new List<LogLine>();
            _totalLines = 0;
            Rows.Clear();
            EmptyText = "No application logs have been written yet.";
            Summary = "No log files";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }
        if (Equals(SelectedFile, match)) LoadSelectedFile();
        else SelectedFile = match;
    }

    private async void LoadSelectedFile()
    {
        var file = SelectedFile;
        var generation = ++_loadGeneration;
        if (file == null)
        {
            _allLines = new List<LogLine>();
            _totalLines = 0;
            ApplyFilter();
            return;
        }
        IsLoading = true;
        EmptyText = "Loading log…";
        try
        {
            var result = await Task.Run(() => ReadTail(file.Path));
            if (_closed || generation != _loadGeneration) return;
            if (result == null)
            {
                _allLines = new List<LogLine>();
                _totalLines = 0;
                ApplyFilter("The log file could not be read (it may have been removed).");
                return;
            }
            _allLines = result.Value.Lines.ToList();
            _totalLines = result.Value.Total;
            ApplyFilter();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (generation != _loadGeneration) return;
            _allLines = new List<LogLine>();
            _totalLines = 0;
            ApplyFilter("The log file could not be read: " + ex.Message);
        }
        finally
        {
            if (generation == _loadGeneration) IsLoading = false;
        }
    }

    private (IReadOnlyList<LogLine> Lines, int Total)? ReadTail(string path)
    {
        try
        {
            var lines = AppLogText.ReadTail(path, MaxLines, out var total);
            return (lines, total);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool Matches(LogLine line)
    {
        var levelKey = SelectedLevel?.Key ?? "all";
        if (levelKey == "errors" && line.Level != LogLevelSetting.Error) return false;
        if (levelKey == "warn" && line.Level > LogLevelSetting.Warning) return false;
        if (levelKey == "info" && line.Level > LogLevelSetting.Information) return false;
        if (string.IsNullOrWhiteSpace(Filter)) return true;
        var q = Filter.Trim();
        return line.Message.Contains(q, StringComparison.OrdinalIgnoreCase)
               || line.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
               || line.Level.ToString().Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter(string? emptyOverride = null)
    {
        Rows.Clear();
        foreach (var line in _allLines)
            if (Matches(line)) Rows.Add(new LogRow(line));
        OnPropertyChanged(nameof(IsEmpty));
        if (Rows.Count == 0)
            EmptyText = emptyOverride ?? (_allLines.Count == 0 ? "This log file is empty." : "No log lines match the current filter.");
        else
            EmptyText = "";
        var shown = Rows.Count;
        var parts = new List<string> { $"{shown:N0} of {_totalLines:N0} line{(shown == 1 && _totalLines == 1 ? "" : "s")}" };
        if (_totalLines > _allLines.Count) parts.Add($"last {_allLines.Count:N0} loaded");
        if (SelectedFile != null) parts.Add(SelectedFile.Name);
        Summary = string.Join(" · ", parts);
    }

    private void OnLineWritten(object? sender, LogLine line)
    {
        if (_closed) return;
        Hub.OnUi(() =>
        {
            if (_closed || !IsCurrentFileSelected()) return;
            _totalLines++;
            _allLines.Add(line);
            if (_allLines.Count > MaxLines) _allLines.RemoveAt(0);
            if (!Matches(line)) { UpdateSummaryOnly(); return; }
            Rows.Add(new LogRow(line));
            while (Rows.Count > MaxLines) Rows.RemoveAt(0);
            OnPropertyChanged(nameof(IsEmpty));
            UpdateSummaryOnly();
        });
    }

    private bool IsCurrentFileSelected()
        => SelectedFile != null && string.Equals(Path.GetFullPath(SelectedFile.Path), Path.GetFullPath(_hub.Log.CurrentFile), StringComparison.OrdinalIgnoreCase);

    private void UpdateSummaryOnly()
    {
        var shown = Rows.Count;
        var parts = new List<string> { $"{shown:N0} of {_totalLines:N0} line{(_totalLines == 1 ? "" : "s")}" };
        if (_totalLines > _allLines.Count) parts.Add($"last {_allLines.Count:N0} loaded");
        if (SelectedFile != null) parts.Add(SelectedFile.Name);
        Summary = string.Join(" · ", parts);
        if (Rows.Count > 0) EmptyText = "";
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_hub.Paths.LogsFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_hub.Paths.LogsFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _hub.Notify.Error("Could not open the log folder", ex.Message);
        }
    }

    [RelayCommand]
    private void CopyVisible()
    {
        if (Rows.Count == 0) { _hub.Notify.Info("Nothing to copy", "No log lines are visible with the current filter."); return; }
        try
        {
            System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, Rows.Select(r => r.RawLine)));
            _hub.Notify.Success($"Copied {Rows.Count:N0} log line{(Rows.Count == 1 ? "" : "s")}", "The visible (filtered) lines are on the clipboard.");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            _hub.Notify.Error("Could not copy the log lines", ex.Message);
        }
    }

    [RelayCommand]
    private void SaveAs()
    {
        if (Rows.Count == 0) { _hub.Notify.Info("Nothing to save", "No log lines are visible with the current filter."); return; }
        var suggested = SelectedFile?.Name ?? $"sessionctrl-{DateTime.Now:yyyyMMdd}.log";
        var path = FilePicker.Save("Save application log", "Log files (*.log)|*.log|Text files (*.txt)|*.txt", suggested);
        if (path == null) return;
        try
        {
            File.WriteAllLines(path, Rows.Select(r => r.RawLine), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _hub.Notify.Success("Application log saved", $"{Rows.Count:N0} visible line{(Rows.Count == 1 ? "" : "s")} written to {path}", "Open", () => OpenSaved(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hub.Notify.Error("Could not save the log", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExportSanitizedAsync()
    {
        if (Files.Count == 0)
        {
            _hub.Notify.Info("No log files to export", "No application logs have been written yet.");
            return;
        }
        var current = SelectedFile;
        var choices = Files.Select(f => new SelectableLogFile(f.Path, f.Name, LogFileItem.FormatSize(f.Size), string.Equals(f.Path, current?.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        var visibleLines = Rows.Select(r => r.RawLine).ToList();
        var dialog = new SanitizedLogExportDialog(choices, current?.Name ?? "current log", visibleLines);
        var request = await _hub.Dialogs.ShowAsync(dialog);
        if (request == null) return;
        var path = FilePicker.Save("Export sanitized logs", "Log files (*.log)|*.log|Text files (*.txt)|*.txt", $"sessionctrl-sanitized-{DateTime.Now:yyyyMMdd-HHmm}.log");
        if (path == null) return;
        try
        {
            var result = await Task.Run(() => BuildSanitizedExport(request));
            if (!result.Ok)
            {
                _hub.Notify.Warning("Nothing exported", result.Summary);
                return;
            }
            await File.WriteAllTextAsync(path, result.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _hub.Log.Info("logs", $"Exported sanitized log to {path}: {result.Summary}");
            _hub.Notify.Success("Sanitized logs exported", $"{result.Summary} Saved to {path}", "Open", () => OpenSaved(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hub.Notify.Error("Could not export sanitized logs", ex.Message);
        }
    }

    private (bool Ok, string Text, string Summary) BuildSanitizedExport(SanitizedLogExportRequest request)
    {
        var options = new LogSanitizationOptions
        {
            IpAddresses = request.IpAddresses,
            HostNames = request.HostNames,
            UserNames = request.UserNames,
            Names = request.Names,
            PathsAndUrls = request.PathsAndUrls,
            MacAddresses = request.MacAddresses,
            CustomTerms = request.CustomTerms,
        };
        var result = SanitizedLogExporter.Build(new SanitizedLogExportInput(
            request.Files, request.VisibleOnly, SelectedFile?.Name ?? "current log", request.VisibleLines, options, BuildKnownTerms()));
        return (result.Ok, result.Text, result.Summary);
    }

    /// <summary>Known local and saved values that should not leak into a sanitized export even if they look like ordinary words.</summary>
    private KnownLogTerms BuildKnownTerms()
    {
        var hosts = new List<string>();
        var users = new List<string>();
        var domains = new List<string>();
        var names = new List<string>();
        void AddHost(string? value)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0) return;
            if (IPAddress.TryParse(text.Trim('[', ']'), out _)) return; // IP addresses are handled by the IP option.
            hosts.Add(text);
        }
        void AddAccount(string? value)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0) return;
            var slash = text.IndexOf('\\');
            if (slash > 0)
            {
                domains.Add(text[..slash].Trim());
                users.Add(text[(slash + 1)..].Trim());
                return;
            }
            var at = text.IndexOf('@');
            if (at > 0)
            {
                users.Add(text[..at].Trim());
                domains.Add(text[(at + 1)..].Trim());
            }
            users.Add(text);
        }
        AddHost(Environment.MachineName);
        AddHost(Dns.GetHostName());
        users.Add(Environment.UserName);
        domains.Add(Environment.UserDomainName);
        foreach (var session in _hub.Store.Sessions)
        {
            names.Add(session.Name);
            AddHost(session.Host);
            var resolved = _hub.Settings.Resolve(session);
            AddHost(resolved.GatewayHost);
            AddAccount(resolved.Username);
            if (!string.IsNullOrWhiteSpace(resolved.Domain)) domains.Add(resolved.Domain.Trim());
        }
        foreach (var folder in _hub.Store.Folders) names.Add(folder.Name);
        foreach (var credential in _hub.Store.Credentials)
        {
            names.Add(credential.Name);
            if (!string.IsNullOrWhiteSpace(credential.Domain)) domains.Add(credential.Domain.Trim());
            AddAccount(string.IsNullOrWhiteSpace(credential.Domain) || (credential.Username?.Contains('\\') == true) || (credential.Username?.Contains('@') == true)
                ? credential.Username
                : credential.Domain + "\\" + credential.Username);
        }
        foreach (var known in _hub.Store.KnownHosts) AddHost(known.Host);
        return new KnownLogTerms { HostNames = hosts, UserNames = users, Domains = domains, Names = names };
    }

    private static void OpenSaved(string path)
    {
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
    }

    public override Task<bool> CloseAsync()
    {
        _closed = true;
        _loadGeneration++;
        _hub.Log.LineWritten -= OnLineWritten;
        return Task.FromResult(true);
    }
}
