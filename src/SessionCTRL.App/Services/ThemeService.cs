using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.App.Services;

/// <summary>Applies light/dark/high-contrast palettes, accent color, density and motion preferences.</summary>
public sealed class ThemeService
{
    /// <summary>Base font sizes used by literal FontSize values in XAML; every one is scaled by the Font size setting.</summary>
    private static readonly (string Key, double Base)[] ScaledFontSizes =
    {
        ("9", 9), ("9_5", 9.5), ("10", 10), ("10_5", 10.5), ("11", 11), ("11_5", 11.5), ("12", 12), ("12_5", 12.5),
        ("13", 13), ("13_2", 13.2), ("13_5", 13.5), ("14", 14), ("15", 15), ("15_5", 15.5), ("16", 16), ("16_5", 16.5),
        ("17", 17), ("18", 18), ("19", 19), ("20", 20), ("21", 21), ("22", 22), ("24", 24),
    };

    private ResourceDictionary? _palette;
    private ThemeMode _mode = ThemeMode.System;
    private string _accent = "";
    private AppColorScheme _scheme = AppColorScheme.Standard;

    public event EventHandler? ThemeChanged;

    public bool IsDark { get; private set; } = true;

    /// <summary>For mixed schemes: the palette for the title bar, explorer and status bar (null when they match the workspace).</summary>
    public ResourceDictionary? SidePalette { get; private set; }
    public bool IsHighContrast => SystemParameters.HighContrast;
    public bool ReduceMotion { get; private set; }

