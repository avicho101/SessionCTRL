using System.Text;
using System.Text.RegularExpressions;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.Infrastructure.Services;

/// <summary>Formats, parses and reads the redacted application log files (one line per entry).</summary>
public static class AppLogText
{
    private static readonly Regex Entry = new(@"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) \[(?<level>[A-Za-z]+)\] (?<category>[^:]*): ?(?<message>.*)$", RegexOptions.Compiled);

    public static string LevelTag(LogLevelSetting level) => level switch
    {
        LogLevelSetting.Error => "ERRO",
        LogLevelSetting.Warning => "WARN",
        LogLevelSetting.Information => "INFO",
        _ => "DEBU",
    };

    public static string Format(LogLine line)
        => $"{line.Time:yyyy-MM-dd HH:mm:ss.fff} [{LevelTag(line.Level)}] {line.Category}: {line.Message}";

    public static bool TryParseLine(string? text, out LogLine line)
    {
        line = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = Entry.Match(text);
        if (!match.Success) return false;
        if (!DateTime.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var time)) return false;
        var level = match.Groups["level"].Value.ToUpperInvariant() switch
        {
            "ERRO" or "ERROR" or "ERR" => LogLevelSetting.Error,
            "WARN" or "WARNING" => LogLevelSetting.Warning,
            "DEBU" or "DEBUG" or "DBG" => LogLevelSetting.Debug,
            "INFO" or "INFORMATION" => LogLevelSetting.Information,
            _ => LogLevelSetting.Information,
        };
        line = new LogLine(new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Local)), level, match.Groups["category"].Value, match.Groups["message"].Value);
        return true;
    }

    /// <summary>Reads up to <paramref name="maxLines"/> complete lines from a log file that may still be open for writing.</summary>
    public static IReadOnlyList<LogLine> ReadTail(string path, int maxLines, out int totalLines)
    {
        totalLines = 0;
        if (maxLines <= 0) maxLines = 1;
        if (!File.Exists(path)) return Array.Empty<LogLine>();
        var tail = new Queue<LogLine>(Math.Min(maxLines, 4096));
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            totalLines++;
            if (!TryParseLine(raw, out var line))
                line = new LogLine(DateTimeOffset.MinValue, LogLevelSetting.Information, "", raw.Trim());
            if (tail.Count >= maxLines) tail.Dequeue();
            tail.Enqueue(line);
        }
        return tail.ToArray();
    }
}
