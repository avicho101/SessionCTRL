using System.Text;
using SessionCTRL.Core.Security;

namespace SessionCTRL.Infrastructure.Ssh;

/// <summary>Writes terminal output to a plain-text log with ANSI codes stripped and secrets redacted.</summary>
public sealed class SessionLogWriter : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly TerminalLogRedactor _redactor = new();
    private readonly bool _redact;
    private readonly object _gate = new();

    public SessionLogWriter(string folder, string sessionName, bool redact)
    {
        Directory.CreateDirectory(folder);
        var safe = string.Concat(sessionName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (safe.Length > 60) safe = safe[..60];
        FilePath = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{safe}.log");
        _writer = new StreamWriter(new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = false };
        _redact = redact;
        _writer.WriteLine($"# SessionCTRL session log — {sessionName} — started {DateTimeOffset.Now:O}");
    }

    public string FilePath { get; }

    public void Append(ReadOnlySpan<byte> data)
    {
        var chars = new char[_decoder.GetCharCount(data, flush: false)];
        _decoder.GetChars(data, chars, flush: false);
        var text = TerminalLogRedactor.StripAnsi(new string(chars)).Replace("\r\n", "\n").Replace('\r', '\n');
        if (_redact) text = _redactor.Process(text);
        lock (_gate)
        {
            _writer.Write(text);
            _writer.Flush();
        }
    }

    public void Note(string line)
    {
        lock (_gate)
        {
            _writer.WriteLine();
            _writer.WriteLine($"# {DateTimeOffset.Now:O} {line}");
            _writer.Flush();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _writer.WriteLine($"\n# ended {DateTimeOffset.Now:O}"); } catch (IOException) { }
            _writer.Dispose();
        }
    }

    /// <summary>Deletes logs beyond the retention period and the size budget (oldest first).</summary>
    public static int Prune(string folder, int retentionDays, long maxBytes)
    {
        if (!Directory.Exists(folder)) return 0;
        var deleted = 0;
        var files = new DirectoryInfo(folder).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-retentionDays) || total > maxBytes)
            {
                try { f.Delete(); deleted++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        return deleted;
    }
}