    public void Initialize()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)
                Application.Current.Dispatcher.BeginInvoke(() => Apply(_mode, _accent));
        };
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
                Application.Current.Dispatcher.BeginInvoke(() => Apply(_mode, _accent));
        };
    }

    public void Apply(AppSettings settings)
    {
        ReduceMotion = settings.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        var res = Application.Current.Resources;
        res["Motion.Enabled"] = !ReduceMotion;
        res["Font.Ui"] = new FontFamily(string.IsNullOrWhiteSpace(settings.UiFontFamily) ? "Segoe UI Variable Text, Segoe UI" : settings.UiFontFamily);
        var scale = settings.FontSize.Scale();
        res["Font.Scale"] = scale;
        res["Row.Height"] = Math.Round((settings.Density == UiDensity.Compact ? 24.0 : 30.0) * scale, 2);
        res["ExplorerQuickMaxHeight"] = Math.Round(86.0 * scale, 2);
        res["Size.Body"] = Math.Round((settings.Density == UiDensity.Compact ? 12.5 : 13.0) * scale, 2);
        res["Size.Small"] = Math.Round(11.5 * scale, 2);
        res["Size.Title"] = Math.Round(20.0 * scale, 2);
        res["Size.Subtitle"] = Math.Round(15.0 * scale, 2);
        foreach (var (key, baseSize) in ScaledFontSizes) res["Fs." + key] = Math.Round(baseSize * scale, 2);
        _scheme = settings.ColorScheme;
        Apply(settings.Theme, settings.AccentColor);
    }

    public void Apply(ThemeMode mode, string accent)
    {
        _mode = mode;
        _accent = accent;
        var def = IsHighContrast ? null : SchemeDefinition.For(_scheme);
        var dark = def?.Dark ?? mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => SystemUsesDarkTheme(),
        };
        IsDark = dark;
        var res = Application.Current.Resources;
        // Scheme defaults apply when no custom accent is set; the accent also tints the sidebar,
        // title bar and Start page hero so every scheme visibly reaches both panes.
        var accentText = def != null && string.IsNullOrWhiteSpace(accent) ? def.Accent : accent;
        var accentColor = ResolveAccent(accentText, dark);
        var baseWindow = def?.Window ?? StandardWindowColor(dark);
        var palette = IsHighContrast ? BuildHighContrast() : BuildPalette(baseWindow, dark, accentColor, def?.PureWhite == true);
        if (def?.Monochrome == true) ApplyMonochrome(palette);
        SidePalette = def?.Side is { } side ? BuildPalette(side.Window, side.Dark, accentColor) : null;
        if (_palette != null) res.MergedDictionaries.Remove(_palette);
        else if (res.MergedDictionaries.Count > 0) res.MergedDictionaries.RemoveAt(0); // the design-time palette from App.xaml
        res.MergedDictionaries.Insert(0, palette);
        _palette = palette;
        if (!IsHighContrast)
        {
            ApplyAccent(res, accentColor, dark);
            if (SidePalette != null) ApplyAccent(SidePalette, accentColor, def!.Side!.Dark);
        }
        else foreach (var k in new[] { "Brush.Accent", "Brush.AccentHover", "Brush.AccentPressed", "Brush.AccentText", "Brush.AccentSoft", "Brush.Focus", "Color.Accent", "Brush.HeroTint" }) res.Remove(k);
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Color StandardWindowColor(bool dark) => dark ? Color.FromRgb(0x0B, 0x14, 0x1D) : Color.FromRgb(0xED, 0xF5, 0xFC);

    private static ResourceDictionary LoadBase(bool dark) => new()
    {
        Source = new Uri(dark ? "pack://application:,,,/SessionCTRL;component/Themes/Colors.Dark.xaml" : "pack://application:,,,/SessionCTRL;component/Themes/Colors.Light.xaml", UriKind.Absolute),
    };

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>
    /// A complete palette derived from one window color: surfaces, borders, text and inputs are steps toward
    /// white or black, so every scheme keeps the same contrast relationships as the built-in light/dark palettes.
    /// The optional accent tints the workspace, title bar, sidebar gradient and cards, so the session library
    /// and the main workspace clearly follow the chosen color scheme. Status and protocol colors come from the
    /// matching built-in palette.
    /// </summary>
    public static ResourceDictionary BuildPalette(Color window, bool dark, Color? accent = null, bool pureWhite = false)
    {
        var d = new ResourceDictionary();
        var baseline = LoadBase(dark);
        foreach (var key in baseline.Keys) d[key] = baseline[key];
        var white = Colors.White;
        var black = Colors.Black;
        void B(string key, Color c) => d[key] = Freeze(new SolidColorBrush(c));
        LinearGradientBrush Grad(Color a, Color b) { var g = new LinearGradientBrush(a, b, 90); g.Freeze(); return g; }
        var tinted = pureWhite ? window : accent is { } a ? Mix(window, a, dark ? 0.045 : 0.055) : window;
        if (dark)
        {
            var ink = Color.FromRgb(0xF2, 0xF4, 0xF8);
            B("Brush.Window", tinted);
            B("Brush.Chrome", Mix(tinted, black, 0.28));
            B("Brush.Surface", Mix(tinted, white, 0.05));
            B("Brush.SurfaceAlt", Mix(tinted, white, 0.08));
            B("Brush.SurfaceRaised", Mix(tinted, white, 0.115));
            B("Brush.Hover", Mix(tinted, white, 0.14));
            B("Brush.Pressed", Mix(tinted, white, 0.185));
            B("Brush.Border", Mix(tinted, white, 0.155));
            B("Brush.BorderStrong", Mix(tinted, white, 0.26));
            B("Brush.Text", Mix(ink, tinted, 0.04));
            B("Brush.TextMuted", Mix(ink, tinted, 0.34));
            B("Brush.TextFaint", Mix(ink, tinted, 0.54));
            B("Brush.Input", Mix(tinted, black, 0.16));
            if (accent is { } da)
            {
                d["Brush.TitleBar"] = Grad(Mix(Mix(tinted, da, 0.16), white, 0.055), Mix(Mix(tinted, da, 0.05), black, 0.25));
                d["Brush.Sidebar"] = Grad(Mix(Mix(tinted, da, 0.22), white, 0.045), Mix(Mix(tinted, da, 0.07), black, 0.24));
            }
            else
            {
                d["Brush.TitleBar"] = Grad(Mix(tinted, white, 0.075), Mix(tinted, black, 0.24));
                d["Brush.Sidebar"] = Grad(Mix(tinted, white, 0.045), Mix(tinted, black, 0.24));
            }
        }
        else
        {
            var ink = Color.FromRgb(0x17, 0x1B, 0x22);
            B("Brush.Window", tinted);
            B("Brush.Chrome", Mix(tinted, black, 0.045));
            var cardBase = accent is { } ca ? Mix(tinted, ca, 0.008) : tinted;
            B("Brush.Surface", Mix(cardBase, white, 0.88));
            B("Brush.SurfaceAlt", Mix(cardBase, white, 0.52));
            B("Brush.SurfaceRaised", Mix(cardBase, white, 0.94));
            B("Brush.Hover", Mix(tinted, black, 0.045));
            B("Brush.Pressed", Mix(tinted, black, 0.09));
            B("Brush.Border", Mix(tinted, black, 0.105));
            B("Brush.BorderStrong", Mix(tinted, black, 0.215));
            B("Brush.Text", Mix(ink, tinted, 0.02));
            B("Brush.TextMuted", Mix(ink, tinted, 0.36));
            B("Brush.TextFaint", Mix(ink, tinted, 0.55));
            B("Brush.Input", Mix(tinted, white, 0.9));
            if (pureWhite)
            {
                // Pure White: truly white workspace and cards; greys only for borders, hover and the light sidebar.
                B("Brush.Chrome", Mix(window, black, 0.025));
                B("Brush.Surface", white);
                B("Brush.SurfaceAlt", Mix(window, black, 0.04));
                B("Brush.SurfaceRaised", white);
                B("Brush.Hover", Mix(window, black, 0.055));
                B("Brush.Pressed", Mix(window, black, 0.105));
                B("Brush.Border", Mix(window, black, 0.115));
                B("Brush.BorderStrong", Mix(window, black, 0.25));
                B("Brush.Input", white);
                d["Brush.TitleBar"] = Grad(white, Mix(window, black, 0.035));
                d["Brush.Sidebar"] = Grad(Mix(window, black, 0.05), Mix(window, black, 0.015));
            }
            else if (accent is { } la)
            {
                d["Brush.TitleBar"] = Grad(Mix(Mix(tinted, la, 0.12), white, 0.62), Mix(Mix(tinted, la, 0.05), black, 0.05));
                d["Brush.Sidebar"] = Grad(Mix(Mix(tinted, la, 0.20), white, 0.28), Mix(Mix(tinted, la, 0.12), white, 0.10));
            }
            else
            {
                d["Brush.TitleBar"] = Grad(Mix(tinted, white, 0.72), Mix(tinted, black, 0.045));
                d["Brush.Sidebar"] = Grad(Mix(tinted, white, 0.62), Mix(tinted, black, 0.035));
            }
        }
        return d;
    }

    /// <summary>Black &amp; white dark scheme: status and protocol colours use readable grayscale shades instead of hues.</summary>
    private static void ApplyMonochrome(ResourceDictionary d)
    {
        void B(string key, Color c) => d[key] = Freeze(new SolidColorBrush(c));
        B("Brush.Success", Color.FromRgb(0xF2, 0xF2, 0xF2));
        B("Brush.SuccessSoft", Color.FromArgb(0x2E, 0xF2, 0xF2, 0xF2));
        B("Brush.Warning", Color.FromRgb(0xCF, 0xCF, 0xCF));
        B("Brush.WarningSoft", Color.FromArgb(0x2B, 0xCF, 0xCF, 0xCF));
        B("Brush.Danger", Color.FromRgb(0xAC, 0xAC, 0xAC));
        B("Brush.DangerSoft", Color.FromArgb(0x30, 0xAC, 0xAC, 0xAC));
        B("Brush.Info", Color.FromRgb(0xD8, 0xD8, 0xD8));
        B("Brush.Protocol.Ssh", Color.FromRgb(0xEC, 0xEC, 0xEC));
        B("Brush.Protocol.Rdp", Color.FromRgb(0xC8, 0xC8, 0xC8));
        B("Brush.Protocol.Sftp", Color.FromRgb(0xA6, 0xA6, 0xA6));
    }

    private static Color ResolveAccent(string accent, bool dark)
    {
        if (!string.IsNullOrWhiteSpace(accent))
        {
            try { return (Color)ColorConverter.ConvertFromString(accent.Trim()); }
            catch (FormatException) { }
        }
        // Default to the SessionCTRL brand blue so the app always looks consistent with its brand assets.
        return dark ? Color.FromRgb(0x5C, 0xB8, 0xF0) : Color.FromRgb(0x22, 0x88, 0xDA);
    }

    private static void ApplyAccent(ResourceDictionary res, Color accent, bool dark)
    {
        static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        var white = Colors.White;
        var black = Colors.Black;
        var luminance = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
        res["Brush.Accent"] = Freeze(new SolidColorBrush(accent));
        res["Brush.AccentHover"] = Freeze(new SolidColorBrush(dark ? Mix(accent, white, 0.15) : Mix(accent, black, 0.12)));
        res["Brush.AccentPressed"] = Freeze(new SolidColorBrush(dark ? Mix(accent, black, 0.15) : Mix(accent, black, 0.25)));
        res["Brush.AccentText"] = Freeze(new SolidColorBrush(luminance > 0.6 ? Color.FromRgb(0x10, 0x14, 0x1A) : white));
        res["Brush.AccentSoft"] = Freeze(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x38 : (byte)0x26, accent.R, accent.G, accent.B)));
        res["Brush.Focus"] = Freeze(new SolidColorBrush(dark ? Mix(accent, white, 0.35) : accent));
        var gradient = new LinearGradientBrush(accent, Mix(accent, white, dark ? 0.36 : 0.28), 45);
        gradient.Freeze();
        res["Brush.AccentGradient"] = gradient;
        byte HeroAlpha(byte max) => dark ? (byte)(max + 0x20) : max;
        var heroTint = new LinearGradientBrush(
            Color.FromArgb(HeroAlpha(0x54), accent.R, accent.G, accent.B),
            Color.FromArgb(HeroAlpha(0x06), accent.R, accent.G, accent.B), 12);
        heroTint.Freeze();
        res["Brush.HeroTint"] = heroTint;
        res["Color.Accent"] = accent;
    }

    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    /// <summary>High contrast uses the user's system colors so Windows contrast themes are honoured.</summary>
    private static ResourceDictionary BuildHighContrast()
    {
        var d = new ResourceDictionary();
        void B(string key, Color c) => d[key] = Freeze(new SolidColorBrush(c));
        B("Brush.Window", SystemColors.WindowColor);
        B("Brush.Chrome", SystemColors.WindowColor);
        B("Brush.Surface", SystemColors.WindowColor);
        B("Brush.SurfaceAlt", SystemColors.WindowColor);
        B("Brush.SurfaceRaised", SystemColors.WindowColor);
        B("Brush.Hover", SystemColors.HighlightColor);
        B("Brush.Pressed", SystemColors.HighlightColor);
        B("Brush.Border", SystemColors.WindowTextColor);
        B("Brush.BorderStrong", SystemColors.WindowTextColor);
        B("Brush.Text", SystemColors.WindowTextColor);
        B("Brush.TextMuted", SystemColors.WindowTextColor);
        B("Brush.TextFaint", SystemColors.GrayTextColor);
        B("Brush.Input", SystemColors.WindowColor);
        B("Brush.Scrim", Color.FromArgb(0x99, 0, 0, 0));
        B("Brush.Success", SystemColors.HotTrackColor);
        B("Brush.Warning", SystemColors.HotTrackColor);
        B("Brush.Danger", SystemColors.HotTrackColor);
        B("Brush.Info", SystemColors.HotTrackColor);
        B("Brush.DangerSoft", SystemColors.WindowColor);
        B("Brush.WarningSoft", SystemColors.WindowColor);
        B("Brush.SuccessSoft", SystemColors.WindowColor);
        B("Brush.Protocol.Ssh", SystemColors.WindowTextColor);
        B("Brush.Protocol.Rdp", SystemColors.WindowTextColor);
        B("Brush.Protocol.Sftp", SystemColors.WindowTextColor);
        B("Brush.Accent", SystemColors.HighlightColor);
        B("Brush.AccentHover", SystemColors.HighlightColor);
        B("Brush.AccentPressed", SystemColors.HighlightColor);
        B("Brush.AccentText", SystemColors.HighlightTextColor);
        B("Brush.AccentSoft", SystemColors.HighlightColor);
        B("Brush.Focus", SystemColors.HotTrackColor);
        B("Brush.TitleBar", SystemColors.WindowColor);
        B("Brush.Sidebar", SystemColors.WindowColor);
        B("Brush.AccentGradient", SystemColors.HighlightColor);
        B("Brush.HeroTint", Colors.Transparent);
        d["Color.Shadow"] = Colors.Transparent;
        return d;
    }

    public static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception) { return false; }
    }

    public string BrushHex(string key)
        => Application.Current.TryFindResource(key) is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : "#000000";
}

