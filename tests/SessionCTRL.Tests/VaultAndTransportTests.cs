using System.Text;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Security;
using SessionCTRL.Core.Vault;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.Tests;

public class VaultAndTransportTests
{
    // ---------------------------------------------------------------- password health

    private static CredentialHealthInput Input(Guid id, string name, string? password, DateTimeOffset? changed, CredentialKind kind = CredentialKind.Password)
        => new(id, name, kind, password != null, password, changed);

    [Fact]
    public void VaultHealthDetectsWeakReusedOldMissingAndStrongPasswords()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid(); var d = Guid.NewGuid(); var e = Guid.NewGuid(); var key = Guid.NewGuid();
        const string strong = "Correct-Horse-Battery-Staple-42!";
        var entries = new[]
        {
            Input(a, "weak", "abc", now.AddDays(-5)),
            Input(b, "reused1", strong, now.AddDays(-5)),
            Input(c, "reused2", strong, now.AddDays(-5)),
            Input(d, "old", "Xy9!mQ2#vR7@kL4$zN8&pW3", now.AddDays(-200)),
            Input(e, "missing", null, null),
            Input(key, "key entry", null, null, CredentialKind.PrivateKey),
        };
        var report = VaultInsights.Analyze(entries, now);
        Assert.Equal(5, report.Total); // the SSH key entry is not a password
        Assert.Equal(1, report.Weak);
        Assert.Equal(2, report.Reused);
        Assert.Equal(1, report.Old);
        Assert.Equal(1, report.Missing);
        Assert.True(report.Score is >= 0 and <= 100);
        Assert.False(string.IsNullOrWhiteSpace(report.Summary));

