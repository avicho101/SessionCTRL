namespace SessionCTRL.Core.Shell;

/// <summary>Font-size zoom math shared by the terminal toolbar, shortcuts, command palette and tests.</summary>
public static class TerminalZoom
{
    public const double MinFontSize = 6;
    public const double MaxFontSize = 48;
    public const double DefaultFontSize = 13;
    public const double Step = 1;

    public static double Clamp(double fontSize)
    {
        if (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0) return DefaultFontSize;
        var rounded = Math.Round(fontSize, 1);
        return Math.Clamp(rounded, MinFontSize, MaxFontSize);
    }

    /// <summary>Returns the font size after adding or subtracting <paramref name="steps"/> (1 pt each), clamped to 6–48.</summary>
    public static double Adjust(double current, int steps) => Clamp((current is > 0 ? current : DefaultFontSize) + steps * Step);

    public static double Reset() => DefaultFontSize;

    /// <summary>Zoom percentage relative to the built-in 13 pt default (13 → 100%, 26 → 200%).</summary>
    public static int Percent(double fontSize, double baseline = DefaultFontSize)
    {
        if (baseline <= 0 || double.IsNaN(baseline)) baseline = DefaultFontSize;
        return (int)Math.Round(Clamp(fontSize) / baseline * 100, MidpointRounding.AwayFromZero);
    }

    public static string FormatPercent(double fontSize) => Percent(fontSize).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
}
