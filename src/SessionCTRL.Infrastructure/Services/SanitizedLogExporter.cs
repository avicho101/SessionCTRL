using System.Text;
using SessionCTRL.Core.Security;

namespace SessionCTRL.Infrastructure.Services;

public sealed record SanitizedLogExportInput(
    IReadOnlyList<string> Files,
    bool VisibleOnly,
    string VisibleFileName,
    IReadOnlyList<string> VisibleLines,
    LogSanitizationOptions Options,
    KnownLogTerms KnownTerms);

public sealed record SanitizedLogExportResult(bool Ok, string Text, string Summary);

/// <summary>Builds the shareable, sanitized text of one or more application log files.</summary>
public static class SanitizedLogExporter
{
    public static SanitizedLogExportResult Build(SanitizedLogExportInput request, DateTime? now = null)
    {
        var sanitizer = new LogSanitizer(request.Options, request.KnownTerms);
        var sb = new StringBuilder();
        var filesProcessed = 0;
        var lines = 0;
        var stamp = (now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm");
        if (request.VisibleOnly)
        {
            filesProcessed = 1;
            sb.AppendLine($"# SessionCTRL sanitized log export - visible filtered lines ({request.VisibleFileName}) - {stamp}");
            sb.AppendLine("# Sensitive values are replaced with numbered placeholders (e.g. [IP-1], [HOST-1], [USER-1]); no mapping is included.");
            foreach (var line in request.VisibleLines)
            {
                if (line.Length == 0) continue;
                sb.AppendLine(sanitizer.SanitizeLine(line));
                lines++;
            }
        }
        else
        {
            sb.AppendLine($"# SessionCTRL sanitized log export - {request.Files.Count} log file(s) - {stamp}");
            sb.AppendLine("# Sensitive values are replaced with numbered placeholders (e.g. [IP-1], [HOST-1], [USER-1]); no mapping is included.");
            var unreadable = new List<string>();
            foreach (var file in request.Files)
            {
                if (!File.Exists(file)) { unreadable.Add(Path.GetFileName(file)); continue; }
                try
                {
                    sb.AppendLine($"# ==== {Path.GetFileName(file)} ====");
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    while (reader.ReadLine() is { } raw)
                    {
                        if (raw.Length == 0) continue;
                        sb.AppendLine(sanitizer.SanitizeLine(raw));
                        lines++;
                    }
                    filesProcessed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unreadable.Add(Path.GetFileName(file));
                }
            }
            if (filesProcessed == 0) return new SanitizedLogExportResult(false, "", "None of the selected log files could be read.");
            if (unreadable.Count > 0) sb.AppendLine("# Could not read: " + string.Join(", ", unreadable.Select(n => sanitizer.SanitizeLine(n))));
        }
        if (lines == 0) return new SanitizedLogExportResult(false, "", "The selected logs contain no lines to export.");
        var summary = $"{lines:N0} line{(lines == 1 ? "" : "s")} from {filesProcessed} file{(filesProcessed == 1 ? "" : "s")}; {sanitizer.Report.Summary}";
        return new SanitizedLogExportResult(true, sb.ToString(), summary);
    }
}
