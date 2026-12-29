using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.App.ViewModels;

public enum SettingEditorKind { Toggle, Number, Text, MultilineText, Choice }

public sealed record SettingOption(object? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One inheritable connection setting. <see cref="OwnValue"/> is null when inheriting; the row shows the
/// inherited value and where it comes from, and can be reset back to inheriting.
/// </summary>
public sealed partial class SettingRow : ObservableObject
{
    public override string ToString() => Label ?? "";

    private readonly Func<object?, string> _format;
    private object? _ownValue;
    private object? _inheritedValue;
    private string _inheritedFrom = "Global default";

    public SettingRow(PropertyInfo property, SettingAttribute meta, SettingEditorKind kind, IReadOnlyList<SettingOption>? options, bool allowInherit, Func<object?, string> format)
    {
        Property = property;
        Meta = meta;
        Kind = kind;
        Options = options ?? Array.Empty<SettingOption>();
        AllowInherit = allowInherit;
        _format = format;
    }

    public PropertyInfo Property { get; }
    public SettingAttribute Meta { get; }
    public string Key => Property.Name;
    public string Label => Meta.Label;
    public string Description => Meta.Description;
    public string? Warning => Meta.Warning;
    public string Category => Meta.Category;
    public SettingEditorKind Kind { get; }
    public IReadOnlyList<SettingOption> Options { get; private set; }
    public bool AllowInherit { get; }
    public Type ValueType => Nullable.GetUnderlyingType(Property.PropertyType) ?? Property.PropertyType;

    public event EventHandler? Edited;

    public object? OwnValue
    {
        get => _ownValue;
        set
        {
            if (Equals(_ownValue, value)) return;
            _ownValue = value;
            Error = null;
            RaiseAll();
            Edited?.Invoke(this, EventArgs.Empty);
        }
    }

    public object? Effective => _ownValue ?? _inheritedValue;
    public object? InheritedValue => _inheritedValue;
    public bool IsOverridden => _ownValue != null;
    public bool ShowWarning => Warning != null && Effective is true;

    public string InheritanceText => AllowInherit
        ? IsOverridden ? $"Set here · {_inheritedFrom}: {_format(_inheritedValue)}" : $"Inherited from {_inheritedFrom}"
        : IsOverridden ? $"Changed (default: {_format(_inheritedValue)})" : "Default";

    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isVisible = true;

    public void SetInherited(object? value, string from)
    {
        _inheritedValue = value;
        _inheritedFrom = from;
        RaiseAll();
    }

    public void SetOptions(IReadOnlyList<SettingOption> options)
    {
        Options = options;
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(SelectedOption));
    }

    /// <summary>Sets the value without raising <see cref="Edited"/> (used while loading).</summary>
    public void Load(object? own)
    {
        _ownValue = own;
        RaiseAll();
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(OwnValue));
        OnPropertyChanged(nameof(Effective));
        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(InheritanceText));
        OnPropertyChanged(nameof(BoolValue));
        OnPropertyChanged(nameof(TextValue));
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(ShowWarning));
    }

    // ---- editor bindings ----

    public bool BoolValue
    {
        get => Effective is true;
        set => OwnValue = value;
    }

    public string TextValue
    {
        get => Effective switch
        {
            null => "",
            double d => d.ToString(CultureInfo.CurrentCulture),
            IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
            var o => o.ToString() ?? "",
        };
        set
        {
            if (Kind == SettingEditorKind.Number)
            {
                if (string.IsNullOrWhiteSpace(value)) { OwnValue = null; return; }
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) || (ValueType == typeof(int) && d != Math.Floor(d)))
                {
                    Error = "Enter a whole number.";
                    return;
                }
                if (!double.IsNaN(Meta.Min) && d < Meta.Min || !double.IsNaN(Meta.Max) && d > Meta.Max)
                {
                    Error = $"Enter a value between {Meta.Min:0.##} and {Meta.Max:0.##}.";
                    return;
                }
                OwnValue = ValueType == typeof(int) ? (int)d : d;
            }
            else
            {
                // An empty text box means "inherit".
                OwnValue = string.IsNullOrEmpty(value) ? null : value;
            }
        }
    }

    public SettingOption? SelectedOption
    {
        get => Options.FirstOrDefault(o => Equals(o.Value, Effective)) ?? (Effective == null ? null : Options.FirstOrDefault(o => o.Value is Guid g && g == Guid.Empty));
        set { if (value != null) OwnValue = value.Value; }
    }

    [RelayCommand]
    private void Reset()
    {
        OwnValue = null;
        Error = null;
    }
}

