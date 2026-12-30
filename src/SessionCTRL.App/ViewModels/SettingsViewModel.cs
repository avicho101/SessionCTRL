using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.ViewModels;

/// <summary>One clickable accent swatch next to the accent color setting.</summary>
public sealed partial class AccentSwatch : ObservableObject
{
    public AccentSwatch(AccentPreset preset, bool selected)
    {
        Name = preset.Name;
        Hex = preset.Hex;
        ToolTip = $"{preset.Name} ({preset.Hex})";
        var color = (Color)ColorConverter.ConvertFromString(preset.Hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Brush = brush;
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        CheckBrush = luminance > 0.6 ? new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x1A)) : Brushes.White;
        _isSelected = selected;
    }

    public string Name { get; }
    public string Hex { get; }
    public string ToolTip { get; }
    public SolidColorBrush Brush { get; }
    public Brush CheckBrush { get; }
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One application setting. Edits are validated and saved immediately.</summary>
public sealed partial class AppSettingRow : ObservableObject
{
    public override string ToString() => LabelText ?? "";

    private readonly Hub _hub;

    public AppSettingRow(Hub hub, PropertyInfo property, AppSettingAttribute meta)
    {
        _hub = hub;
        Property = property;
        Meta = meta;
        var t = property.PropertyType;
        Kind = t == typeof(bool) ? SettingEditorKind.Toggle : t == typeof(int) ? SettingEditorKind.Number : t.IsEnum ? SettingEditorKind.Choice : SettingEditorKind.Text;
        if (t.IsEnum) Options = Enum.GetValues(t).Cast<object>().Select(v => new SettingOption(v, Label(v))).ToList();
        Default = property.GetValue(new AppSettings());
        if (IsAccentColor) RebuildAccentSwatches();
    }

    internal static string Label(object v) => v switch
    {
        ThemeMode.System => "Follow Windows",
        AppColorScheme.Standard => "Standard (follows Theme)",
        AppColorScheme.MidnightBlue => "Midnight blue (dark)",
        AppColorScheme.GraphiteEmber => "Graphite ember (dark)",
        AppColorScheme.Forest => "Forest (dark)",
        AppColorScheme.Plum => "Plum (dark)",
        AppColorScheme.Arctic => "Arctic (light)",
        AppColorScheme.Sandstone => "Sandstone (light)",
        AppColorScheme.Mint => "Mint (light)",
        AppColorScheme.Pearl => "Pearl (light)",
        AppColorScheme.Blossom => "Blossom (light)",
        AppColorScheme.Lavender => "Lavender (light)",
        AppColorScheme.Ocean => "Ocean (light)",
        AppColorScheme.Sage => "Sage (light)",
        AppColorScheme.MidnightSidebarLightWorkspace => "Mix: midnight sidebar, light workspace",
        AppColorScheme.EmberSidebarSandWorkspace => "Mix: ember sidebar, sand workspace",
        AppColorScheme.DaySidebarDarkWorkspace => "Mix: light sidebar, dark workspace",
        AppColorScheme.Sunrise => "Sunrise (light)",
        AppColorScheme.Rosewater => "Rosewater (light)",
        AppColorScheme.Glacier => "Glacier (light)",
        AppColorScheme.Seafoam => "Seafoam (light)",
        AppColorScheme.Buttercream => "Buttercream (light)",
        AppColorScheme.Orchid => "Orchid (light)",
        AppColorScheme.Cloud => "Cloud (light)",
        AppColorScheme.Terracotta => "Terracotta (light)",
        AppColorScheme.Monochrome => "Monochrome (black & white, dark)",
        AppColorScheme.Frost => "Frost (white, grey & light blue)",
        AppColorScheme.PureWhite => "Pure White (light)",
        InterfaceMode.Simple => "Simple UI (calm and focused)",
        InterfaceMode.Advanced => "Advanced UI (full workspace)",
        UiFontSize.Smaller => "Smaller (90%)",
        UiFontSize.Normal => "Normal (100%)",
        UiFontSize.Larger => "Larger (115%)",
        UiFontSize.Largest => "Largest (130%)",
        StartupBehavior.RestoreWorkspace => "Restore previous tabs",
        StartupBehavior.ShowWelcome => "Show the start page",
        DoubleClickAction.OpenFiles => "Open file browser",
        SessionSortMode.RecentlyUsed => "Recently used",
        ConflictPolicy.Ask => "Ask me",
        ConflictPolicy.Rename => "Keep both (rename)",
        ConflictPolicy.OverwriteIfNewer => "Overwrite if newer",
        HostKeyPolicy.AskOnFirstConnect => "Ask for unknown hosts",
        HostKeyPolicy.StrictKnownOnly => "Only known hosts",
        ConnectionProtocol.Ssh => "SSH",
        ConnectionProtocol.Rdp => "Remote Desktop",
        ConnectionProtocol.Sftp => "SFTP",
        LogLevelSetting.Information => "Information",
        _ => SettingsEditorModel.Humanize(v.ToString()!),
    };

