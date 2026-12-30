using System.Text.Json;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Services;

/// <summary>Loads, validates and persists <see cref="AppSettings"/> and the workspace layout.</summary>
public sealed class SettingsService
{
    private const string SettingsKey = "settings.app";
    private const string WorkspaceKey = "settings.workspace";
    private readonly DataStore _store;
    private AppSettings _current = new();

    public SettingsService(DataStore store)
    {
        _store = store;
        Resolver = new SettingsResolver(() => _current.ConnectionDefaults, id => _store.GetFolder(id));
    }

    public AppSettings Current => _current;
    public SettingsResolver Resolver { get; }

    /// <summary>Set when stored settings were unreadable and defaults were used. The bad copy is kept in app_state.</summary>
    public string? LoadProblem { get; private set; }

    public event EventHandler? Changed;

    public void Load()
    {
        var json = _store.GetState(SettingsKey);
        if (json == null) { _current = new AppSettings { DesignVersion = 4 }.Normalize(); return; }
        try
        {
            _current = (JsonSerializer.Deserialize<AppSettings>(json, Json.Options) ?? new AppSettings()).Normalize();
        }
        catch (JsonException ex)
        {
            _store.SetState(SettingsKey + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), json);
            _current = new AppSettings { DesignVersion = 4 }.Normalize();
            LoadProblem = "Your settings could not be read and were reset to defaults. (" + ex.Message + ")";
        }
    }

    public void Save(AppSettings settings)
    {
        settings.Normalize();
        _store.SetState(SettingsKey, JsonSerializer.Serialize(settings, Json.Options));
        _current = settings;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Update(Action<AppSettings> change)
    {
        var copy = Clone(_current);
        change(copy);
        Save(copy);
    }

    public static AppSettings Clone(AppSettings s) => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, Json.Options), Json.Options)!;

    public void ResetAll() => Save(new AppSettings { DesignVersion = 4 }.Normalize());

    public SettingsBag Resolve(Session session) => Resolver.Resolve(session);

    public WorkspaceState LoadWorkspace()
    {
        var json = _store.GetState(WorkspaceKey);
        if (json == null) return new WorkspaceState();
        try { return JsonSerializer.Deserialize<WorkspaceState>(json, Json.Options) ?? new WorkspaceState(); }
        catch (JsonException) { return new WorkspaceState(); }
    }

    public void SaveWorkspace(WorkspaceState state) => _store.SetState(WorkspaceKey, JsonSerializer.Serialize(state, Json.Options));

    /// <summary>Settings backup file (no secrets): app settings only.</summary>
    public string ExportSettingsJson() => JsonSerializer.Serialize(_current, Json.Indented);

    public void ImportSettingsJson(string json)
    {
        if (json.Length > 2 * 1024 * 1024) throw new InvalidDataException("The settings file is too large.");
        AppSettings? s;
        try { s = JsonSerializer.Deserialize<AppSettings>(json, Json.Options); }
        catch (JsonException ex) { throw new InvalidDataException("The file is not a SessionCTRL settings backup: " + ex.Message, ex); }
        if (s == null) throw new InvalidDataException("The file is empty.");
        // Credential references are machine-specific; drop them if they do not exist here.
        if (s.ConnectionDefaults.CredentialId is { } c && _store.GetCredential(c) == null) s.ConnectionDefaults.CredentialId = null;
        if (s.ConnectionDefaults.RdpCredentialId is { } rdp && _store.GetCredential(rdp) == null) s.ConnectionDefaults.RdpCredentialId = null;
        Save(s);
    }
}