public sealed partial class SettingGroup : ObservableObject
{
    public override string ToString() => Name ?? "";

    public SettingGroup(string name, IEnumerable<SettingRow> rows) { Name = name; Rows = new ObservableCollection<SettingRow>(rows); }
    public string Name { get; }
    public ObservableCollection<SettingRow> Rows { get; }
    [ObservableProperty] private bool _isVisible = true;
    public void Update() => IsVisible = Rows.Any(r => r.IsVisible);
}

/// <summary>Builds and evaluates inheritable setting rows for a session, a folder, or the global defaults.</summary>
public sealed partial class SettingsEditorModel : ObservableObject
{
    private readonly Hub _hub;
    private readonly bool _isGlobal;
    private Guid? _folderId;
    private ConnectionProtocol? _protocol;

    public SettingsEditorModel(Hub hub, SettingsBag own, Guid? folderId, ConnectionProtocol? protocol, bool isGlobal = false, Guid? selfSessionId = null)
    {
        _hub = hub;
        _isGlobal = isGlobal;
        _folderId = folderId;
        _protocol = protocol;
        SelfSessionId = selfSessionId;
        Rows = SettingsBag.Properties.Select(p => CreateRow(p, p.GetCustomAttribute<SettingAttribute>()!)).ToList();
        foreach (var r in Rows)
        {
            r.Load(Normalize(r, r.Property.GetValue(own)));
            r.Edited += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
        RefreshInherited();
        ApplyProtocol();
        Groups = new ObservableCollection<SettingGroup>(Rows.GroupBy(r => r.Category).Select(g => new SettingGroup(g.Key, g)));
        foreach (var g in Groups) g.Update();
    }

    public Guid? SelfSessionId { get; }
    public IReadOnlyList<SettingRow> Rows { get; }
    public ObservableCollection<SettingGroup> Groups { get; }
    public event EventHandler? Changed;

    [ObservableProperty] private string _filter = "";
    partial void OnFilterChanged(string value) => ApplyProtocol();

    public SettingRow? this[string key] => Rows.FirstOrDefault(r => r.Key == key);
    public int OverrideCount => Rows.Count(r => r.IsOverridden);
    public bool HasErrors => Rows.Any(r => r.Error != null);

    private static object? Normalize(SettingRow row, object? v) => v;

    private SettingRow CreateRow(PropertyInfo p, SettingAttribute meta)
    {
        var t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        var allowInherit = !_isGlobal;
        if (t == typeof(bool)) return new SettingRow(p, meta, SettingEditorKind.Toggle, null, allowInherit, FormatValue);
        if (t == typeof(int) || t == typeof(double)) return new SettingRow(p, meta, SettingEditorKind.Number, null, allowInherit, FormatValue);
        if (t.IsEnum)
        {
            var opts = Enum.GetValues(t).Cast<object>().Select(v => new SettingOption(v, Humanize(v.ToString()!))).ToList();
            return new SettingRow(p, meta, SettingEditorKind.Choice, opts, allowInherit, FormatValue);
        }
        if (t == typeof(Guid)) return new SettingRow(p, meta, SettingEditorKind.Choice, GuidOptions(p.Name), allowInherit, FormatValue);
        if (p.Name == nameof(SettingsBag.TerminalScheme))
            return new SettingRow(p, meta, SettingEditorKind.Choice, TerminalSchemes.All.Select(s => new SettingOption(s.Name, s.Name)).ToList(), allowInherit, FormatValue);
        var multi = p.Name is nameof(SettingsBag.StartupCommand) or nameof(SettingsBag.EnvironmentVariables);
        return new SettingRow(p, meta, multi ? SettingEditorKind.MultilineText : SettingEditorKind.Text, null, allowInherit, FormatValue);
    }

    private IReadOnlyList<SettingOption> GuidOptions(string name)
    {
        var list = new List<SettingOption> { new(Guid.Empty, "None") };
        if (name == nameof(SettingsBag.JumpHostSessionId))
        {
            list.AddRange(_hub.Store.Sessions
                .Where(s => s.Protocol == ConnectionProtocol.Ssh && s.Id != SelfSessionId)
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(s => new SettingOption(s.Id, $"{s.Name}  ({s.Host})")));
        }
        else
        {
            list.AddRange(_hub.Store.Credentials.Select(c => new SettingOption(c.Id, $"{c.Name}  · {DescribeKind(c.Kind)}{(c.Username is { Length: > 0 } u ? " · " + u : "")}")));
        }
        return list;
    }

    public static string DescribeKind(CredentialKind k) => k switch
    {
        CredentialKind.Password => "password",
        CredentialKind.PrivateKey => "SSH key",
        CredentialKind.Agent => "SSH agent",
        _ => "ask every time",
    };

    public void RefreshOptions()
    {
        foreach (var r in Rows.Where(r => r.ValueType == typeof(Guid))) r.SetOptions(GuidOptions(r.Key));
    }

    public string FormatValue(object? v) => v switch
    {
        null => "not set",
        true => "On",
        false => "Off",
        Guid g when g == Guid.Empty => "None",
        Guid g => _hub.Store.GetCredential(g)?.Name ?? _hub.Store.GetSession(g)?.Name ?? "(missing)",
        Enum e => Humanize(e.ToString()),
        string s when s.Length == 0 => "empty",
        string s => s.Length > 40 ? s[..40] + "…" : s,
        _ => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "",
    };

    public static string Humanize(string name) => name switch
    {
        "Bpp15" => "15-bit", "Bpp16" => "16-bit", "Bpp24" => "24-bit", "Bpp32" => "32-bit (best)",
        "FitToTab" => "Fit to tab", "FullScreen" => "Full screen", "Fixed" => "Fixed resolution",
        "AutoDetect" => "Auto-detect", "Lan" => "LAN (best quality)",
        "PlayOnThisComputer" => "Play on this computer", "PlayOnRemote" => "Play on remote computer", "DoNotPlay" => "Do not play",
        "WarnAndAsk" => "Warn and ask", "Block" => "Block connection",
        "PublicKey" => "Public key", "Socks4" => "SOCKS4", "Socks5" => "SOCKS5", "Http" => "HTTP CONNECT",
        "Sftp" => "SFTP", "Scp" => "SCP",
        "Off" => "Off", "Always" => "Always", "Detect" => "Detect automatically",
        "Ask" => "Ask first",
        _ => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " "),
    };

