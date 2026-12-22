using System.Collections.Concurrent;
using System.Text;
using SessionCTRL.Core.Security;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.Infrastructure.Services;

public sealed record LogLine(DateTimeOffset Time, LogLevelSetting Level, string Category, string Message);

/// <summary>Application log: daily files, size-capped, always redacted. No telemetry is ever sent anywhere.</summary>
public sealed class AppLog : IDisposable
{
    private readonly string _folder;
    private readonly BlockingCollection<string> _queue = new(new ConcurrentQueue<string>(), 10_000);
    private readonly Thread _writer;
    private readonly ConcurrentQueue<LogLine> _recent = new();

    public AppLog(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "SessionCTRL log writer" };
        _writer.Start();
        Prune();
    }

    public LogLevelSetting Level { get; set; } = LogLevelSetting.Information;
    public bool Redact { get; set; } = true;

    public event EventHandler<LogLine>? LineWritten;

    public string CurrentFile => Path.Combine(_folder, $"sessionctrl-{DateTime.Now:yyyyMMdd}.log");

    public IReadOnlyCollection<LogLine> Recent => _recent.ToArray();

    public void Error(string category, string message, Exception? ex = null) => Write(LogLevelSetting.Error, category, ex == null ? message : $"{message}: {Describe(ex)}");
    public void Warn(string category, string message) => Write(LogLevelSetting.Warning, category, message);
    public void Info(string category, string message) => Write(LogLevelSetting.Information, category, message);
    public void Debug(string category, string message) => Write(LogLevelSetting.Debug, category, message);

    public void Write(LogLevelSetting level, string category, string message)
    {
        if (level > Level) return;
        // The application log is always redacted. (The "Redact secrets" setting governs session logs.)
        var text = Redactor.Redact(message);
        var line = new LogLine(DateTimeOffset.Now, level, category, text);
        _recent.Enqueue(line);
        while (_recent.Count > 1000 && _recent.TryDequeue(out _)) { }
        _queue.TryAdd($"{line.Time:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString()[..4].ToUpperInvariant()}] {category}: {text}");
        LineWritten?.Invoke(this, line);
    }

    public static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (sb.Length > 0) sb.Append(" → ");
            sb.Append(e.GetType().Name).Append(": ").Append(e.Message);
        }
        return Redactor.Redact(sb.ToString());
    }

    private void WriteLoop()
    {
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var file = CurrentFile;
                if (File.Exists(file) && new FileInfo(file).Length > 20 * 1024 * 1024) continue; // cap a runaway day
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void Prune()
    {
        try
        {
            foreach (var f in new DirectoryInfo(_folder).GetFiles("sessionctrl-*.log").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14)))
                f.Delete();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
    }
}
