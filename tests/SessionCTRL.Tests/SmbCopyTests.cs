using System.Security.Cryptography;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Smb;

namespace SessionCTRL.Tests;

public sealed class SmbPathTests
{
    [Theory]
    [InlineData(@"\\PC\Share", @"\\PC\Share", "PC", "Share")]
    [InlineData(@"\\PC\Share\Folder\Sub", @"\\PC\Share\Folder\Sub", "PC", "Share")]
    [InlineData("//PC/Share/Folder", @"\\PC\Share\Folder", "PC", "Share")]
    [InlineData(@"  \\PC\C$\Backups\  ", @"\\PC\C$\Backups", "PC", "C$")]
    [InlineData("  \"\\\\pc\\share\"  ", @"\\pc\share", "pc", "share")]
    public void ParsesUncPaths(string input, string full, string server, string share)
    {
        Assert.True(SmbPath.TryParse(input, out var path, out var error), error);
        Assert.Equal(SmbPathKind.Unc, path.Kind);
        Assert.Equal(full, path.FullPath);
        Assert.Equal(server, path.Server);
        Assert.Equal(share, path.Share);
        Assert.Equal($@"\\{server}\{share}", path.ShareRoot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\PC")]
    [InlineData(@"\\PC\")]
    [InlineData("relative\\folder")]
    [InlineData(@"\\PC\Sh<are")]
    [InlineData(@"\\PC\Share\..\x")]
    public void RejectsBadPaths(string input)
    {
        Assert.False(SmbPath.TryParse(input, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ParsesLocalPathsAndExpandsVariables()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rh-smb-path-test-" + Guid.NewGuid().ToString("N"));
        Assert.True(SmbPath.TryParse(dir + Path.DirectorySeparatorChar, out var path, out var error), error);
        Assert.Equal(SmbPathKind.Local, path.Kind);
        Assert.Equal(dir, path.FullPath);
        Assert.Null(path.ShareRoot);

        var previous = Environment.GetEnvironmentVariable("RH_SMB_TEST_ROOT");
        Environment.SetEnvironmentVariable("RH_SMB_TEST_ROOT", dir);
        try
        {
            Assert.True(SmbPath.TryParse(@"%RH_SMB_TEST_ROOT%\child", out var expanded, out error), error);
            Assert.Equal(Path.Combine(dir, "child"), expanded.FullPath);
        }
        finally { Environment.SetEnvironmentVariable("RH_SMB_TEST_ROOT", previous); }
    }

    [Fact]
    public void KeepsDriveRoots()
    {
        Assert.True(SmbPath.TryParse(@"D:\", out var path, out var error), error);
        Assert.Equal(@"D:\", path.FullPath);
    }

    [Theory]
    [InlineData(@"\\PC\Share\", true)]
    [InlineData(@"\\PC\Share", false)]
    [InlineData("D:/folder/", true)]
    [InlineData("  \"D:\\folder\\\"  ", true)]
    [InlineData("", false)]
    public void DetectsTrailingSeparators(string input, bool expected) => Assert.Equal(expected, SmbPath.EndsWithSeparator(input));
}

public sealed class SmbCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rh-smb-" + Guid.NewGuid().ToString("N"));

    public SmbCopyTests() { Directory.CreateDirectory(_root); }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                var attrs = File.GetAttributes(f);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, attrs & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(_root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());

    private static byte[] Random(int n)
    {
        var b = new byte[n];
        new Random(n * 7919 + 13).NextBytes(b);
        return b;
    }

    private sealed class Capture : IProgress<SmbCopyUpdate>
    {
        public List<SmbCopyUpdate> Updates { get; } = new();
        public Action<SmbCopyUpdate>? OnUpdate { get; set; }
        public void Report(SmbCopyUpdate value) { Updates.Add(value); OnUpdate?.Invoke(value); }
    }

    private static SmbCopyRequest Req(string source, string destination, ConflictPolicy policy = ConflictPolicy.Overwrite, bool timestamps = true) =>
        new() { Source = source, Destination = destination, ConflictPolicy = policy, PreserveTimestamps = timestamps, BufferSize = 64 * 1024 };

    // ------------------------------------------------------------------ single files

    [Fact]
    public async Task CopiesOneFileToANewPath()
    {
        var source = P("source.bin");
        var dest = P("out", "copy.bin");
        var data = Random(300_000);
        await File.WriteAllBytesAsync(source, data);
        var old = new DateTime(2020, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, old);

        var progress = new Capture();
        var engine = new SmbCopyEngine();
        var result = await engine.CopyAsync(Req(source, dest), progress);

        Assert.False(result.Cancelled);
        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(data, await File.ReadAllBytesAsync(dest));
        Assert.Equal(data.LongLength, result.BytesCopied);
        Assert.Equal(old, File.GetLastWriteTimeUtc(dest), TimeSpan.FromSeconds(2));
        Assert.False(File.Exists(dest + ".sessionctrl-part"));

        var planned = Assert.Single(progress.Updates, u => u.Phase == SmbCopyPhase.Planned);
        Assert.NotNull(planned.Plan);
        Assert.Equal(data.LongLength, planned.TotalBytes);
        Assert.Contains(progress.Updates, u => u.Phase == SmbCopyPhase.Completed);
        Assert.All(progress.Updates, u => Assert.InRange(u.ProcessedBytes, 0, data.LongLength));
    }

    [Fact]
    public async Task CopiesFileIntoExistingFolder()
    {
        var source = P("report.txt");
        var folder = P("dest");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(source, "hello");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, folder));

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(folder, "report.txt")));
    }

    [Fact]
    public async Task TrailingSeparatorOnDestinationMeansFolder()
    {
        var source = P("note.txt");
        await File.WriteAllTextAsync(source, "hi");
        var destFolder = P("Brand New Folder");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, destFolder + Path.DirectorySeparatorChar));

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal("hi", await File.ReadAllTextAsync(Path.Combine(destFolder, "note.txt")));
    }

    [Fact]
    public async Task CanTurnOffTimestampPreservation()
    {
        var source = P("t.txt");
        var dest = P("t-copy.txt");
        await File.WriteAllTextAsync(source, "x");
        File.SetLastWriteTimeUtc(source, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        await new SmbCopyEngine().CopyAsync(Req(source, dest, timestamps: false));

        Assert.True(File.GetLastWriteTimeUtc(dest) > DateTime.UtcNow.AddDays(-1));
    }

    // ------------------------------------------------------------------ folders

    [Fact]
    public async Task CopiesFolderTreeIncludingEmptyFoldersAndUnicodeNames()
    {
        var source = P("src");
        Directory.CreateDirectory(Path.Combine(source, "a", "b"));
        Directory.CreateDirectory(Path.Combine(source, "a", "a"));
        Directory.CreateDirectory(Path.Combine(source, "empty folder"));
        Directory.CreateDirectory(Path.Combine(source, "ünïcode dir"));
        var files = new Dictionary<string, byte[]>
        {
            [Path.Combine("root.txt")] = Random(10),
            [Path.Combine("a", "one.bin")] = Random(70_000),
            [Path.Combine("a", "b", "two.bin")] = Random(64 * 1024 + 17),
            [Path.Combine("a", "a", "zero.dat")] = Array.Empty<byte>(),
            [Path.Combine("ünïcode dir", "résumé file.txt")] = Random(5000),
        };
        foreach (var (rel, data) in files) await File.WriteAllBytesAsync(Path.Combine(source, rel), data);

        var dest = P("dst");
        var progress = new Capture();
        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest), progress);

        Assert.False(result.Cancelled);
        Assert.Equal(files.Count, result.CompletedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(files.Values.Sum(v => (long)v.Length), result.BytesCopied);
        Assert.True(Directory.Exists(Path.Combine(dest, "empty folder")));
        Assert.True(Directory.Exists(Path.Combine(dest, "a", "b")));
        foreach (var (rel, data) in files)
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(dest, rel)));
        Assert.Empty(Directory.EnumerateFiles(dest, "*.sessionctrl-part", SearchOption.AllDirectories));

        var planned = Assert.Single(progress.Updates, u => u.Phase == SmbCopyPhase.Planned);
        Assert.Equal(files.Count, planned.Plan!.Items.Count);
        Assert.Equal(files.Values.Sum(v => (long)v.Length), planned.TotalBytes);
        Assert.Equal(100, progress.Updates.Last(u => u.Phase == SmbCopyPhase.Completed).ProcessedBytes * 100.0 / Math.Max(1, planned.TotalBytes), 0);
    }

    [Fact]
    public async Task CopiesEmptyFolder()
    {
        var source = P("empty-src");
        Directory.CreateDirectory(source);
        var dest = P("empty-dst");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest));

        Assert.Empty(result.Items);
        Assert.True(Directory.Exists(dest));
    }

