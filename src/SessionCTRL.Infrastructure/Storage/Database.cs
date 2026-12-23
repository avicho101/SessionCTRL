using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SessionCTRL.Infrastructure.Storage;

/// <summary>SQLite access with versioned, transactional schema migrations.</summary>
public sealed class Database
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public Database(string path)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public string Path { get; }

    /// <summary>Ordered migrations. Never edit a shipped migration—append a new one.</summary>
    public static IReadOnlyList<(int Version, string Description, string Sql)> Migrations { get; } = new List<(int, string, string)>
    {
        (1, "Initial schema", """
            CREATE TABLE folders (
                id TEXT PRIMARY KEY,
                parent_id TEXT NULL,
                name TEXT NOT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                is_expanded INTEGER NOT NULL DEFAULT 1,
                defaults_json TEXT NOT NULL DEFAULT '{}',
                notes TEXT NULL
            );
            CREATE TABLE sessions (
                id TEXT PRIMARY KEY,
                folder_id TEXT NULL,
                name TEXT NOT NULL,
                protocol INTEGER NOT NULL,
                host TEXT NOT NULL,
                port INTEGER NULL,
                tags_json TEXT NOT NULL DEFAULT '[]',
                is_favorite INTEGER NOT NULL DEFAULT 0,
                is_template INTEGER NOT NULL DEFAULT 0,
                notes TEXT NULL,
                color_tag TEXT NULL,
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                last_connected_utc TEXT NULL,
                connect_count INTEGER NOT NULL DEFAULT 0,
                settings_json TEXT NOT NULL DEFAULT '{}',
                forwards_json TEXT NOT NULL DEFAULT '[]'
            );
            CREATE INDEX ix_sessions_folder ON sessions(folder_id);
            CREATE TABLE credentials (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                kind INTEGER NOT NULL,
                username TEXT NULL,
                domain TEXT NULL,
                password_secret_id TEXT NULL,
                key_id TEXT NULL,
                notes TEXT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE ssh_keys (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                algorithm TEXT NOT NULL,
                bits INTEGER NOT NULL,
                fingerprint TEXT NOT NULL,
                public_key TEXT NOT NULL,
                certificate TEXT NULL,
                private_secret_id TEXT NOT NULL,
                passphrase_secret_id TEXT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE secrets (
                id TEXT PRIMARY KEY,
                purpose TEXT NOT NULL,
                nonce BLOB NOT NULL,
                tag BLOB NOT NULL,
                ciphertext BLOB NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE known_hosts (
                id TEXT PRIMARY KEY,
                host TEXT NOT NULL,
                port INTEGER NOT NULL,
                algorithm TEXT NOT NULL,
                fingerprint TEXT NOT NULL,
                key_base64 TEXT NOT NULL,
                comment TEXT NULL,
                added_utc TEXT NOT NULL,
                last_seen_utc TEXT NULL,
                UNIQUE(host, port, algorithm)
            );
            CREATE TABLE snippets (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                body TEXT NOT NULL,
                description TEXT NULL,
                append_newline INTEGER NOT NULL DEFAULT 1,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE transfers (
                id TEXT PRIMARY KEY,
                session_id TEXT NOT NULL,
                session_name TEXT NOT NULL,
                direction INTEGER NOT NULL,
                local_path TEXT NOT NULL,
                remote_path TEXT NOT NULL,
                size INTEGER NOT NULL DEFAULT 0,
                transferred INTEGER NOT NULL DEFAULT 0,
                state INTEGER NOT NULL,
                error TEXT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                conflict INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                completed_utc TEXT NULL
            );
            CREATE INDEX ix_transfers_created ON transfers(created_utc);
            CREATE TABLE audit (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts TEXT NOT NULL,
                kind TEXT NOT NULL,
                session_id TEXT NULL,
                session_name TEXT NULL,
                host TEXT NULL,
                message TEXT NOT NULL
            );
            CREATE INDEX ix_audit_ts ON audit(ts);
            CREATE TABLE app_state (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """),
        (2, "Session Wake-on-LAN MAC address", "ALTER TABLE sessions ADD COLUMN mac_address TEXT NULL;"),
        (3, "PowerShell scripts and Shortcuts", """
            CREATE TABLE powershell_scripts (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NULL,
                body TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE shortcuts (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                target TEXT NOT NULL,
                kind INTEGER NOT NULL DEFAULT 0,
                description TEXT NULL,
                name_is_auto INTEGER NOT NULL DEFAULT 0,
                icon_png BLOB NULL,
                thumbnail_png BLOB NULL,
                is_favorite INTEGER NOT NULL DEFAULT 0,
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                last_opened_utc TEXT NULL,
                open_count INTEGER NOT NULL DEFAULT 0
            );
            """),
        (4, "Pin snippets to the terminal snippet bar", "ALTER TABLE snippets ADD COLUMN is_pinned INTEGER NOT NULL DEFAULT 0;"),
        (5, "Folder sync jobs", """
            CREATE TABLE sync_jobs (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                session_id TEXT NOT NULL,
                session_name TEXT NOT NULL,
                direction INTEGER NOT NULL DEFAULT 0,
                local_folder TEXT NOT NULL,
                remote_folder TEXT NOT NULL,
                delete_extras INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                last_run_utc TEXT NULL,
                last_result TEXT NULL
            );
            """),
        (6, "Password vault metadata", """
            ALTER TABLE credentials ADD COLUMN folder TEXT NULL;
            ALTER TABLE credentials ADD COLUMN tags_json TEXT NOT NULL DEFAULT '[]';
            ALTER TABLE credentials ADD COLUMN url TEXT NULL;
            ALTER TABLE credentials ADD COLUMN is_favorite INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE credentials ADD COLUMN created_utc TEXT NULL;
            ALTER TABLE credentials ADD COLUMN password_changed_utc TEXT NULL;
            ALTER TABLE credentials ADD COLUMN last_used_utc TEXT NULL;
            """),
        (7, "KeePass entry links", "ALTER TABLE credentials ADD COLUMN keepass_uuid TEXT NULL;"),
        (8, "Session device identification (Cisco router/switch icon)", """
            ALTER TABLE sessions ADD COLUMN device_kind INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE sessions ADD COLUMN detected_device INTEGER NOT NULL DEFAULT 0;
            """),
        (9, "Shortcut categories", "ALTER TABLE shortcuts ADD COLUMN category TEXT NULL;"),
    };

    public static int LatestVersion => Migrations[^1].Version;

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Applies pending migrations. Returns the number applied. A backup is taken before upgrading an existing database.</summary>
    public int Migrate(string? backupFolder = null)
    {
        using var c = Open();
        Exec(c, "PRAGMA journal_mode = WAL;");
        Exec(c, "CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL, applied_utc TEXT NOT NULL, description TEXT NOT NULL);");
        var current = Convert.ToInt32(Scalar(c, "SELECT IFNULL(MAX(version), 0) FROM schema_version;"), CultureInfo.InvariantCulture);
        if (current > LatestVersion)
            throw new InvalidOperationException($"The database was created by a newer SessionCTRL (schema {current}). Update SessionCTRL to open it.");

        var pending = Migrations.Where(m => m.Version > current).ToList();
        if (pending.Count == 0) return 0;

        if (current > 0 && backupFolder != null)
        {
            Directory.CreateDirectory(backupFolder);
            var backup = System.IO.Path.Combine(backupFolder, $"sessionctrl-schema{current}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            using var dest = new SqliteConnection($"Data Source={backup}");
            dest.Open();
            c.BackupDatabase(dest);
        }

        foreach (var m in pending)
        {
            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = m.Sql;
                cmd.ExecuteNonQuery();
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO schema_version (version, applied_utc, description) VALUES ($v, $t, $d);";
                cmd.Parameters.AddWithValue("$v", m.Version);
                cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$d", m.Description);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return pending.Count;
    }

    public int GetSchemaVersion()
    {
        using var c = Open();
        return Convert.ToInt32(Scalar(c, "SELECT IFNULL(MAX(version), 0) FROM schema_version;"), CultureInfo.InvariantCulture);
    }

    /// <summary>Checks file integrity (used at startup to detect corruption).</summary>
    public bool CheckIntegrity()
    {
        try
        {
            using var c = Open();
            return string.Equals(Scalar(c, "PRAGMA quick_check;") as string, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException) { return false; }
    }

    public void BackupTo(string file)
    {
        using var c = Open();
        if (File.Exists(file)) File.Delete(file);
        using var dest = new SqliteConnection($"Data Source={file};Pooling=False");
        dest.Open();
        c.BackupDatabase(dest);
    }

    /// <summary>Runs a write operation serialized against other writes, inside a transaction.</summary>
    public async Task WriteAsync(Action<SqliteConnection, SqliteTransaction> work, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var c = Open();
                using var tx = c.BeginTransaction();
                work(c, tx);
                tx.Commit();
            }, ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public void Write(Action<SqliteConnection, SqliteTransaction> work)
    {
        _writeLock.Wait();
        try
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            work(c, tx);
            tx.Commit();
        }
        finally { _writeLock.Release(); }
    }

    public T Read<T>(Func<SqliteConnection, T> work)
    {
        using var c = Open();
        return work(c);
    }

    public static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd.ExecuteScalar();
    }

    public static List<T> Query<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}

