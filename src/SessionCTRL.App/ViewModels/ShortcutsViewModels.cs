using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Text;
using SessionCTRL.App.Services;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Shortcuts;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

public sealed record ShortcutFilterOption(string Key, string Label);
public sealed record ShortcutKindOption(ShortcutKind Kind, string Label);
public sealed record ShortcutCategoryOption(string Key, string Label);

/// <summary>View model for one shortcut card in the Shortcuts grid.</summary>
public sealed partial class ShortcutCardViewModel : ObservableObject
{
    private Shortcut _model;

    public ShortcutCardViewModel(Shortcut model, Action<ShortcutCardViewModel> open, Action<ShortcutCardViewModel> openExternal, Action<ShortcutCardViewModel> edit,
        Action<ShortcutCardViewModel> toggleFavorite, Action<ShortcutCardViewModel> delete, Action<ShortcutCardViewModel> refresh)
    {
        _model = model;
        OpenCommand = new RelayCommand(() => open(this));
        OpenExternalCommand = new RelayCommand(() => openExternal(this));
        EditCommand = new RelayCommand(() => edit(this));
        ToggleFavoriteCommand = new RelayCommand(() => toggleFavorite(this));
        DeleteCommand = new RelayCommand(() => delete(this));
        RefreshPreviewCommand = new RelayCommand(() => refresh(this));
        Thumbnail = ToImage(model.ThumbnailPng);
        Icon = ToImage(model.IconPng);
    }

    public Shortcut Model => _model;
    public ShortcutKind Kind => _model.Kind;
    public string Name => _model.Name;
    public string Detail => Kind switch
    {
        ShortcutKind.Url => Uri.TryCreate(_model.Target, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) + (u.AbsolutePath.Trim('/').Length > 0 ? "/" + u.AbsolutePath.Trim('/') : "") : _model.Target,
        ShortcutKind.Command => _model.Target,
        _ => _model.Target,
    };
    public string Tooltip => Kind == ShortcutKind.Url
        ? $"{_model.Target}\nClick: open in SessionCTRL browser - right-click: open in default browser"
        : $"{_model.Target}\n{_model.Description}".Trim();
    public string KindLabel => Kind switch { ShortcutKind.Url => "Link", ShortcutKind.File => "File", ShortcutKind.Folder => "Folder", _ => "Command" };
    public string IconKey => Kind switch { ShortcutKind.Url => "Icon.Globe", ShortcutKind.File => "Icon.File", ShortcutKind.Folder => "Icon.Folder", _ => "Icon.PowerShell" };
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : char.ToUpperInvariant(Name.Trim()[0]).ToString();
    public bool IsUrl => Kind == ShortcutKind.Url;
    public bool IsFavorite => _model.IsFavorite;
    public bool HasThumbnail => Thumbnail != null;
    public bool HasIcon => Icon != null;
    public bool HasDescription => !string.IsNullOrWhiteSpace(_model.Description);
    public string Description => _model.Description ?? "";
    public string CategoryLabel => _model.Category ?? "";
    public bool HasCategory => !string.IsNullOrWhiteSpace(_model.Category);
    public bool IsCapturing { get; set; }

    [ObservableProperty] private ImageSource? _thumbnail;
    [ObservableProperty] private ImageSource? _icon;

    public RelayCommand OpenCommand { get; }
    /// <summary>Opens this URL in the default external browser (OpenCommand opens URLs in SessionCTRL's built-in browser).</summary>
    public RelayCommand OpenExternalCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand ToggleFavoriteCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand RefreshPreviewCommand { get; }

    public void Update(Shortcut model)
    {
        _model = model;
        Thumbnail = ToImage(model.ThumbnailPng);
        Icon = ToImage(model.IconPng);
        OnPropertyChanged(string.Empty);
    }

    partial void OnThumbnailChanged(ImageSource? value) => OnPropertyChanged(nameof(HasThumbnail));
    partial void OnIconChanged(ImageSource? value) => OnPropertyChanged(nameof(HasIcon));

