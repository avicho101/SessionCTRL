using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;

namespace SessionCTRL.App.ViewModels;

public sealed partial class SelectableLogFile : ObservableObject
{
    public SelectableLogFile(string path, string name, string sizeText, bool selected)
    {
        Path = path;
        Name = name;
        SizeText = sizeText;
        _isSelected = selected;
    }

    public string Path { get; }
    public string Name { get; }
    public string SizeText { get; }
    public string Label => $"{Name}  ({SizeText})";
    public string ToolTip => Path;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What the user chose in the sanitized log export dialog.</summary>
public sealed record SanitizedLogExportRequest(
    IReadOnlyList<string> Files,
    bool VisibleOnly,
    IReadOnlyList<string> VisibleLines,
    bool IpAddresses,
    bool HostNames,
    bool UserNames,
    bool Names,
    bool PathsAndUrls,
    bool MacAddresses,
    IReadOnlyList<string> CustomTerms);

/// <summary>Choose which logs and categories of sensitive data to hide when exporting a shareable log file.</summary>
public sealed partial class SanitizedLogExportDialog : DialogBase<SanitizedLogExportRequest>
{
    private readonly IReadOnlyList<string> _visibleLines;

    public SanitizedLogExportDialog(IEnumerable<SelectableLogFile> files, string visibleFileLabel, IReadOnlyList<string> visibleLines)
    {
        Title = "Export sanitized logs";
        Width = 620;
        Files = new ObservableCollection<SelectableLogFile>(files);
        _visibleLines = visibleLines;
        VisibleFileLabel = visibleFileLabel;
        CanVisibleOnly = visibleLines.Count > 0;
        _visibleOnly = false;
    }

    public ObservableCollection<SelectableLogFile> Files { get; }
    public string VisibleFileLabel { get; }
    public bool CanVisibleOnly { get; }
    public string Intro => "Exports a shareable copy of the selected application logs. Passwords and tokens are always removed; the options below also replace identifying values with numbered placeholders such as [IP-1], [HOST-2] or [USER-1].";
    public string VisibleHint => $"Only the {_visibleLines.Count:N0} line(s) currently visible in {VisibleFileLabel} (with the current text and level filters) will be exported.";

    [ObservableProperty] private bool _visibleOnly;
    [ObservableProperty] private bool _ipAddresses = true;
    [ObservableProperty] private bool _hostNames = true;
    [ObservableProperty] private bool _userNames = true;
    [ObservableProperty] private bool _names = true;
    [ObservableProperty] private bool _pathsAndUrls = true;
    [ObservableProperty] private bool _macAddresses = true;
    [ObservableProperty] private string _extraWords = "";
    [ObservableProperty] private string? _error;

    partial void OnVisibleOnlyChanged(bool value) => Error = null;

    [RelayCommand]
    private void SelectAll() { foreach (var file in Files) file.IsSelected = true; Error = null; }

    [RelayCommand]
    private void SelectNone() { foreach (var file in Files) file.IsSelected = false; Error = null; }

    [RelayCommand]
    private void Accept()
    {
        Error = null;
        var custom = ExtraWords.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!IpAddresses && !HostNames && !UserNames && !Names && !PathsAndUrls && !MacAddresses && custom.Count == 0)
        {
            Error = "Choose at least one type of sensitive data to hide, or enter words to hide.";
            return;
        }
        if (VisibleOnly)
        {
            if (_visibleLines.Count == 0) { Error = "There are no visible log lines to export with the current filters."; return; }
            Complete(new SanitizedLogExportRequest(Array.Empty<string>(), true, _visibleLines, IpAddresses, HostNames, UserNames, Names, PathsAndUrls, MacAddresses, custom));
            return;
        }
        var selected = Files.Where(f => f.IsSelected).Select(f => f.Path).ToList();
        if (selected.Count == 0) { Error = "Select at least one log file to export, or tick “Only export the currently visible lines”."; return; }
        Complete(new SanitizedLogExportRequest(selected, false, Array.Empty<string>(), IpAddresses, HostNames, UserNames, Names, PathsAndUrls, MacAddresses, custom));
    }
}
