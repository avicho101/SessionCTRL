using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class DataStoreTests
{
    private static DataStore Reopen(TestEnv env)
    {
        var store = new DataStore(new Database(env.DbPath));
        store.Load();
        return store;
    }

    [Fact]
    public void SaveAndLoadRoundTripThroughFreshStore()
    {
        using var env = new TestEnv();
        var folder = new Folder { Name = "Prod", SortOrder = 3, IsExpanded = false, Notes = "folder notes" };
        folder.Defaults.KeepAliveSeconds = 45;
        folder.Defaults.SshAuth = SshAuthPreference.PublicKey;
        env.Store.SaveFolder(folder);
        var sub = new Folder { Name = "Sub", ParentId = folder.Id };
        env.Store.SaveFolder(sub);

        var session = new Session
        {
            Name = "db-01", Host = "db01.example.com", Port = 2222, FolderId = sub.Id, Protocol = ConnectionProtocol.Sftp,
            Tags = { "db", "prod" }, IsFavorite = true, Notes = "multi\nline ü", ColorTag = "#ff0000", SortOrder = 7, ConnectCount = 4,
            CreatedUtc = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            LastConnectedUtc = new DateTimeOffset(2025, 6, 7, 8, 9, 10, TimeSpan.Zero),
        };
        session.Settings.TerminalType = "vt100";
        session.Settings.CredentialId = Guid.Empty;
        session.Settings.RdpColorDepth = RdpColorDepth.Bpp16;
        session.PortForwards.Add(new PortForwardRule { Kind = PortForwardKind.Remote, BindHost = "0.0.0.0", BindPort = 9000, TargetHost = "localhost", TargetPort = 80, AutoStart = true, Description = "web" });
        var template = new Session { Name = "tpl", Host = "", IsTemplate = true };
        env.Store.SaveSessions(new[] { session, template });

        var cred = new CredentialProfile { Name = "ops", Kind = CredentialKind.PromptOnConnect, Username = "ops", Domain = "CORP", Notes = "n" };
        env.Store.SaveCredential(cred);
        var key = new SshKeyEntry { Name = "k", Algorithm = "ssh-ed25519", Bits = 256, FingerprintSha256 = "SHA256:x", PublicKey = "ssh-ed25519 AAAA", PrivateKeySecretId = Guid.NewGuid() };
        env.Store.SaveKey(key);
        env.Store.SaveSnippet(new Snippet { Name = "up", Body = "uptime", AppendNewline = false, Description = "d" });
        env.Store.SaveKnownHost(new KnownHost { Host = "h.example.com", Port = 2222, Algorithm = "ssh-ed25519", FingerprintSha256 = "SHA256:abc", KeyBase64 = "AAAA" });
        env.Store.SetState("some.key", "some value");

        var fresh = Reopen(env);
        var f = fresh.GetFolder(folder.Id)!;
        Assert.Equal("Prod", f.Name);
        Assert.Equal(3, f.SortOrder);
        Assert.False(f.IsExpanded);
        Assert.Equal("folder notes", f.Notes);
        Assert.Equal(45, f.Defaults.KeepAliveSeconds);
        Assert.Equal(SshAuthPreference.PublicKey, f.Defaults.SshAuth);
        Assert.Null(f.Defaults.TerminalType);
        Assert.Equal(folder.Id, fresh.GetFolder(sub.Id)!.ParentId);

        var s = fresh.GetSession(session.Id)!;
        Assert.Equal("db-01", s.Name);
        Assert.Equal(ConnectionProtocol.Sftp, s.Protocol);
        Assert.Equal("db01.example.com", s.Host);
        Assert.Equal(2222, s.Port);
        Assert.Equal(sub.Id, s.FolderId);
        Assert.Equal(new[] { "db", "prod" }, s.Tags);
        Assert.True(s.IsFavorite);
        Assert.Equal("multi\nline ü", s.Notes);
        Assert.Equal("#ff0000", s.ColorTag);
        Assert.Equal(7, s.SortOrder);
        Assert.Equal(4, s.ConnectCount);
        Assert.Equal(session.CreatedUtc, s.CreatedUtc);
        Assert.Equal(session.LastConnectedUtc, s.LastConnectedUtc);
        Assert.Equal("vt100", s.Settings.TerminalType);
        Assert.Equal(Guid.Empty, s.Settings.CredentialId);
        Assert.Equal(RdpColorDepth.Bpp16, s.Settings.RdpColorDepth);
        Assert.Null(s.Settings.KeepAliveSeconds);
        var pf = Assert.Single(s.PortForwards);
        Assert.Equal(PortForwardKind.Remote, pf.Kind);
        Assert.Equal("0.0.0.0", pf.BindHost);
        Assert.Equal(9000, pf.BindPort);
        Assert.Equal("web", pf.Description);
        Assert.True(pf.AutoStart);

        Assert.Single(fresh.Sessions);
        Assert.Equal("tpl", Assert.Single(fresh.Templates).Name);

        var c = fresh.GetCredential(cred.Id)!;
        Assert.Equal(CredentialKind.PromptOnConnect, c.Kind);
        Assert.Equal("CORP", c.Domain);
        var k = fresh.GetKey(key.Id)!;
        Assert.Equal(key.PrivateKeySecretId, k.PrivateKeySecretId);
        Assert.Equal(256, k.Bits);
        var sn = Assert.Single(fresh.Snippets);
        Assert.False(sn.AppendNewline);
        Assert.Equal("uptime", sn.Body);
        var kh = Assert.Single(fresh.FindKnownHosts("H.EXAMPLE.COM", 2222));
        Assert.Equal("SHA256:abc", kh.FingerprintSha256);
        Assert.Empty(fresh.FindKnownHosts("h.example.com", 22));
        Assert.Equal("some value", fresh.GetState("some.key"));
        Assert.Null(fresh.GetState("missing"));
    }

    [Fact]
    public void ReturnedSessionsAreCopies()
    {
        using var env = new TestEnv();
        var s = new Session { Name = "a", Host = "a.example.com" };
        env.Store.SaveSession(s);
        s.Name = "mutated after save";
        var got = env.Store.GetSession(s.Id)!;
        Assert.Equal("a", got.Name);
        got.Name = "mutated copy";
        got.Tags.Add("x");
        Assert.Equal("a", env.Store.GetSession(s.Id)!.Name);
        Assert.Empty(env.Store.Sessions.Single().Tags);
    }

    [Fact]
    public void ReturnedFoldersAreCopies()
    {
        using var env = new TestEnv();
        var f = new Folder { Name = "orig" };
        env.Store.SaveFolder(f);
        env.Store.GetFolder(f.Id)!.Name = "mutated";
        Assert.Equal("orig", env.Store.GetFolder(f.Id)!.Name);
    }

    [Fact]
    public void DeleteFolderKeepingContentsMovesChildrenToParent()
    {
        using var env = new TestEnv();
        var parent = new Folder { Name = "P" };
        env.Store.SaveFolder(parent);
        var doomed = new Folder { Name = "F", ParentId = parent.Id };
        env.Store.SaveFolder(doomed);
        var childFolder = new Folder { Name = "C", ParentId = doomed.Id };
        env.Store.SaveFolder(childFolder);
        var grandChild = new Folder { Name = "G", ParentId = childFolder.Id };
        env.Store.SaveFolder(grandChild);
        var direct = new Session { Name = "direct", Host = "d.example.com", FolderId = doomed.Id };
        var nested = new Session { Name = "nested", Host = "n.example.com", FolderId = childFolder.Id };
        env.Store.SaveSessions(new[] { direct, nested });

        env.Store.DeleteFolder(doomed.Id, keepContents: true);

        foreach (var store in new[] { env.Store, Reopen(env) })
        {
            Assert.Null(store.GetFolder(doomed.Id));
            Assert.Equal(parent.Id, store.GetFolder(childFolder.Id)!.ParentId);
            Assert.Equal(childFolder.Id, store.GetFolder(grandChild.Id)!.ParentId);
            Assert.Equal(parent.Id, store.GetSession(direct.Id)!.FolderId);
            Assert.Equal(childFolder.Id, store.GetSession(nested.Id)!.FolderId);
            Assert.Equal(2, store.Sessions.Count);
        }
    }

    [Fact]
    public void DeleteRootFolderKeepingContentsMovesChildrenToRoot()
    {
        using var env = new TestEnv();
        var root = new Folder { Name = "R" };
        env.Store.SaveFolder(root);
        var child = new Folder { Name = "C", ParentId = root.Id };
        env.Store.SaveFolder(child);
        var s = new Session { Name = "s", Host = "s.example.com", FolderId = root.Id };
        env.Store.SaveSession(s);

        env.Store.DeleteFolder(root.Id, keepContents: true);
        var fresh = Reopen(env);
        Assert.Null(fresh.GetFolder(child.Id)!.ParentId);
        Assert.Null(fresh.GetSession(s.Id)!.FolderId);
    }

    [Fact]
    public void DeleteFolderWithContentsDeletesSubtreeOnly()
    {
        using var env = new TestEnv();
        var keep = new Folder { Name = "Keep" };
        env.Store.SaveFolder(keep);
        var doomed = new Folder { Name = "Doomed" };
        env.Store.SaveFolder(doomed);
        var child = new Folder { Name = "Child", ParentId = doomed.Id };
        env.Store.SaveFolder(child);
        var grand = new Folder { Name = "Grand", ParentId = child.Id };
        env.Store.SaveFolder(grand);
        var s1 = new Session { Name = "s1", Host = "a.example.com", FolderId = doomed.Id };
        var s2 = new Session { Name = "s2", Host = "b.example.com", FolderId = grand.Id };
        var s3 = new Session { Name = "s3", Host = "c.example.com", FolderId = keep.Id };
        var s4 = new Session { Name = "s4", Host = "d.example.com" };
        env.Store.SaveSessions(new[] { s1, s2, s3, s4 });

        var changes = new List<DataChangedEventArgs>();
        env.Store.Changed += (_, e) => changes.Add(e);
        env.Store.DeleteFolder(doomed.Id, keepContents: false);

        foreach (var store in new[] { env.Store, Reopen(env) })
        {
            Assert.Equal(new[] { "Keep" }, store.Folders.Select(f => f.Name));
            Assert.Equal(new[] { "s3", "s4" }, store.Sessions.Select(s => s.Name).OrderBy(n => n));
        }
        Assert.Contains(changes, c => c.Kind == DataKind.Folders && c.Ids.Count == 3);
        Assert.Contains(changes, c => c.Kind == DataKind.Sessions && c.Ids.Count == 2);

        // Deleting a missing folder is a no-op.
        env.Store.DeleteFolder(Guid.NewGuid(), keepContents: false);
    }

    [Fact]
    public void MovingFolderIntoItselfOrDescendantThrows()
    {
        using var env = new TestEnv();
        var a = new Folder { Name = "A" };
        env.Store.SaveFolder(a);
        var b = new Folder { Name = "B", ParentId = a.Id };
        env.Store.SaveFolder(b);
        var c = new Folder { Name = "C", ParentId = b.Id };
        env.Store.SaveFolder(c);

        var intoGrandchild = a.Clone();
        intoGrandchild.ParentId = c.Id;
        Assert.Throws<InvalidOperationException>(() => env.Store.SaveFolder(intoGrandchild));
        var intoChild = a.Clone();
        intoChild.ParentId = b.Id;
        Assert.Throws<InvalidOperationException>(() => env.Store.SaveFolder(intoChild));
        var intoSelf = b.Clone();
        intoSelf.ParentId = b.Id;
        Assert.Throws<InvalidOperationException>(() => env.Store.SaveFolder(intoSelf));
        var missingParent = c.Clone();
        missingParent.ParentId = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => env.Store.SaveFolder(missingParent));
        Assert.Throws<ArgumentException>(() => env.Store.SaveFolder(new Folder { Name = " " }));

        // Nothing changed, in memory or on disk.
        foreach (var store in new[] { env.Store, Reopen(env) })
        {
            Assert.Null(store.GetFolder(a.Id)!.ParentId);
            Assert.Equal(a.Id, store.GetFolder(b.Id)!.ParentId);
            Assert.Equal(b.Id, store.GetFolder(c.Id)!.ParentId);
        }

        // A legal move works: C up to the root, then A under C.
        var cToRoot = c.Clone();
        cToRoot.ParentId = null;
        env.Store.SaveFolder(cToRoot);
        var aUnderC = a.Clone();
        aUnderC.ParentId = c.Id;
        env.Store.SaveFolder(aUnderC);
        Assert.Equal(c.Id, Reopen(env).GetFolder(a.Id)!.ParentId);
    }

    [Fact]
    public void LoadRepairsOrphans()
    {
        using var env = new TestEnv();
        var ghost = Guid.NewGuid();
        var orphanFolder = Guid.NewGuid();
        var orphanSession = Guid.NewGuid();
        env.Db.Write((c, tx) =>
        {
            Database.Exec(c, "INSERT INTO folders (id, parent_id, name) VALUES ($id, $p, 'orphan');", tx, ("$id", orphanFolder.ToString()), ("$p", ghost.ToString()));
            Database.Exec(c, "INSERT INTO sessions (id, folder_id, name, protocol, host, created_utc, settings_json) VALUES ($id, $f, 'lost', 0, 'lost.example.com', '2025-01-01T00:00:00Z', 'not json');", tx,
                ("$id", orphanSession.ToString()), ("$f", ghost.ToString()));
        });

        var store = Reopen(env);
        Assert.Null(store.GetFolder(orphanFolder)!.ParentId);
        var s = store.GetSession(orphanSession)!;
        Assert.Null(s.FolderId);
        Assert.NotNull(s.Settings); // unreadable JSON falls back to empty settings
        Assert.True(s.Settings.IsEmpty);
    }

    [Fact]
    public void SavingSessionWithUnknownFolderStoresItAtRoot()
    {
        using var env = new TestEnv();
        var s = new Session { Name = "s", Host = "s.example.com", FolderId = Guid.NewGuid() };
        env.Store.SaveSession(s);
        Assert.Null(env.Store.GetSession(s.Id)!.FolderId);
        Assert.Null(Reopen(env).GetSession(s.Id)!.FolderId);
    }

    [Fact]
    public void DeleteSessionsAndMarkConnectedPersist()
    {
        using var env = new TestEnv();
        var a = new Session { Name = "a", Host = "a.example.com" };
        var b = new Session { Name = "b", Host = "b.example.com" };
        env.Store.SaveSessions(new[] { a, b });
        env.Store.MarkConnected(b.Id);
        env.Store.MarkConnected(b.Id);
        env.Store.DeleteSessions(new[] { a.Id });

        var fresh = Reopen(env);
        Assert.Null(fresh.GetSession(a.Id));
        var got = fresh.GetSession(b.Id)!;
        Assert.Equal(2, got.ConnectCount);
        Assert.NotNull(got.LastConnectedUtc);
    }

    [Fact]
    public void DeleteKeyClearsCredentialReferences()
    {
        using var env = new TestEnv();
        var key = new SshKeyEntry { Name = "k", Algorithm = "ssh-ed25519", PublicKey = "x", PrivateKeySecretId = Guid.NewGuid() };
        env.Store.SaveKey(key);
        var cred = new CredentialProfile { Name = "c", Kind = CredentialKind.PrivateKey, KeyId = key.Id };
        env.Store.SaveCredential(cred);
        env.Store.DeleteKey(key.Id);
        Assert.Null(env.Store.GetCredential(cred.Id)!.KeyId);
        Assert.Null(Reopen(env).GetCredential(cred.Id)!.KeyId);
        Assert.Empty(Reopen(env).Keys);
    }

    [Fact]
    public void KnownHostWithSameEndpointAndAlgorithmReplacesOldEntry()
    {
        using var env = new TestEnv();
        env.Store.SaveKnownHost(new KnownHost { Host = "h", Port = 22, Algorithm = "ssh-ed25519", FingerprintSha256 = "SHA256:old" });
        env.Store.SaveKnownHost(new KnownHost { Host = "H", Port = 22, Algorithm = "ssh-ed25519", FingerprintSha256 = "SHA256:new" });
        env.Store.SaveKnownHost(new KnownHost { Host = "h", Port = 22, Algorithm = "ecdsa-sha2-nistp256", FingerprintSha256 = "SHA256:ec" });
        foreach (var store in new[] { env.Store, Reopen(env) })
        {
            var all = store.FindKnownHosts("h", 22);
            Assert.Equal(2, all.Count);
            Assert.Equal("SHA256:new", all.Single(k => k.Algorithm == "ssh-ed25519").FingerprintSha256);
        }
    }

    [Fact]
    public void ValidationOfRequiredNames()
    {
        using var env = new TestEnv();
        Assert.Throws<ArgumentException>(() => env.Store.SaveCredential(new CredentialProfile { Name = "" }));
        Assert.Throws<ArgumentException>(() => env.Store.SaveSnippet(new Snippet { Name = "  " }));
    }

    [Fact]
    public void CredentialUsageCountsSessionsAndFolders()
    {
        using var env = new TestEnv();
        var id = Guid.NewGuid();
        var f = new Folder { Name = "f" };
        f.Defaults.CredentialId = id;
        env.Store.SaveFolder(f);
        var s1 = new Session { Name = "1", Host = "h" }; s1.Settings.CredentialId = id;
        var s2 = new Session { Name = "2", Host = "h" }; s2.Settings.GatewayCredentialId = id;
        var s3 = new Session { Name = "3", Host = "h" }; s3.Settings.ProxyCredentialId = id;
        var s4 = new Session { Name = "4", Host = "h" };
        env.Store.SaveSessions(new[] { s1, s2, s3, s4 });
        Assert.Equal(4, env.Store.CountCredentialUsage(id));
    }
}

