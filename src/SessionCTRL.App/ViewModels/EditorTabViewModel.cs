using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Editor;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Sync;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

public sealed record EditorLanguageOption(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed record EditorDirectionOption(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Preferences of the editor workspace (persisted in the app data store, not in settings backups).</summary>
public sealed record EditorPreferences(bool Wrap, string Direction, int FontSize, string IndentMode, int IndentSize);

/// <summary>The native editor page behind <see cref="TextEditorViewModel"/> (implemented by the WebView2 EditorControl).</summary>
public interface IEditorSurface
{
    bool IsReady { get; }
    void CreateDocument(string id, string text, string language);
    void ActivateDocument(string id);
    void CloseDocument(string id);
    void SetDocumentText(string id, string text);
    void MarkSaved(string id, string text);
    void SetLanguage(string id, string language);
    void ApplyPreferences(EditorPreferences prefs);
    void FocusEditor();
    void Undo();
    void Redo();
    void OpenSearch();
    void OpenGoTo();
    Task<string?> GetTextAsync(string docId);
}

/// <summary>One open file in the Text editor workspace tab: local, remote (SFTP/SCP) or unsaved.</summary>
public sealed partial class EditorDocumentViewModel : ObservableObject
{
    public EditorDocumentViewModel(string id, string title)
    {
        Id = id;
        _title = title;
    }

    public override string ToString() => Title;

    public string Id { get; }

    [ObservableProperty] private string _title;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReload))]
    [NotifyPropertyChangedFor(nameof(IsLocal))]
    [NotifyPropertyChangedFor(nameof(IsUntitled))]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private string? _filePath;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReload))]
    [NotifyPropertyChangedFor(nameof(IsLocal))]
    [NotifyPropertyChangedFor(nameof(IsUntitled))]
    [NotifyPropertyChangedFor(nameof(IsRemoteFile))]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private bool _isRemote;
    [ObservableProperty] private Guid _remoteSessionId;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private string? _remoteSessionName;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    private string? _remotePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanguageLabel))]
    private string _languageId = EditorLanguages.PlainText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EncodingLabel))]
    private EditorTextEncoding _encoding = EditorTextEncoding.Utf8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineEndingLabel))]
    private EditorLineEnding _lineEnding = EditorLineEnding.CrLf;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineEndingLabel))]
    private bool _mixedLineEndings;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isDirty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isReadOnly;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _hasExternalChange;
    [ObservableProperty] private int _line = 1;
    [ObservableProperty] private int _column = 1;
    [ObservableProperty] private int _lineCount = 1;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionLabel))]
    private int _selectedChars;

    public string LanguageLabel => EditorLanguages.LabelFor(LanguageId);
    public bool CanReload => IsRemote || !string.IsNullOrEmpty(FilePath);
    public string EncodingLabel => EditorFileService.EncodingLabel(Encoding);
    public string LineEndingLabel => EditorFileService.LineEndingLabel(LineEnding) + (MixedLineEndings ? " · mixed" : "");
    public bool CanSave => IsDirty && !IsReadOnly;
    public bool IsLocal => !IsRemote && !string.IsNullOrEmpty(FilePath);
    public bool IsUntitled => !IsRemote && string.IsNullOrEmpty(FilePath);
    public bool IsRemoteFile => IsRemote;
    public string LocationText => IsRemote ? $"{RemoteSessionName}:{RemotePath}" : (string.IsNullOrEmpty(FilePath) ? "Not saved yet" : FilePath!);
    public string SelectionLabel => SelectedChars > 0 ? $" ({SelectedChars} selected)" : "";

    /// <summary>Text of the document as last read from disk/server or pushed to the editor page (used to re-sync the WebView).</summary>
    internal string InitialText { get; set; } = "";
    /// <summary>On-disk content stamp recorded when the document was loaded or saved (local files).</summary>
    internal EditorFileStamp? LocalStamp { get; set; }
    /// <summary>SHA-256 of the remote bytes recorded when loaded or saved (remote files).</summary>
    internal string? RemoteSha256 { get; set; }
}

