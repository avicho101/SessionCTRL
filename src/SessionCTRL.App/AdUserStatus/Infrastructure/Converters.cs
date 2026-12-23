using System.Globalization;
using System.Windows.Data;

namespace ADUserStatus.Infrastructure;

public enum Tone { Normal, Good, Warn, Bad, Neutral, Accent }

/// <summary>One "Label : Value" row in a status card. Tone is styled in XAML so it follows the session theme.</summary>
public sealed record InfoRow(string Label, string Value, Tone Tone = Tone.Normal, string? Hint = null);

public sealed record StatusChip(string Text, Tone Tone, string Icon);

public sealed record ResetPasswordRequest(string Password, bool MustChange, bool Unlock);

/// <summary>Async dialogs used by the AD-UserStatus view models, implemented with SessionCTRL's own dialog service.</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText, bool danger);
    Task ErrorAsync(string title, string message);
    Task InfoAsync(string title, string message);
    Task<ResetPasswordRequest?> ResetPasswordAsync(string displayName, string sam, bool isLocked);
}

public sealed class AdDateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is DateTime d ? Fmt.Date(d) : "-";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AdSpanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is TimeSpan t ? Fmt.Span(t) : "-";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Two-way int ? bool for radio tiles: ConverterParameter is the page/filter index.</summary>
public sealed class AdIndexToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter as string, out var p) && i == p;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && int.TryParse(parameter as string, out var p) ? p : System.Windows.Data.Binding.DoNothing;
}

public sealed class AdDateSecondsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime d ? d.ToString("dd MMM yyyy  HH:mm:ss", Loc.I.Culture) : "-";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public static class Fmt
{
    public static string Date(DateTime? d) => d is { } x ? x.ToString("dd MMM yyyy  HH:mm", Loc.I.Culture) : "-";

    public static string Relative(DateTime? d)
    {
        if (d is not { } x) return "";
        var diff = DateTime.Now - x;
        var future = diff < TimeSpan.Zero;
        var a = future ? -diff : diff;
        static string P(int n, string one, string many) => n == 1 ? Loc.T(one) : Loc.F(many, n);
        string s = a.TotalMinutes < 1 ? Loc.T("Rel.Moments") :
                   a.TotalHours < 1 ? Loc.F("Rel.Min", (int)a.TotalMinutes) :
                   a.TotalDays < 1 ? Loc.F("Rel.Hours", (int)a.TotalHours) :
                   a.TotalDays < 60 ? P((int)a.TotalDays, "Rel.Day1", "Rel.Days") :
                   a.TotalDays < 730 ? P((int)(a.TotalDays / 30), "Rel.Month1", "Rel.Months") : P((int)(a.TotalDays / 365), "Rel.Year1", "Rel.Years");
        return Loc.F(future ? "Rel.In" : "Rel.Ago", s);
    }

    public static string DateRel(DateTime? d) => d is null ? "-" : $"{Date(d)}   ·   {Relative(d)}";

    public static string Span(TimeSpan t) =>
        t.TotalDays >= 1 ? Loc.F("Span.DH", (int)t.TotalDays, t.Hours)
        : t.TotalHours >= 1 ? Loc.F("Span.HM", (int)t.TotalHours, t.Minutes)
        : Loc.F("Span.M", (int)t.TotalMinutes);

    /// <summary>Policy durations such as lockoutDuration.</summary>
    public static string Duration(TimeSpan span)
    {
        if (span == TimeSpan.MaxValue) return Loc.T("Dur.Forever");
        if (span.TotalDays >= 1) return Loc.F("Dur.DH", (int)span.TotalDays, span.Hours);
        if (span.TotalHours >= 1) return Loc.F("Dur.HM", (int)span.TotalHours, span.Minutes);
        if (span.TotalMinutes >= 1) return Loc.F("Dur.Min", (int)span.TotalMinutes);
        return Loc.F("Dur.Sec", Math.Max(0, (int)span.TotalSeconds));
    }
}