public class MigrationTests
{
    [Fact]
    public void FreshDatabaseReachesLatestVersion()
    {
        using var dir = new TempDir();
        var db = new Database(dir.Combine("fresh.db"));
        var applied = db.Migrate();
        Assert.Equal(Database.Migrations.Count, applied);
        Assert.Equal(Database.LatestVersion, db.GetSchemaVersion());
        Assert.True(db.CheckIntegrity());

        var tables = db.Read(c => Database.Query(c, "SELECT name FROM sqlite_master WHERE type = 'table';", r => r.GetString(0)));
        foreach (var t in new[] { "folders", "sessions", "credentials", "ssh_keys", "secrets", "known_hosts", "snippets", "transfers", "audit", "app_state", "schema_version" })
            Assert.Contains(t, tables);
        var journal = db.Read(c => Database.Scalar(c, "PRAGMA journal_mode;") as string);
        Assert.Equal("wal", journal);
    }

    [Fact]
    public void MigrateIsIdempotentAndKeepsData()
    {
        using var env = new TestEnv(); // already migrated once
        var s = new Session { Name = "s", Host = "h.example.com" };
        env.Store.SaveSession(s);

        Assert.Equal(0, env.Db.Migrate());
        Assert.Equal(0, new Database(env.DbPath).Migrate(env.Dir.Combine("backups")));
        Assert.Equal(Database.LatestVersion, env.Db.GetSchemaVersion());
        var rows = env.Db.Read(c => Database.Scalar(c, "SELECT COUNT(*) FROM schema_version;"));
        Assert.Equal((long)Database.Migrations.Count, rows);
        Assert.False(Directory.Exists(env.Dir.Combine("backups"))); // nothing to upgrade, no backup

        var store = new DataStore(new Database(env.DbPath));
        store.Load();
        Assert.NotNull(store.GetSession(s.Id));
    }