internal static class ReaderExtensions
{
    public static string? Str(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetString(i); }
    public static string S(this SqliteDataReader r, string col) => r.Str(col) ?? "";
    public static Guid G(this SqliteDataReader r, string col) => Guid.Parse(r.S(col));
    public static Guid? GN(this SqliteDataReader r, string col) => r.Str(col) is { } s && Guid.TryParse(s, out var g) ? g : null;
    public static int I(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : r.GetInt32(i); }
    public static int? IN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : r.GetInt32(i); }
    public static long L(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? 0 : r.GetInt64(i); }
    public static bool B(this SqliteDataReader r, string col) => r.I(col) != 0;
    public static DateTimeOffset D(this SqliteDataReader r, string col) => DateTimeOffset.TryParse(r.S(col), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTimeOffset.MinValue;
    public static DateTimeOffset? DN(this SqliteDataReader r, string col) => r.Str(col) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;
    public static byte[] Blob(this SqliteDataReader r, string col) => (byte[])r[col];
    public static byte[]? BlobN(this SqliteDataReader r, string col) { var i = r.GetOrdinal(col); return r.IsDBNull(i) ? null : (byte[])r[i]; }
    public static string Iso(this DateTimeOffset d) => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static object Db(this DateTimeOffset? d) => d is { } v ? v.Iso() : DBNull.Value;
    public static object Db(this Guid? g) => g is { } v ? v.ToString() : DBNull.Value;
}
