using System.Text;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Sync;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Sync;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.Tests;

public class FilesTransferFeaturesTests
{
    // ---------------------------------------------------------------- folder sync planner

    [Fact]
    public void SyncPlannerDetectsNewChangedAndDeletedEntries()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var source = new[]
        {
            new SyncEntry("docs", true, 0, t0),
            new SyncEntry("docs/readme.md", false, 100, t0),
            new SyncEntry("docs/same.txt", false, 10, t0),
            new SyncEntry("docs/changed.txt", false, 20, t0),
            new SyncEntry("docs/new.txt", false, 5, t0),
        };
        var dest = new[]
        {
            new SyncEntry("docs", true, 0, t0),
            new SyncEntry("docs/readme.md", false, 100, t0),
            new SyncEntry("docs/same.txt", false, 10, t0.AddSeconds(1)),
            new SyncEntry("docs/changed.txt", false, 21, t0),
            new SyncEntry("docs/extra.txt", false, 1, t0),
        };

        var plan = FolderSyncPlanner.BuildPlan(source, dest, deleteExtras: false);
        Assert.Equal(1, plan.NewFiles);      // docs/new.txt (readme.md exists at the destination)
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "docs/changed.txt" && c.Reason == "size changed");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "docs/new.txt" && c.Reason == "new file");
        Assert.DoesNotContain(plan.Changes, c => c.RelativePath == "docs/same.txt"); // 1s timestamp difference is within tolerance
        Assert.DoesNotContain(plan.Changes, c => c.RelativePath == "docs/extra.txt"); // deleteExtras off
        Assert.Equal(1, plan.ChangedFiles);
        Assert.Equal(0, plan.Deletions);
        Assert.True(plan.HasChanges);

        var mirror = FolderSyncPlanner.BuildPlan(source, dest, deleteExtras: true);
        Assert.Contains(mirror.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "docs/extra.txt");
        Assert.Equal(1, mirror.Deletions);
        // Deletions come first in the execution order.
        Assert.Equal(SyncChangeKind.Delete, mirror.Changes[0].Kind);
    }

    [Fact]
    public void SyncPlannerMirrorsExtrasWithTopMostFoldersAndTypeConflicts()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var source = new[]
        {
            new SyncEntry("a", true, 0, t0),
            new SyncEntry("a/keep.txt", false, 3, t0),
            new SyncEntry("wasdir", false, 5, t0), // file now where destination has a folder
            new SyncEntry("wasfile", true, 0, t0), // folder now where destination has a file
        };
        var dest = new[]
        {
            new SyncEntry("a", true, 0, t0),
            new SyncEntry("a/keep.txt", false, 3, t0),
            new SyncEntry("wasdir", true, 0, t0),
            new SyncEntry("wasdir/inside.txt", false, 2, t0),
            new SyncEntry("wasfile", false, 2, t0),
            new SyncEntry("old", true, 0, t0),
            new SyncEntry("old/child", true, 0, t0),
            new SyncEntry("old/child/file.txt", false, 1, t0),
        };
        var plan = FolderSyncPlanner.BuildPlan(source, dest, deleteExtras: true);

        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "old" && c.IsDirectory);
        Assert.DoesNotContain(plan.Changes, c => c.RelativePath == "old/child" || c.RelativePath == "old/child/file.txt");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "wasdir" && c.IsDirectory);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "wasdir" && !c.IsDirectory);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "wasfile" && !c.IsDirectory);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "wasfile" && c.IsDirectory);
        Assert.DoesNotContain(plan.Changes, c => c.RelativePath == "a/keep.txt");
        Assert.Equal(3, plan.Deletions);
    }

    [Fact]
    public void SyncPlannerTreatsNewerTimestampAsChanged()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var src = new[] { new SyncEntry("cfg.txt", false, 10, t0.AddSeconds(10)) };
        var dst = new[] { new SyncEntry("cfg.txt", false, 10, t0) };
        var plan = FolderSyncPlanner.BuildPlan(src, dst, false);
        var change = Assert.Single(plan.Changes);
        Assert.Equal("newer than destination", change.Reason);
        Assert.Equal(1, plan.ChangedFiles);
        Assert.Contains("1 changed file", plan.Summary);
    }

    // ---------------------------------------------------------------- folder sync execution

    [Fact]
    public async Task FolderSyncRunnerMirrorsLocalToRemoteThroughFakeFileSystem()
    {
        using var env = new TestEnv();
        using var local = new TempDir("rhsync");
        Directory.CreateDirectory(Path.Combine(local.Path, "sub"));
        File.WriteAllText(Path.Combine(local.Path, "new.txt"), "hello");
        File.WriteAllText(Path.Combine(local.Path, "changed.txt"), "new content!");
        File.WriteAllText(Path.Combine(local.Path, "sub", "deep.conf"), "x=1");
        var changedTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(local.Path, "changed.txt"), changedTime);

        var fs = new FakeRemoteFileSystem();
        fs.AddFile("/site/changed.txt", Encoding.UTF8.GetBytes("old"), new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        fs.AddFile("/site/extra.txt", Encoding.UTF8.GetBytes("extra"), new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        fs.AddDirectory("/site/olddir");
        fs.AddFile("/site/olddir/gone.txt", new byte[] { 1 }, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var job = new SyncJob
        {
            Name = "site", SessionId = Guid.NewGuid(), Direction = SyncDirection.LocalToRemote,
            LocalFolder = local.Path, RemoteFolder = "/site", DeleteExtras = true,
        };
        var plan = await FolderSyncRunner.PreviewAsync(job, fs, CancellationToken.None);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "new.txt" && c.Reason == "new file");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "changed.txt");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "sub" && c.IsDirectory);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "sub/deep.conf");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "extra.txt");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "olddir" && c.IsDirectory);
        Assert.DoesNotContain(plan.Changes, c => c.RelativePath == "olddir/gone.txt");

        var result = await FolderSyncRunner.RunAsync(job, plan, fs, verifyChecksum: true, null, CancellationToken.None);
        Assert.Equal(0, result.Failed);
        Assert.Equal(3, result.CopiedFiles);
        Assert.Equal(1, result.CreatedFolders);
        Assert.Equal(2, result.Deleted);
        Assert.Equal("hello", Encoding.UTF8.GetString(fs.GetFile("/site/new.txt")!));
        Assert.Equal("new content!", Encoding.UTF8.GetString(fs.GetFile("/site/changed.txt")!));
        Assert.Equal("x=1", Encoding.UTF8.GetString(fs.GetFile("/site/sub/deep.conf")!));
        Assert.Null(fs.GetFile("/site/extra.txt"));
        Assert.Null(fs.GetFile("/site/olddir/gone.txt"));
        Assert.Empty(fs.TempFiles);

        var second = await FolderSyncRunner.PreviewAsync(job, fs, CancellationToken.None);
        Assert.False(second.HasChanges, second.Summary);
    }

    [Fact]
    public async Task FolderSyncRunnerMirrorsRemoteToLocal()
    {
        using var env = new TestEnv();
        using var local = new TempDir("rhsync");
        File.WriteAllText(Path.Combine(local.Path, "local-extra.txt"), "remove me");
        var fs = new FakeRemoteFileSystem();
        fs.AddFile("/www/index.html", Encoding.UTF8.GetBytes("<h1>hi</h1>"));
        fs.AddFile("/www/assets/app.js", Encoding.UTF8.GetBytes("console.log(1)"));
        var job = new SyncJob { Name = "www", SessionId = Guid.NewGuid(), Direction = SyncDirection.RemoteToLocal, LocalFolder = local.Path, RemoteFolder = "/www", DeleteExtras = true };
        var plan = await FolderSyncRunner.PreviewAsync(job, fs, CancellationToken.None);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "index.html");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "assets" && c.IsDirectory);
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Copy && c.RelativePath == "assets/app.js");
        Assert.Contains(plan.Changes, c => c.Kind == SyncChangeKind.Delete && c.RelativePath == "local-extra.txt");
        var result = await FolderSyncRunner.RunAsync(job, plan, fs, verifyChecksum: true, null, CancellationToken.None);
        Assert.Equal(0, result.Failed);
        Assert.Equal("<h1>hi</h1>", File.ReadAllText(Path.Combine(local.Path, "index.html")));
        Assert.Equal("console.log(1)", File.ReadAllText(Path.Combine(local.Path, "assets", "app.js")));
        Assert.False(File.Exists(Path.Combine(local.Path, "local-extra.txt")));
        Assert.Equal(2, result.CopiedFiles);
    }

    [Fact]
    public async Task SavedSyncJobsPersistAcrossReload()
    {
        using var env = new TestEnv();
        var job = new SyncJob
        {
            Name = "Site upload", SessionId = Guid.NewGuid(), SessionName = "web01", Direction = SyncDirection.LocalToRemote,
            LocalFolder = @"C:\site", RemoteFolder = "/var/www/site", DeleteExtras = true,
        };
        env.Store.SaveSyncJob(job);
        var fresh = new DataStore(new Database(env.DbPath));
        fresh.Load();
        var stored = Assert.Single(fresh.SyncJobs);
        Assert.Equal(job.Id, stored.Id);
        Assert.Equal("Site upload", stored.Name);
        Assert.Equal(job.SessionId, stored.SessionId);
        Assert.Equal(SyncDirection.LocalToRemote, stored.Direction);
        Assert.Equal("/var/www/site", stored.RemoteFolder);
        Assert.True(stored.DeleteExtras);

        stored.LastRunUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        stored.LastResult = "Copied 2 files";
        fresh.SaveSyncJob(stored);
        var again = new DataStore(new Database(env.DbPath));
        again.Load();
        Assert.Equal("Copied 2 files", again.GetSyncJob(job.Id)!.LastResult);
        Assert.Equal(stored.LastRunUtc, again.GetSyncJob(job.Id)!.LastRunUtc);

        again.DeleteSyncJob(job.Id);
        var afterDelete = new DataStore(new Database(env.DbPath));
        afterDelete.Load();
        Assert.Empty(afterDelete.SyncJobs);
    }

    // ---------------------------------------------------------------- remote file search

    [Fact]
    public void RemoteFileSearchSupportsPlainTextWildcardsAndValidation()
    {
        Assert.True(RemoteFileSearch.IsMatch("nginx.conf", "nginx"));
        Assert.True(RemoteFileSearch.IsMatch("NGINX.CONF", "nginx"));
        Assert.False(RemoteFileSearch.IsMatch("apache.conf", "nginx"));
        Assert.True(RemoteFileSearch.IsMatch("nginx.conf", "*.conf"));
        Assert.False(RemoteFileSearch.IsMatch("nginx.conf.bak", "*.conf"));
        Assert.True(RemoteFileSearch.IsMatch("app1.log", "app?.log"));
        Assert.False(RemoteFileSearch.IsMatch("app10.log", "app?.log"));
        Assert.True(RemoteFileSearch.IsMatch("a-b-c.txt", "a*c.txt"));
        Assert.True(RemoteFileSearch.IsMatch("anything", "*"));
        Assert.False(RemoteFileSearch.IsMatch("anything", ""));
        Assert.True(RemoteFileSearch.ValidatePattern("*.conf") == null);
        Assert.NotNull(RemoteFileSearch.ValidatePattern(""));
        Assert.NotNull(RemoteFileSearch.ValidatePattern("dir/file"));
        Assert.NotNull(RemoteFileSearch.ValidatePattern("bad\\name"));
        Assert.NotNull(RemoteFileSearch.ValidatePattern(new string('a', 201)));
    }

    // ---------------------------------------------------------------- remote text editor helpers

    [Fact]
    public void TextFileInspectorDetectsBinaryAndDecodesBomVariants()
    {
        Assert.False(TextFileInspector.LooksBinary(Encoding.UTF8.GetBytes("key=value\n# comment\n")));
        Assert.True(TextFileInspector.LooksBinary(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02 }));
        Assert.True(TextFileInspector.LooksBinary(new byte[] { 1, 2, 3, 4, 0, 5, 6, 7 }));

        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("line1\nline2")).ToArray();
        Assert.True(TextFileInspector.HasUtf8Bom(utf8Bom));
        var decoded = TextFileInspector.Decode(utf8Bom, out var hadBom);
        Assert.True(hadBom);
        Assert.Equal("line1\nline2", decoded);
        Assert.Equal(utf8Bom, TextFileInspector.Encode(decoded, withUtf8Bom: true));
        Assert.Equal(Encoding.UTF8.GetBytes("line1\nline2"), TextFileInspector.Encode(decoded, withUtf8Bom: false));

        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("hello")).ToArray();
        Assert.False(TextFileInspector.LooksBinary(utf16.AsSpan(0, 8)));
        Assert.Equal("hello", TextFileInspector.Decode(utf16, out var bom16));
        Assert.False(bom16);
    }

    [Fact]
    public void TextFileInspectorSelectsBasicSyntaxByFileName()
    {
        Assert.Equal("config", TextFileInspector.SyntaxKey("ssh_config"));
        Assert.Equal("config", TextFileInspector.SyntaxKey("nginx.conf", "server { listen 80; }"));
        Assert.Equal("xml", TextFileInspector.SyntaxKey("web.config", "<?xml version=\"1.0\"?><configuration/>"));
        Assert.Equal("config", TextFileInspector.SyntaxKey("app.config", "key=value"));
        Assert.Equal("shell", TextFileInspector.SyntaxKey("backup.sh"));
        Assert.Equal("shell", TextFileInspector.SyntaxKey("nginx.service"));
        Assert.Equal("powershell", TextFileInspector.SyntaxKey("deploy.ps1"));
        Assert.Equal("json", TextFileInspector.SyntaxKey("settings.json"));
        Assert.Null(TextFileInspector.SyntaxKey("photo.png"));
        Assert.True(TextFileInspector.IsLikelyTextName("README.md"));
        Assert.True(TextFileInspector.IsLikelyTextName("sshd_config"));
        Assert.False(TextFileInspector.IsLikelyTextName("archive.zip"));
    }

    // ---------------------------------------------------------------- remote file operations / checksum

    [Fact]
    public async Task RemoteFileOperationsRoundTripWithChecksumVerification()
    {
        using var local = new TempDir("rhops");
        var fs = new FakeRemoteFileSystem();
        fs.AddDirectory("/etc/nginx");
        fs.AddDirectory("/tmp");
        var data = Encoding.UTF8.GetBytes("server { listen 80; root /var/www; }\n");
        await RemoteFileOperations.WriteAllBytesAtomicAsync(fs, "/etc/nginx/site.conf", data, null, CancellationToken.None);
        Assert.Equal(data, fs.GetFile("/etc/nginx/site.conf"));
        Assert.Empty(fs.TempFiles);
        Assert.Equal(RemoteFileOperations.Sha256Hex(data), await RemoteFileOperations.Sha256RemoteFileAsync(fs, "/etc/nginx/site.conf", CancellationToken.None));
        Assert.Equal(data, await RemoteFileOperations.ReadAllBytesAsync(fs, "/etc/nginx/site.conf", 1024, CancellationToken.None));

        var tooLarge = await Assert.ThrowsAsync<IOException>(() => RemoteFileOperations.ReadAllBytesAsync(fs, "/etc/nginx/site.conf", 4, CancellationToken.None));
        Assert.Contains("too large", tooLarge.Message);

        var src = Path.Combine(local.Path, "upload.txt");
        await File.WriteAllTextAsync(src, "upload me");
        await RemoteFileOperations.UploadFileAtomicAsync(fs, src, "/tmp/uploaded.txt", verify: true, CancellationToken.None);
        Assert.Equal("upload me", Encoding.UTF8.GetString(fs.GetFile("/tmp/uploaded.txt")!));
        Assert.Empty(fs.TempFiles);

        var dst = Path.Combine(local.Path, "sub", "downloaded.txt");
        await RemoteFileOperations.DownloadFileAtomicAsync(fs, "/tmp/uploaded.txt", dst, verify: true, CancellationToken.None);
        Assert.Equal("upload me", await File.ReadAllTextAsync(dst));
    }

    [Fact]
    public async Task TransferQueueVerifiesChecksumsWhenEnabled()
    {
        using var env = new TestEnv();
        using var local = new TempDir("rhverify");
        var fs = new FakeRemoteFileSystem();
        fs.AddDirectory("/etc");
        var options = new TransferQueueOptions { Concurrency = 1, RetryDelay = TimeSpan.FromMilliseconds(20), VerifyChecksum = true, PreserveTimestamps = false };
        using var queue = new TransferQueue(new FakeFileSystemFactory(fs), new FakePrompts(), () => options);
        var session = new Session { Name = "srv", Host = "srv.example.com" };
        var localFile = Path.Combine(local.Path, "config.txt");
        await File.WriteAllTextAsync(localFile, "verified upload");
        queue.EnqueueUploads(session, new[] { localFile }, "/etc", ConflictPolicy.Overwrite);
        await Wait.UntilAsync(() => queue.Jobs.Count == 1 && queue.Jobs[0].IsFinished, "upload finished");
        Assert.Equal(TransferState.Completed, queue.Jobs[0].State);
        Assert.Equal("verified upload", Encoding.UTF8.GetString(fs.GetFile("/etc/config.txt")!));
        Assert.True(fs.DownloadCalls.Any(c => c.Path.StartsWith("/etc/.config.txt.", StringComparison.Ordinal) && c.Path.EndsWith(TransferQueue.TempSuffix, StringComparison.Ordinal)));

        fs.AddFile("/etc/remote.txt", Encoding.UTF8.GetBytes("verified download"));
        var target = Path.Combine(local.Path, "remote.txt");
        queue.EnqueueDownloads(session, new[] { new RemoteEntry("remote.txt", "/etc/remote.txt", false, false, 17, null, null, null) }, local.Path, ConflictPolicy.Overwrite);
        await Wait.UntilAsync(() => queue.Jobs.Count == 2 && queue.Jobs[1].IsFinished, "download finished");
        Assert.Equal(TransferState.Completed, queue.Jobs[1].State);
        Assert.Equal("verified download", await File.ReadAllTextAsync(target));
    }
}