/// <summary>A named color scheme: the workspace palette, an optional different sidebar palette, and a default accent.</summary>
public sealed record SchemeDefinition(Color Window, bool Dark, string Accent, SchemePart? Side = null, bool Monochrome = false, bool PureWhite = false)
{
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static SchemeDefinition? For(AppColorScheme scheme) => scheme switch
    {
        AppColorScheme.MidnightBlue => new(C("#0A1430"), true, "#2EA8FF"),
        AppColorScheme.GraphiteEmber => new(C("#16140F"), true, "#FF8A3D"),
        AppColorScheme.Forest => new(C("#0E1A15"), true, "#3FC98A"),
        AppColorScheme.Plum => new(C("#1A1222"), true, "#B884FF"),
        AppColorScheme.Arctic => new(C("#EEF3F8"), false, "#1F74DB"),
        AppColorScheme.Sandstone => new(C("#F6F1E9"), false, "#B85A26"),
        AppColorScheme.Mint => new(C("#EEF6F3"), false, "#0F8A77"),
        AppColorScheme.Pearl => new(C("#F3F4F8"), false, "#4D5BD6"),
        AppColorScheme.Blossom => new(C("#FBF0F4"), false, "#C24B78"),
        AppColorScheme.Lavender => new(C("#F4F1FB"), false, "#6A56D6"),
        AppColorScheme.Ocean => new(C("#ECF4FA"), false, "#0E7FA8"),
        AppColorScheme.Sage => new(C("#F0F5EC"), false, "#568A3A"),
        AppColorScheme.MidnightSidebarLightWorkspace => new(C("#F1F4F9"), false, "#1F7AE0", new SchemePart(C("#0A1430"), true)),
        AppColorScheme.EmberSidebarSandWorkspace => new(C("#F6F1E9"), false, "#C8642D", new SchemePart(C("#1B1611"), true)),
        AppColorScheme.DaySidebarDarkWorkspace => new(C("#121419"), true, "#4C8DFF", new SchemePart(C("#EEF1F5"), false)),
        AppColorScheme.Sunrise => new(C("#FFF3E6"), false, "#D9652B"),
        AppColorScheme.Rosewater => new(C("#FFF0F3"), false, "#C23B63"),
        AppColorScheme.Glacier => new(C("#EEF7FF"), false, "#0B7FD1"),
        AppColorScheme.Seafoam => new(C("#EDF8F5"), false, "#0B8C86"),
        AppColorScheme.Buttercream => new(C("#FFF8E6"), false, "#B7791F"),
        AppColorScheme.Orchid => new(C("#F8F0FF"), false, "#8E44D0"),
        AppColorScheme.Cloud => new(C("#F2F4F7"), false, "#3F6B8A"),
        AppColorScheme.Terracotta => new(C("#FBF1EB"), false, "#B5533C"),
        AppColorScheme.Monochrome => new(C("#070707"), true, "#F2F2F2", Monochrome: true),
        AppColorScheme.Frost => new(C("#F5F7FA"), false, "#3380C4"),
        AppColorScheme.PureWhite => new(C("#FFFFFF"), false, "#111827", PureWhite: true),
        _ => null,
    };
}

public sealed record SchemePart(Color Window, bool Dark);