    [Fact]
    public async Task MergesIntoExistingFolderWithoutReplacingUnrelatedFiles()
    {
        var source = P("src");
        var dest = P("dst");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(dest);
        await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new");
        await File.WriteAllTextAsync(Path.Combine(dest, "keep.txt"), "keep");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest));

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(dest, "new.txt")));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(dest, "keep.txt")));
    }

    // ------------------------------------------------------------------ conflicts

    [Fact]
    public async Task SkipKeepsExistingFile()
    {
        var source = P("same.txt");
        var dest = P("same.txt.dest");
        await File.WriteAllTextAsync(source, "new");
        await File.WriteAllTextAsync(dest, "old");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Skip));

        Assert.Equal(1, result.SkippedCount);
        Assert.Equal("old", await File.ReadAllTextAsync(dest));
        Assert.Equal(SmbCopyItemState.Skipped, result.Items[0].State);
    }

    [Fact]
    public async Task OverwriteReplacesExistingFileEvenWhenReadOnly()
    {
        var source = P("same.txt");
        var dest = P("same.txt.dest");
        await File.WriteAllTextAsync(source, "new content");
        await File.WriteAllTextAsync(dest, "old content");
        File.SetAttributes(dest, File.GetAttributes(dest) | FileAttributes.ReadOnly);

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Overwrite));

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal("new content", await File.ReadAllTextAsync(dest));
    }

    [Fact]
    public async Task RenameKeepsBothFiles()
    {
        var source = P("report.txt");
        var outDir = P("out");
        Directory.CreateDirectory(outDir);
        var dest = Path.Combine(outDir, "report.txt");
        await File.WriteAllTextAsync(source, "new");
        await File.WriteAllTextAsync(dest, "old");

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Rename));

        Assert.Equal(1, result.CompletedCount);
        Assert.Equal("old", await File.ReadAllTextAsync(dest));
        Assert.EndsWith("report (1).txt", result.Items[0].DestinationPath);
        Assert.Equal("new", await File.ReadAllTextAsync(result.Items[0].DestinationPath));
        Assert.Contains("report (1).txt", result.Items[0].Note);
    }

    [Fact]
    public async Task OverwriteIfNewerOnlyReplacesOlderFiles()
    {
        var source = P("data.txt");
        var dest = P("data-out.txt");
        await File.WriteAllTextAsync(source, "fresh");
        await File.WriteAllTextAsync(dest, "stale");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow);
        File.SetLastWriteTimeUtc(dest, DateTime.UtcNow.AddMinutes(-10));

        var first = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.OverwriteIfNewer));
        Assert.Equal(1, first.CompletedCount);
        Assert.Equal("fresh", await File.ReadAllTextAsync(dest));

        // Make the source look older than the destination: now it must be skipped.
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-30));
        File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);
        await File.WriteAllTextAsync(source, "older edit");
        var second = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.OverwriteIfNewer));
        Assert.Equal(1, second.SkippedCount);
        Assert.Equal("fresh", await File.ReadAllTextAsync(dest));
    }

    [Fact]
    public async Task AskIsCalledOnceWhenApplyToAllIsChosen()
    {
        var source = P("src");
        var dest = P("dst");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(dest);
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(source, name), "new " + name);
            await File.WriteAllTextAsync(Path.Combine(dest, name), "old " + name);
        }

        var requests = new List<TransferConflictRequest>();
        Task<TransferConflictResponse> Ask(TransferConflictRequest r, CancellationToken ct)
        {
            requests.Add(r);
            return Task.FromResult(new TransferConflictResponse(ConflictDecision.Rename, ApplyToAll: true));
        }

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Ask), null, Ask);

        Assert.Single(requests);
        Assert.Equal(3, result.CompletedCount);
        foreach (var name in new[] { "a", "b", "c" })
        {
            Assert.Equal($"old {name}.txt", await File.ReadAllTextAsync(Path.Combine(dest, name + ".txt")));
            Assert.Equal($"new {name}.txt", await File.ReadAllTextAsync(Path.Combine(dest, $"{name} (1).txt")));
        }
    }

    [Fact]
    public async Task AskSkipLeavesDestinationUntouched()
    {
        var source = P("f.txt");
        var dest = P("f-out.txt");
        await File.WriteAllTextAsync(source, "new");
        await File.WriteAllTextAsync(dest, "old");
        TransferConflictRequest? seen = null;

        var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Ask), null, (r, _) =>
        {
            seen = r;
            return Task.FromResult(new TransferConflictResponse(ConflictDecision.Skip, false));
        });

        Assert.NotNull(seen);
        Assert.Equal("f-out.txt", seen!.FileName);
        Assert.Equal("old", await File.ReadAllTextAsync(dest));
        Assert.Equal(1, result.SkippedCount);
    }

    // ------------------------------------------------------------------ validation and failures

    [Fact]
    public async Task MissingSourceIsReported()
    {
        var ex = await Assert.ThrowsAsync<SmbCopyException>(() =>
            new SmbCopyEngine().CopyAsync(Req(P("nope.txt"), P("out.txt"))));
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public async Task BadPathIsReportedBeforeAnyWork()
    {
        var ex = await Assert.ThrowsAsync<SmbCopyException>(() =>
            new SmbCopyEngine().CopyAsync(Req("relative\\path", P("out"))));
        Assert.Contains("Source path", ex.Message);
    }

    [Fact]
    public async Task CopyingAFolderIntoItselfIsRefused()
    {
        var source = P("tree");
        Directory.CreateDirectory(source);
        await Assert.ThrowsAsync<SmbCopyException>(() => new SmbCopyEngine().CopyAsync(Req(source, source)));
        await Assert.ThrowsAsync<SmbCopyException>(() => new SmbCopyEngine().CopyAsync(Req(source, Path.Combine(source, "inner"))));
    }

    [Fact]
    public async Task CopyingAFileOntoItselfIsRefused()
    {
        var file = P("self.txt");
        await File.WriteAllTextAsync(file, "x");
        var ex = await Assert.ThrowsAsync<SmbCopyException>(() => new SmbCopyEngine().CopyAsync(Req(file, file)));
        Assert.Contains("same file", ex.Message);
    }

    [Fact]
    public async Task FolderOntoAFilePathIsRefused()
    {
        var source = P("folder");
        var destFile = P("existing.txt");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(destFile, "x");
        var ex = await Assert.ThrowsAsync<SmbCopyException>(() => new SmbCopyEngine().CopyAsync(Req(source, destFile)));
        Assert.Contains("is a file", ex.Message);
    }

    [Fact]
    public async Task LockedDestinationFailsThatFileAndContinues()
    {
        var source = P("src");
        var dest = P("dst");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(dest);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "new a");
        await File.WriteAllTextAsync(Path.Combine(source, "b.txt"), "new b");
        var lockedPath = Path.Combine(dest, "a.txt");
        await File.WriteAllTextAsync(lockedPath, "old a");

        using (var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await new SmbCopyEngine().CopyAsync(Req(source, dest, ConflictPolicy.Overwrite));
            Assert.Equal(1, result.FailedCount);
            Assert.Equal(1, result.CompletedCount);
            Assert.Equal(SmbCopyItemState.Failed, result.Items.Single(i => i.RelativePath == "a.txt").State);
            Assert.False(string.IsNullOrWhiteSpace(result.Items.Single(i => i.RelativePath == "a.txt").Error));
            Assert.Equal("new b", await File.ReadAllTextAsync(Path.Combine(dest, "b.txt")));
        }

        Assert.Empty(Directory.EnumerateFiles(dest, "*.sessionctrl-part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancelStopsAndRemovesThePartialFile()
    {
        // Report every chunk so the test cancels right after the first chunk has been written.
        var source = P("big.bin");
        var dest = P("big-copy.bin");
        await File.WriteAllBytesAsync(source, Random(1024 * 1024));
        using var cts = new CancellationTokenSource();
        var progress = new Capture
        {
            OnUpdate = u =>
            {
                if (u.Phase == SmbCopyPhase.Copying && u.Item is { State: SmbCopyItemState.Copying } && u.Item.BytesCopied > 0) cts.Cancel();
            },
        };
        var request = new SmbCopyRequest
        {
            Source = source, Destination = dest, ConflictPolicy = ConflictPolicy.Overwrite, BufferSize = 64 * 1024, ProgressIntervalMs = 0,
        };

        var result = await new SmbCopyEngine().CopyAsync(request, progress, null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(1, result.CancelledCount);
        Assert.Equal(0, result.CompletedCount);
        Assert.Equal(SmbCopyItemState.Cancelled, result.Items[0].State);
        Assert.InRange(result.Items[0].BytesCopied, 1, 1024 * 1024 - 1);
        Assert.Contains(progress.Updates, u => u.Phase == SmbCopyPhase.Copying && u.ProcessedBytes > 0);
        Assert.Equal(SmbCopyPhase.Cancelled, progress.Updates[^1].Phase);
        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".sessionctrl-part"));
    }

    // ------------------------------------------------------------------ credentials / connections

    private sealed class FakeConnector : ISmbConnector
    {
        public List<(string Root, string? User, string? Password)> Connected { get; } = new();
        public List<string> Disposed { get; } = new();
        public IDisposable Connect(string shareRoot, string? userName, string? password)
        {
            Connected.Add((shareRoot, userName, password));
            return new Scope(shareRoot, Disposed);
        }
        private sealed class Scope : IDisposable
        {
            private readonly string _root;
            private readonly List<string> _disposed;
            public Scope(string root, List<string> disposed) { _root = root; _disposed = disposed; }
            public void Dispose() => _disposed.Add(_root);
        }
    }

    [Fact]
    public async Task CredentialsConnectOncePerShareAndAreReleasedAfterwards()
    {
        var connector = new FakeConnector();
        var engine = new SmbCopyEngine(connector);
        var request = new SmbCopyRequest
        {
            Source = @"\\FakePC\Share\a.bin",
            Destination = @"\\FakePC\Share\b.bin",
            SourceCredentials = new SmbCredentials("PC\\alice", "secret"),
            DestinationCredentials = new SmbCredentials("PC\\alice", "secret"),
        };

        // The share does not really exist; the engine connects first, then reports the missing source.
        await Assert.ThrowsAsync<SmbCopyException>(() => engine.CopyAsync(request));

        var call = Assert.Single(connector.Connected);
        Assert.Equal(@"\\FakePC\Share", call.Root);
        Assert.Equal("PC\\alice", call.User);
        Assert.Equal("secret", call.Password);
        Assert.Equal(new[] { @"\\FakePC\Share" }, connector.Disposed);
    }

    [Fact]
    public async Task DifferentServersGetSeparateConnections()
    {
        var connector = new FakeConnector();
        var engine = new SmbCopyEngine(connector);
        var request = new SmbCopyRequest
        {
            Source = @"\\PC-A\Share\file.bin",
            Destination = @"\\PC-B\Share\file.bin",
            SourceCredentials = new SmbCredentials("PC-A\\alice", "one"),
            DestinationCredentials = new SmbCredentials("PC-B\\bob", "two"),
        };

        await Assert.ThrowsAsync<SmbCopyException>(() => engine.CopyAsync(request));

        Assert.Equal(2, connector.Connected.Count);
        Assert.Equal(@"\\PC-A\Share", connector.Connected[0].Root);
        Assert.Equal(@"\\PC-B\Share", connector.Connected[1].Root);
        Assert.Equal(2, connector.Disposed.Count);
    }

    [Fact]
    public async Task NoCredentialsMeansNoExplicitConnection()
    {
        var connector = new FakeConnector();
        var engine = new SmbCopyEngine(connector);
        var request = new SmbCopyRequest
        {
            Source = @"\\FakePC\Share\a.bin",
            Destination = @"\\FakePC\Share\b.bin",
            SourceCredentials = new SmbCredentials("", ""),
            DestinationCredentials = null,
        };

        await Assert.ThrowsAsync<SmbCopyException>(() => engine.CopyAsync(request));

        Assert.Empty(connector.Connected);
        Assert.Empty(connector.Disposed);
    }
}
