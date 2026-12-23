using ADUserStatus.Core;
using System.Text.Json;

namespace ADUserStatus.Core.Services;

public sealed record AuditEntry(DateTime Time, string Operator, string Action, string Target, bool Success, string? Details);

/// <summary>Append-only local log of every administrative action performed with the tool (JSON lines).</summary>
public sealed class AuditLog
{
    private readonly object _lock = new();
    public string FilePath { get; }

    public AuditLog(string? filePath = null)
    {
        FilePath = filePath ?? AppPaths.File("audit.log");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
    }

    public event Action<AuditEntry>? Written;

    public AuditEntry Write(string action, string target, bool success, string? details = null)
    {
        var entry = new AuditEntry(DateTime.Now, $"{Environment.UserDomainName}\\{Environment.UserName}", action, target, success, details);
        lock (_lock) File.AppendAllText(FilePath, JsonSerializer.Serialize(entry) + Environment.NewLine);
        Written?.Invoke(entry);
        return entry;
    }

    public IReadOnlyList<AuditEntry> ReadAll()
    {
        lock (_lock)
        {
            if (!File.Exists(FilePath)) return Array.Empty<AuditEntry>();
            return File.ReadAllLines(FilePath)
                .Select(l => { try { return JsonSerializer.Deserialize<AuditEntry>(l); } catch { return null; } })
                .Where(e => e != null).Cast<AuditEntry>()
                .OrderByDescending(e => e.Time).ToList();
        }
    }
}
