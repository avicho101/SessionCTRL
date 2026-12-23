using KpDatabase = DgNet.Keepass.Database;
using Entry = DgNet.Keepass.Entry;
using EntryString = DgNet.Keepass.EntryString;
using Group = DgNet.Keepass.Group;
using KeyFile = DgNet.Keepass.KeyFile;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class KeePassSyncTests
{
    private static KeePassSyncItem Item(
        Guid? id = null,
        string name = "Web admin",
        string? user = "admin",
        string? password = "S3cret!Pass",
        string? url = "https://web.example.com/login",
        string? notes = "Primary web console",
        string? folder = "Work/Production",
        string[]? tags = null,
        bool favorite = true,
        string? keepassUuid = null)
        => new(id ?? Guid.NewGuid(), name, user, password, url, notes, folder, tags ?? new[] { "web", "prod" }, favorite, keepassUuid);

    private static void SetString(Entry entry, string key, string value)
    {
        if (entry.Strings.TryGetValue(key, out var existing) && existing != null) existing.Value = value;
        else entry.Strings[key] = new EntryString { Value = value };
    }

    [Fact]
    public void SyncCreatesDatabaseWithGroupsTagsFavoriteAndLinks()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "new-vault.kdbx");
        var id1 = Guid.NewGuid(); var id2 = Guid.NewGuid();
        var items = new[]
        {
            Item(id1, "Web admin", "admin", "S3cret!Pass", "https://web.example.com/login", "Line one\nLine two — ünicode", "Work/Production", new[] { "web", "prod" }, true),
            Item(id2, "Router", "root", "toor", "", "", null, Array.Empty<string>(), false),
        };

        var result = KeePassSync.Sync(path, "master-pass", null, items, createIfMissing: true, importNewEntries: false);
        Assert.True(result.DatabaseCreated);
        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.Equal(2, result.GroupsCreated);
        Assert.Equal(2, result.Links.Count);
        Assert.Empty(result.NewEntries);
        Assert.True(File.Exists(path));

        var entries = KeePassReader.Read(path, "master-pass");
        Assert.Equal(2, entries.Count);
        var web = Assert.Single(entries, e => e.Title == "Web admin");
        Assert.Equal("admin", web.UserName);
        Assert.Equal("S3cret!Pass", web.Password);
        Assert.Equal("https://web.example.com/login", web.Url);
        Assert.Equal("Line one\nLine two — ünicode", web.Notes);
        Assert.Equal("Work/Production", web.GroupPath);
        Assert.Equal(new[] { "web", "prod" }, web.Tags);
        Assert.True(web.IsFavorite);
        Assert.Equal(result.Links[id1], web.Uuid);
        var router = Assert.Single(entries, e => e.Title == "Router");
        Assert.Equal("", router.GroupPath);
        Assert.False(router.IsFavorite);
        Assert.Empty(router.Tags!);

        using var db = KpDatabase.Open(path, "master-pass");
        var linked = db.FindEntry("Web admin")!;
        Assert.Equal(id1.ToString("D"), linked.Strings["SessionCTRL.Id"].Value);
        Assert.Equal("true", linked.Strings["SessionCTRL.Favorite"].Value);
        Assert.True(db.FindEntry("Web admin")!.Password == "S3cret!Pass");
    }

    [Fact]
    public void SyncUpdatesLinkedEntriesMovesGroupsAndKeepsPasswordWhenMissing()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "update.kdbx");
        var id = Guid.NewGuid();
        var first = KeePassSync.Sync(path, "pw", null, new[] { Item(id, folder: "Work/Old") }, createIfMissing: true, importNewEntries: false);
        Assert.Equal(1, first.Added);
        var uuid = first.Links[id];

        var changed = Item(id, "Web admin renamed", "admin2", "N3w!Password", "https://new.example.com", "Changed notes",
            "Work/New/Deep", new[] { "edge", "new" }, false, uuid);
        var second = KeePassSync.Sync(path, "pw", null, new[] { changed }, createIfMissing: false, importNewEntries: false);
        Assert.False(second.DatabaseCreated);
        Assert.Equal(0, second.Added);
        Assert.Equal(1, second.Updated);
        Assert.Equal(0, second.Unchanged);
        Assert.Equal(2, second.GroupsCreated); // New and Deep; Work already existed
        Assert.Equal(uuid, second.Links[id]);

        var entry = Assert.Single(KeePassReader.Read(path, "pw"));
        Assert.Equal("Web admin renamed", entry.Title);
        Assert.Equal("admin2", entry.UserName);
        Assert.Equal("N3w!Password", entry.Password);
        Assert.Equal("https://new.example.com", entry.Url);
        Assert.Equal("Changed notes", entry.Notes);
        Assert.Equal("Work/New/Deep", entry.GroupPath);
        Assert.Equal(new[] { "edge", "new" }, entry.Tags);
        Assert.False(entry.IsFavorite);
        Assert.Equal(uuid, entry.Uuid);

        // No stored password in SessionCTRL: metadata updates, existing KeePass secret is preserved.
        var noPassword = changed with { Password = null, Notes = "Metadata only", Folder = "Work/New/Deep" };
        var third = KeePassSync.Sync(path, "pw", null, new[] { noPassword }, createIfMissing: false, importNewEntries: false);
        Assert.Equal(0, third.Added);
        Assert.Equal(1, third.Updated);
        Assert.Equal(uuid, third.Links[id]);
        var kept = Assert.Single(KeePassReader.Read(path, "pw"));
        Assert.Equal("Metadata only", kept.Notes);
        Assert.Equal("N3w!Password", kept.Password);
        Assert.Equal("Work/New/Deep", kept.GroupPath);

        // Same data again is a no-op.
        var fourth = KeePassSync.Sync(path, "pw", null, new[] { noPassword }, createIfMissing: false, importNewEntries: false);
        Assert.Equal(0, fourth.Added);
        Assert.Equal(0, fourth.Updated);
        Assert.Equal(1, fourth.Unchanged);
        Assert.Single(KeePassReader.Read(path, "pw"));

        using var db = KpDatabase.Open(path, "pw");
        var historyEntry = db.FindEntry("Web admin renamed")!;
        Assert.True(historyEntry.History.Count >= 2);
        Assert.Equal(id.ToString("D"), historyEntry.Strings["SessionCTRL.Id"].Value);
    }

    [Fact]
    public void SyncMatchesByStoredUuidCustomIdAndFallbackTitleUserWithoutDuplicates()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "match.kdbx");
        var idFallback = Guid.NewGuid(); var idCustom = Guid.NewGuid(); var idByUuid = Guid.NewGuid();
        string e1Uuid, e2Uuid, e3Uuid;
        using (var db = KpDatabase.Create("pw"))
        {
            var dev = new Group { Name = "Dev" };
            db.RootGroup.AddGroup(dev);
            var e1 = new Entry { Title = "GitHub", UserName = "octo", Password = "old", Url = "https://github.com", Notes = "n1" };
            dev.AddEntry(e1);
            e1Uuid = e1.Uuid.ToString("D");
            var e2 = new Entry { Title = "Renamed in KeePass", UserName = "root", Password = "keep" };
            SetString(e2, "SessionCTRL.Id", idCustom.ToString("D"));
            db.RootGroup.AddEntry(e2);
            e2Uuid = e2.Uuid.ToString("D");
            var e3 = new Entry { Title = "Uuid linked", UserName = "before", Password = "old3" };
            db.RootGroup.AddEntry(e3);
            e3Uuid = e3.Uuid.ToString("D");
            var e4 = new Entry { Title = "Unrelated", UserName = "x", Password = "stay" };
            db.RootGroup.AddEntry(e4);
            db.SaveAs(path);
        }

        var items = new[]
        {
            Item(idFallback, "GitHub", "octo", "newpass", "https://github.com/new", "n1", null, Array.Empty<string>(), false, null),
            Item(idCustom, "Entry matched by custom id", "root", "updated", "", "", "Ops", Array.Empty<string>(), false, null),
            Item(idByUuid, "Different title", "after", "new3", "", "", null, Array.Empty<string>(), false, e3Uuid),
        };
        var first = KeePassSync.Sync(path, "pw", null, items, createIfMissing: false, importNewEntries: false);
        Assert.Equal(0, first.Added);
        Assert.Equal(3, first.Updated);
        Assert.Equal(e1Uuid, first.Links[idFallback]);
        Assert.Equal(e2Uuid, first.Links[idCustom]);
        Assert.Equal(3, first.Links.Count);

        var entries = KeePassReader.Read(path, "pw");
        Assert.Equal(4, entries.Count); // no duplicates; unrelated entry kept
        var github = Assert.Single(entries, e => e.Uuid == e1Uuid);
        Assert.Equal("newpass", github.Password);
        Assert.Equal("https://github.com/new", github.Url);
        Assert.Equal("Dev", github.GroupPath); // empty folder never moves an existing entry
        var custom = Assert.Single(entries, e => e.Uuid == e2Uuid);
        Assert.Equal("Entry matched by custom id", custom.Title);
        Assert.Equal("updated", custom.Password);
        Assert.Equal("Ops", custom.GroupPath);
        var uuidEntry = Assert.Single(entries, e => e.Uuid == e3Uuid);
        Assert.Equal("Different title", uuidEntry.Title);
        Assert.Equal("after", uuidEntry.UserName);
        Assert.Equal("new3", uuidEntry.Password);
        Assert.Single(entries, e => e.Title == "Unrelated" && e.Password == "stay");

        using var db2 = KpDatabase.Open(path, "pw");
        Assert.Equal(idFallback.ToString("D"), db2.FindEntry("GitHub")!.Strings["SessionCTRL.Id"].Value);
        Assert.Equal(idCustom.ToString("D"), db2.FindEntry("Entry matched by custom id")!.Strings["SessionCTRL.Id"].Value);

        // Renaming a linked entry keeps matching by UUID instead of adding a new one.
        var renamed = items[0] with { Name = "GitHub Renamed", Username = "octo-new", KeePassUuid = e1Uuid, Password = "newpass2" };
        var second = KeePassSync.Sync(path, "pw", null, new[] { renamed }, createIfMissing: false, importNewEntries: false);
        Assert.Equal(0, second.Added);
        Assert.Equal(1, second.Updated);
        Assert.Equal(e1Uuid, second.Links[idFallback]);
        var renamedEntry = Assert.Single(KeePassReader.Read(path, "pw"), e => e.Uuid == e1Uuid);
        Assert.Equal("GitHub Renamed", renamedEntry.Title);
        Assert.Equal("octo-new", renamedEntry.UserName);
        Assert.Equal("newpass2", renamedEntry.Password);
        Assert.Equal(4, KeePassReader.Read(path, "pw").Count);
    }

    [Fact]
    public void SyncCanReturnUnmatchedEntriesAndImportLinksThemIntoSqliteVault()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "two-way.kdbx");
        var matchedId = Guid.NewGuid();
        var matchedUuid = Guid.NewGuid().ToString("D");
        var kpOnlyUuid = Guid.NewGuid().ToString("D");
        using (var db = KpDatabase.Create("pw"))
        {
            var production = new Group { Name = "Production" };
            db.RootGroup.AddGroup(production);
            var matched = new Entry { Uuid = Guid.Parse(matchedUuid), Title = "Already here", UserName = "admin", Password = "old" };
            db.RootGroup.AddEntry(matched);
            var kpOnly = new Entry
            {
                Uuid = Guid.Parse(kpOnlyUuid), Title = "KeePass only", UserName = "ops", Password = "kp-secret",
                Url = "https://kp.example.com", Notes = "from KeePass", Tags = "infra;dns",
            };
            SetString(kpOnly, "SessionCTRL.Favorite", "true");
            production.AddEntry(kpOnly);
            db.SaveAs(path);
        }

        var item = Item(matchedId, "Already here", "admin", "updated", "", "", "Production", new[] { "one", "two" }, false, matchedUuid);
        var noPull = KeePassSync.Sync(path, "pw", null, new[] { item }, createIfMissing: false, importNewEntries: false);
        Assert.Equal(1, noPull.Updated);
        Assert.Empty(noPull.NewEntries);

        var pull = KeePassSync.Sync(path, "pw", null, new[] { item }, createIfMissing: false, importNewEntries: true);
        Assert.Equal(1, pull.Unchanged);
        var newEntry = Assert.Single(pull.NewEntries);
        Assert.Equal(kpOnlyUuid, newEntry.Uuid);
        Assert.Equal("KeePass only", newEntry.Title);
        Assert.Equal("kp-secret", newEntry.Password);
        Assert.Equal("Production", newEntry.GroupPath);
        Assert.Equal(new[] { "infra", "dns" }, newEntry.Tags);
        Assert.True(newEntry.IsFavorite);

        using var env = new TestEnv();
        var report = env.CreateImportExport().ImportKeePassEntries(pull.NewEntries, null, createSessions: false);
        Assert.Equal(1, report.Credentials);
        Assert.Empty(report.Warnings);
        var profile = Assert.Single(env.Store.Credentials);
        Assert.Equal(kpOnlyUuid, profile.KeePassUuid);
        Assert.Equal("Production", profile.Folder);
        Assert.Equal("https://kp.example.com", profile.Url);
        Assert.Equal(new[] { "infra", "dns" }, profile.Tags);
        Assert.True(profile.IsFavorite);
        Assert.Equal("kp-secret", env.Credentials.GetPassword(profile));

        // Re-importing skips by UUID / name+user instead of duplicating.
        var again = env.CreateImportExport().ImportKeePassEntries(pull.NewEntries, null, createSessions: false);
        Assert.Equal(0, again.Credentials);
        Assert.Contains(again.Warnings, w => w.Contains("skipped", StringComparison.OrdinalIgnoreCase));

        // The link survives credential edits in SQLite.
        var edited = env.Credentials.Save(profile.Clone(), "new-secret");
        Assert.Equal(kpOnlyUuid, edited.KeePassUuid);
        Assert.Equal(kpOnlyUuid, new DataStore(new Database(env.DbPath)).Also(s => s.Load()).GetCredential(profile.Id)!.KeePassUuid);
    }

    [Fact]
    public void SyncSupportsKeyFilesBackupAndClearValidationErrors()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "keyed.kdbx");
        var keyPath = Path.Combine(dir.Path, "keyed.keyx");
        KeyFile.Generate(keyPath);
        var id = Guid.NewGuid();
        var item = Item(id, "Keyed entry", "admin", "first");

        var created = KeePassSync.Sync(path, "pw", keyPath, new[] { item }, createIfMissing: true, importNewEntries: false);
        Assert.True(created.DatabaseCreated);
        Assert.Equal("Keyed entry", Assert.Single(KeePassReader.Read(path, "pw", keyPath)).Title);
        Assert.ThrowsAny<Exception>(() => KeePassReader.Read(path, "wrong", keyPath));
        Assert.ThrowsAny<Exception>(() => KeePassReader.Read(path, "pw"));

        var updated = KeePassSync.Sync(path, "pw", keyPath, new[] { item with { Password = "second" } }, createIfMissing: false, importNewEntries: false);
        Assert.Equal(1, updated.Updated);
        Assert.Equal("second", Assert.Single(KeePassReader.Read(path, "pw", keyPath)).Password);
        var backup = path + ".sessionctrl.bak";
        Assert.True(File.Exists(backup));
        Assert.Equal("first", Assert.Single(KeePassReader.Read(backup, "pw", keyPath)).Password);
        Assert.Equal("second", Assert.Single(KeePassReader.Read(path, "pw", keyPath)).Password);

        // Missing file without permission to create, missing key file and empty master password for new DBs fail clearly.
        var missing = Assert.Throws<FileNotFoundException>(() => KeePassSync.Sync(Path.Combine(dir.Path, "nope.kdbx"), "pw", null, Array.Empty<KeePassSyncItem>(), createIfMissing: false, importNewEntries: false));
        Assert.Contains("not found", missing.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<FileNotFoundException>(() => KeePassSync.Sync(path, "pw", Path.Combine(dir.Path, "missing.key"), Array.Empty<KeePassSyncItem>(), createIfMissing: false, importNewEntries: false));
        var noPass = Assert.Throws<InvalidDataException>(() => KeePassSync.Sync(Path.Combine(dir.Path, "fresh.kdbx"), "", null, Array.Empty<KeePassSyncItem>(), createIfMissing: true, importNewEntries: false));
        Assert.Contains("master password", noPass.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(dir.Path, "fresh.kdbx")));
        var wrong = Assert.Throws<InvalidDataException>(() => KeePassSync.Sync(path, "wrong", keyPath, Array.Empty<KeePassSyncItem>(), createIfMissing: false, importNewEntries: false));
        Assert.Contains("Could not open", wrong.Message);
    }

    [Fact]
    public void SyncWithNoItemsNeverDeletesOrModifiesExistingEntries()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "keep.kdbx");
        using (var db = KpDatabase.Create("pw"))
        {
            db.RootGroup.AddEntry(new Entry { Title = "Existing", UserName = "u", Password = "p" });
            db.SaveAs(path);
        }
        var result = KeePassSync.Sync(path, "pw", null, Array.Empty<KeePassSyncItem>(), createIfMissing: false, importNewEntries: true);
        Assert.Equal(0, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.Equal(0, result.Unchanged);
        Assert.Single(result.NewEntries);
        var entry = Assert.Single(KeePassReader.Read(path, "pw"));
        Assert.Equal("Existing", entry.Title);
        Assert.Equal("p", entry.Password);
    }
}

internal static class TestFluentExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