    private static ImageSource? ToImage(byte[]? png)
    {
        if (png is not { Length: > 0 }) return null;
        try
        {
            using var ms = new MemoryStream(png);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>
/// Links and Shortcuts manager: URL, file, folder and command cards with categories and screenshot previews.
/// Links dragged from a browser's address bar (or .url shortcuts) can be dropped anywhere on the page to add them.
/// </summary>
public sealed partial class ShortcutsViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly List<ShortcutCardViewModel> _all = new();
    private bool _suppressReload;

    public ShortcutsViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "Links and Shortcuts";
        Filters = new[] { new ShortcutFilterOption("all", "All"), new ShortcutFilterOption("url", "Links"), new ShortcutFilterOption("file", "Files"), new ShortcutFilterOption("folder", "Folders"), new ShortcutFilterOption("command", "Commands") };
        KindOptions = new[] { new ShortcutKindOption(ShortcutKind.Url, "Link (URL)"), new ShortcutKindOption(ShortcutKind.File, "File"), new ShortcutKindOption(ShortcutKind.Folder, "Folder"), new ShortcutKindOption(ShortcutKind.Command, "PowerShell command") };
        _selectedFilter = Filters[0];
        _editKind = KindOptions[0];
        CategoryFilters.Add(new ShortcutCategoryOption("", "All categories"));
        _selectedCategoryFilter = CategoryFilters[0];
        hub.Store.Changed += (_, e) => { if (e.Kind == DataKind.Shortcuts && !_suppressReload) Hub.OnUi(Reload); };
        Reload();
    }

    public override string IconKey => "Icon.Bookmark";
    public ObservableCollection<ShortcutCardViewModel> Cards { get; } = new();
    public ObservableCollection<string> Categories { get; } = new();
    public ObservableCollection<ShortcutCategoryOption> CategoryFilters { get; } = new();
    public IReadOnlyList<ShortcutFilterOption> Filters { get; }
    public IReadOnlyList<ShortcutKindOption> KindOptions { get; }
    private bool _buildingCategories;
    public int TotalCount => _all.Count;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private ShortcutFilterOption _selectedFilter;
    [ObservableProperty] private bool _isDragOver;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private Guid? _editingId;
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editTarget = "";
    [ObservableProperty] private string _editDescription = "";
    [ObservableProperty] private string _editCategory = "";
    [ObservableProperty] private ShortcutKindOption _editKind;
    [ObservableProperty] private ShortcutCategoryOption _selectedCategoryFilter;
    [ObservableProperty] private string? _editError;

    public Hub Hub => _hub;

    public bool IsEmpty => Cards.Count == 0;
    public bool HasAny => _all.Count > 0;
    public string CountLabel => _all.Count == 1 ? "1 shortcut" : $"{_all.Count} shortcuts";
    public string EmptyTitle => HasAny ? "No matching links or shortcuts" : "Your Links and Shortcuts deck is empty";
    public string EmptyMessage => HasAny
        ? "Try a different search, category or type filter."
        : "Drag a link from your browser's address bar (or a .url shortcut) and drop it anywhere on this page, or add a link, file, folder or PowerShell command.";
    public bool IsUrlEditing => EditKind?.Kind == ShortcutKind.Url;
    public string EditorTitle => EditingId == null ? "New shortcut" : "Edit shortcut";
    public string TargetLabel => EditKind?.Kind switch { ShortcutKind.Url => "URL", ShortcutKind.File => "File path", ShortcutKind.Folder => "Folder path", _ => "PowerShell command" };
    public string TargetPlaceholder => EditKind?.Kind switch { ShortcutKind.Url => "https://example.com", ShortcutKind.File => @"C:\Users\you\file.pdf", ShortcutKind.Folder => @"C:\Users\you\Projects", _ => "Get-Process | Sort-Object CPU -Descending | Select-Object -First 10" };
    public bool CanBrowse => EditKind?.Kind is ShortcutKind.File or ShortcutKind.Folder;

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnSelectedFilterChanged(ShortcutFilterOption value) { if (value != null) ApplyFilter(); }
    partial void OnSelectedCategoryFilterChanged(ShortcutCategoryOption value) { if (value != null && !_buildingCategories) ApplyFilter(); }
    partial void OnEditKindChanged(ShortcutKindOption value)
    {
        OnPropertyChanged(nameof(IsUrlEditing)); OnPropertyChanged(nameof(TargetLabel)); OnPropertyChanged(nameof(TargetPlaceholder)); OnPropertyChanged(nameof(CanBrowse));
    }

    private void Reload()
    {
        _all.Clear();
        foreach (var s in _hub.Store.Shortcuts)
            _all.Add(new ShortcutCardViewModel(s, Open, OpenExternal, Edit, ToggleFavorite, Delete, RefreshPreview));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(HasAny));
        RebuildCategoryOptions();
        ApplyFilter();
    }