/// <summary>
/// The built-in Text editor workspace tab: a CodeMirror 6 page in WebView2 (bundled locally; no network) hosted
/// inside one SessionCTRL tab with multiple document tabs. Handles local files (encoding/line endings preserved,
/// binary/large-file guards, atomic saves, external-change checks) and remote SFTP/SCP text files (atomic save with
/// a .bak backup and overwrite confirmation when the server copy changed). Rich features live in the page:
/// syntax highlighting, search/replace (regex), go-to-line, folding, multi-cursor, word wrap, zoom and per-line
/// Hebrew/RTL direction.
/// </summary>
public sealed partial class TextEditorViewModel : TabViewModel, IDisposable
{
    private const string PrefsStateKey = "editor.preferences";
    public const string OpenFilter = "Text and code files|*.txt;*.md;*.markdown;*.json;*.jsonc;*.xml;*.xaml;*.yaml;*.yml;*.ini;*.cfg;*.conf;*.properties;*.env;*.toml;*.ps1;*.psm1;*.sh;*.bash;*.zsh;*.bat;*.cmd;*.py;*.js;*.mjs;*.ts;*.tsx;*.jsx;*.html;*.htm;*.css;*.scss;*.sql;*.cs;*.c;*.h;*.cpp;*.hpp;*.java;*.php;*.rs;*.go;*.rb;*.lua;*.pl;*.swift;*.config;*.log;*.csv;*.tsv;*.dockerfile;Dockerfile;*.service|All files (*.*)|*.*";
    public const string SaveFilter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
    public const int MinFontSize = 8;
    public const int MaxFontSize = 40;

    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private readonly Dictionary<string, EditorDocumentViewModel> _byId = new();
    private bool _loadingPrefs;
    private bool _disposed;

