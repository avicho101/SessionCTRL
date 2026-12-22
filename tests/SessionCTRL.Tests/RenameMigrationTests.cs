using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class RenameMigrationTests
{
    [Fact]
    public void MigratesLegacyDataFolderOnFirstStart()
    {
        using var dir = new TempDir("mig");
        var legacy = dir.Combine("RemoteHub");
        var fresh = dir.Combine("SessionCTRL");
        Directory.CreateDirectory(Path.Combine(legacy, "logs"));
        Directory.CreateDirectory(Path.Combine(legacy, "webview"));
        File.WriteAllText(Path.Combine(legacy, "remotehub.db"), "legacy-db");
        File.WriteAllText(Path.Combine(legacy, "remotehub.db-wal"), "legacy-wal");
        File.WriteAllText(Path.Combine(legacy, "logs", "app.log"), "log line");
        File.WriteAllText(Path.Combine(legacy, "webview", "cache.bin"), "skip me");

        Assert.True(AppPaths.MigrateLegacyData(legacy, fresh));

        Assert.True(File.Exists(Path.Combine(fresh, "sessionctrl.db")));
        Assert.True(File.Exists(Path.Combine(fresh, "sessionctrl.db-wal")));
        Assert.False(File.Exists(Path.Combine(fresh, "remotehub.db")));
        Assert.Equal("legacy-db", File.ReadAllText(Path.Combine(fresh, "sessionctrl.db")));
        Assert.Equal("log line", File.ReadAllText(Path.Combine(fresh, "logs", "app.log")));
        Assert.False(Directory.Exists(Path.Combine(fresh, "webview")));
        // The old folder stays behind as a backup.
        Assert.True(File.Exists(Path.Combine(legacy, "remotehub.db")));

        // A second start does nothing and never overwrites the new location.
        File.WriteAllText(Path.Combine(legacy, "remotehub.db"), "changed");
        Assert.False(AppPaths.MigrateLegacyData(legacy, fresh));
        Assert.Equal("legacy-db", File.ReadAllText(Path.Combine(fresh, "sessionctrl.db")));
    }

    [Fact]
    public void MigratesDatabaseInRelocatedCustomFolderWithoutRemovingOriginal()
    {
        using var dir = new TempDir("mig");
        var custom = dir.Combine("custom-data");
        Directory.CreateDirectory(custom);
        File.WriteAllText(Path.Combine(custom, "remotehub.db"), "db");
        File.WriteAllText(Path.Combine(custom, "remotehub.db-shm"), "shm");

        Assert.True(AppPaths.MigrateDatabaseFile(custom, deleteOld: false));
        Assert.Equal("db", File.ReadAllText(Path.Combine(custom, "sessionctrl.db")));
        Assert.True(File.Exists(Path.Combine(custom, "sessionctrl.db-shm")));
        Assert.True(File.Exists(Path.Combine(custom, "remotehub.db")));
    }

    [Fact]
    public void DoesNotMigrateWhenLegacyFolderHasNoData()
    {
        using var dir = new TempDir("mig");
        var legacy = dir.Combine("RemoteHub");
        var fresh = dir.Combine("SessionCTRL");
        Directory.CreateDirectory(legacy);
        Assert.False(AppPaths.MigrateLegacyData(legacy, fresh));
        Assert.False(Directory.Exists(fresh));
    }
}