    private void RebuildCategoryOptions()
    {
        var currentKey = SelectedCategoryFilter?.Key ?? "";
        var cats = _hub.Store.Shortcuts
            .Select(s => s.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (!Categories.SequenceEqual(cats, StringComparer.OrdinalIgnoreCase))
        {
            Categories.Clear();
            foreach (var c in cats) Categories.Add(c);
        }
        _buildingCategories = true;
        try
        {
            CategoryFilters.Clear();
            CategoryFilters.Add(new ShortcutCategoryOption("", "All categories"));
            foreach (var c in cats) CategoryFilters.Add(new ShortcutCategoryOption(c, c));
            if (_all.Any(s => string.IsNullOrWhiteSpace(s.Model.Category)))
                CategoryFilters.Add(new ShortcutCategoryOption("__none__", "Uncategorized"));
            SelectedCategoryFilter = CategoryFilters.FirstOrDefault(o => string.Equals(o.Key, currentKey, StringComparison.OrdinalIgnoreCase)) ?? CategoryFilters[0];
        }
        finally { _buildingCategories = false; }
    }

    private string? CurrentCategory()
    {
        var key = SelectedCategoryFilter?.Key ?? "";
        return key.Length > 0 && key != "__none__" ? ShortcutRules.NormalizeCategory(key) : null;
    }

    private void ApplyFilter()
    {
        var key = SelectedFilter?.Key ?? "all";
        var categoryKey = SelectedCategoryFilter?.Key ?? "";
        Cards.Clear();
        foreach (var c in _all)
        {
            if (key != "all" && c.Kind.ToString().ToLowerInvariant() != key) continue;
            if (categoryKey == "__none__")
            {
                if (!string.IsNullOrWhiteSpace(c.Model.Category)) continue;
            }
            else if (categoryKey.Length > 0 && !string.Equals(c.Model.Category ?? "", categoryKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(Search) && Fuzzy(Search, c)) continue;
            Cards.Add(c);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private static bool Fuzzy(string search, ShortcutCardViewModel c)
    {
        var s = c.Model;
        if (s.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)) return false;
        if (s.Target.Contains(search, StringComparison.OrdinalIgnoreCase)) return false;
        if ((s.Description ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase)) return false;
        if ((s.Category ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase)) return false;
        return Core.Search.FuzzyMatcher.BestScore(search, (s.Name, 3), (s.Target, 1), (s.Description ?? "", 1), (s.Category ?? "", 2)) <= 0;
    }

    // ------------------------------------------------------------- drag and drop / adding

    /// <summary>Adds a dropped or pasted link. Duplicate URLs are not created twice.</summary>
    public ShortcutCardViewModel? AddUrl(string url, string? title = null, string? category = null)
    {
        if (!ShortcutRules.TryNormalizeUrl(url, out var uri)) return null;
        var canonical = uri.ToString();
        var existing = _hub.Store.Shortcuts.FirstOrDefault(s => s.Kind == ShortcutKind.Url && SameUrl(s.Target, canonical));
        if (existing != null)
        {
            _hub.Notify.Info("Already in Links and Shortcuts", $"“{existing.Name}” already points to {uri.Host}.");
            SelectedFilter = Filters[0];
            Search = "";
            return _all.FirstOrDefault(c => c.Model.Id == existing.Id);
        }
        var auto = string.IsNullOrWhiteSpace(title);
        var s = new Shortcut
        {
            Name = auto ? ShortcutRules.DefaultNameForUrl(uri) : title!.Trim(),
            Target = canonical,
            Kind = ShortcutKind.Url,
            Category = ShortcutRules.NormalizeCategory(category) ?? CurrentCategory(),
            NameIsAuto = true,
            SortOrder = NextSortOrder(),
        };
        SaveInternal(s);
        if (auto) _hub.Notify.Success("Shortcut added", $"Capturing a preview of {uri.Host}…");
        else _hub.Notify.Success("Shortcut added", s.Name);
        _ = CapturePreviewAsync(s.Id, notifyOnFailure: false);
        return _all.FirstOrDefault(c => c.Model.Id == s.Id);
    }

    /// <summary>Adds dropped files/folders (and URLs if paths contained links).</summary>
    public int AddDroppedPaths(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var cand in ShortcutRules.FromPaths(paths))
        {
            if (cand.Kind == ShortcutKind.Url) { if (AddUrl(cand.Target, cand.Name) != null) added++; continue; }
            var s = new Shortcut
            {
                Name = cand.Name ?? ShortcutRules.DefaultNameForPath(cand.Target),
                Target = cand.Target,
                Kind = cand.Kind,
                Category = CurrentCategory(),
                SortOrder = NextSortOrder(),
            };
            SaveInternal(s);
            added++;
        }
        if (added > 0) _hub.Notify.Success(added == 1 ? "Shortcut added" : $"{added} shortcuts added");
        return added;
    }

    public void AddFromDropCandidates(IEnumerable<ShortcutDropCandidate> candidates)
    {
        foreach (var cand in candidates)
        {
            if (cand.Kind == ShortcutKind.Url) AddUrl(cand.Target, cand.Name);
            else AddDroppedPaths(new[] { cand.Target });
        }
    }

    private static bool SameUrl(string a, string b)
    {
        static string Norm(string s) => s.Trim().TrimEnd('/').ToLowerInvariant();
        return Norm(a) == Norm(b) || (ShortcutRules.TryNormalizeUrl(a, out var ua) && ShortcutRules.TryNormalizeUrl(b, out var ub)
            && string.Equals(ua.GetLeftPart(UriPartial.Path).TrimEnd('/'), ub.GetLeftPart(UriPartial.Path).TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && ua.Query == ub.Query);
    }

    private int NextSortOrder() => _hub.Store.Shortcuts.Count == 0 ? 0 : _hub.Store.Shortcuts.Max(s => s.SortOrder) + 1;

    private void SaveInternal(Shortcut s)
    {
        _suppressReload = true;
        try { _hub.Store.SaveShortcut(s); }
        finally { _suppressReload = false; }
        Reload();
    }

    // ------------------------------------------------------------- export / import (portable to another PC)

    /// <summary>Exports every link and shortcut (with categories, favorites, descriptions and card images) to a JSON file.</summary>
    [RelayCommand]
    private async Task ExportAllAsync()
    {
        var count = _hub.Store.Shortcuts.Count;
        if (count == 0)
        {
            _hub.Notify.Info("Nothing to export", "Add links or shortcuts first, then export them for another PC.");
            return;
        }
        var suggested = $"SessionCTRL-links-and-shortcuts-{DateTime.Now:yyyyMMdd}.json";
        var path = FilePicker.Save("Export links and shortcuts", "SessionCTRL Links and Shortcuts (*.json)|*.json|All files (*.*)|*.*", suggested);
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var text = _hub.ImportExport.ExportShortcuts();
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
            _hub.Log.Info("shortcuts", $"Exported {count} links and shortcuts to {path}");
            _hub.Notify.Success("Links and shortcuts exported",
                $"{CountLabel} saved to {Path.GetFileName(path)}. Copy the file to another PC and use Import… in Links and Shortcuts there.",
                "Open folder", () => OpenInExplorer(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            _hub.Notify.Error("Export failed", ex.Message);
        }
    }

    /// <summary>Imports links and shortcuts from an export file (or a SessionCTRL JSON export that contains them).</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        var files = FilePicker.Open("Import links and shortcuts", "SessionCTRL Links and Shortcuts (*.json)|*.json|All files (*.*)|*.*", multi: false);
        if (files.Length == 0) return;
        try
        {
            var info = new FileInfo(files[0]);
            if (!info.Exists) return;
            if (info.Length > ShortcutExportFormat.MaxImportBytes)
            {
                _hub.Notify.Error("File too large", $"{info.Name} is larger than {ShortcutExportFormat.MaxImportBytes / 1024 / 1024} MB.");
                return;
            }
            var text = await File.ReadAllTextAsync(files[0]);
            var doc = ShortcutExportFormat.Deserialize(text);
            var report = _hub.ImportExport.ImportShortcuts(doc);
            _hub.Log.Info("shortcuts", $"Imported links and shortcuts from {files[0]}: {report.ShortcutSummary}");
            if (report.Warnings.Count > 0)
            {
                await _hub.Dialogs.ShowAsync(new ConfirmDialog
                {
                    Title = report.Shortcuts > 0 ? "Links and shortcuts imported with warnings" : "Nothing was imported",
                    Message = report.ShortcutSummary,
                    Items = report.Warnings.Take(30).ToList(),
                    PrimaryText = "OK",
                    CancelText = "Close",
                });
            }
            else if (report.Shortcuts > 0) _hub.Notify.Success("Links and shortcuts imported", report.ShortcutSummary);
            else _hub.Notify.Info("Nothing new to import", report.ShortcutSummary);
            // Show the whole deck so the imported cards are visible.
            SelectedFilter = Filters[0];
            SelectedCategoryFilter = CategoryFilters.FirstOrDefault() ?? SelectedCategoryFilter;
            Search = "";
        }
        catch (ExportFormatException ex) { _hub.Notify.Error("Import failed", ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            _hub.Notify.Error("Import failed", ex.Message);
        }
    }

    private static void OpenInExplorer(string filePath)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    // ------------------------------------------------------------- commands

    [RelayCommand]
    private void New()
    {
        EditingId = null;
        EditName = "";
        EditTarget = "";
        EditDescription = "";
        EditCategory = CurrentCategory() ?? "";
        EditKind = KindOptions[0];
        EditError = null;
        IsEditing = true;
        OnPropertyChanged(nameof(EditorTitle));
    }

    private void Edit(ShortcutCardViewModel card)
    {
        var s = _hub.Store.GetShortcut(card.Model.Id) ?? card.Model;
        EditingId = s.Id;
        EditName = s.Name;
        EditTarget = s.Target;
        EditDescription = s.Description ?? "";
        EditCategory = s.Category ?? "";
        EditKind = KindOptions.FirstOrDefault(k => k.Kind == s.Kind) ?? KindOptions[0];
        EditError = null;
        IsEditing = true;
        OnPropertyChanged(nameof(EditorTitle));
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        EditError = null;
    }

    [RelayCommand]
    private void Save()
    {
        var kind = EditKind?.Kind ?? ShortcutKind.Url;
        var error = ShortcutRules.Validate(kind, EditName, EditTarget, EditCategory);
        if (error != null) { EditError = error; return; }
        var name = EditName.Trim();
        var target = EditTarget.Trim();
        if (kind == ShortcutKind.Url && ShortcutRules.TryNormalizeUrl(target, out var uri)) target = uri.ToString();
        if (kind == ShortcutKind.Url)
        {
            var dup = _hub.Store.Shortcuts.FirstOrDefault(s => s.Kind == ShortcutKind.Url && s.Id != EditingId && SameUrl(s.Target, target));
            if (dup != null) { EditError = $"“{dup.Name}” already uses this URL."; return; }
        }
        var existing = EditingId is { } id ? _hub.Store.GetShortcut(id) : null;
        var isNew = existing == null;
        var s = existing ?? new Shortcut();
        var targetChanged = s.Kind != kind || !string.Equals(s.Target, target, StringComparison.OrdinalIgnoreCase);
        s.Name = name;
        s.Target = target;
        s.Kind = kind;
        s.Description = string.IsNullOrWhiteSpace(EditDescription) ? null : EditDescription.Trim();
        s.Category = ShortcutRules.NormalizeCategory(EditCategory);
        s.NameIsAuto = false;
        if (targetChanged) { s.IconPng = null; s.ThumbnailPng = null; }
        if (isNew) s.SortOrder = NextSortOrder();
        SaveInternal(s);
        IsEditing = false;
        EditError = null;
        _hub.Notify.Success(isNew ? "Shortcut added" : "Shortcut saved", s.Name);
        if (kind == ShortcutKind.Url && isNew) _ = CapturePreviewAsync(s.Id, notifyOnFailure: false);
        else if (kind == ShortcutKind.Url && targetChanged) _ = CapturePreviewAsync(s.Id, notifyOnFailure: false);
    }

    [RelayCommand]
    private void BrowseTarget()
    {
        var kind = EditKind?.Kind ?? ShortcutKind.Url;
        if (kind == ShortcutKind.File)
        {
            var f = FilePicker.Open("Choose a file for the shortcut", "All files (*.*)|*.*", initialDir: SafeDir(EditTarget));
            if (f.Length > 0) { EditTarget = f[0]; if (string.IsNullOrWhiteSpace(EditName)) EditName = ShortcutRules.DefaultNameForPath(f[0]); }
        }
        else if (kind == ShortcutKind.Folder)
        {
            var folder = FilePicker.Folder("Choose a folder for the shortcut", SafeDir(EditTarget));
            if (folder != null) { EditTarget = folder; if (string.IsNullOrWhiteSpace(EditName)) EditName = ShortcutRules.DefaultNameForPath(folder); }
        }
    }

    private static string? SafeDir(string? target)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target)) return target;
            if (!string.IsNullOrWhiteSpace(target) && File.Exists(target)) return Path.GetDirectoryName(target);
        }
        catch (ArgumentException) { }
        return null;
    }

