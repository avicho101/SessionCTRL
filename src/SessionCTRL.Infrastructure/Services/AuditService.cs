using SessionCTRL.Core.Models;
using SessionCTRL.Core.Security;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Services;

/// <summary>Local activity history. Messages are redacted before they are written; secrets are never recorded.</summary>
public sealed class AuditService
{
    private readonly Database _db;

    public AuditService(Database db) { _db = db; }

    public event EventHandler<AuditEntry>? Added;

    public void Record(AuditKind kind, string message, Session? session = null, string? host = null)
    {
        var entry = new AuditEntry
        {
            Kind = kind,
            Message = Redactor.Redact(message),
            SessionId = session?.Id,
            SessionName = session?.Name,
            Host = host ?? session?.Host,
        };
        _ = _db.WriteAsync((c, tx) => Database.Exec(c,
            "INSERT INTO audit (ts, kind, session_id, session_name, host, message) VALUES ($t, $k, $s, $n, $h, $m);", tx,
            ("$t", entry.TimestampUtc.Iso()), ("$k", kind.ToString()), ("$s", entry.SessionId?.ToString()), ("$n", entry.SessionName),
            ("$h", entry.Host), ("$m", entry.Message)));
        Added?.Invoke(this, entry);
    }

    public IReadOnlyList<AuditEntry> Recent(int limit = 500, string? filter = null) => _db.Read(c => Database.Query(c,
        "SELECT * FROM audit WHERE ($f IS NULL OR message LIKE $f OR session_name LIKE $f OR host LIKE $f OR kind LIKE $f) ORDER BY id DESC LIMIT $l;",
        r => new AuditEntry
        {
            Id = r.L("id"), TimestampUtc = r.D("ts"), Kind = Enum.TryParse<AuditKind>(r.S("kind"), out var k) ? k : AuditKind.Security,
            SessionId = r.GN("session_id"), SessionName = r.Str("session_name"), Host = r.Str("host"), Message = r.S("message"),
        }, ("$f", string.IsNullOrWhiteSpace(filter) ? null : "%" + filter.Trim() + "%"), ("$l", limit)));

    public int Prune(int retentionDays)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays).Iso();
        var n = 0;
        _db.Write((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM audit WHERE ts < $c;";
            cmd.Parameters.AddWithValue("$c", cutoff);
            n = cmd.ExecuteNonQuery();
        });
        return n;
    }

    public void Clear() => _db.Write((c, tx) => Database.Exec(c, "DELETE FROM audit;", tx));
}