    [Fact]
    public void DatabaseFromNewerVersionIsRefused()
    {
        using var dir = new TempDir();
        var path = dir.Combine("newer.db");
        var db = new Database(path);
        db.Migrate();
        db.Write((c, tx) => Database.Exec(c, "INSERT INTO schema_version (version, applied_utc, description) VALUES ($v, '2030-01-01', 'future');", tx, ("$v", Database.LatestVersion + 1)));

        var ex = Assert.Throws<InvalidOperationException>(() => new Database(path).Migrate());
        Assert.Contains("newer", ex.Message);
        Assert.Equal(Database.LatestVersion + 1, db.GetSchemaVersion());
    }

    [Fact]
    public void MigrationVersionsAreStrictlyIncreasing()
    {
        var versions = Database.Migrations.Select(m => m.Version).ToList();
        Assert.Equal(versions.OrderBy(v => v).Distinct(), versions);
        Assert.Equal(1, versions[0]);
        Assert.All(Database.Migrations, m => Assert.False(string.IsNullOrWhiteSpace(m.Description)));
    }

    [Fact]
    public void BackupProducesUsableCopy()
    {
        using var env = new TestEnv();
        env.Store.SaveSession(new Session { Name = "s", Host = "h.example.com" });
        var backup = env.Dir.Combine("backup.db");
        env.Db.BackupTo(backup);
        var copy = new Database(backup);
        Assert.True(copy.CheckIntegrity());
        Assert.Equal(Database.LatestVersion, copy.GetSchemaVersion());
        Assert.Equal(1L, copy.Read(c => Database.Scalar(c, "SELECT COUNT(*) FROM sessions;")));
    }

    [Fact]
    public void CorruptFileFailsIntegrityCheck()
    {
        using var dir = new TempDir();
        var path = dir.Combine("garbage.db");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0x42, 8192).ToArray());
        Assert.False(new Database(path).CheckIntegrity());
    }
}