    [RelayCommand]
    private void PasteLink()
    {
        string text;
        try { text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : ""; }
        catch (System.Runtime.InteropServices.COMException) { return; }
        if (ShortcutRules.ParseUrlDrop(text) is { } cand) AddUrl(cand.Target, cand.Name);
        else _hub.Notify.Warning("No link on the clipboard", "Copy a URL first, then try again.");
    }

    /// <summary>Default action: URL cards open in SessionCTRL's built-in browser; files/folders/commands open as usual.</summary>
    private void Open(ShortcutCardViewModel card)
    {
        var s = _hub.Store.GetShortcut(card.Model.Id) ?? card.Model;
        switch (s.Kind)
        {
            case ShortcutKind.Url:
                if (!ShortcutRules.TryNormalizeUrl(s.Target, out var uri))
                {
                    _hub.Notify.Warning("This shortcut has no valid web address", s.Target);
                    return;
                }
                _main.OpenBrowserTab(uri.ToString());
                break;
            case ShortcutKind.File:
            case ShortcutKind.Folder:
                if (Directory.Exists(s.Target) || File.Exists(s.Target)) OpenTarget(s.Target, s.Name);
                else _hub.Notify.Warning("Shortcut target not found", s.Target);
                break;
            case ShortcutKind.Command:
                _main.OpenPowerShell(s.Target);
                break;
        }
        _hub.Store.MarkShortcutOpened(s.Id);
    }