    public PropertyInfo Property { get; }
    public AppSettingAttribute Meta { get; }
    public string Key => Property.Name;
    public string Category => Meta.Category;
    public string LabelText => Meta.Label;
    public string Description => Meta.Description;
    public SettingEditorKind Kind { get; }
    public IReadOnlyList<SettingOption> Options { get; } = Array.Empty<SettingOption>();
    public object? Default { get; }
    public object? Value => Property.GetValue(_hub.Settings.Current);
    public bool IsDefault => Equals(Value, Default);
    public string DefaultText => Default switch { bool b => b ? "On" : "Off", string s when s.Length == 0 => "empty", Enum e => Label(e), var o => Convert.ToString(o, CultureInfo.CurrentCulture) ?? "" };

    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isVisible = true;

    public bool BoolValue { get => Value is true; set => Apply(value); }

    public string TextValue
    {
        get => Convert.ToString(Value, CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (Kind == SettingEditorKind.Number)
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var n)) { Error = "Enter a whole number."; return; }
                if (!double.IsNaN(Meta.Min) && n < Meta.Min || !double.IsNaN(Meta.Max) && n > Meta.Max) { Error = $"Enter a value between {Meta.Min:0} and {Meta.Max:0}."; return; }
                Apply(n);
            }
            else
            {
                var v = value.Trim();
                if (Key == nameof(AppSettings.AccentColor) && v.Length > 0 && !Regex.IsMatch(v, "^#[0-9A-Fa-f]{6}$")) { Error = "Use the form #RRGGBB, or leave empty to follow Windows."; return; }
                if (Key == nameof(AppSettings.UiFontFamily) && v.Length == 0) { Error = "Enter a font family."; return; }
                Apply(v);
            }
        }
    }

    public SettingOption? SelectedOption
    {
        get => Options.FirstOrDefault(o => Equals(o.Value, Value));
        set { if (value != null) Apply(value.Value); }
    }

    private void Apply(object? v)
    {
        Error = null;
        if (Equals(Value, v)) return;
        _hub.Settings.Update(s => Property.SetValue(s, v));
        Refresh();
    }

    /// <summary>Curated accent swatches tuned for the current color scheme (the accent color row shows them under the text box).</summary>
    public ObservableCollection<AccentSwatch> AccentSwatches { get; } = new();
    public bool IsAccentColor => Key == nameof(AppSettings.AccentColor);

    private void RebuildAccentSwatches()
    {
        AccentSwatches.Clear();
        var current = (Convert.ToString(Value, CultureInfo.CurrentCulture) ?? "").Trim();
        foreach (var preset in AccentPresets.For(_hub.Settings.Current.ColorScheme, _hub.Theme.IsDark).Where(p => !p.IsSchemeDefault && p.Hex.Length == 7))
            AccentSwatches.Add(new AccentSwatch(preset, string.Equals(preset.Hex, current, StringComparison.OrdinalIgnoreCase)));
        OnPropertyChanged(nameof(HasAccentSwatches));
    }

    public bool HasAccentSwatches => AccentSwatches.Count > 0;

    [RelayCommand]
    private void SelectAccent(AccentSwatch? swatch)
    {
        if (swatch != null) TextValue = swatch.Hex;
    }

    [RelayCommand]
    private void UseSchemeAccent() => TextValue = "";

    public void Refresh()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(TextValue));
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsDefault));
        if (IsAccentColor) RebuildAccentSwatches();
    }

    [RelayCommand]
    private void Reset() => Apply(Default);
}