        Assert.Equal(PasswordHealthLevel.Weak, report.Items[a].Level);
        Assert.True(report.Items[a].Flags.HasFlag(PasswordHealthFlags.Weak));
        Assert.Equal(PasswordHealthLevel.Reused, report.Items[b].Level);
        Assert.True(report.Items[b].Flags.HasFlag(PasswordHealthFlags.Reused));
        Assert.Equal(2, report.Items[b].ReuseCount);
        // The reused strong password is reported as Reused (not Weak/Old) and counted in both reused entries.
        Assert.False(report.Items[b].Flags.HasFlag(PasswordHealthFlags.Weak));
        Assert.True(report.Items[d].Flags.HasFlag(PasswordHealthFlags.Old));
        Assert.Equal(PasswordHealthLevel.Missing, report.Items[e].Level);
        Assert.True(report.Items[e].Flags.HasFlag(PasswordHealthFlags.Missing));
        Assert.DoesNotContain(key, report.Items.Keys);
    }

    [Fact]
    public void VaultHealthEdgeCasesAndThresholds()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var empty = VaultInsights.Analyze(Array.Empty<CredentialHealthInput>(), now);
        Assert.Equal(100, empty.Score);
        Assert.Equal(0, empty.Total);

        var strong = VaultInsights.Evaluate(true, "A-very-long-random-Passw0rd!#2026", now.AddDays(-3), now, 1);
        Assert.Equal(PasswordHealthFlags.None, strong.Flags);
        Assert.Equal(PasswordHealthLevel.Good, strong.Level);
        var fair = VaultInsights.Evaluate(true, "Short1!", now.AddDays(-10), now, 1);
        Assert.Equal(PasswordHealthLevel.Weak, fair.Level);
        var missing = VaultInsights.Evaluate(false, null, null, now, 0);
        Assert.Equal(PasswordHealthFlags.Missing, missing.Flags);
        Assert.Equal(0, missing.EntropyBits);
        var old = VaultInsights.Evaluate(true, "A-very-long-random-Passw0rd!#2026", now.AddDays(-VaultInsights.OldPasswordDays), now, 1);
        Assert.True(old.Flags.HasFlag(PasswordHealthFlags.Old));
        Assert.Equal(PasswordHealthLevel.Old, old.Level);
        Assert.Equal(VaultInsights.OldPasswordDays, old.AgeDays);
    }

    [Fact]
    public void VaultSearchMatchesAcrossAllMetadataAndTagsParse()
    {
        var profile = new CredentialProfile
        {
            Name = "Production web", Username = "admin", Domain = "CORP", Url = "https://web.example.com/login",
            Folder = "Work/Prod", Tags = new List<string> { "nginx", "edge" }, Notes = "primary load balancer",
        };
        Assert.True(VaultInsights.MatchesQuery(profile, ""));
        Assert.True(VaultInsights.MatchesQuery(profile, "production"));
        Assert.True(VaultInsights.MatchesQuery(profile, "ADMIN corp"));
        Assert.True(VaultInsights.MatchesQuery(profile, "example.com nginx"));
        Assert.True(VaultInsights.MatchesQuery(profile, "load balancer"));
        Assert.True(VaultInsights.MatchesQuery(profile, "work/prod edge"));
        Assert.False(VaultInsights.MatchesQuery(profile, "database"));
        Assert.False(VaultInsights.MatchesQuery(profile, "admin missingterm"));

        Assert.Equal(new[] { "a", "b", "c" }, TagList.Parse(" a, b ; c , A "));
        Assert.Empty(TagList.Parse("  "));
        Assert.Equal(20, TagList.Parse(string.Join(",", Enumerable.Range(1, 30).Select(i => "tag" + i))).Count);
        Assert.Equal(40, TagList.Parse(new string('x', 60))[0].Length);
        Assert.Equal("one, two", TagList.Format(new[] { "one", "two" }));
        Assert.True(TagList.ContainsTag(new[] { "Prod" }, "prod"));
        Assert.False(TagList.ContainsTag(new[] { "Prod" }, "dev"));
    }

    // ---------------------------------------------------------------- generators

    [Fact]
    public void PassphraseGeneratorProducesRequestedWordCountAndEntropy()
    {
        var p = PasswordGenerator.GeneratePassphrase(5, "-", capitalize: true, includeNumber: true);
        var parts = p.Split('-');
        Assert.Equal(6, parts.Length); // 5 words + two-digit number
        Assert.All(parts.Take(5), w => Assert.True(char.IsUpper(w[0]) && w.Skip(1).All(char.IsLower)));
        Assert.True(int.TryParse(parts[^1], out var n) && n is >= 10 and <= 99);
        Assert.NotEqual(p, PasswordGenerator.GeneratePassphrase(5, "-", true, true));
        Assert.Equal(Passphrase(p, 5), PasswordGenerator.PassphraseEntropyBits(5, true), 3);

        var four = PasswordGenerator.GeneratePassphrase(99, ".", capitalize: false, includeNumber: false).Split('.');
        Assert.Equal(PasswordGenerator.MaxPassphraseWords, four.Length); // clamped
        Assert.All(four, w => Assert.True(w.All(char.IsLower)));
        Assert.True(PasswordGenerator.PassphraseVocabularySize >= 150);
        var bits5 = PasswordGenerator.PassphraseEntropyBits(5);
        Assert.True(bits5 > 35);
        Assert.True(PasswordGenerator.PassphraseEntropyBits(6) > bits5);

        static double Passphrase(string value, int words) => words * Math.Log2(PasswordGenerator.PassphraseVocabularySize) + Math.Log2(90);
    }

    // ---------------------------------------------------------------- transfer: CSV / encrypted JSON / plain JSON

    private static VaultExportEntry Entry(string name, string user, string pass, string url = "", string notes = "", string folder = "", string[]? tags = null, bool fav = false)
        => new(name, user, pass, url, notes, folder, tags ?? Array.Empty<string>(), fav);

    [Fact]
    public void VaultCsvRoundTripsSpecialCharactersAndAliases()
    {
        var entries = new[]
        {
            Entry("Mail, \"Important\"", "alice", "p@ss,word\"1\nline2", "https://mail.example.com", "line1\nline2", "Work/Email", new[] { "prod", "mail" }, true),
            Entry("Router", "admin", "", "", "", "", Array.Empty<string>()),
        };
        var csv = VaultTransfer.ToCsv(entries);
        Assert.StartsWith(VaultTransfer.CsvHeader, csv);
        var parsed = VaultTransfer.ParseCsv(csv);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(entries[0].Name, parsed[0].Name);
        Assert.Equal(entries[0].Username, parsed[0].Username);
        Assert.Equal(entries[0].Password, parsed[0].Password);
        Assert.Equal(entries[0].Url, parsed[0].Url);
        Assert.Equal(entries[0].Notes, parsed[0].Notes);
        Assert.Equal(entries[0].Folder, parsed[0].Folder);
        Assert.Equal(entries[0].Tags, parsed[0].Tags);
        Assert.Equal(entries[0].Favorite, parsed[0].Favorite);
        Assert.Equal(entries[1].Name, parsed[1].Name);
        Assert.Equal("", parsed[1].Password);
        Assert.Equal(new[] { "prod", "mail" }, parsed[0].Tags);
        Assert.True(parsed[0].Favorite);

        // Bitwarden-style header
        var bitwarden = "folder,favorite,type,name,notes,fields,reprompt,login_uri,login_username,login_password,login_totp\n" +
                        "Ops,1,login,GitHub,work account,,0,https://github.com,octo,gh-secret,\n";
        var bw = VaultTransfer.ParseCsv(bitwarden);
        var gh = Assert.Single(bw);
        Assert.Equal("GitHub", gh.Name);
        Assert.Equal("octo", gh.Username);
        Assert.Equal("gh-secret", gh.Password);
        Assert.Equal("https://github.com", gh.Url);
        Assert.Equal("Ops", gh.Folder);
        Assert.True(gh.Favorite);

        // KeePass-style header and LastPass-style header
        var keepass = "Account,Login Name,Password,Web Site,Comments\nServer,root,toor,ssh://host,notes here\n";
        var kp = Assert.Single(VaultTransfer.ParseCsv(keepass));
        Assert.Equal("Server", kp.Name);
        Assert.Equal("root", kp.Username);
        Assert.Equal("toor", kp.Password);
        Assert.Equal("ssh://host", kp.Url);
        var lastpass = "url,username,password,totp,extra,name,grouping,fav\nhttps://x.example,u,p,,\"line1\nline2\",X site,Group,1\n";
        var lp = Assert.Single(VaultTransfer.ParseCsv(lastpass));
        Assert.Equal("X site", lp.Name);
        Assert.Equal("Group", lp.Folder);
        Assert.True(lp.Favorite);
        Assert.Equal("line1\nline2", lp.Notes);

        Assert.Throws<InvalidDataException>(() => VaultTransfer.ParseCsv("alpha,beta\n1,2\n"));
    }

    [Fact]
    public void VaultEncryptedJsonRoundTripsAndRejectsWrongPassphrase()
    {
        var entries = new[] { Entry("Server", "root", "sup3r-s3cret!", "ssh://host", "notes", "Infra", new[] { "prod" }, true) };
        var json = VaultTransfer.EncryptJson(entries, "correct horse battery staple");
        Assert.True(VaultTransfer.IsEncryptedJson(json));
        Assert.DoesNotContain("sup3r-s3cret!", json); // encrypted: plaintext password must not appear
        Assert.DoesNotContain("Server", json);
        var restored = Assert.Single(VaultTransfer.DecryptJson(json, "correct horse battery staple"));
        Assert.Equal(entries[0].Name, restored.Name);
        Assert.Equal(entries[0].Username, restored.Username);
        Assert.Equal(entries[0].Password, restored.Password);
        Assert.Equal(entries[0].Url, restored.Url);
        Assert.Equal(entries[0].Notes, restored.Notes);
        Assert.Equal(entries[0].Folder, restored.Folder);
        Assert.Equal(entries[0].Tags, restored.Tags);
        Assert.Equal(entries[0].Favorite, restored.Favorite);

        var wrong = Assert.Throws<InvalidDataException>(() => VaultTransfer.DecryptJson(json, "wrong passphrase"));
        Assert.Contains("Wrong passphrase", wrong.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ArgumentException>(() => VaultTransfer.EncryptJson(entries, ""));
        Assert.False(VaultTransfer.IsEncryptedJson("[{\"name\":\"x\"}]"));
    }

    [Fact]
    public void VaultPlainJsonImportsArraysAndObjects()
    {
        var array = "[{\"name\":\"Web\",\"username\":\"admin\",\"password\":\"pw\",\"url\":\"https://web\",\"notes\":\"n\",\"folder\":\"Work\",\"tags\":[\"a\",\"b\"],\"favorite\":true}]";
        var e = Assert.Single(VaultTransfer.ParsePlainJson(array));
        Assert.Equal("Web", e.Name);
        Assert.Equal("admin", e.Username);
        Assert.Equal("pw", e.Password);
        Assert.Equal("Work", e.Folder);
        Assert.Equal(new[] { "a", "b" }, e.Tags);
        Assert.True(e.Favorite);

        var obj = "{\"version\":1,\"entries\":[{\"Name\":\"Dns\",\"Username\":\"ops\",\"Password\":\"x\"},{\"Name\":\"\",\"Username\":\"\",\"Password\":\"\"}]}";
        var one = Assert.Single(VaultTransfer.ParsePlainJson(obj));
        Assert.Equal("Dns", one.Name);
        Assert.Throws<InvalidDataException>(() => VaultTransfer.ParsePlainJson("{\"unrelated\":true}"));
        Assert.Throws<InvalidDataException>(() => VaultTransfer.ParsePlainJson("not json"));
        var encrypted = VaultTransfer.EncryptJson(new[] { Entry("X", "u", "p") }, "12345678");
        Assert.Throws<InvalidDataException>(() => VaultTransfer.ParsePlainJson(encrypted));
    }

    // ---------------------------------------------------------------- persistence / migration / service

    [Fact]
    public void VaultMetadataPersistsAndMigratesOldCredentialsTable()
    {
        using var env = new TestEnv();
        Assert.Equal(9, env.Db.GetSchemaVersion());
        Assert.Equal(9, Database.LatestVersion);
        var now = DateTimeOffset.UtcNow;
        var profile = new CredentialProfile
        {
            Name = "Prod admin", Username = "admin", Kind = CredentialKind.Password, Folder = "Work/Prod",
            Tags = new List<string> { "prod", "admin" }, Url = "https://admin.example.com", IsFavorite = true,
            CreatedUtc = now.AddDays(-30), PasswordChangedUtc = now.AddDays(-10), LastUsedUtc = now.AddHours(-2),
            KeePassUuid = "11111111-2222-3333-4444-555555555555",
        };
        var saved = env.Credentials.Save(profile, "S3cret!Password");
        Assert.True(saved.IsFavorite);
        Assert.Equal("Work/Prod", saved.Folder);
        Assert.Equal(new[] { "prod", "admin" }, saved.Tags);
        Assert.Equal(now.AddDays(-30), saved.CreatedUtc);
        Assert.NotNull(saved.PasswordChangedUtc);
        // Cloned objects do not share the mutable tag list.
        var clone = saved.Clone(); clone.Tags.Add("mutated");
        Assert.DoesNotContain("mutated", saved.Tags);

        var fresh = new DataStore(new Database(env.DbPath));
        fresh.Load();
        var loaded = fresh.GetCredential(saved.Id)!;
        Assert.Equal("Prod admin", loaded.Name);
        Assert.Equal("Work/Prod", loaded.Folder);
        Assert.Equal(new[] { "prod", "admin" }, loaded.Tags);
        Assert.Equal("https://admin.example.com", loaded.Url);
        Assert.True(loaded.IsFavorite);
        Assert.Equal(saved.CreatedUtc, loaded.CreatedUtc);
        Assert.Equal(saved.PasswordChangedUtc, loaded.PasswordChangedUtc);
        Assert.Equal("11111111-2222-3333-4444-555555555555", loaded.KeePassUuid);
        Assert.Equal("S3cret!Password", env.Credentials.GetPassword(loaded));

        var updatedBefore = fresh.GetCredential(saved.Id)!.UpdatedUtc;
        fresh.TouchCredentialUsed(saved.Id);
        var used = fresh.GetCredential(saved.Id)!;
        Assert.NotNull(used.LastUsedUtc);
        Assert.True(used.UpdatedUtc <= updatedBefore.AddSeconds(1)); // touching usage does not count as an edit
        Assert.Equal("S3cret!Password", env.Credentials.GetPassword(used)); // secret untouched

        // Metadata-only save (null password) keeps the stored password and its change time.
        var meta = used.Clone(); meta.Folder = "Work";
        var savedMeta = env.Credentials.Save(meta, null);
        Assert.Equal("Work", savedMeta.Folder);
        Assert.Equal(saved.PasswordChangedUtc, savedMeta.PasswordChangedUtc);
        Assert.Equal("S3cret!Password", env.Credentials.GetPassword(savedMeta));

        // Changing the password updates PasswordChangedUtc; removing it clears PasswordChangedUtc.
        var changed = env.Credentials.Save(savedMeta, "Another!Passw0rd");
        Assert.True(changed.PasswordChangedUtc >= now.AddSeconds(-2));
        var removed = env.Credentials.Save(changed, "");
        Assert.Null(removed.PasswordChangedUtc);
        Assert.False(env.Credentials.HasPassword(removed));
    }

    [Fact]
    public void MigrationSixAddsVaultColumnsToAnExistingDatabase()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "old.db");
        var db = new Database(path);
        db.Migrate();
        // Simulate a schema-5 database by rebuilding credentials without the new columns.
        db.Write((c, tx) =>
        {
            Database.Exec(c, "ALTER TABLE credentials RENAME TO credentials_old;", tx);
            Database.Exec(c, "CREATE TABLE credentials (id TEXT PRIMARY KEY, name TEXT NOT NULL, kind INTEGER NOT NULL, username TEXT NULL, domain TEXT NULL, password_secret_id TEXT NULL, key_id TEXT NULL, notes TEXT NULL, updated_utc TEXT NOT NULL);", tx);
            Database.Exec(c, "INSERT INTO credentials (id, name, kind, username, updated_utc) VALUES ('00000000-0000-0000-0000-000000000001', 'Legacy', 0, 'olduser', '2025-01-02T03:04:05.0000000+00:00');", tx);
            Database.Exec(c, "DROP TABLE credentials_old;", tx);
            // Also roll sessions back to the pre-8 shape so migration 8 can be re-applied.
            Database.Exec(c, "ALTER TABLE sessions RENAME TO sessions_old;", tx);
            Database.Exec(c, "CREATE TABLE sessions (id TEXT PRIMARY KEY, folder_id TEXT NULL, name TEXT NOT NULL, protocol INTEGER NOT NULL, host TEXT NOT NULL, port INTEGER NULL, tags_json TEXT NOT NULL DEFAULT '[]', is_favorite INTEGER NOT NULL DEFAULT 0, is_template INTEGER NOT NULL DEFAULT 0, notes TEXT NULL, color_tag TEXT NULL, sort_order INTEGER NOT NULL DEFAULT 0, created_utc TEXT NOT NULL, last_connected_utc TEXT NULL, connect_count INTEGER NOT NULL DEFAULT 0, settings_json TEXT NOT NULL DEFAULT '{}', forwards_json TEXT NOT NULL DEFAULT '[]', mac_address TEXT NULL);", tx);
            Database.Exec(c, "DROP TABLE sessions_old;", tx);
            // And shortcuts to the pre-9 shape so migration 9 can be re-applied.
            Database.Exec(c, "ALTER TABLE shortcuts RENAME TO shortcuts_old;", tx);
            Database.Exec(c, "CREATE TABLE shortcuts (id TEXT PRIMARY KEY, name TEXT NOT NULL, target TEXT NOT NULL, kind INTEGER NOT NULL DEFAULT 0, description TEXT NULL, name_is_auto INTEGER NOT NULL DEFAULT 0, icon_png BLOB NULL, thumbnail_png BLOB NULL, is_favorite INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NOT NULL DEFAULT 0, created_utc TEXT NOT NULL, last_opened_utc TEXT NULL, open_count INTEGER NOT NULL DEFAULT 0);", tx);
            Database.Exec(c, "DROP TABLE shortcuts_old;", tx);
            Database.Exec(c, "DELETE FROM schema_version WHERE version = 6;", tx);
            Database.Exec(c, "DELETE FROM schema_version WHERE version = 7;", tx);
            Database.Exec(c, "DELETE FROM schema_version WHERE version = 8;", tx);
            Database.Exec(c, "DELETE FROM schema_version WHERE version = 9;", tx);
        });
        var migrated = new Database(path);
        Assert.Equal(4, migrated.Migrate());
        Assert.Equal(9, migrated.GetSchemaVersion());
        var store = new DataStore(migrated);
        store.Load();
        var legacy = Assert.Single(store.Credentials);
        Assert.Equal("Legacy", legacy.Name);
        Assert.Equal("olduser", legacy.Username);
        Assert.Null(legacy.Folder);
        Assert.Empty(legacy.Tags);
        Assert.Null(legacy.Url);
        Assert.False(legacy.IsFavorite);
        Assert.Null(legacy.PasswordChangedUtc);
        Assert.Null(legacy.LastUsedUtc);
        Assert.Null(legacy.KeePassUuid);
        Assert.Equal(legacy.UpdatedUtc, legacy.CreatedUtc);

        // Storing a KeePass link only updates the link column, not the edited timestamp or secret.
        var before = legacy.UpdatedUtc;
        store.SetCredentialKeePassUuid(legacy.Id, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var linked = store.GetCredential(legacy.Id)!;
        Assert.Equal("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", linked.KeePassUuid);
        Assert.Equal(before, linked.UpdatedUtc);
        var reopened = new DataStore(new Database(path));
        reopened.Load();
        Assert.Equal("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", reopened.GetCredential(legacy.Id)!.KeePassUuid);
    }

    [Fact]
    public void CredentialServiceImportsEntriesAndSkipsDuplicates()
    {
        using var env = new TestEnv();
        var entries = new[]
        {
            Entry("Web", "admin", "pw1", "https://web", "notes", "Prod", new[] { "edge", "prod" }, true),
            Entry("DB", "root", "pw2", "", "", "", Array.Empty<string>()),
            Entry("web", "ADMIN", "dup", "", "", "", Array.Empty<string>()), // same name + user -> skipped
        };
        var (imported, skipped) = env.Credentials.ImportEntries(entries);
        Assert.Equal(2, imported);
        Assert.Equal(1, skipped);
        var web = Assert.Single(env.Store.Credentials, c => c.Name == "Web");
        Assert.Equal(CredentialKind.Password, web.Kind);
        Assert.Equal("Prod", web.Folder);
        Assert.Equal("https://web", web.Url);
        Assert.Equal(new[] { "edge", "prod" }, web.Tags);
        Assert.True(web.IsFavorite);
        Assert.Equal("pw1", env.Credentials.GetPassword(web));
        Assert.NotNull(web.PasswordChangedUtc);
        var db = Assert.Single(env.Store.Credentials, c => c.Name == "DB");
        Assert.Equal("pw2", env.Credentials.GetPassword(db));
    }

    [Fact]
    public void KeePassImportAlsoFillsFolderAndUrlMetadata()
    {
        using var env = new TestEnv();
        var entries = new[]
        {
            new KeePassEntry("Web", "admin", "pw", "ssh://admin@web.example.com:2222", "notes", "Prod/Servers"),
        };
        var report = env.CreateImportExport().ImportKeePassEntries(entries, null, createSessions: false);
        Assert.Equal(1, report.Credentials);
        var saved = Assert.Single(env.Store.Credentials);
        Assert.Equal("ssh://admin@web.example.com:2222", saved.Url);
        Assert.Equal("Prod/Servers", saved.Folder);
        Assert.Equal("pw", env.Credentials.GetPassword(saved));
    }

    // ---------------------------------------------------------------- Services SMB transport selection / protocol / cleanup

    [Fact]
    public void ServiceTransportFallsBackOnlyInAutoModeWithCredentialAndConnectivityError()
    {
        Assert.True(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, true, "The WinRM client cannot process the request."));
        Assert.True(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, true, "Timed out after 60 seconds waiting for PowerShell."));
        Assert.True(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, true, "Connecting to remote server pc01 failed"));
        Assert.False(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, false, "WinRM is not available"));
        Assert.False(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.WinRm, true, "WinRM is not available"));
        Assert.False(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.SmbAgent, true, "WinRM is not available"));
        Assert.False(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, true, "Cannot stop service 'Spooler' because it has dependent services."));
        Assert.False(ServiceTransport.ShouldFallbackToSmbAgent(ServiceTransportPreference.Auto, true, ""));
        Assert.False(ServiceTransport.IsWinRmConnectivityError(null));
        Assert.True(ServiceTransport.IsWinRmConnectivityError("The WinRM client sent a request to an HTTP server and got a response."));
        Assert.True(ServiceTransport.IsWinRmConnectivityError("ensure TCP 5985 is reachable"));
        Assert.True(ServiceTransport.IsWinRmConnectivityError("No connection could be made because the target machine actively refused it"));
        Assert.Equal("SMB agent", ServiceTransport.Label(ServiceTransportUsed.SmbAgent));
        Assert.Equal("WinRM", ServiceTransport.Label(ServiceTransportUsed.WinRm));
        Assert.Equal("local", ServiceTransport.Label(ServiceTransportUsed.Local));
        var combined = ServiceTransport.CombineFallbackErrors("WinRM failed.", "SMB failed.");
        Assert.Contains("WinRM failed", combined);
        Assert.Contains("SMB agent fallback also failed", combined);
    }

    [Fact]
    public void SmbServiceProtocolBuildsRequestsParsesResponsesAndReportsErrors()
    {
        var request = RemoteSmbServiceProtocol.BuildRequest(7, "restart", "My \"Service\"");
        Assert.Contains("\"id\":7", request);
        Assert.Contains("\"op\":\"restart\"", request);
        Assert.Contains("\"name\":\"My \\u0022Service\\u0022\"", request, StringComparison.OrdinalIgnoreCase);

        var list = RemoteSmbServiceProtocol.ParseResponse("{\"id\":7,\"ok\":true,\"services\":[{\"name\":\"Spooler\",\"displayName\":\"Print Spooler\",\"state\":\"Running\",\"startMode\":\"Auto\",\"processId\":123,\"description\":\"Print jobs\",\"acceptStop\":true}]}");
        Assert.True(list.Ok);
        var svc = Assert.Single(list.Services!);
        Assert.Equal("Spooler", svc.Name);
        Assert.True(svc.IsRunning);
        Assert.True(svc.AcceptStop);
        Assert.Equal(123, svc.ProcessId);

        var status = RemoteSmbServiceProtocol.ParseResponse("{\"id\":2,\"ok\":true,\"status\":\"Running\"}");
        Assert.True(status.Ok);
        Assert.Equal("Running", status.Status);
        Assert.Null(status.Services);

        var error = RemoteSmbServiceProtocol.ParseResponse("{\"id\":3,\"ok\":false,\"error\":\"Service \\\"x\\\" was not found.\",\"code\":1060}");
        Assert.False(error.Ok);
        Assert.Equal(1060u, error.ErrorCode);
        Assert.Contains("not found", error.Error);

        Assert.Throws<RemoteSmbServiceException>(() => RemoteSmbServiceProtocol.ParseResponse(""));
        Assert.Throws<RemoteSmbServiceException>(() => RemoteSmbServiceProtocol.ParseResponse("{}"));
        Assert.Throws<RemoteSmbServiceException>(() => RemoteSmbServiceProtocol.ParseResponse("{\"ok\":\"yes\"}"));
        Assert.Throws<RemoteSmbServiceException>(() => RemoteSmbServiceProtocol.ParseResponse("not json"));

        Assert.Equal("Custom message", RemoteSmbServiceProtocol.DescribeError(1060, "Custom message"));
        Assert.Contains("Windows error 5", RemoteSmbServiceProtocol.DescribeError(5, null));
        Assert.Contains("LocalSystem", RemoteSmbServiceProtocol.DescribeError(5, "Access is denied"));
        Assert.Contains("LocalSystem", RemoteSmbServiceProtocol.DescribeError(5, null));
    }

    [Fact]
    public async Task SmbServiceProtocolFramesRoundTripAndRejectBadLengths()
    {
        using var ms = new MemoryStream();
        await RemoteSmbServiceProtocol.WriteFrameAsync(ms, RemoteSmbServiceProtocol.FrameJson, Encoding.UTF8.GetBytes("{\"ok\":true}"), CancellationToken.None);
        ms.Position = 0;
        var frame = await RemoteSmbServiceProtocol.ReadFrameAsync(ms, CancellationToken.None);
        Assert.NotNull(frame);
        Assert.Equal(RemoteSmbServiceProtocol.FrameJson, frame!.Value.Type);
        Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(frame.Value.Payload));
        Assert.Null(await RemoteSmbServiceProtocol.ReadFrameAsync(ms, CancellationToken.None));

        using var bad = new MemoryStream(new byte[] { 1, 0xFF, 0xFF, 0xFF, 0x7F });
        await Assert.ThrowsAsync<RemoteSmbServiceException>(() => RemoteSmbServiceProtocol.ReadFrameAsync(bad, CancellationToken.None));
    }

    [Fact]
    public void SmbTransportErrorsExplainRequirementsAndCleanupRunsAllSteps()
    {
        Assert.Contains("TCP 445", WindowsServiceManager.DescribeSmbError(new IOException("boom"), "pc01"));
        Assert.Contains("administrator", WindowsServiceManager.DescribeSmbError(new IOException("boom"), "pc01"));
        Assert.Contains("WinRM is not required", WindowsServiceManager.DescribeSmbError(new IOException("boom"), "pc01"));
        var agentError = WindowsServiceManager.DescribeSmbError(new RemoteSmbServiceException("Service \"x\" was not found."), "pc01");
        Assert.Equal("Service \"x\" was not found.", agentError);
        var scmWrapped = new InvalidOperationException("SMB agent is installed permanently as a LocalSystem service; TCP 445 is required.");
        Assert.Equal(scmWrapped.Message, WindowsServiceManager.DescribeSmbError(scmWrapped, "pc01"));

        var steps = new List<string>();
        RemoteAgentConnection.RunCleanupSteps(
            () => { steps.Add("pipes"); throw new IOException("pipe close failed"); },
            () => steps.Add("shares"));
        Assert.Equal(new[] { "pipes", "shares" }, steps);
        Assert.Equal("SessionCTRLRemoteAgent", RemoteAgentConnection.PermanentServiceName);
        Assert.Equal(@"C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe", RemoteAgentConnection.InstalledExePath);
        Assert.Contains("permanent", RemoteAgentCompiler.ReadSource(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SessionCTRL-Agent-ctl", RemoteAgentCompiler.ReadSource());
    }
}