    public void SetContext(Guid? folderId, ConnectionProtocol? protocol)
    {
        _folderId = folderId;
        _protocol = protocol;
        RefreshInherited();
        ApplyProtocol();
    }

    public void RefreshInherited()
    {
        if (_isGlobal)
        {
            var defaults = SettingsBag.CreateBuiltInDefaults();
            foreach (var r in Rows) r.SetInherited(r.Property.GetValue(defaults), "Built-in default");
            return;
        }
        var resolved = _hub.Settings.Resolver.ResolveDetailed(_folderId, null);
        foreach (var r in Rows)
        {
            var rv = resolved[r.Key];
            r.SetInherited(rv.Value, rv.Source.ToString());
        }
    }

    private void ApplyProtocol()
    {
        var f = Filter.Trim();
        foreach (var r in Rows)
        {
            var protoOk = _protocol == null || r.Meta.Protocols == null || r.Meta.Protocols.Contains(_protocol.Value);
            var textOk = f.Length == 0 || r.Label.Contains(f, StringComparison.CurrentCultureIgnoreCase) || r.Description.Contains(f, StringComparison.CurrentCultureIgnoreCase);
            r.IsVisible = protoOk && textOk;
        }
        if (Groups != null) foreach (var g in Groups) g.Update();
    }

    /// <summary>Writes the overrides into a fresh bag.</summary>
    public SettingsBag ToBag()
    {
        var bag = new SettingsBag();
        foreach (var r in Rows) r.Property.SetValue(bag, r.OwnValue);
        return bag;
    }

    public void ResetAll()
    {
        foreach (var r in Rows) r.OwnValue = null;
    }
}