public sealed partial class ShortcutRow : ObservableObject
{
    public override string ToString() => Title ?? "";

    public ShortcutRow(AppCommand command) { Command = command; }
    public AppCommand Command { get; }
    public string Title => Command.Title;
    public string Category => Command.Category;
    public string Gesture => GestureText.Display(Command.Gesture);
    public bool IsCustomized => Command.IsCustomized;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isVisible = true;
    public void Refresh() { OnPropertyChanged(nameof(Gesture)); OnPropertyChanged(nameof(IsCustomized)); }
}

public sealed partial class SettingsSection : ObservableObject
{
    public override string ToString() => Name ?? "";

    public SettingsSection(string name, string icon, string blurb) { Name = name; IconKey = icon; Blurb = blurb; }
    public string Name { get; }
    public string IconKey { get; }
    public string Blurb { get; }
    public ObservableCollection<AppSettingRow> Rows { get; } = new();
    [ObservableProperty] private bool _isVisible = true;
}

/// <summary>Searchable settings with immediate validation, per-setting reset, backup/restore and diagnostics.</summary>
public sealed partial class SettingsViewModel : TabViewModel
{
    private readonly MainViewModel _main;
    private readonly Hub _hub;
    private bool _savingDefaults;

    public SettingsViewModel(MainViewModel main, Hub hub)
    {
        _main = main;
        _hub = hub;
        Title = "Settings";
        var blurbs = new Dictionary<string, (string Icon, string Blurb)>
        {
            ["General"] = ("Icon.Settings", "Startup, tray and closing behavior."),
            ["Appearance"] = ("Icon.Palette", "Theme, accent color, density and motion."),
            ["Sessions"] = ("Icon.Folder", "Explorer behavior and defaults for new sessions."),
            ["Terminal"] = ("Icon.Terminal", "Paste safety and session logs."),
            ["Transfers"] = ("Icon.Transfer", "Concurrency, conflicts, retries and bandwidth."),
            ["Security & Privacy"] = ("Icon.Shield", "Host keys, app lock, history and redaction."),
            ["TFTP server"] = ("Icon.Server", "Built-in TFTP server: folder, address, port and upload rules."),
            ["Advanced"] = ("Icon.Activity", "Logging, data folder, backups and diagnostics."),
        };
        foreach (var p in AppSettings.Properties)
        {
            var meta = p.GetCustomAttribute<AppSettingAttribute>()!;
            var section = Sections.FirstOrDefault(s => s.Name == meta.Category);
            if (section == null)
            {
                var b = blurbs.TryGetValue(meta.Category, out var x) ? x : ("Icon.Settings", "");
                section = new SettingsSection(meta.Category, b.Item1, b.Item2);
                Sections.Add(section);
            }
            section.Rows.Add(new AppSettingRow(hub, p, meta));
        }
        // Advanced goes last; connection defaults and shortcuts sit before it.
        var adv = Sections.FirstOrDefault(s => s.Name == "Advanced");
        if (adv != null) { Sections.Remove(adv); }
        Sections.Add(new SettingsSection(DefaultsSection, "Icon.Plug", "Inherited by every folder and session unless they override a value."));
        Sections.Add(new SettingsSection(ShortcutsSection, "Icon.Command", "Click a shortcut, then press the new key combination."));
        if (adv != null) Sections.Add(adv);
        _selectedSection = Sections[0];

        Defaults = new SettingsEditorModel(hub, DefaultsAsOverrides(), null, null, isGlobal: true);
        Defaults.Changed += (_, _) => SaveDefaults();
        foreach (var c in hub.Commands.Commands.Where(c => c.ShowInPalette || c.DefaultGesture.Length > 0)) Shortcuts.Add(new ShortcutRow(c));
        hub.Settings.Changed += (_, _) => Hub.OnUi(() =>
        {
            foreach (var r in Sections.SelectMany(s => s.Rows)) r.Refresh();
            OnPropertyChanged(nameof(DataFolder));
        });
        _ = RefreshLockAvailability();
    }