    public TextEditorViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Languages = new ObservableCollection<EditorLanguageOption>(EditorLanguages.All.Select(l => new EditorLanguageOption(l.Id, l.Label)));
        LoadPreferences();
        Title = "Text editor";
        Subtitle = "No open files";
    }

    public override string IconKey => "Icon.Edit";
    public Hub Hub => _hub;

    public ObservableCollection<EditorDocumentViewModel> Documents { get; } = new();
    public ObservableCollection<EditorLanguageOption> Languages { get; }
    public IReadOnlyList<EditorDirectionOption> Directions { get; } = new[]
    {
        new EditorDirectionOption("auto", "Auto (per line)"),
        new EditorDirectionOption("ltr", "Left to right"),
        new EditorDirectionOption("rtl", "Right to left"),
    };

    public IEditorSurface? Surface { get; private set; }
    public event EventHandler? SelectedDocumentFocusRequested;

    [ObservableProperty] private EditorDocumentViewModel? _selectedDocument;
    [ObservableProperty] private bool _wrap;
    [ObservableProperty] private int _fontSize = 14;
    [ObservableProperty] private string _direction = "auto";
    [ObservableProperty] private bool _useTabs;
    [ObservableProperty] private int _indentSize = 4;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string _statusMessage = "";

    public bool HasDocuments => Documents.Count > 0;
    public bool HasSelection => SelectedDocument != null;
    public bool SelectedReadOnly => SelectedDocument?.IsReadOnly == true;
    public bool IsEmpty => Documents.Count == 0;
    public string FontSizeLabel => $"{FontSize}px";
    public string IndentLabel => UseTabs ? "Tabs" : $"Spaces: {IndentSize}";
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasExternalChange => SelectedDocument?.HasExternalChange == true;
    public string ExternalChangeText => SelectedDocument?.IsRemote == true
        ? "This file changed on the server since it was opened."
        : "This file changed on disk since it was opened.";
    public bool HasUnsavedChanges => Documents.Any(d => d.IsDirty);
    public IReadOnlyList<string> UnsavedTitles => Documents.Where(d => d.IsDirty).Select(d => d.Title).ToList();
    /// <summary>Local files to reopen when the workspace is restored after a restart.</summary>
    public IReadOnlyList<string> RestorePaths => Documents.Where(d => d.IsLocal).Select(d => d.FilePath!).ToList();

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        if (!string.IsNullOrEmpty(value)) StatusMessage = value;
    }

    partial void OnFontSizeChanged(int value) => OnPropertyChanged(nameof(FontSizeLabel));
    partial void OnUseTabsChanged(bool value) { OnPropertyChanged(nameof(IndentLabel)); if (!_loadingPrefs) ApplyPreferenceChange(); }
    partial void OnIndentSizeChanged(int value) { OnPropertyChanged(nameof(IndentLabel)); if (!_loadingPrefs) ApplyPreferenceChange(); }
    partial void OnWrapChanged(bool value) { if (!_loadingPrefs) ApplyPreferenceChange(); }
    partial void OnDirectionChanged(string value) { if (!_loadingPrefs) ApplyPreferenceChange(); }

    partial void OnSelectedDocumentChanged(EditorDocumentViewModel? oldValue, EditorDocumentViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.IsActive = false;
            oldValue.PropertyChanged -= OnSelectedDocumentPropertyChanged;
        }
        if (newValue != null)
        {
            newValue.IsActive = true;
            newValue.PropertyChanged += OnSelectedDocumentPropertyChanged;
            if (Surface is { IsReady: true }) Surface.ActivateDocument(newValue.Id);
            CheckExternalChange();
        }
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedReadOnly));
        OnPropertyChanged(nameof(HasExternalChange));
        OnPropertyChanged(nameof(ExternalChangeText));
        UpdateTitle();
    }

    private void OnSelectedDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var doc = SelectedDocument;
        if (doc == null) return;
        if (e.PropertyName == nameof(EditorDocumentViewModel.LanguageId))
        {
            Surface?.SetLanguage(doc.Id, doc.LanguageId);
            UpdateTitle();
        }
        else if (e.PropertyName is nameof(EditorDocumentViewModel.IsDirty) or nameof(EditorDocumentViewModel.Title)
                 or nameof(EditorDocumentViewModel.FilePath) or nameof(EditorDocumentViewModel.IsRemote)
                 or nameof(EditorDocumentViewModel.RemotePath) or nameof(EditorDocumentViewModel.RemoteSessionName))
        {
            UpdateTitle();
        }
        else if (e.PropertyName == nameof(EditorDocumentViewModel.IsReadOnly))
        {
            OnPropertyChanged(nameof(SelectedReadOnly));
        }
        else if (e.PropertyName == nameof(EditorDocumentViewModel.HasExternalChange))
        {
            OnPropertyChanged(nameof(HasExternalChange));
        }
        else if (e.PropertyName == nameof(EditorDocumentViewModel.SelectedChars))
        {
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private void UpdateTitle()
    {
        var doc = SelectedDocument;
        Title = doc == null ? "Text editor" : doc.Title + (doc.IsDirty ? " •" : "");
        Subtitle = doc == null ? "No open files" : doc.LocationText;
    }

    // ------------------------------------------------------------------ surface sync

    /// <summary>Called when the editor page is loaded or its script became ready: push preferences and all open files to it.</summary>
    public void AttachSurface(IEditorSurface surface)
    {
        Surface = surface;
        if (surface.IsReady) SyncToSurface();
    }

    public void DetachSurface() => Surface = null;

    /// <summary>Pushes preferences and every open document to a fresh editor page (first load or reloaded WebView).</summary>
    public void SyncToSurface()
    {
        if (Surface is not { IsReady: true } surface) return;
        surface.ApplyPreferences(Prefs());
        foreach (var doc in Documents) surface.CreateDocument(doc.Id, doc.InitialText, doc.LanguageId);
        if (SelectedDocument is { } selected) surface.ActivateDocument(selected.Id);
    }

    private EditorPreferences Prefs() => new(Wrap, Direction, FontSize, UseTabs ? "tabs" : "spaces", Math.Clamp(IndentSize, 1, 16));

    private void ApplyPreferenceChange()
    {
        Surface?.ApplyPreferences(Prefs());
        SavePreferences();
    }

    private void LoadPreferences()
    {
        _loadingPrefs = true;
        try
        {
            var json = _hub.Store.GetState(PrefsStateKey);
            if (!string.IsNullOrWhiteSpace(json) && JsonSerializer.Deserialize<StoredPrefs>(json) is { } p)
            {
                Wrap = p.Wrap;
                FontSize = Math.Clamp(p.FontSize <= 0 ? 14 : p.FontSize, MinFontSize, MaxFontSize);
                Direction = p.Direction is "ltr" or "rtl" ? p.Direction : "auto";
                UseTabs = p.IndentMode == "tabs";
                IndentSize = p.IndentSize is 2 or 4 or 8 ? p.IndentSize : 4;
            }
        }
        catch (JsonException) { /* corrupt preference blob: keep defaults */ }
        finally { _loadingPrefs = false; }
    }

    private void SavePreferences()
    {
        try
        {
            _hub.Store.SetState(PrefsStateKey, JsonSerializer.Serialize(new StoredPrefs
            {
                Wrap = Wrap, FontSize = FontSize, Direction = Direction, IndentMode = UseTabs ? "tabs" : "spaces", IndentSize = IndentSize,
            }));
        }
        catch (Exception ex) { _hub.Log.Warn("editor", "Could not save editor preferences: " + ex.Message); }
    }

    private sealed class StoredPrefs
    {
        public bool Wrap { get; set; }
        public int FontSize { get; set; } = 14;
        public string Direction { get; set; } = "auto";
        public string IndentMode { get; set; } = "spaces";
        public int IndentSize { get; set; } = 4;
    }

    // ------------------------------------------------------------------ documents: open/new

    public void NewDocument()
    {
        if (_disposed) return;
        var n = 1;
        string title;
        do { title = $"Untitled-{n++}"; } while (Documents.Any(d => d.Title == title && d.IsUntitled));
        var doc = new EditorDocumentViewModel(Guid.NewGuid().ToString("N"), title) { InitialText = "" };
        ErrorMessage = null;
        AddDocument(doc, activate: true);
        StatusMessage = "New file";
    }

    private void AddDocument(EditorDocumentViewModel doc, bool activate)
    {
        _byId[doc.Id] = doc;
        Documents.Add(doc);
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(IsEmpty));
        if (Surface is { IsReady: true } surface) surface.CreateDocument(doc.Id, doc.InitialText, doc.LanguageId);
        if (activate || SelectedDocument == null) SelectedDocument = doc;
        else if (ReferenceEquals(SelectedDocument, doc) && Surface is { IsReady: true } s) s.ActivateDocument(doc.Id);
        _main.SaveWorkspace();
    }

    /// <summary>Opens one or more local files in the editor workspace (refuses binary and too-large files safely).</summary>
    public async Task<bool> OpenLocalAsync(string path, bool activate = true)
    {
        if (_disposed) return false;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { ShowError("The file name is not valid: " + ex.Message); return false; }
        var existing = Documents.FirstOrDefault(d => d.IsLocal && string.Equals(d.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { if (activate) SelectedDocument = existing; return true; }

        ErrorMessage = null;
        var loaded = await Task.Run(() => EditorFileService.Load(full));
        if (_disposed) return false;
        if (!loaded.Success || loaded.Content == null) { ShowError(loaded.Error ?? "Could not open the file."); return false; }
        var content = loaded.Content;
        var doc = CreateLocalDocument(full, content);
        AddDocument(doc, activate);
        StatusMessage = $"Opened {doc.Title} · {doc.EncodingLabel} · {doc.LineEndingLabel}";
        return true;
    }

    private static EditorDocumentViewModel CreateLocalDocument(string full, EditorFileContent content)
    {
        var sample = content.Text.Length > 2048 ? content.Text[..2048] : content.Text;
        var language = EditorLanguages.Detect(full, sample);
        var doc = new EditorDocumentViewModel(Guid.NewGuid().ToString("N"), Path.GetFileName(full))
        {
            FilePath = full,
            LanguageId = language,
            Encoding = content.Encoding,
            LineEnding = content.LineEnding,
            MixedLineEndings = content.MixedLineEndings,
            IsReadOnly = content.IsReadOnly,
            InitialText = content.Text,
            LocalStamp = EditorFileService.TryStamp(full),
        };
        return doc;
    }

    /// <summary>Opens a remote text/config file in the editor workspace (reusing an existing document for the same file).</summary>
    public async Task<bool> OpenRemoteAsync(Session session, string remotePath)
    {
        if (_disposed) return false;
        var existing = Documents.FirstOrDefault(d => d.IsRemote && d.RemoteSessionId == session.Id && string.Equals(d.RemotePath, remotePath, StringComparison.Ordinal));
        if (existing != null) { SelectedDocument = existing; return true; }
        ErrorMessage = null;
        try
        {
            var (content, error) = await ReadRemoteAsync(session, remotePath);
            if (_disposed) return false;
            if (content == null) { ShowError(error ?? "Could not open the remote file."); return false; }
            var fileName = SafeNames.RemoteFileName(remotePath);
            if (string.IsNullOrEmpty(fileName)) fileName = remotePath;
            var sample = content.Text.Length > 2048 ? content.Text[..2048] : content.Text;
            var doc = new EditorDocumentViewModel(Guid.NewGuid().ToString("N"), fileName)
            {
                IsRemote = true,
                RemoteSessionId = session.Id,
                RemoteSessionName = session.Name,
                RemotePath = remotePath,
                LanguageId = EditorLanguages.Detect(fileName, sample),
                Encoding = content.Encoding,
                LineEnding = content.LineEnding,
                MixedLineEndings = content.MixedLineEndings,
                InitialText = content.Text,
                RemoteSha256 = content.Sha256,
            };
            AddDocument(doc, activate: true);
            StatusMessage = $"Opened {doc.LocationText} · {doc.EncodingLabel} · {doc.LineEndingLabel}";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError("Could not open the remote file: " + ex.Message);
            return false;
        }
    }

    private async Task<(EditorFileContent? Content, string? Error)> ReadRemoteAsync(Session session, string remotePath)
    {
        using var fs = await _hub.Files.OpenAsync(session, CancellationToken.None);
        var bytes = await RemoteFileOperations.ReadAllBytesAsync(fs, remotePath, TextFileInspector.MaxEditableBytes, CancellationToken.None);
        var decoded = EditorFileService.Decode(bytes, isReadOnly: false, maxBytes: TextFileInspector.MaxEditableBytes);
        return decoded.Success ? (decoded.Content, null) : (null, decoded.Error);
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        ErrorMessage = null;
        var files = FilePicker.Open("Open text file", OpenFilter, multi: true);
        foreach (var f in files) await OpenLocalAsync(f);
    }

    public Task OpenPathsAsync(IEnumerable<string> paths)
    {
        _hub.Fire(async () =>
        {
            foreach (var path in paths) await OpenLocalAsync(path);
        });
        return Task.CompletedTask;
    }

    /// <summary>Called when a restored workspace reopens local files of this tab.</summary>
    public void RestoreFiles(IEnumerable<string> paths)
    {
        var list = paths.Where(File.Exists).ToList();
        if (list.Count > 0) _ = OpenPathsAsync(list);
    }

    // ------------------------------------------------------------------ save

    [RelayCommand] private Task SaveFileAsync() => SaveActiveAsync();
    [RelayCommand] private Task SaveFileAsAsync() => SaveAsActiveAsync();
    [RelayCommand] private Task ReloadFileAsync() => ReloadActiveAsync();

    public Task SaveActiveAsync() => SaveDocumentAsync(SelectedDocument, saveAs: false);
    public Task SaveAsActiveAsync() => SaveDocumentAsync(SelectedDocument, saveAs: true);
    public async Task ReloadActiveAsync() => await ReloadDocumentAsync(SelectedDocument);

    public void SaveOrNotify() => _hub.Fire(SaveActiveAsync);

    private async Task<bool> SaveDocumentAsync(EditorDocumentViewModel? doc, bool saveAs, bool promptExternal = true)
    {
        if (doc == null || _disposed) return false;
        ErrorMessage = null;
        if (!saveAs && !doc.IsDirty) { StatusMessage = "No changes to save."; return true; }
        if (!saveAs && doc.IsReadOnly)
        {
            ShowError($"\"{doc.Title}\" is read-only. Use Save As to save a copy, or clear the Read-only attribute in File Explorer.");
            return false;
        }

        string? text;
        if (Surface is { IsReady: true } surface) text = await surface.GetTextAsync(doc.Id);
        else text = doc.IsDirty ? null : doc.InitialText;
        if (text == null) { ShowError("The editor is not ready yet, so the file was not saved. Try again in a moment."); return false; }

        if (doc.IsRemote && !saveAs) return await SaveRemoteAsync(doc, text);
        if (string.IsNullOrEmpty(doc.FilePath) || saveAs)
        {
            var suggested = SuggestedFileName(doc);
            var chosen = FilePicker.Save("Save as", SaveFilter, suggested);
            if (chosen == null) return false;
            return await SaveLocalAsync(doc, chosen, text);
        }

        if (promptExternal && doc.LocalStamp != null && EditorFileService.ChangedSince(doc.FilePath!, doc.LocalStamp))
        {
            var ok = await _hub.Dialogs.ConfirmAsync("File changed on disk",
                $"\"{doc.Title}\" was changed or removed on disk since you opened it. Overwrite it with your version?",
                "Overwrite", danger: true);
            if (!ok) { StatusMessage = "Save cancelled."; return false; }
        }
        return await SaveLocalAsync(doc, doc.FilePath!, text);
    }

    private static string SuggestedFileName(EditorDocumentViewModel doc)
    {
        if (!string.IsNullOrWhiteSpace(doc.Title) && doc.Title != "Text editor") return doc.IsRemote ? doc.Title : (doc.IsUntitled ? doc.Title + ".txt" : doc.Title);
        return "Untitled.txt";
    }

    private async Task<bool> SaveLocalAsync(EditorDocumentViewModel doc, string path, string text)
    {
        try
        {
            var bytes = EditorFileService.Serialize(text, doc.Encoding, doc.LineEnding);
            await Task.Run(() => EditorFileService.SaveAtomic(path, bytes));
            if (_disposed) return false;
            var wasRemote = doc.IsRemote;
            var wasUntitledOrRemote = doc.IsUntitled || wasRemote;
            if (wasRemote)
            {
                doc.IsRemote = false;
                doc.RemoteSessionId = Guid.Empty;
                doc.RemoteSessionName = null;
                doc.RemotePath = null;
                doc.RemoteSha256 = null;
            }
            doc.FilePath = path;
            doc.Title = Path.GetFileName(path);
            if (doc.LanguageId == EditorLanguages.PlainText)
                doc.LanguageId = EditorLanguages.Detect(path, text.Length > 2048 ? text[..2048] : text);
            doc.InitialText = text;
            doc.IsReadOnly = false;
            doc.HasExternalChange = false;
            doc.LocalStamp = EditorFileService.TryStamp(path);
            doc.IsDirty = false;
            Surface?.MarkSaved(doc.Id, text);
            ErrorMessage = null;
            StatusMessage = $"Saved {doc.Title} at {DateTime.Now:HH:mm:ss} · {doc.EncodingLabel} · {doc.LineEndingLabel}";
            if (wasUntitledOrRemote)
            {
                _hub.Notify.Success(wasRemote ? "Saved local copy" : "File saved", $"{doc.Title} — {EncodingText(doc)}");
                _main.SaveWorkspace();
            }
            return true;
        }
        catch (EditorFileException ex)
        {
            ShowError(ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("The file could not be saved: " + ex.Message);
            return false;
        }
    }

    private static string EncodingText(EditorDocumentViewModel doc) => $"{doc.EncodingLabel}, {doc.LineEndingLabel}";

    private async Task<bool> SaveRemoteAsync(EditorDocumentViewModel doc, string text)
    {
        var session = _hub.Store.GetSession(doc.RemoteSessionId);
        if (session == null || doc.RemoteSessionId == Guid.Empty)
        {
            ShowError("The saved session for this remote file no longer exists. Use Save As to keep a local copy, or reopen the file from a session.");
            return false;
        }
        try
        {
            using var fs = await _hub.Files.OpenAsync(session, CancellationToken.None);
            var current = await fs.StatAsync(doc.RemotePath!, CancellationToken.None);
            byte[]? previous = null;
            if (current != null)
            {
                if (current.IsDirectory) throw new IOException("The path is a folder.");
                previous = await RemoteFileOperations.ReadAllBytesAsync(fs, doc.RemotePath!, TextFileInspector.MaxEditableBytes * 4, CancellationToken.None);
                var currentHash = EditorFileService.Sha256Hex(previous);
                if (!string.Equals(currentHash, doc.RemoteSha256, StringComparison.OrdinalIgnoreCase))
                {
                    var ok = await _hub.Dialogs.ConfirmAsync("File changed on the server",
                        $"\"{doc.Title}\" was modified on {session.Name} since you opened it. Overwrite the server version with your edit? The current server version is kept as {doc.Title}.bak.",
                        "Overwrite", danger: true);
                    if (!ok) { StatusMessage = "Save cancelled."; return false; }
                }
                await RemoteFileOperations.WriteAllBytesAtomicAsync(fs, doc.RemotePath! + ".bak", previous, null, CancellationToken.None);
            }
            var bytes = EditorFileService.Serialize(text, doc.Encoding, doc.LineEnding);
            await RemoteFileOperations.WriteAllBytesAtomicAsync(fs, doc.RemotePath!, bytes, DateTimeOffset.UtcNow, CancellationToken.None);
            if (_disposed) return false;
            doc.RemoteSha256 = EditorFileService.Sha256Hex(bytes);
            doc.InitialText = text;
            doc.IsDirty = false;
            Surface?.MarkSaved(doc.Id, text);
            ErrorMessage = null;
            var backup = previous != null ? $" · previous version kept as {doc.Title}.bak" : "";
            StatusMessage = $"Saved {DateTime.Now:HH:mm:ss} to {session.Name}:{doc.RemotePath}{backup}";
            _hub.Notify.Success("Remote file saved", $"{doc.Title} saved to {session.Name}:{doc.RemotePath}" + (previous != null ? $" (backup: {doc.Title}.bak)" : ""));
            _hub.Audit.Record(AuditKind.SessionChanged, $"Saved remote file {doc.RemotePath}" + (previous != null ? $" (backup {doc.Title}.bak)" : ""), session);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError("Could not save the remote file: " + ex.Message);
            return false;
        }
    }

    // ------------------------------------------------------------------ reload & external changes

    public async Task ReloadDocumentAsync(EditorDocumentViewModel? doc)
    {
        if (doc == null || _disposed) return;
        if (doc.IsDirty && !await _hub.Dialogs.ConfirmAsync("Discard unsaved changes?",
                $"Reload \"{doc.Title}\" and discard your edits?", "Discard and reload", danger: true))
            return;
        ErrorMessage = null;
        if (doc.IsRemote)
        {
            var session = _hub.Store.GetSession(doc.RemoteSessionId);
            if (session == null) { ShowError("The saved session for this remote file no longer exists."); return; }
            try
            {
                var (content, error) = await ReadRemoteAsync(session, doc.RemotePath!);
                if (content == null) { ShowError(error ?? "Could not reload the remote file."); return; }
                ApplyReloadedContent(doc, content);
                doc.RemoteSha256 = content.Sha256;
                StatusMessage = $"Reloaded {doc.Title} from {session.Name}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { ShowError("Could not reload the remote file: " + ex.Message); }
            return;
        }
        if (string.IsNullOrEmpty(doc.FilePath)) return;
        var path = doc.FilePath!;
        var loaded = await Task.Run(() => EditorFileService.Load(path));
        if (_disposed) return;
        if (!loaded.Success || loaded.Content == null) { ShowError(loaded.Error ?? "Could not reload the file."); return; }
        ApplyReloadedContent(doc, loaded.Content);
        doc.LocalStamp = EditorFileService.TryStamp(path);
        StatusMessage = $"Reloaded {doc.Title} from disk";
    }

    private void ApplyReloadedContent(EditorDocumentViewModel doc, EditorFileContent content)
    {
        var sample = content.Text.Length > 2048 ? content.Text[..2048] : content.Text;
        doc.LanguageId = EditorLanguages.Detect(doc.IsRemote ? doc.Title : doc.FilePath ?? doc.Title, sample);
        doc.Encoding = content.Encoding;
        doc.LineEnding = content.LineEnding;
        doc.MixedLineEndings = content.MixedLineEndings;
        doc.IsReadOnly = content.IsReadOnly;
        doc.InitialText = content.Text;
        doc.IsDirty = false;
        doc.HasExternalChange = false;
        Surface?.SetDocumentText(doc.Id, content.Text);
        ErrorMessage = null;
    }

    /// <summary>Checks the selected local file for changes on disk (called when the tab is shown/activated and before saving).</summary>
    public void CheckExternalChange()
    {
        var doc = SelectedDocument;
        if (doc == null || doc.IsRemote || string.IsNullOrEmpty(doc.FilePath) || doc.LocalStamp == null)
        {
            if (doc != null && !doc.IsRemote && !string.IsNullOrEmpty(doc.FilePath) && doc.LocalStamp == null) doc.LocalStamp = EditorFileService.TryStamp(doc.FilePath);
            return;
        }
        var changed = EditorFileService.ChangedSince(doc.FilePath, doc.LocalStamp);
        if (doc.HasExternalChange != changed) doc.HasExternalChange = changed;
    }

    // ------------------------------------------------------------------ close

    [RelayCommand]
    private Task CloseFileAsync(EditorDocumentViewModel? doc) => CloseDocumentCoreAsync(doc ?? SelectedDocument);

    private async Task<bool> CloseDocumentCoreAsync(EditorDocumentViewModel? doc)
    {
        if (doc == null || _disposed) return true;
        if (doc.IsDirty)
        {
            var result = await _hub.Dialogs.ShowAsync(new ConfirmDialog
            {
                Title = "Save changes before closing?",
                Message = $"\"{doc.Title}\" has unsaved changes.",
                Detail = doc.IsRemote ? "Save your changes back to the server, discard them, or keep editing." : "Save your changes to disk, discard them, or keep editing.",
                PrimaryText = "Save",
                SecondaryText = "Don't save",
                CancelText = "Cancel",
            });
            if (result == null) return false; // Cancel / Esc / closed
            if (result.Confirmed && !result.Secondary)
            {
                if (!await SaveDocumentAsync(doc, saveAs: false)) return false;
            }
        }
        var index = Documents.IndexOf(doc);
        if (index < 0) return true;
        if (ReferenceEquals(SelectedDocument, doc)) SelectedDocument = null;
        Surface?.CloseDocument(doc.Id);
        Documents.RemoveAt(index);
        _byId.Remove(doc.Id);
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(IsEmpty));
        if (Documents.Count > 0) SelectedDocument = Documents[Math.Min(index, Documents.Count - 1)];
        StatusMessage = $"Closed {doc.Title}";
        ErrorMessage = null;
        _main.SaveWorkspace();
        return true;
    }

    /// <summary>Asks before the main window exits when the editor has unsaved files. Returns false to cancel the exit.</summary>
    public async Task<bool> ConfirmDiscardAllAsync()
    {
        if (!HasUnsavedChanges) return true;
        var names = UnsavedTitles;
        var shown = names.Count <= 4 ? string.Join(", ", names) : string.Join(", ", names.Take(4)) + $" and {names.Count - 4} more";
        return await _hub.Dialogs.ConfirmAsync("Unsaved files in the text editor",
            $"{names.Count} file(s) have unsaved changes: {shown}. Exit anyway and discard them?", "Exit without saving", danger: true);
    }

    public override async Task<bool> CloseAsync()
    {
        foreach (var doc in Documents.ToList())
            if (!await CloseDocumentCoreAsync(doc)) return false;
        Dispose();
        return true;
    }

    public override void Focus()
    {
        if (Surface is { IsReady: true }) Surface.FocusEditor();
        SelectedDocumentFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnSelectedChanged(bool selected)
    {
        if (!selected) return;
        CheckExternalChange();
        if (Surface is { IsReady: true }) Surface.FocusEditor();
    }

    // ------------------------------------------------------------------ state from the page

    public void OnDocumentState(string id, int line, int column, int lineCount, int selectedChars, bool dirty, bool canUndo, bool canRedo)
    {
        if (!_byId.TryGetValue(id, out var doc)) return;
        doc.Line = line;
        doc.Column = column;
        doc.LineCount = lineCount;
        doc.SelectedChars = selectedChars;
        doc.IsDirty = dirty;
        CanUndo = canUndo;
        CanRedo = canRedo;
    }

    /// <summary>Commands sent by the editor page's keyboard shortcuts (Ctrl+S, Ctrl+Shift+S, Ctrl+O, Ctrl+N, Ctrl+W, zoom).</summary>
    public void OnSurfaceCommand(string name)
    {
        if (_disposed) return;
        switch (name)
        {
            case "save": _hub.Fire(SaveActiveAsync); break;
            case "saveAs": _hub.Fire(SaveAsActiveAsync); break;
            case "open": _hub.Fire(OpenFileAsync); break;
            case "new": NewDocument(); break;
            case "closeDoc": _hub.Fire(() => CloseDocumentCoreAsync(SelectedDocument)); break;
            case "zoomIn": ZoomIn(); break;
            case "zoomOut": ZoomOut(); break;
            case "zoomReset": ZoomReset(); break;
        }
    }

    // ------------------------------------------------------------------ toolbar commands

    [RelayCommand] private void Undo() => Surface?.Undo();
    [RelayCommand] private void Redo() => Surface?.Redo();
    [RelayCommand] private void Find() => Surface?.OpenSearch();
    [RelayCommand] private void GoToLine() => Surface?.OpenGoTo();

    [RelayCommand]
    private void ZoomIn()
    {
        FontSize = Math.Min(MaxFontSize, FontSize + 1);
        if (!_loadingPrefs) ApplyPreferenceChange();
    }

    [RelayCommand]
    private void ZoomOut()
    {
        FontSize = Math.Max(MinFontSize, FontSize - 1);
        if (!_loadingPrefs) ApplyPreferenceChange();
    }

    [RelayCommand]
    private void ZoomReset()
    {
        FontSize = 14;
        if (!_loadingPrefs) ApplyPreferenceChange();
    }

    [RelayCommand] private void ToggleWrap() => Wrap = !Wrap;

    [RelayCommand]
    private void ToggleIndent()
    {
        // Switch between spaces (4) and tabs in one step, notifying the page and saving preferences once.
        _loadingPrefs = true;
        UseTabs = !UseTabs;
        if (!UseTabs) IndentSize = 4;
        _loadingPrefs = false;
        ApplyPreferenceChange();
    }

    [RelayCommand] private void ToggleDirection()
    {
        Direction = Direction switch { "auto" => "ltr", "ltr" => "rtl", _ => "auto" };
    }

    [RelayCommand] private void DismissError() => ErrorMessage = null;

    private void ShowError(string message)
    {
        ErrorMessage = message;
        StatusMessage = message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (SelectedDocument != null) SelectedDocument.PropertyChanged -= OnSelectedDocumentPropertyChanged;
        Surface = null;
    }
}
