using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace ADUserStatus.Infrastructure;

/// <summary>
/// Runtime localisation (English / Hebrew). XAML binds through <see cref="TExtension"/>;
/// code calls <see cref="T"/> / <see cref="F"/>. Switching raises PropertyChanged("Item[]") so every
/// binding updates live, and <see cref="Changed"/> so view-models can rebuild computed texts.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();
    public static readonly string[] Supported = { "en", "he" };

    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");
    private static readonly CultureInfo He = CultureInfo.GetCultureInfo("he-IL");

    public string Lang { get; private set; } = "en";
    public bool IsHebrew => Lang == "he";
    public FlowDirection Flow => IsHebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public CultureInfo Culture => IsHebrew ? He : En;
    /// <summary>Label of the toggle button: the *other* language, written in that language.</summary>
    public string OtherLanguageName => IsHebrew ? "English" : "עברית";

    public string this[string key] => Strings.Get(key, Lang);

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;

    public void Set(string? lang)
    {
        lang = lang?.Trim().ToLowerInvariant() switch { "he" or "he-il" or "iw" or "hebrew" => "he", _ => "en" };
        if (lang == Lang) return;
        Lang = lang;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        foreach (var p in new[] { "Item[]", nameof(Lang), nameof(IsHebrew), nameof(Flow), nameof(Culture), nameof(OtherLanguageName) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        Changed?.Invoke();
    }

    public void Toggle() => Set(IsHebrew ? "en" : "he");

    /// <summary>Asks view-models to rebuild computed texts/colours (used after a theme change).</summary>
    public void Refresh() => Changed?.Invoke();

    public static string T(string key) => I[key];

    public static string F(string key, params object?[] args) => string.Format(I.Culture, I[key], args);

    /// <summary>Translates a runtime English value (session state, audit action, test name…) if it is in the table.</summary>
    public static string FromEnglish(string? english) =>
        english is null ? "" : Strings.KeyForEnglish(english) is { } k ? I[k] : english;
}

/// <summary>{l:T Key} – live-updating localised string.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string key) => Key = key;
    [ConstructorArgument("key")] public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.I, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}

/// <summary>Converter wrapper around <see cref="Loc.FromEnglish"/> for values produced by the Core library.</summary>
public sealed class LocValueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Loc.FromEnglish(value?.ToString());
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Formats technical values (durations, test details, audit targets). Used together with the "LtrCell" style,
/// which renders them left-to-right so punctuation is not reordered when the UI is right-to-left.
/// </summary>
public sealed class LtrTextConverter : IValueConverter
{
    public string? Format { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? "" : Format is null ? value.ToString() ?? "" : string.Format(CultureInfo.InvariantCulture, Format, value);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