    public const string DefaultsSection = "Connection defaults";
    public const string ShortcutsSection = "Shortcuts";

    public override string IconKey => "Icon.Settings";
    public ObservableCollection<SettingsSection> Sections { get; } = new();
    public ObservableCollection<ShortcutRow> Shortcuts { get; } = new();
    public SettingsEditorModel Defaults { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsDefaultsSection), nameof(IsShortcutsSection), nameof(IsAdvancedSection), nameof(IsRowsSection))] private SettingsSection _selectedSection;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSearching), nameof(IsDefaultsSection), nameof(IsShortcutsSection), nameof(IsAdvancedSection), nameof(IsRowsSection))] private string _search = "";
    [ObservableProperty] private string? _lockAvailability;
    [ObservableProperty] private string? _status;

    public bool IsSearching => Search.Trim().Length > 0;
    public bool IsDefaultsSection => !IsSearching && SelectedSection?.Name == DefaultsSection;
    public bool IsShortcutsSection => IsSearching || SelectedSection?.Name == ShortcutsSection;
    public bool IsAdvancedSection => !IsSearching && SelectedSection?.Name == "Advanced";
    public bool IsRowsSection => IsSearching || SelectedSection is { Name: not (DefaultsSection or ShortcutsSection) };
    public IEnumerable<SettingsSection> VisibleSections => IsSearching ? Sections.Where(s => s.IsVisible && s.Rows.Count > 0) : SelectedSection is { } s && s.Rows.Count > 0 ? new[] { s } : Array.Empty<SettingsSection>();

    public string DataFolder => _hub.Paths.DataRoot;
    public string DatabaseInfo => $"Schema v{_hub.Db.GetSchemaVersion()} · {_hub.Store.Sessions.Count} sessions · {_hub.Store.Folders.Count} folders · {_hub.Vault.Count} vault entries";
    public string VaultInfo => _hub.Vault.Status == Infrastructure.Security.VaultStatus.Ready
        ? $"Ready · key held by {_hub.Vault.KeyStoreDescription}"
        : "The vault key is missing for this Windows account. Saved secrets cannot be read. Reset the vault, then re-enter passwords and keys.";
    public bool VaultBroken => _hub.Vault.Status != Infrastructure.Security.VaultStatus.Ready;
    public string AppVersion => Services.AppInfo.Version;
    public string Credit => Services.AppInfo.Credit;
    public string RuntimeInfo => $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription} · WebView2 {Services.TerminalEnvironment.RuntimeVersion ?? "not installed"}";

    partial void OnSearchChanged(string value) => ApplySearch();
    partial void OnSelectedSectionChanged(SettingsSection value) => OnPropertyChanged(nameof(VisibleSections));

    private void ApplySearch()
    {
        var q = Search.Trim();
        foreach (var s in Sections)
        {
            foreach (var r in s.Rows) r.IsVisible = q.Length == 0 || Matches(q, r.LabelText, r.Description, s.Name);
            s.IsVisible = s.Rows.Any(r => r.IsVisible);
        }
        foreach (var r in Shortcuts) r.IsVisible = q.Length == 0 || Matches(q, r.Title, r.Category, r.Gesture);
        Defaults.Filter = q;
        OnPropertyChanged(nameof(VisibleSections));
    }

    private static bool Matches(string q, params string?[] fields) => fields.Any(f => f != null && f.Contains(q, StringComparison.CurrentCultureIgnoreCase));

    public void ShowSection(string name)
    {
        Search = "";
        SelectedSection = Sections.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? SelectedSection;
    }

    // ---------------- connection defaults ----------------

    private SettingsBag DefaultsAsOverrides()
    {
        var builtIn = SettingsBag.CreateBuiltInDefaults();
        var current = _hub.Settings.Current.ConnectionDefaults;
        var own = new SettingsBag();
        foreach (var p in SettingsBag.Properties)
        {
            var v = p.GetValue(current);
            if (v != null && !Equals(v, p.GetValue(builtIn))) p.SetValue(own, v);
        }
        return own;
    }

    private void SaveDefaults()
    {
        if (_savingDefaults || Defaults.HasErrors) return;
        _savingDefaults = true;
        try
        {
            var bag = Defaults.ToBag();
            var builtIn = SettingsBag.CreateBuiltInDefaults();
            foreach (var p in SettingsBag.Properties)
                if (p.GetValue(bag) == null) p.SetValue(bag, p.GetValue(builtIn));
            if (bag.ProxyHost is { Length: > 0 } ph && Core.HostValidator.Validate(ph) is { } e) { Defaults[nameof(SettingsBag.ProxyHost)]!.Error = e; return; }
            if (bag.EnvironmentVariables is { Length: > 0 } env && Core.EnvironmentVariableParser.Validate(env) is { } ee) { Defaults[nameof(SettingsBag.EnvironmentVariables)]!.Error = ee; return; }
            _hub.Settings.Update(s => s.ConnectionDefaults = bag);
        }
        finally { _savingDefaults = false; }
    }

    [RelayCommand]
    private async Task ResetDefaults()
    {
        if (!await _hub.Dialogs.ConfirmAsync("Reset connection defaults?", "All global connection defaults return to their built-in values. Folder and session overrides are kept.", "Reset")) return;
        Defaults.ResetAll();
        SaveDefaults();
    }

    // ---------------- shortcuts ----------------

    /// <summary>Called by the view when a key combination is captured for a row.</summary>
    public void SetGesture(ShortcutRow row, string gesture)
    {
        row.Error = null;
        if (GestureText.TextEditingGestures.Contains(gesture)) { row.Error = $"{GestureText.Display(gesture)} is reserved for text editing."; return; }
        if (_hub.Commands.FindConflict(row.Command, gesture) is { } other) { row.Error = $"Already used by “{other.Title}”. Change that shortcut first."; return; }
        row.Command.Gesture = gesture;
        SaveShortcuts();
        row.IsRecording = false;
        row.Refresh();
    }

    [RelayCommand]
    private void RecordShortcut(ShortcutRow? row)
    {
        foreach (var r in Shortcuts) r.IsRecording = false;
        if (row != null) { row.IsRecording = true; row.Error = null; }
    }

    [RelayCommand]
    private void ClearShortcut(ShortcutRow? row)
    {
        if (row == null) return;
        row.Command.Gesture = "";
        SaveShortcuts();
        row.Refresh();
    }

    [RelayCommand]
    private void ResetShortcut(ShortcutRow? row)
    {
        if (row == null) return;
        if (row.Command.DefaultGesture.Length > 0 && row.Command.DefaultGesture.Split(", ").Select(g => _hub.Commands.FindConflict(row.Command, g)).FirstOrDefault(c => c != null) is { } other)
        {
            row.Error = $"The default is now used by “{other.Title}”.";
            return;
        }
        row.Command.Gesture = row.Command.DefaultGesture;
        SaveShortcuts();
        row.Refresh();
    }

    [RelayCommand]
    private void ResetAllShortcuts()
    {
        foreach (var r in Shortcuts) { r.Command.Gesture = r.Command.DefaultGesture; r.Error = null; r.Refresh(); }
        SaveShortcuts();
    }

    private void SaveShortcuts()
    {
        var map = _hub.Commands.Commands.Where(c => c.IsCustomized).ToDictionary(c => c.Id, c => c.Gesture);
        _hub.Settings.Update(s => s.Shortcuts = map);
        _hub.Commands.ApplyOverrides(map);
    }

    // ---------------- advanced ----------------

    private async Task RefreshLockAvailability()
    {
        var (ok, msg) = await AppLockService.GetAvailabilityAsync();
        LockAvailability = ok ? "Windows Hello is available. Locking requires your face, fingerprint or PIN to unlock." : msg;
    }

    [RelayCommand]
    private async Task ResetAll()
    {
        if (!await _hub.Dialogs.ConfirmAsync("Reset all settings?", "Every application setting, connection default and shortcut returns to its default. Sessions, folders, credentials and keys are not changed.", "Reset settings", danger: true)) return;
        _hub.Settings.ResetAll();
        _hub.Commands.ApplyOverrides(new Dictionary<string, string>());
        foreach (var r in Shortcuts) r.Refresh();
        Defaults.ResetAll();
        _hub.Notify.Success("Settings reset");
    }

    [RelayCommand]
    private async Task ExportSettings()
    {
        var path = FilePicker.Save("Back up settings", "SessionCTRL settings (*.json)|*.json", $"sessionctrl-settings-{DateTime.Now:yyyyMMdd}.json");
        if (path == null) return;
        await File.WriteAllTextAsync(path, _hub.Settings.ExportSettingsJson());
        _hub.Notify.Success("Settings backed up", "The file contains no passwords or keys.");
    }

    [RelayCommand]
    private async Task ImportSettings()
    {
        var files = FilePicker.Open("Restore settings", "SessionCTRL settings (*.json)|*.json");
        if (files.Length == 0) return;
        if (new FileInfo(files[0]).Length > 1024 * 1024) { _hub.Notify.Error("Not a settings file", "The file is too large."); return; }
        try
        {
            _hub.Settings.ImportSettingsJson(await File.ReadAllTextAsync(files[0]));
            _hub.Commands.ApplyOverrides(_hub.Settings.Current.Shortcuts);
            foreach (var r in Shortcuts) r.Refresh();
            _hub.Notify.Success("Settings restored");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or NotSupportedException)
        {
            _hub.Notify.Error("Settings not restored", "The file is not a valid SessionCTRL settings file.");
        }
    }

    [RelayCommand]
    private void BackupData()
    {
        var path = FilePicker.Save("Back up all data", "SessionCTRL database (*.db)|*.db", $"sessionctrl-backup-{DateTime.Now:yyyyMMdd-HHmm}.db");
        if (path == null) return;
        _hub.Db.BackupTo(path);
        _hub.Audit.Record(AuditKind.Export, "Created a full data backup");
        _hub.Notify.Success("Backup created", "Saved secrets stay encrypted and can only be restored by your Windows account on a PC that has the vault key.");
    }

    [RelayCommand]
    private async Task RestoreData()
    {
        var files = FilePicker.Open("Restore data backup", "SessionCTRL database (*.db)|*.db");
        if (files.Length == 0) return;
        if (!BackupValidator.IsSessionCTRLDatabase(files[0], out var why)) { _hub.Notify.Error("Not a SessionCTRL backup", why); return; }
        if (!await _hub.Dialogs.ConfirmAsync("Restore this backup?", "Your current sessions, folders, credentials and settings are replaced by the backup when SessionCTRL restarts. A copy of the current data is kept in the backups folder.", "Restore and restart", danger: true)) return;
        File.Copy(files[0], Path.Combine(_hub.Paths.DataRoot, App.PendingRestoreFile), overwrite: true);
        _main.RestartApp();
    }

    [RelayCommand]
    private async Task ChangeDataFolder()
    {
        var folder = FilePicker.Folder("Choose the SessionCTRL data folder", _hub.Paths.DataRoot);
        if (folder == null) return;
        if (string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(_hub.Paths.DataRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        if (!await _hub.Dialogs.ConfirmAsync("Move the data folder?", $"SessionCTRL will use “{folder}” after a restart. Your database is copied there if the folder has none; otherwise the existing SessionCTRL data in that folder is used.", "Use folder and restart")) return;
        try
        {
            _hub.Paths.Relocate(folder);
            _main.RestartApp();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _hub.Notify.Error("The data folder was not changed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenDataFolder() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_hub.Paths.DataRoot}\"") { UseShellExecute = true });

    [RelayCommand]
    private void OpenLogs() => _main.OpenLogs();

    [RelayCommand]
    private async Task ExportDiagnostics()
    {
        var path = FilePicker.Save("Export diagnostics", "Zip archive (*.zip)|*.zip", $"sessionctrl-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (path == null) return;
        await Task.Run(() =>
        {
            if (File.Exists(path)) File.Delete(path);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            var info = new StringBuilder()
                .AppendLine($"SessionCTRL {AppVersion}")
                .AppendLine(RuntimeInfo)
                .AppendLine($"64-bit process: {Environment.Is64BitProcess}")
                .AppendLine($"Remote Desktop control: {Rdp.RdpAxHost.FindAvailable()?.Name ?? "not available"}")
                .AppendLine(DatabaseInfo)
                .AppendLine($"Vault: {_hub.Vault.Status}")
                .AppendLine($"Active connections: {_hub.Registry.ActiveCount}")
                .AppendLine($"Integrity check: {(_hub.Db.CheckIntegrity() ? "ok" : "FAILED")}");
            using (var w = new StreamWriter(zip.CreateEntry("system.txt").Open())) w.Write(info.ToString());
            // Settings contain no secrets by design (credentials are referenced by id only).
            using (var w = new StreamWriter(zip.CreateEntry("settings.json").Open())) w.Write(_hub.Settings.ExportSettingsJson());
            foreach (var log in Directory.EnumerateFiles(_hub.Paths.LogsFolder, "sessionctrl-*.log").OrderByDescending(f => f).Take(7))
            {
                using var src = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = zip.CreateEntry("logs/" + Path.GetFileName(log)).Open();
                src.CopyTo(dst);
            }
        });
        _hub.Notify.Success("Diagnostics exported", "Logs are redacted. Session logs and secrets are not included. Review the archive before sharing it.");
    }

    [RelayCommand]
    private async Task ClearSessionLogs()
    {
        if (!await _hub.Dialogs.ConfirmAsync("Delete all session logs?", "Terminal session logs are deleted permanently. Logs of open sessions are kept.", "Delete logs", danger: true)) return;
        var n = 0;
        foreach (var f in Directory.EnumerateFiles(_hub.Paths.SessionLogsFolder))
        {
            try { File.Delete(f); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        _hub.Notify.Info($"Deleted {n} session log(s)");
    }

    [RelayCommand]
    private async Task ResetVault()
    {
        var dlg = new ConfirmDialog
        {
            Title = "Reset the secret vault?",
            Message = "Every saved password, passphrase and private key is deleted permanently and a new vault key is created. Credential profiles and sessions are kept, but you must re-enter passwords and re-import keys.",
            PrimaryText = "Delete all secrets",
            IsDanger = true,
            CheckboxText = "I understand that saved secrets cannot be recovered",
        };
        var r = await _hub.Dialogs.ShowAsync(dlg);
        if (r is not { Confirmed: true, Checked: true }) return;
        _hub.Vault.ResetVault();
        _hub.Audit.Record(AuditKind.Security, "Vault reset; all saved secrets deleted");
        OnPropertyChanged(nameof(VaultInfo));
        OnPropertyChanged(nameof(VaultBroken));
        OnPropertyChanged(nameof(DatabaseInfo));
        _hub.Notify.Success("Vault reset");
    }

    [RelayCommand]
    private void OpenNotices()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (File.Exists(file)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{file}\"") { UseShellExecute = true });
        else _hub.Notify.Warning("Notices file not found", file);
    }

    [RelayCommand]
    private void LockNow() => _main.LockCommand.Execute(null);
}

/// <summary>Checks that a file is a SessionCTRL SQLite database before it is restored.</summary>
public static class BackupValidator
{
    public static bool IsSessionCTRLDatabase(string path, out string reason)
    {
        reason = "";
        try
        {
            var header = new byte[16];
            using (var fs = File.OpenRead(path))
            {
                if (fs.Length < 1024) { reason = "The file is too small."; return false; }
                if (fs.Read(header, 0, 16) != 16 || Encoding.ASCII.GetString(header, 0, 15) != "SQLite format 3") { reason = "The file is not an SQLite database."; return false; }
            }
            var db = new Database(path);
            var v = db.GetSchemaVersion();
            if (v < 1) { reason = "The database has no SessionCTRL schema."; return false; }
            if (v > Database.LatestVersion) { reason = "The backup was made by a newer version of SessionCTRL."; return false; }
            if (!db.CheckIntegrity()) { reason = "The backup is damaged (integrity check failed)."; return false; }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            reason = ex.Message;
            return false;
        }
    }
}