    /// <summary>Secondary action for URL cards: opens the link in the user's default external browser.</summary>
    private void OpenExternal(ShortcutCardViewModel card)
    {
        var s = _hub.Store.GetShortcut(card.Model.Id) ?? card.Model;
        if (s.Kind != ShortcutKind.Url) return;
        if (!ShortcutRules.TryNormalizeUrl(s.Target, out var uri))
        {
            _hub.Notify.Warning("This shortcut has no valid web address", s.Target);
            return;
        }
        OpenTarget(uri.ToString(), s.Name);
        _hub.Store.MarkShortcutOpened(s.Id);
    }

    private void OpenTarget(string target, string name)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            _hub.Notify.Error($"Could not open “{name}”", ex.Message);
        }
    }

    private void ToggleFavorite(ShortcutCardViewModel card)
    {
        var s = _hub.Store.GetShortcut(card.Model.Id);
        if (s == null) return;
        s.IsFavorite = !s.IsFavorite;
        SaveInternal(s);
    }

    private void Delete(ShortcutCardViewModel card)
    {
        _hub.Fire(async () =>
        {
            var s = _hub.Store.GetShortcut(card.Model.Id) ?? card.Model;
            if (!await _hub.Dialogs.ConfirmAsync("Delete shortcut?", $"“{s.Name}” will be removed from Links and Shortcuts.", "Delete", danger: true)) return;
            SaveDelete(s.Id);
        });
    }

    private void SaveDelete(Guid id)
    {
        _suppressReload = true;
        try { _hub.Store.DeleteShortcut(id); }
        finally { _suppressReload = false; }
        Reload();
    }

    private void RefreshPreview(ShortcutCardViewModel card)
    {
        var s = _hub.Store.GetShortcut(card.Model.Id) ?? card.Model;
        if (s.Kind != ShortcutKind.Url) { _hub.Notify.Info("No preview for this shortcut", "Screenshots are captured for links."); return; }
        card.IsCapturing = true;
        _ = CapturePreviewAsync(s.Id, notifyOnFailure: true);
    }

    private async Task CapturePreviewAsync(Guid id, bool notifyOnFailure)
    {
        var s = _hub.Store.GetShortcut(id);
        if (s is not { Kind: ShortcutKind.Url } || !Hub.Ui.CheckAccess()) return;
        var result = await _hub.LinkPreview.CaptureAsync(s.Target);
        if (result == null)
        {
            if (notifyOnFailure) _hub.Notify.Warning("Could not capture a preview", "The page did not load. Check your connection and try again.");
            return;
        }
        var latest = _hub.Store.GetShortcut(id);
        if (latest == null) return;
        if (latest.NameIsAuto && !string.IsNullOrWhiteSpace(result.Title)) latest.Name = result.Title;
        if (result.IconPng != null) latest.IconPng = result.IconPng;
        if (result.ThumbnailPng != null) latest.ThumbnailPng = result.ThumbnailPng;
        SaveInternal(latest);
        var card = _all.FirstOrDefault(c => c.Model.Id == id);
        if (card != null) card.IsCapturing = false;
        if (notifyOnFailure) _hub.Notify.Success("Preview updated", latest.Name);
    }

    public override void Focus() { }
}
