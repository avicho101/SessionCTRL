using Microsoft.Data.Sqlite;
using SessionCTRL.Core;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class SshWorkspaceTests
{
    [Fact]
    public void PinnedSnippetsPersistAcrossReload()
    {
        using var env = new TestEnv();
        var pinned = new Snippet { Name = "Disk usage", Body = "df -h", IsPinned = true };
        var plain = new Snippet { Name = "Uptime", Body = "uptime" };
        env.Store.SaveSnippet(pinned);
        env.Store.SaveSnippet(plain);

        var fresh = new DataStore(new Database(env.DbPath));
        fresh.Load();
        Assert.True(fresh.Snippets.Single(s => s.Name == "Disk usage").IsPinned);
        Assert.False(fresh.Snippets.Single(s => s.Name == "Uptime").IsPinned);

        var stored = fresh.Snippets.Single(s => s.Name == "Disk usage");
        stored.IsPinned = false;
        fresh.SaveSnippet(stored);
        var again = new DataStore(new Database(env.DbPath));
        again.Load();
        Assert.All(again.Snippets, s => Assert.False(s.IsPinned));
    }

    [Fact]
    public void SchemaMigrationAddsPinnedColumnToExistingSnippetTable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sessionctrl-tests-mig-{Guid.NewGuid():N}.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE schema_version (version INTEGER NOT NULL, applied_utc TEXT NOT NULL, description TEXT NOT NULL);
                    INSERT INTO schema_version VALUES (3, '2026-01-01T00:00:00Z', 'prior');
                    CREATE TABLE snippets (id TEXT PRIMARY KEY, name TEXT NOT NULL, body TEXT NOT NULL, description TEXT NULL, append_newline INTEGER NOT NULL DEFAULT 1, updated_utc TEXT NOT NULL);
                    INSERT INTO snippets VALUES ('11111111-1111-1111-1111-111111111111', 'old', 'uptime', NULL, 1, '2026-01-01T00:00:00Z');
                    CREATE TABLE credentials (id TEXT PRIMARY KEY, name TEXT NOT NULL, kind INTEGER NOT NULL, username TEXT NULL, domain TEXT NULL, password_secret_id TEXT NULL, key_id TEXT NULL, notes TEXT NULL, updated_utc TEXT NOT NULL);
                    CREATE TABLE sessions (id TEXT PRIMARY KEY, name TEXT NOT NULL);
                    CREATE TABLE shortcuts (id TEXT PRIMARY KEY, name TEXT NOT NULL);
                    """;
                cmd.ExecuteNonQuery();
            }
            var db = new Database(path);
            Assert.Equal(6, db.Migrate()); // pin column (4) + sync jobs (5) + vault metadata (6) + KeePass links (7) + device identification (8) + shortcut categories (9)
            Assert.Equal(9, db.GetSchemaVersion());
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT is_pinned FROM snippets WHERE name = 'old';";
                Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public void ShellQuoteMakesDroppedRemotePathsSafeForThePrompt()
    {
        Assert.Equal("'/home/me/report.txt'", EnvironmentVariableParser.ShellQuote("/home/me/report.txt"));
        Assert.Equal("'/home/me/it'\\''s here.txt'", EnvironmentVariableParser.ShellQuote("/home/me/it's here.txt"));
    }

    [Fact]
    public void CombineRemoteBuildsUploadedDestinationPaths()
    {
        Assert.Equal("/home/me/report.txt", Core.Transfers.SafeNames.CombineRemote("/home/me", "report.txt"));
        Assert.Equal("/home/me/report.txt", Core.Transfers.SafeNames.CombineRemote("/home/me/", "report.txt"));
        Assert.Equal("/report.txt", Core.Transfers.SafeNames.CombineRemote("/", "report.txt"));
    }
}
