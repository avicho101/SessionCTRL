using System.IO.Compression;
using System.Reflection;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Readers;
using SessionCTRL.Core.Archives;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Archives;

namespace SessionCTRL.Tests;

/// <summary>Validation of the 0.4 Archive Manager: formats, path safety, split volumes, create/extract/update/test, CLI parsing.</summary>
public sealed class ArchiveManagerTests
{
    private readonly ArchiveEngine _engine = new();
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static string BuildSourceTree(TempDir dir)
    {
        var src = dir.Combine("source");
        WriteText(Path.Combine(src, "alpha.txt"), "alpha content line\n" + new string('a', 4000));
        WriteText(Path.Combine(src, "sub", "beta.txt"), "beta " + string.Concat(Enumerable.Repeat("xyz ", 3000)));
        WriteText(Path.Combine(src, "sub", "deep", "gamma.bin"), "gamma-binary");
        Directory.CreateDirectory(Path.Combine(src, "empty-folder"));
        return src;
    }

    // =================================================================== format catalogue & path safety

    [Fact]
    public void Format_catalogue_detects_extensions_and_split_parts()
    {
        Assert.Equal(ArchiveFormat.Zip, ArchiveFormats.DetectFromPath(@"C:\x\a.zip"));
        Assert.Equal(ArchiveFormat.SevenZip, ArchiveFormats.DetectFromPath(@"C:\x\a.7z"));
        Assert.Equal(ArchiveFormat.TarGz, ArchiveFormats.DetectFromPath(@"C:\x\a.tar.gz"));
        Assert.Equal(ArchiveFormat.TarGz, ArchiveFormats.DetectFromPath(@"C:\x\a.tgz"));
        Assert.Equal(ArchiveFormat.TarBz2, ArchiveFormats.DetectFromPath(@"C:\x\a.tar.bz2"));
        Assert.Equal(ArchiveFormat.TarXz, ArchiveFormats.DetectFromPath(@"C:\x\a.tar.xz"));
        Assert.Equal(ArchiveFormat.Rar, ArchiveFormats.DetectFromPath(@"C:\x\a.part1.rar"));
        Assert.Equal(ArchiveFormat.Zip, ArchiveFormats.DetectFromPath(@"C:\x\data.zip.001"));
        Assert.Equal(ArchiveFormat.SevenZip, ArchiveFormats.DetectFromPath(@"C:\x\data.7z.002"));
        Assert.Equal(ArchiveFormat.Auto, ArchiveFormats.DetectFromPath(@"C:\x\notes.txt"));

        Assert.True(ArchiveFormats.TryGetSplitPart(@"C:\x\data.7z.003", out var basePath, out var part));
        Assert.Equal(@"C:\x\data.7z", basePath);
        Assert.Equal(3, part);
        Assert.False(ArchiveFormats.TryGetSplitPart(@"C:\x\a.zip", out _, out _));
    }

    [Fact]
    public void Format_catalogue_offers_many_read_formats_and_several_create_formats()
    {
        var readable = ArchiveFormats.ReadableFormats.Select(f => f.Format).ToList();
        foreach (var f in new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Rar, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.TarXz, ArchiveFormat.Gzip, ArchiveFormat.Bzip2, ArchiveFormat.Xz, ArchiveFormat.Zstd })
            Assert.Contains(f, readable);
        var creatable = ArchiveFormats.CreatableFormats.Select(f => f.Format).ToList();
        foreach (var f in new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.Gzip })
            Assert.Contains(f, creatable);
        Assert.DoesNotContain(ArchiveFormat.Rar, creatable);
        Assert.Contains("*.zip", ArchiveFormats.OpenFilter);
        Assert.Contains("*.7z", ArchiveFormats.OpenFilter);
        Assert.Contains("*.001", ArchiveFormats.OpenFilter);
        Assert.Equal(".7z", ArchiveFormats.Info(ArchiveFormat.SevenZip).SaveExtension);
        Assert.Equal("folder.7z", ArchiveFormats.SuggestArchiveName(new[] { @"C:\x\folder" }, ArchiveFormat.SevenZip));
        Assert.Equal("report.zip", ArchiveFormats.SuggestArchiveName(new[] { @"C:\x\report" }, ArchiveFormat.Zip));
        Assert.True(ArchiveFormats.TryParse("7z", out var parsed) && parsed == ArchiveFormat.SevenZip);
        Assert.True(ArchiveFormats.TryParse(".tar.gz", out parsed) && parsed == ArchiveFormat.TarGz);
    }

    [Fact]
    public void Dialog_filter_strings_are_valid_win32_description_pattern_pairs()
    {
        // File dialogs (WPF OpenFileDialog/SaveFileDialog) accept only "description|pattern|description|pattern|..."
        // with an even number of '|' tokens; a stray '|' throws "Provided filter string is not valid" when a dialog opens.
        static void AssertValid(string filter, string what)
        {
            var tokens = filter.Split('|');
            Assert.True(tokens.Length >= 2 && tokens.Length % 2 == 0, $"{what}: expected description/pattern pairs, got {tokens.Length} tokens: {filter}");
            for (var i = 0; i < tokens.Length; i += 2)
            {
                Assert.False(string.IsNullOrWhiteSpace(tokens[i]), $"{what}: empty description in pair {i / 2}");
                Assert.False(string.IsNullOrWhiteSpace(tokens[i + 1]), $"{what}: empty pattern in pair {i / 2}");
                foreach (var ext in tokens[i + 1].Split(';')) Assert.StartsWith("*.", ext);
            }
        }

        AssertValid(ArchiveFormats.OpenFilter, "OpenFilter");
        var openPairs = ArchiveFormats.OpenFilter.Split('|');
        Assert.Equal("All supported archives", openPairs[0]);
        var allPatterns = openPairs[1].Split(';');
        Assert.Contains("*.zip", allPatterns);
        Assert.Contains("*.7z", allPatterns);
        Assert.Contains("*.rar", allPatterns);
        Assert.Contains("*.tar.gz", allPatterns);
        Assert.Contains("*.001", allPatterns); // numbered split-volume parts are part of the FIRST pattern, not a separate filter
        Assert.Equal("All files", openPairs[^2]);
        Assert.Equal("*.*", openPairs[^1]);
        // Every readable extension is offered by the "All supported archives" pattern and each has its own named pair after it.
        foreach (var ext in ArchiveFormats.ReadableExtensions) Assert.Contains("*" + ext, allPatterns);
        var namedPairs = Enumerable.Range(1, (openPairs.Length - 4) / 2).Select(i => openPairs[2 * i]).ToList();
        foreach (var f in ArchiveFormats.ReadableFormats) Assert.Contains(f.Name, namedPairs);

        foreach (var f in ArchiveFormats.CreatableFormats)
        {
            var save = ArchiveFormats.SaveFilter(f.Format);
            AssertValid(save, "SaveFilter(" + f.Format + ")");
            var pairs = save.Split('|');
            Assert.Equal("*" + f.SaveExtension, pairs[1]); // the selected format is listed first
            Assert.Contains($"*{f.SaveExtension}", pairs[1]);
        }
    }

    [Fact]
    public void Signature_detection_recognises_magic_numbers()
    {
        Assert.Equal(ArchiveFormat.Zip, ArchiveFormats.DetectFromSignature(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0 }));
        Assert.Equal(ArchiveFormat.SevenZip, ArchiveFormats.DetectFromSignature(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }));
        Assert.Equal(ArchiveFormat.Rar, ArchiveFormats.DetectFromSignature(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07 }));
        Assert.Equal(ArchiveFormat.Gzip, ArchiveFormats.DetectFromSignature(new byte[] { 0x1F, 0x8B, 0x08, 0 }));
        Assert.Equal(ArchiveFormat.Xz, ArchiveFormats.DetectFromSignature(new byte[] { 0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00 }));
        Assert.Equal(ArchiveFormat.Bzip2, ArchiveFormats.DetectFromSignature(new byte[] { 0x42, 0x5A, 0x68, 0x39 }));
        Assert.Equal(ArchiveFormat.Zstd, ArchiveFormats.DetectFromSignature(new byte[] { 0x28, 0xB5, 0x2F, 0xFD }));
        Assert.Equal(ArchiveFormat.Auto, ArchiveFormats.DetectFromSignature(new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void Volume_size_parser_and_formatter()
    {
        Assert.True(ArchiveVolumeSize.TryParse("700m", out var b) && b == 700L * 1024 * 1024);
        Assert.True(ArchiveVolumeSize.TryParse("4g", out b) && b == 4L * 1024 * 1024 * 1024);
        Assert.True(ArchiveVolumeSize.TryParse("65536k", out b) && b == 64L * 1024 * 1024);
        Assert.True(ArchiveVolumeSize.TryParse("1048576", out b) && b == 1048576);
        Assert.True(ArchiveVolumeSize.TryParse("10", out b, bareIsMegabytes: true) && b == 10L * 1024 * 1024);
        Assert.True(ArchiveVolumeSize.TryParse("1.5 gb", out b) && b == (long)(1.5 * 1024 * 1024 * 1024));
        Assert.False(ArchiveVolumeSize.TryParse("", out _));
        Assert.False(ArchiveVolumeSize.TryParse("0", out _));
        Assert.False(ArchiveVolumeSize.TryParse("-5m", out _));
        Assert.False(ArchiveVolumeSize.TryParse("many", out _));
        Assert.Equal("512 B", ArchiveVolumeSize.Format(512));
        Assert.Equal("1.50 KB", ArchiveVolumeSize.Format(1536));
        Assert.Equal("50.0 MB", ArchiveVolumeSize.Format(50 * 1024 * 1024));
        Assert.Equal("1.00 GB", ArchiveVolumeSize.Format(1024L * 1024 * 1024));
        Assert.Equal("50%", ArchiveVolumeSize.FormatRatio(50, 100));
        Assert.Equal("-", ArchiveVolumeSize.FormatRatio(1, 0));
        Assert.Equal(3, ArchiveFormats.GetVolumePaths(@"C:\x\a.7z", 1000, 400).Count);
        Assert.Equal(@"C:\x\a.7z.001", ArchiveFormats.GetVolumePaths(@"C:\x\a.7z", 1000, 400)[0]);
    }

    [Theory]
    [InlineData("file.txt", "file.txt")]
    [InlineData("sub/dir/file.txt", "sub/dir/file.txt")]
    [InlineData("./a/./b.txt", "a/b.txt")]
    [InlineData("a\\b\\c.txt", "a/b/c.txt")]
    [InlineData("a/../b.txt", "b.txt")]
    [InlineData("../evil.txt", null)]
    [InlineData("a/../../evil.txt", null)]
    [InlineData("/etc/passwd", null)]
    [InlineData("C:\\Windows\\win.ini", null)]
    [InlineData("C:/Windows/win.ini", null)]
    [InlineData("\\\\server\\share\\x.txt", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("a/bad:name?.txt", "a/bad_name_.txt")]
    [InlineData("CON", "_CON")]
    [InlineData("sub/NUL.txt", "sub/_NUL.txt")]
    [InlineData("trailing./x. ", "trailing/x")]
    public void Archive_path_sanitizes_traversal_and_invalid_names(string key, string? expected)
    {
        Assert.Equal(expected, ArchivePath.Sanitize(key));
    }

    [Fact]
    public void Archive_path_resolve_never_escapes_the_destination()
    {
        var root = Path.Combine(Path.GetTempPath(), "sc-resolve-root");
        Assert.Null(ArchivePath.Resolve(root, "../evil.txt"));
        Assert.Null(ArchivePath.Resolve(root, "a/../../evil.txt"));
        Assert.Null(ArchivePath.Resolve(root, @"C:\Windows\x.txt"));
        var ok = ArchivePath.Resolve(root, "sub/file.txt");
        Assert.NotNull(ok);
        Assert.True(ArchivePath.IsUnderRoot(root, ok!));
        Assert.Equal("file.txt", Path.GetFileName(ok));
        // Flat extraction keeps only the last segment.
        var flat = ArchivePath.Resolve(root, "deep/sub/file.txt", keepPaths: false);
        Assert.Equal(Path.Combine(root, "file.txt"), flat);
        Assert.True(ArchivePath.IsUnderRoot(root, Path.Combine(root, "file.txt")));
        Assert.False(ArchivePath.IsUnderRoot(root, Path.Combine(root + "-other", "file.txt")));
    }

    [Fact]
    public void Archive_path_unique_names_avoid_collisions()
    {
        var dir = new TempDir("scuniq");
        try
        {
            var f = dir.Combine("report.txt");
            Assert.Equal(f, ArchivePath.MakeUnique(f));
            File.WriteAllText(f, "x");
            var second = ArchivePath.MakeUnique(f);
            Assert.Equal(dir.Combine("report (2).txt"), second);
            File.WriteAllText(second, "y");
            Assert.Equal(dir.Combine("report (3).txt"), ArchivePath.MakeUnique(f));
        }
        finally { dir.Dispose(); }
    }

    // =================================================================== command line

    [Fact]
    public void Command_line_parses_explorer_switches()
    {
        var open = ArchiveCommandLine.TryParse(new[] { "--archive-open", @"C:\data\a.zip" });
        Assert.NotNull(open);
        Assert.Equal(ArchiveCommandKind.Open, open!.Kind);
        Assert.Equal(@"C:\data\a.zip", open.ArchivePath);

        var here = ArchiveCommandLine.TryParse(new[] { "--archive-extract-here", @"C:\data\a.7z" });
        Assert.Equal(ArchiveCommandKind.ExtractHere, here!.Kind);

        var to = ArchiveCommandLine.TryParse(new[] { "--archive-extract-to", @"C:\data\a.rar" });
        Assert.Equal(ArchiveCommandKind.ExtractToFolder, to!.Kind);

        var prompt = ArchiveCommandLine.TryParse(new[] { "--archive-extract", @"C:\data\a.zip" });
        Assert.Equal(ArchiveCommandKind.ExtractPrompt, prompt!.Kind);

        var create = ArchiveCommandLine.TryParse(new[] { "--archive-create", @"C:\data\one.txt", @"C:\data\My Folder", "--archive-format", "7z" });
        Assert.Equal(ArchiveCommandKind.Create, create!.Kind);
        Assert.Equal(2, create.SourcePaths.Count);
        Assert.Equal(ArchiveFormat.SevenZip, create.Format);

        var addTo = ArchiveCommandLine.TryParse(new[] { "--archive-add-to", @"C:\data\photos.zip", @"C:\data\docs.7z", "--archive-format", "zip" });
        Assert.Equal(ArchiveCommandKind.AddToArchive, addTo!.Kind);
        Assert.Equal(2, addTo.SourcePaths.Count);
        Assert.Equal(@"C:\data\photos.zip", addTo.SourcePaths[0]);
        Assert.Equal(@"C:\data\docs.7z", addTo.SourcePaths[1]);
        Assert.Equal(ArchiveFormat.Zip, addTo.Format);
        Assert.Null(ArchiveCommandLine.TryParse(new[] { "--archive-add-to" }));
        Assert.True(ArchiveCommandLine.HasArchiveCommand(new[] { "--archive-add-to", "x.zip" }));

        var bare = ArchiveCommandLine.TryParse(new[] { @"C:\data\a.zip" }); // a bare archive path opens the archive
        Assert.Equal(ArchiveCommandKind.Open, bare!.Kind);
        Assert.Null(ArchiveCommandLine.TryParse(new[] { "--archive-create" }));
        Assert.Null(ArchiveCommandLine.TryParse(new[] { "--archive-open" }));
        Assert.Null(ArchiveCommandLine.TryParse(Array.Empty<string>()));
        Assert.True(ArchiveCommandLine.HasArchiveCommand(new[] { "--archive-open", "x.zip" }));
        Assert.False(ArchiveCommandLine.HasArchiveCommand(new[] { "--data-dir", "C:\\x" }));
    }

    // =================================================================== round trips for every creatable format

    public static IEnumerable<object[]> CreatableFormats()
    {
        yield return new object[] { ArchiveFormat.Zip, "out.zip" };
        yield return new object[] { ArchiveFormat.SevenZip, "out.7z" };
        yield return new object[] { ArchiveFormat.Tar, "out.tar" };
        yield return new object[] { ArchiveFormat.TarGz, "out.tar.gz" };
        yield return new object[] { ArchiveFormat.TarBz2, "out.tar.bz2" };
    }

    [Theory]
    [MemberData(nameof(CreatableFormats))]
    public async Task Create_list_test_and_extract_roundtrip_for_each_format(ArchiveFormat format, string fileName)
    {
        using var dir = new TempDir("scfmt");
        var src = BuildSourceTree(dir);
        var archive = dir.Combine("out", fileName);
        var progress = new List<ArchiveProgress>();
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = format, CompressionLevel = 5 }, new Progress<ArchiveProgress>(progress.Add), Ct);
        Assert.True(File.Exists(archive), $"{fileName} should exist");
        Assert.Equal(archive, Assert.Single(create.ArchivePaths));
        Assert.Contains(progress, p => p.Phase == ArchivePhase.Done && p.Percent >= 99.9);

        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Equal(format, listing.Format);
        Assert.Contains(listing.Entries, e => e.Path == "source/alpha.txt" && !e.IsDirectory && e.Size == new FileInfo(Path.Combine(src, "alpha.txt")).Length);
        Assert.Contains(listing.Entries, e => e.Path == "source/sub/beta.txt");
        Assert.Contains(listing.Entries, e => e.Path == "source/sub/deep/gamma.bin");
        Assert.Contains(listing.Entries, e => e.Path == "source/empty-folder" && e.IsDirectory);
        Assert.True(listing.TotalSize > 10000);

        var test = await _engine.TestAsync(archive, null, null, Ct);
        Assert.True(test.Success);
        Assert.Equal(3, test.FilesProcessed);

        var dest = dir.Combine("extracted");
        var extract = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(3, extract.EntriesExtracted);
        Assert.Equal(File.ReadAllText(Path.Combine(src, "alpha.txt")), File.ReadAllText(Path.Combine(dest, "source", "alpha.txt")));
        Assert.Equal(File.ReadAllText(Path.Combine(src, "sub", "beta.txt")), File.ReadAllText(Path.Combine(dest, "source", "sub", "beta.txt")));
        Assert.Equal("gamma-binary", File.ReadAllText(Path.Combine(dest, "source", "sub", "deep", "gamma.bin")));
        Assert.True(Directory.Exists(Path.Combine(dest, "source", "empty-folder")));
        Assert.DoesNotContain(Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories), f => f.EndsWith(".sessionctrl-part", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Zip_created_by_engine_is_standard_and_readable_by_net_ziparchive()
    {
        using var dir = new TempDir("sczip");
        var src = BuildSourceTree(dir);
        var archive = dir.Combine("standard.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 6 }, null, Ct);
        using var zip = ZipFile.OpenRead(archive);
        Assert.Contains(zip.Entries, e => e.FullName == "source/alpha.txt");
        Assert.Contains(zip.Entries, e => e.FullName == "source/sub/deep/gamma.bin");
        using var reader = new StreamReader(zip.GetEntry("source/alpha.txt")!.Open());
        Assert.StartsWith("alpha content line", reader.ReadToEnd());
    }

    [Fact]
    public async Task Sevenzip_created_by_engine_is_readable_by_sharpcompress_and_bsdtar()
    {
        using var dir = new TempDir("sc7z");
        var src = BuildSourceTree(dir);
        var archive = dir.Combine("solid.7z");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip, CompressionLevel = 5 }, null, Ct);
        // SharpCompress reads it independently of our engine.
        using (var a = ArchiveFactory.OpenArchive(archive))
        {
            var keys = a.Entries.Select(e => e.Key.TrimEnd('/')).ToList();
            Assert.Contains("source/alpha.txt", keys);
            Assert.Contains("source/sub/beta.txt", keys);
        }
        // bsdtar (libarchive) is an independent implementation: verify it can list our 7z when present on the machine.
        var tarExe = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (File.Exists(tarExe))
        {
            var psi = new System.Diagnostics.ProcessStartInfo(tarExe, $"-tf \"{archive}\"") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            Assert.Equal(0, p.ExitCode);
            Assert.Contains("source/alpha.txt", output);
        }
    }

    [Fact]
    public async Task Gzip_single_file_roundtrip()
    {
        using var dir = new TempDir("scgz");
        var file = dir.Combine("notes.txt");
        WriteText(file, string.Concat(Enumerable.Repeat("gzip line\n", 2000)));
        var archive = dir.Combine("notes.txt.gz");
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Gzip, CompressionLevel = 6 }, null, Ct);
        Assert.Equal(archive, Assert.Single(create.ArchivePaths));
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Equal(ArchiveFormat.Gzip, listing.Format);
        var entry = Assert.Single(listing.Entries);
        var dest = dir.Combine("out");
        var extract = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(1, extract.EntriesExtracted);
        var extracted = Assert.Single(Directory.GetFiles(dest));
        Assert.Equal(File.ReadAllText(file), File.ReadAllText(extracted));
        Assert.True(new FileInfo(archive).Length < new FileInfo(file).Length / 4);
    }

    [Fact]
    public async Task Gzip_rejects_multiple_sources_and_folders()
    {
        using var dir = new TempDir("scgzerr");
        var a = dir.Combine("a.txt"); var b = dir.Combine("b.txt");
        WriteText(a, "a"); WriteText(b, "b");
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("x.gz"), new[] { a, b }, new ArchiveCreateOptions { Format = ArchiveFormat.Gzip }, null, Ct));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("y.gz"), new[] { dir.Path }, new ArchiveCreateOptions { Format = ArchiveFormat.Gzip }, null, Ct));
    }

    // =================================================================== reading foreign archives

    [Theory]
    [InlineData("foreign.tar.xz", ArchiveFixtures.SAMPLE_TAR_XZ, ArchiveFormat.TarXz)]
    [InlineData("foreign.tar.zst", ArchiveFixtures.SAMPLE_TAR_ZST, ArchiveFormat.Zstd)]
    [InlineData("foreign.7z", ArchiveFixtures.SAMPLE_7Z, ArchiveFormat.SevenZip)]
    [InlineData("foreign.tar.gz", ArchiveFixtures.SAMPLE_TAR_GZ, ArchiveFormat.TarGz)]
    public async Task Reads_archives_created_by_another_tool(string name, string base64, ArchiveFormat expectedFormat)
    {
        using var dir = new TempDir("scforeign");
        var archive = dir.Combine(name);
        File.WriteAllBytes(archive, Convert.FromBase64String(base64));
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Equal(expectedFormat, listing.Format);
        Assert.Contains(listing.Entries, e => e.Path == "hello.txt" && !e.IsDirectory);
        Assert.Contains(listing.Entries, e => e.Path == "docs/notes.txt");
        var dest = dir.Combine("out");
        var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(2, result.EntriesExtracted);
        Assert.Equal("Hello from SessionCTRL archive tests!", File.ReadAllText(Path.Combine(dest, "hello.txt")));
        Assert.Equal(200 * 5, File.ReadAllText(Path.Combine(dest, "docs", "notes.txt")).Length);
        Assert.True((await _engine.TestAsync(archive, null, null, Ct)).Success);
        Assert.NotEqual(ArchiveFormat.Auto, listing.Format);
    }

    [Fact]
    public async Task Rejects_files_that_are_not_archives_with_a_clear_error()
    {
        using var dir = new TempDir("scbad");
        var bogus = dir.Combine("bogus.zip");
        File.WriteAllText(bogus, "this is definitely not a zip archive");
        var ex = await Assert.ThrowsAsync<ArchiveFormatException>(() => _engine.ListAsync(bogus, null, Ct));
        Assert.Contains("not a supported archive", ex.Message);
        await Assert.ThrowsAsync<ArchiveFormatException>(() => _engine.ListAsync(dir.Combine("missing.zip"), null, Ct));
    }

    // =================================================================== split volumes

    [Theory]
    [InlineData(ArchiveFormat.Zip, "vol.zip")]
    [InlineData(ArchiveFormat.SevenZip, "vol.7z")]
    public async Task Split_volumes_are_created_listed_and_extracted(ArchiveFormat format, string fileName)
    {
        using var dir = new TempDir("scvol");
        var big = dir.Combine("src", "random.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(big)!);
        var rnd = new Random(1234);
        var data = new byte[500_000];
        rnd.NextBytes(data);
        File.WriteAllBytes(big, data);
        WriteText(dir.Combine("src", "tiny.txt"), "tiny file");

        var volumeSize = 128 * 1024;
        var archive = dir.Combine("out", fileName);
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { dir.Combine("src") }, new ArchiveCreateOptions { Format = format, CompressionLevel = 1, VolumeSizeBytes = volumeSize }, null, Ct);
        Assert.True(create.ArchivePaths.Count >= 4, $"expected several volumes, got {create.ArchivePaths.Count}");
        Assert.False(File.Exists(archive), "the single-file archive must be replaced by its volumes");
        Assert.Equal(archive + ".001", create.ArchivePaths[0]);
        for (var i = 0; i < create.ArchivePaths.Count; i++)
        {
            var part = create.ArchivePaths[i];
            var expectedName = archive + "." + (i + 1).ToString("000");
            Assert.Equal(expectedName, part);
            var len = new FileInfo(part).Length;
            Assert.True(len <= volumeSize, $"part {i + 1} is {len} bytes, limit {volumeSize}");
            if (i < create.ArchivePaths.Count - 1) Assert.Equal(volumeSize, len);
        }

        // Listing works from the first part (and from any later part).
        var listing = await _engine.ListAsync(create.ArchivePaths[0], null, Ct);
        Assert.Equal(format, listing.Format);
        Assert.Equal(create.ArchivePaths.Count, listing.Volumes.Count);
        Assert.Contains(listing.Entries, e => e.Path == "src/random.bin" && e.Size == data.Length);
        var listingFromThird = await _engine.ListAsync(create.ArchivePaths[2], null, Ct);
        Assert.Contains(listingFromThird.Entries, e => e.Path == "src/random.bin");

        var dest = dir.Combine("extracted");
        var extract = await _engine.ExtractAsync(create.ArchivePaths[0], new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(2, extract.EntriesExtracted);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dest, "src", "random.bin")));
        Assert.Equal("tiny file", File.ReadAllText(Path.Combine(dest, "src", "tiny.txt")));
        Assert.True((await _engine.TestAsync(create.ArchivePaths[0], null, null, Ct)).Success);
    }

    [Fact]
    public async Task Updating_a_split_archive_replaces_all_parts_and_removes_stale_ones()
    {
        using var dir = new TempDir("scvolupd");
        var srcA = dir.Combine("a"); WriteText(Path.Combine(srcA, "one.bin"), new string('1', 300_000));
        var archive = dir.Combine("pack.zip");
        var first = await _engine.CreateOrUpdateAsync(archive, new[] { srcA }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 0, VolumeSizeBytes = 100_000 }, null, Ct);
        Assert.True(first.ArchivePaths.Count >= 3);

        // Add a small file; the new archive is much smaller, so old parts .004+ must disappear.
        var extra = dir.Combine("extra.txt"); WriteText(extra, "extra");
        var second = await _engine.CreateOrUpdateAsync(archive, new[] { extra }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 0, VolumeSizeBytes = 100_000 }, null, Ct);
        Assert.Equal(archive + ".001", second.ArchivePaths[0]);
        var onDisk = Directory.GetFiles(Path.GetDirectoryName(archive)!, "pack.zip.*").OrderBy(x => x).ToList();
        Assert.Equal(second.ArchivePaths.OrderBy(x => x), onDisk);
        var listing = await _engine.ListAsync(archive + ".001", null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "a/one.bin");
        Assert.Contains(listing.Entries, e => e.Path == "extra.txt");
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive + ".001", new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(300_000, File.ReadAllText(Path.Combine(dest, "a", "one.bin")).Length);
        Assert.Equal("extra", File.ReadAllText(Path.Combine(dest, "extra.txt")));

        // Saving the same archive without splitting turns it back into a single file and cleans all parts.
        var third = await _engine.CreateOrUpdateAsync(archive, new[] { extra }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 0, VolumeSizeBytes = 0 }, null, Ct);
        Assert.Equal(archive, Assert.Single(third.ArchivePaths));
        Assert.True(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(archive)!, "pack.zip.0*"));
    }

    [Fact]
    public async Task Extracting_a_split_archive_can_delete_its_volume_parts_after_success()
    {
        using var dir = new TempDir("scvoldel");
        var big = dir.Combine("src", "random.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(big)!);
        var rnd = new Random(4321);
        var data = new byte[400_000];
        rnd.NextBytes(data);
        File.WriteAllBytes(big, data);
        var archive = dir.Combine("pack.zip");
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { dir.Combine("src") }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 0, VolumeSizeBytes = 100_000 }, null, Ct);
        Assert.True(create.ArchivePaths.Count >= 3);

        // First extract without the option: the split parts must stay.
        var destKeep = dir.Combine("keep");
        var keep = await _engine.ExtractAsync(create.ArchivePaths[0], new ArchiveExtractOptions { DestinationFolder = destKeep, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Empty(keep.DeletedVolumes);
        Assert.All(create.ArchivePaths, p => Assert.True(File.Exists(p)));

        var dest = dir.Combine("out");
        var extract = await _engine.ExtractAsync(create.ArchivePaths[0], new ArchiveExtractOptions
        {
            DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, DeleteVolumesAfterExtract = true,
        }, null, Ct);
        Assert.Equal(1, extract.EntriesExtracted);
        Assert.Equal(create.ArchivePaths.OrderBy(p => p), extract.DeletedVolumes.OrderBy(p => p));
        Assert.Contains("Deleted", extract.Message);
        Assert.All(create.ArchivePaths, p => Assert.False(File.Exists(p)));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dest, "src", "random.bin")));
    }

    [Fact]
    public void Split_into_volumes_handles_exact_multiples_and_empty_inputs()
    {
        using var dir = new TempDir("scsplit");
        var src = dir.Combine("exact.bin");
        File.WriteAllBytes(src, Enumerable.Repeat((byte)7, 300).ToArray());
        var parts = ArchiveEngine.SplitIntoVolumes(src, dir.Combine("exact.bin"), 100);
        Assert.Equal(3, parts.Count);
        Assert.All(parts, p => Assert.Equal(100, new FileInfo(p).Length));
        Assert.Equal(Enumerable.Repeat((byte)7, 300).ToArray(), parts.SelectMany(p => File.ReadAllBytes(p)).ToArray());

        var empty = dir.Combine("empty.bin");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        var emptyParts = ArchiveEngine.SplitIntoVolumes(empty, dir.Combine("empty.bin"), 100);
        Assert.Single(emptyParts);
        Assert.Equal(0, new FileInfo(emptyParts[0]).Length);
        Assert.Throws<ArchiveOperationException>(() => ArchiveEngine.SplitIntoVolumes(src, dir.Combine("x.bin"), 0));
    }

    // =================================================================== update modes

    [Fact]
    public async Task Update_modes_add_replace_update_and_synchronize()
    {
        using var dir = new TempDir("scupd");
        var a = dir.Combine("a.txt"); var b = dir.Combine("b.txt"); var c = dir.Combine("c.txt"); var d = dir.Combine("d.txt");
        WriteText(a, "a-v1"); WriteText(b, "b-v1");
        var archive = dir.Combine("edit.7z");
        await _engine.CreateOrUpdateAsync(archive, new[] { a, b }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip, CompressionLevel = 1 }, null, Ct);
        Assert.Equal(new[] { "a.txt", "b.txt" }, (await _engine.ListAsync(archive, null, Ct)).Entries.Where(e => !e.IsDirectory).Select(e => e.Path).OrderBy(x => x));

        // Add and replace: b changes, c is new.
        WriteText(b, "b-v2"); WriteText(c, "c-v1");
        await _engine.CreateOrUpdateAsync(archive, new[] { b, c }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip, CompressionLevel = 1, UpdateMode = ArchiveUpdateMode.AddAndReplace }, null, Ct);
        var dest1 = dir.Combine("x1");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest1, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("a-v1", File.ReadAllText(Path.Combine(dest1, "a.txt")));
        Assert.Equal("b-v2", File.ReadAllText(Path.Combine(dest1, "b.txt")));
        Assert.Equal("c-v1", File.ReadAllText(Path.Combine(dest1, "c.txt")));

        // Update existing: only replaces names that already exist; d is ignored.
        WriteText(c, "c-v2"); WriteText(d, "d-v1");
        await _engine.CreateOrUpdateAsync(archive, new[] { c, d }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip, CompressionLevel = 1, UpdateMode = ArchiveUpdateMode.UpdateExisting }, null, Ct);
        var dest2 = dir.Combine("x2");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest2, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("c-v2", File.ReadAllText(Path.Combine(dest2, "c.txt")));
        Assert.False(File.Exists(Path.Combine(dest2, "d.txt")));
        Assert.True(File.Exists(Path.Combine(dest2, "a.txt")));

        // Synchronize: the archive mirrors the provided sources only.
        await _engine.CreateOrUpdateAsync(archive, new[] { d }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip, CompressionLevel = 1, UpdateMode = ArchiveUpdateMode.Synchronize }, null, Ct);
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Equal(new[] { "d.txt" }, listing.Entries.Where(e => !e.IsDirectory).Select(e => e.Path).ToArray());
    }

    [Fact]
    public async Task Adding_an_archive_into_another_archive_stores_it_as_an_entry_and_keeps_both_intact()
    {
        using var dir = new TempDir("scaddto");
        // Inner archive (photos.zip) with one file inside.
        var innerSrc = dir.Combine("inner-src");
        WriteText(Path.Combine(innerSrc, "holiday.txt"), "beach");
        var inner = dir.Combine("photos.zip");
        await _engine.CreateOrUpdateAsync(inner, new[] { innerSrc }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 5 }, null, Ct);
        var innerBytes = File.ReadAllBytes(inner);

        // Existing target archive with its own entry.
        var keep = dir.Combine("keep.txt");
        WriteText(keep, "keep me");
        var target = dir.Combine("backup.zip");
        await _engine.CreateOrUpdateAsync(target, new[] { keep }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 5 }, null, Ct);

        // "Add to another archive": photos.zip itself becomes an entry inside backup.zip; keep.txt stays.
        var progress = new List<ArchiveProgress>();
        var result = await _engine.CreateOrUpdateAsync(target, new[] { inner }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 5, UpdateMode = ArchiveUpdateMode.AddAndReplace }, new SyncProgress<ArchiveProgress>(progress.Add), Ct);
        Assert.Contains(progress, p => p.Phase == ArchivePhase.Compressing && p.FilesTotal == 2 && p.FilesDone == 2);

        var listing = await _engine.ListAsync(target, null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "keep.txt" && !e.IsDirectory);
        var entry = Assert.Single(listing.Entries, e => e.Path == "photos.zip");
        Assert.False(entry.IsDirectory);
        Assert.Equal(innerBytes.Length, entry.Size);

        // Extracting yields the original archive byte for byte, and that nested zip is still a valid archive.
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(target, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(dest, "keep.txt")));
        var extractedInner = Path.Combine(dest, "photos.zip");
        Assert.Equal(innerBytes, File.ReadAllBytes(extractedInner));
        var nested = await _engine.ListAsync(extractedInner, null, Ct);
        Assert.Contains(nested.Entries, e => e.Path == "inner-src/holiday.txt");
    }

    [Fact]
    public async Task Updating_a_targz_archive_works_through_the_sequential_reader()
    {
        using var dir = new TempDir("sctgzupd");
        var a = dir.Combine("a.txt"); var b = dir.Combine("b.txt");
        WriteText(a, "first file"); WriteText(b, "second file");
        var archive = dir.Combine("bundle.tar.gz");
        await _engine.CreateOrUpdateAsync(archive, new[] { a }, new ArchiveCreateOptions { Format = ArchiveFormat.TarGz, CompressionLevel = 5 }, null, Ct);
        await _engine.CreateOrUpdateAsync(archive, new[] { b }, new ArchiveCreateOptions { Format = ArchiveFormat.TarGz, CompressionLevel = 5 }, null, Ct);
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "a.txt");
        Assert.Contains(listing.Entries, e => e.Path == "b.txt");
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("first file", File.ReadAllText(Path.Combine(dest, "a.txt")));
        Assert.Equal("second file", File.ReadAllText(Path.Combine(dest, "b.txt")));
    }

    [Fact]
    public async Task Delete_and_rename_entries_rewrite_the_archive()
    {
        using var dir = new TempDir("scedit");
        var src = dir.Combine("pkg");
        WriteText(Path.Combine(src, "keep.txt"), "keep");
        WriteText(Path.Combine(src, "old.txt"), "old");
        WriteText(Path.Combine(src, "folder", "inner.txt"), "inner");
        var archive = dir.Combine("edit.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);

        await _engine.RenameEntryAsync(archive, "pkg/old.txt", "renamed.txt", null, null, Ct);
        await _engine.RenameEntryAsync(archive, "pkg/folder", "renamed-folder", null, null, Ct);
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "pkg/renamed.txt");
        Assert.Contains(listing.Entries, e => e.Path == "pkg/renamed-folder/inner.txt");
        Assert.DoesNotContain(listing.Entries, e => e.Path == "pkg/old.txt");

        await _engine.DeleteEntriesAsync(archive, new[] { "pkg/renamed-folder" }, null, null, Ct);
        listing = await _engine.ListAsync(archive, null, Ct);
        Assert.DoesNotContain(listing.Entries, e => e.Path.StartsWith("pkg/renamed-folder"));
        Assert.Contains(listing.Entries, e => e.Path == "pkg/keep.txt");
        Assert.Contains(listing.Entries, e => e.Path == "pkg/renamed.txt");

        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.RenameEntryAsync(archive, "pkg/keep.txt", "bad/name", null, null, Ct));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.RenameEntryAsync(archive, "pkg/keep.txt", "..", null, null, Ct));
    }

    // =================================================================== extraction policies & selection

    [Fact]
    public async Task Extract_overwrite_policies_skip_rename_and_overwrite()
    {
        using var dir = new TempDir("scpolicy");
        var file = dir.Combine("doc.txt"); WriteText(file, "new content");
        var archive = dir.Combine("doc.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);
        var dest = dir.Combine("dest"); Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "doc.txt"), "existing");

        var skipped = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Skip }, null, Ct);
        Assert.Equal(0, skipped.EntriesExtracted);
        Assert.Equal(1, skipped.Skipped);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(dest, "doc.txt")));

        var asked = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Ask }, null, Ct);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(dest, "doc.txt")));
        Assert.Equal(1, asked.Skipped);

        var renamed = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Rename }, null, Ct);
        Assert.Equal(1, renamed.EntriesExtracted);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(dest, "doc.txt")));
        Assert.Equal("new content", File.ReadAllText(Path.Combine(dest, "doc (2).txt")));

        var overwritten = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(1, overwritten.EntriesExtracted);
        Assert.Equal("new content", File.ReadAllText(Path.Combine(dest, "doc.txt")));
    }

    [Fact]
    public async Task Extract_selected_entries_only_and_flat_extraction()
    {
        using var dir = new TempDir("scsel");
        var src = dir.Combine("tree");
        WriteText(Path.Combine(src, "a.txt"), "A");
        WriteText(Path.Combine(src, "sub", "b.txt"), "B");
        WriteText(Path.Combine(src, "sub", "c.txt"), "C");
        var archive = dir.Combine("tree.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);

        var dest = dir.Combine("only");
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tree/sub/b.txt" };
        var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, SelectedPaths = selected }, null, Ct);
        Assert.Equal(1, result.EntriesExtracted);
        Assert.True(File.Exists(Path.Combine(dest, "tree", "sub", "b.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "tree", "a.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "tree", "sub", "c.txt")));

        // Selecting a folder path extracts everything inside it.
        var dest2 = dir.Combine("folder");
        var folderSel = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tree/sub" };
        var result2 = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest2, Overwrite = ArchiveOverwritePolicy.Overwrite, SelectedPaths = folderSel }, null, Ct);
        Assert.Equal(2, result2.EntriesExtracted);
        Assert.True(File.Exists(Path.Combine(dest2, "tree", "sub", "b.txt")));
        Assert.True(File.Exists(Path.Combine(dest2, "tree", "sub", "c.txt")));
        Assert.False(File.Exists(Path.Combine(dest2, "tree", "a.txt")));

        // Flat extraction drops folders and lands every file in the destination root.
        var dest3 = dir.Combine("flat");
        var result3 = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest3, Overwrite = ArchiveOverwritePolicy.Overwrite, KeepPaths = false }, null, Ct);
        Assert.Equal(3, result3.EntriesExtracted);
        Assert.True(File.Exists(Path.Combine(dest3, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dest3, "b.txt")));
        Assert.True(File.Exists(Path.Combine(dest3, "c.txt")));
        Assert.False(Directory.Exists(Path.Combine(dest3, "tree")));
    }

    // =================================================================== security: zip slip & corruption

    [Fact]
    public async Task Malicious_zip_with_path_traversal_entries_never_writes_outside_destination()
    {
        using var dir = new TempDir("scslip");
        var archive = dir.Combine("evil.zip");
        // System.IO.Compression lets us author hostile entry names directly.
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                var e = zip.CreateEntry(name);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
            Add("../escaped.txt", "evil");
            Add("safe/ok.txt", "ok");
            Add("safe/../../escaped2.txt", "evil2");
        }
        var dest = dir.Combine("sandbox", "inner");
        var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.True(File.Exists(Path.Combine(dest, "safe", "ok.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "sandbox", "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "sandbox", "escaped2.txt")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "escaped2.txt")));
        Assert.True(result.Warnings.Count > 0);
        Assert.True(result.Skipped >= 2);
        // Nothing was written outside the destination: the test folder contains only the archive and the sandbox.
        var top = Directory.EnumerateFileSystemEntries(dir.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(new[] { archive, Path.Combine(dir.Path, "sandbox") }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(), top);
        Assert.Equal(new[] { Path.Combine(dest, "safe", "ok.txt") }, Directory.GetFiles(dest, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Test_detects_a_damaged_archive_and_extraction_reports_it()
    {
        using var dir = new TempDir("sccorrupt");
        var file = dir.Combine("data.bin");
        var rnd = new Random(7);
        var payload = new byte[200_000];
        // Compressible but not trivial content so the payload occupies a real data range in the archive.
        for (var i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 31 + rnd.Next(0, 3)) % 251);
        File.WriteAllBytes(file, payload);
        var archive = dir.Combine("data.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 6 }, null, Ct);

        var bytes = File.ReadAllBytes(archive);
        // Find the start of the stored payload by locating the local header ("PK\x03\x04" + name) and flip bytes after it.
        var name = Encoding.ASCII.GetBytes("data.bin");
        var offset = -1;
        for (var i = 0; i < bytes.Length - name.Length - 30; i++)
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 3] == 0x04 && bytes.AsSpan(i + 30, name.Length).SequenceEqual(name)) { offset = i + 30 + name.Length + 200; break; }
        Assert.True(offset > 0 && offset < bytes.Length - 10);
        for (var i = 0; i < 16; i++) bytes[offset + i] ^= 0xFF;
        File.WriteAllBytes(archive, bytes);

        // The engine must not claim the archive is fine: either Test reports damage or the zip layer fails to open.
        var failed = false;
        try
        {
            var test = await _engine.TestAsync(archive, null, null, Ct);
            failed = !test.Success && test.Failures > 0;
        }
        catch (ArchiveOperationException) { failed = true; }
        Assert.True(failed, "Corrupted zip data must be detected by TestArchive");
    }

    // =================================================================== cancellation & progress

    [Fact]
    public async Task Extraction_can_be_cancelled_and_leaves_no_partial_files()
    {
        using var dir = new TempDir("sccancel");
        var src = dir.Combine("src");
        for (var i = 0; i < 4; i++) WriteText(Path.Combine(src, $"file{i}.txt"), new string((char)('a' + i), 400_000));
        var archive = dir.Combine("many.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 1 }, null, Ct);
        using var cts = new CancellationTokenSource();
        var dest = dir.Combine("out");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite },
            new Progress<ArchiveProgress>(p => { if (p.Percent > 5) cts.Cancel(); }), cts.Token));
        Assert.Empty(Directory.GetFiles(dest, "*.sessionctrl-part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Extraction_progress_reports_extracting_and_done_with_minimum_total()
    {
        using var dir = new TempDir("scprog");
        var src = dir.Combine("src");
        WriteText(Path.Combine(src, "one.txt"), new string('x', 100_000));
        var archive = dir.Combine("one.tar.gz");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.TarGz }, null, Ct);
        var seen = new List<ArchiveProgress>();
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dir.Combine("out"), Overwrite = ArchiveOverwritePolicy.Overwrite }, new SyncProgress<ArchiveProgress>(seen.Add), Ct);
        Assert.Contains(seen, p => p.Phase == ArchivePhase.Extracting);
        Assert.Contains(seen, p => p.Phase == ArchivePhase.Done && p.Percent >= 99.9 && p.FilesDone == 1);
        Assert.All(seen.Where(p => p.Phase == ArchivePhase.Extracting), p => Assert.True(p.TotalBytes >= 100_000, "total should be known for tar archives"));
    }

    [Fact]
    public async Task Creation_progress_reports_scanning_compressing_with_files_and_bytes_then_done()
    {
        using var dir = new TempDir("sccreateprog");
        var src = dir.Combine("src");
        for (var i = 0; i < 6; i++) WriteText(Path.Combine(src, $"file{i}.txt"), new string((char)('a' + i), 200_000));
        var archive = dir.Combine("big.zip");
        var seen = new List<ArchiveProgress>();
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 1 }, new SyncProgress<ArchiveProgress>(seen.Add), Ct);

        Assert.NotEmpty(seen);
        Assert.Equal(ArchivePhase.Scanning, seen[0].Phase);
        Assert.Equal("Scanning sources", seen[0].CurrentItem);
        var compressing = seen.Where(p => p.Phase == ArchivePhase.Compressing).ToList();
        Assert.NotEmpty(compressing);
        // The bar is driven by real totals: 6 files, at least their 1.2 MB of source bytes.
        Assert.Contains(compressing, p => p.TotalBytes >= 1_200_000 && p.FilesTotal == 6);
        Assert.All(compressing, p => Assert.InRange(p.Percent, 0, 100));
        Assert.Contains(compressing, p => p.FilesDone > 0 && p.FilesDone <= 6 && p.CompletedBytes > 0 && p.Percent > 0);
        Assert.Contains(seen, p => p.Phase == ArchivePhase.Done && p.Percent >= 99.9 && p.FilesDone == 6 && p.FilesTotal == 6);
    }

    private static void WriteRandomFile(string path, int size, int seed = 12345, int skip = 0)
    {
        var data = new byte[size + skip];
        new Random(seed).NextBytes(data);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        fs.Write(data, skip, size);
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.SevenZip)]
    public async Task Creation_cancel_stops_mid_file_and_leaves_no_partial_archive(ArchiveFormat format)
    {
        using var dir = new TempDir("sccancelmid");
        var big = dir.Combine("big.bin");
        WriteRandomFile(big, 48 * 1024 * 1024); // incompressible: level 9 takes seconds for one single file
        var archive = dir.Combine("out" + ArchiveFormats.Info(format).SaveExtension);
        using var cts = new CancellationTokenSource();
        var cancelAt = new System.Diagnostics.Stopwatch();
        var progress = new SyncProgress<ArchiveProgress>(p =>
        {
            if (p.Phase == ArchivePhase.Compressing && p.FilesDone == 0 && p.CompletedBytes >= 512 * 1024 && cancelAt.ElapsedMilliseconds == 0)
            {
                cancelAt.Start();
                cts.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _engine.CreateOrUpdateAsync(archive, new[] { big },
            new ArchiveCreateOptions { Format = format, CompressionLevel = 9 }, progress, cts.Token));

        // Cancel must take effect inside the file (not after the file is compressed): the old code only checked between entries.
        Assert.True(cancelAt.IsRunning, "the progress callback should have requested the cancellation mid-file");
        Assert.True(cancelAt.Elapsed < TimeSpan.FromSeconds(2), $"cancelling took {cancelAt.Elapsed.TotalSeconds:0.00}s after the request");
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(dir.Path, ArchiveEngine.TempPrefix + "*"));
    }

    [Fact]
    public async Task Cancelling_an_update_mid_file_keeps_the_existing_archive_untouched()
    {
        using var dir = new TempDir("sccancelupd");
        var keep = dir.Combine("keep.txt");
        WriteText(keep, "original");
        var archive = dir.Combine("existing.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { keep }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 5 }, null, Ct);
        var before = File.ReadAllBytes(archive);

        var big = dir.Combine("big.bin");
        WriteRandomFile(big, 32 * 1024 * 1024, seed: 99);
        using var cts = new CancellationTokenSource();
        var requested = false;
        var progress = new SyncProgress<ArchiveProgress>(p =>
        {
            // Reported when big.bin starts (keep.txt is already done), i.e. before any byte of the 32 MB file is compressed.
            if (p.Phase == ArchivePhase.Compressing && p.CurrentItem.EndsWith("big.bin", StringComparison.OrdinalIgnoreCase) && p.FilesDone == 1 && !requested)
            {
                requested = true;
                cts.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _engine.CreateOrUpdateAsync(archive, new[] { keep, big },
            new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 9, UpdateMode = ArchiveUpdateMode.AddAndReplace }, progress, cts.Token));
        Assert.True(requested);
        Assert.Equal(before, File.ReadAllBytes(archive)); // the old archive is swapped in atomically only after a complete write
        Assert.Empty(Directory.GetFiles(dir.Path, ArchiveEngine.TempPrefix + "*"));
    }

    [Fact]
    public async Task Creation_can_be_paused_and_resumed_without_losing_data()
    {
        using var dir = new TempDir("scpausemid");
        var big = dir.Combine("big.bin");
        WriteRandomFile(big, 16 * 1024 * 1024, seed: 777);
        var archive = dir.Combine("paused.zip");
        var gate = new ArchivePauseGate();
        var pauseRequested = new ManualResetEventSlim(false);
        long lastSeen = 0;
        var progress = new SyncProgress<ArchiveProgress>(p =>
        {
            if (p.Phase == ArchivePhase.Compressing && p.FilesDone == 0 && p.CompletedBytes >= 256 * 1024 && !gate.IsPaused && !pauseRequested.IsSet)
            {
                gate.Pause();
                pauseRequested.Set();
            }
            Interlocked.Exchange(ref lastSeen, p.CompletedBytes);
        });
        var task = _engine.CreateOrUpdateAsync(archive, new[] { big }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 6 }, progress, Ct, gate);
        Assert.True(pauseRequested.Wait(TimeSpan.FromSeconds(30)), "the create should reach the pause point");
        await Task.Delay(300);
        Assert.True(gate.IsPaused);
        Assert.False(task.IsCompleted);
        var whilePaused = Interlocked.Read(ref lastSeen);
        await Task.Delay(300);
        Assert.Equal(whilePaused, Interlocked.Read(ref lastSeen)); // nothing is read or compressed while paused
        Assert.False(File.Exists(archive)); // and the archive is not published half-written

        gate.Resume();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.Success);
        Assert.True(File.Exists(archive));
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "big.bin" && e.Size == new FileInfo(big).Length);
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(File.ReadAllBytes(big), File.ReadAllBytes(Path.Combine(dest, "big.bin")));
    }

    [Fact]
    public async Task Cancelling_while_paused_aborts_the_creation()
    {
        using var dir = new TempDir("scpausecancel");
        var big = dir.Combine("big.bin");
        WriteRandomFile(big, 16 * 1024 * 1024, seed: 4242);
        var archive = dir.Combine("paused.zip");
        var gate = new ArchivePauseGate();
        using var cts = new CancellationTokenSource();
        var pauseRequested = new ManualResetEventSlim(false);
        var progress = new SyncProgress<ArchiveProgress>(p =>
        {
            if (p.Phase == ArchivePhase.Compressing && p.FilesDone == 0 && p.CompletedBytes >= 256 * 1024 && !pauseRequested.IsSet)
            {
                gate.Pause();
                pauseRequested.Set();
            }
        });
        var task = _engine.CreateOrUpdateAsync(archive, new[] { big }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 6 }, progress, cts.Token, gate);
        Assert.True(pauseRequested.Wait(TimeSpan.FromSeconds(30)));
        await Task.Delay(150);
        Assert.False(task.IsCompleted);
        cts.Cancel(); // the pause gate waits with the token, so Cancel wakes the paused worker immediately
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(dir.Path, ArchiveEngine.TempPrefix + "*"));
    }

    [Fact]
    public async Task Split_creation_progress_reports_splitting_phase_then_done()
    {
        using var dir = new TempDir("scsplitprog");
        var src = dir.Combine("src");
        WriteText(Path.Combine(src, "a.bin"), new string('a', 250_000));
        var archive = dir.Combine("parts.zip");
        var seen = new List<ArchiveProgress>();
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 0, VolumeSizeBytes = 100_000 }, new SyncProgress<ArchiveProgress>(seen.Add), Ct);

        Assert.Contains(seen, p => p.Phase == ArchivePhase.Compressing);
        Assert.Contains(seen, p => p.Phase == ArchivePhase.Splitting && p.CurrentItem == "Splitting into volumes");
        var splitIndex = seen.FindIndex(p => p.Phase == ArchivePhase.Splitting);
        Assert.Contains(seen.Skip(splitIndex + 1), p => p.Phase == ArchivePhase.Done && p.Percent >= 99.9);
    }

    [Fact]
    public async Task Extracts_nested_archive_paths_safely_from_linux_style_separators()
    {
        using var dir = new TempDir("scnested");
        var src = dir.Combine("pkg");
        WriteText(Path.Combine(src, "etc", "conf.d", "app.conf"), "key=value");
        var archive = dir.Combine("pkg.tar");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Tar }, null, Ct);
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("key=value", File.ReadAllText(Path.Combine(dest, "pkg", "etc", "conf.d", "app.conf")));
    }

    [Fact]
    public async Task Read_entry_returns_bytes_for_preview_and_rejects_unknown_entries()
    {
        using var dir = new TempDir("scread");
        var src = dir.Combine("src");
        WriteText(Path.Combine(src, "hello.txt"), "hello preview");
        WriteText(Path.Combine(src, "big.txt"), new string('z', 5000));
        var archive = dir.Combine("a.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);
        Assert.Equal("hello preview", Encoding.UTF8.GetString(await _engine.ReadEntryAsync(archive, "src/hello.txt")));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.ReadEntryAsync(archive, "src/big.txt", null, maxBytes: 100));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.ReadEntryAsync(archive, "src/missing.txt"));
    }

    // =================================================================== error handling, duplicates, settings

    [Fact]
    public async Task Create_validation_and_read_only_formats_explain_themselves()
    {
        using var dir = new TempDir("scerr");
        var file = dir.Combine("a.txt"); WriteText(file, "hello");
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("x.rar"), new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Rar }, null, Ct));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("x.zip"), Array.Empty<string>(), new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct));
        await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("x.zip"), new[] { dir.Combine("missing.txt") }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct));

        // A .rar file (even with zip bytes inside, because the extension selects the format) is read-only for updates.
        var zip = dir.Combine("real.zip");
        await _engine.CreateOrUpdateAsync(zip, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);
        var fakeRar = dir.Combine("archive.rar");
        File.Copy(zip, fakeRar);
        var ex = await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(fakeRar, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Auto }, null, Ct));
        Assert.Contains("read-only", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Duplicate_source_names_are_kept_with_a_numbered_suffix_and_empty_folders_survive()
    {
        using var dir = new TempDir("scdupe");
        var a = dir.Combine("one", "readme.txt"); var b = dir.Combine("two", "readme.txt");
        WriteText(a, "first"); WriteText(b, "second");
        var empty = dir.Combine("empty-dir"); Directory.CreateDirectory(empty);
        var archive = dir.Combine("dupes.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { a, b, empty }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);
        var listing = await _engine.ListAsync(archive, null, Ct);
        Assert.Contains(listing.Entries, e => e.Path == "readme.txt");
        Assert.Contains(listing.Entries, e => e.Path == "readme (2).txt");
        Assert.Contains(listing.Entries, e => e.Path == "empty-dir" && e.IsDirectory);
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal("first", File.ReadAllText(Path.Combine(dest, "readme.txt")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(dest, "readme (2).txt")));
        Assert.True(Directory.Exists(Path.Combine(dest, "empty-dir")));
    }

    [Fact]
    public void Archive_settings_exist_with_safe_defaults_and_ranges()
    {
        var s = new AppSettings();
        Assert.Equal("zip", s.ArchiveDefaultFormat);
        Assert.Equal(5, s.ArchiveCompressionLevel);
        Assert.Equal(0, s.ArchiveVolumeSizeMb);
        Assert.True(s.ArchiveExplorerIntegration); // File Explorer right-click menu is on by default
        // Older settings files (written before the Explorer menu existed) pick up the default-on menu instead of an opt-out.
        var legacy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"version\":1,\"archiveDefaultFormat\":\"7z\"}", SessionCTRL.Core.ImportExport.Json.Options)!.Normalize();
        Assert.Equal("7z", legacy.ArchiveDefaultFormat);
        Assert.True(legacy.ArchiveExplorerIntegration);
        // An explicit opt-out is preserved through Save/Normalize.
        var optedOut = new AppSettings { ArchiveExplorerIntegration = false };
        optedOut.Normalize();
        Assert.False(optedOut.ArchiveExplorerIntegration);
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(optedOut, SessionCTRL.Core.ImportExport.Json.Options), SessionCTRL.Core.ImportExport.Json.Options)!;
        Assert.False(roundTrip.ArchiveExplorerIntegration);
        var archiveProps = AppSettings.Properties.Where(p => p.GetCustomAttribute<AppSettingAttribute>()!.Category == "Archives").Select(p => p.Name).ToList();
        Assert.Contains(nameof(AppSettings.ArchiveDefaultFormat), archiveProps);
        Assert.Contains(nameof(AppSettings.ArchiveCompressionLevel), archiveProps);
        Assert.Contains(nameof(AppSettings.ArchiveVolumeSizeMb), archiveProps);
        Assert.Contains(nameof(AppSettings.ArchiveExplorerIntegration), archiveProps);

        s.ArchiveCompressionLevel = 99; s.ArchiveVolumeSizeMb = -3;
        s.Normalize();
        Assert.Equal(9, s.ArchiveCompressionLevel);
        Assert.Equal(0, s.ArchiveVolumeSizeMb);
        s.ArchiveCompressionLevel = -4;
        s.Normalize();
        Assert.Equal(0, s.ArchiveCompressionLevel);
        Assert.True(ArchiveFormats.TryParse(s.ArchiveDefaultFormat, out var fmt) && ArchiveFormats.Info(fmt).CanCreate);
    }

    [Fact]
    public async Task Extract_creates_the_destination_and_never_overwrites_a_folder_with_a_file()
    {
        using var dir = new TempDir("scconflict");
        var file = dir.Combine("thing"); WriteText(file, "file called thing");
        var archive = dir.Combine("thing.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { file }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct);
        var dest = dir.Combine("dest");
        Directory.CreateDirectory(Path.Combine(dest, "thing")); // a folder already has the archive entry's name
        var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct);
        Assert.Equal(0, result.EntriesExtracted);
        Assert.Equal(1, result.Skipped);
        Assert.True(Directory.Exists(Path.Combine(dest, "thing")));
    }

    // =================================================================== encrypted ZIP (WinZip AES-256)

    private static List<ushort> LocalHeaderCompressionMethods(byte[] raw)
    {
        var methods = new List<ushort>();
        for (var i = 0; i + 10 <= raw.Length; i++)
            if (raw[i] == 0x50 && raw[i + 1] == 0x4B && raw[i + 2] == 0x03 && raw[i + 3] == 0x04)
                methods.Add(BitConverter.ToUInt16(raw, i + 8));
        return methods;
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++) if (haystack[i + j] != needle[j]) { ok = false; break; }
            if (ok) return true;
        }
        return false;
    }

    [Fact]
    public async Task Encrypted_zip_uses_aes_256_and_requires_the_password()
    {
        using var dir = new TempDir("scenc");
        var src = BuildSourceTree(dir);
        var archive = dir.Combine("secret.zip");
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 6, Password = "S3cret!Pass" }, null, Ct);
        Assert.Equal(archive, Assert.Single(create.ArchivePaths));

        // The file is a real WinZip AES archive: compressed entries use method 99 and carry the 0x9901 AES extra field (AE vendor).
        var raw = File.ReadAllBytes(archive);
        Assert.True(ContainsSequence(raw, new byte[] { 0x01, 0x99, 0x07, 0x00 }), "the AES extra field (0x9901) must be present");
        // File entries use compression method 99 (WinZip AES marker); folder entries stay plain (not AES).
        var methods = LocalHeaderCompressionMethods(raw);
        Assert.Equal(3, methods.Count(m => m == 99)); // alpha.txt, beta.txt, gamma.bin
        Assert.Contains(methods, m => m != 99);
        // The plaintext must not appear anywhere in the encrypted archive.
        Assert.False(ContainsSequence(raw, Encoding.UTF8.GetBytes("alpha content line")), "plaintext must not leak into the encrypted archive");

        // Listing without a password is refused; with the password entries are listed and flagged as encrypted.
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ListAsync(archive, null, Ct));
        var listing = await _engine.ListAsync(archive, "S3cret!Pass", Ct);
        Assert.True(listing.IsEncrypted);
        Assert.Contains(listing.Entries, e => e.Path == "source/alpha.txt" && e.IsEncrypted);
        Assert.Contains(listing.Entries, e => e.Path == "source/empty-folder" && e.IsDirectory && !e.IsEncrypted);

        // Extraction: no password and wrong password are refused with the dedicated error; nothing is written.
        var dest = dir.Combine("out");
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite }, null, Ct));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "wrong-password" }, null, Ct));
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));

        // Correct password extracts byte-identical files and keeps the folder structure and empty folders.
        var extract = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "S3cret!Pass" }, null, Ct);
        Assert.Equal(3, extract.EntriesExtracted);
        Assert.Equal(File.ReadAllText(Path.Combine(src, "alpha.txt")), File.ReadAllText(Path.Combine(dest, "source", "alpha.txt")));
        Assert.Equal(File.ReadAllText(Path.Combine(src, "sub", "beta.txt")), File.ReadAllText(Path.Combine(dest, "source", "sub", "beta.txt")));
        Assert.Equal("gamma-binary", File.ReadAllText(Path.Combine(dest, "source", "sub", "deep", "gamma.bin")));
        Assert.True(Directory.Exists(Path.Combine(dest, "source", "empty-folder")));

        // Test: succeeds with the right password, refuses without / with a wrong one.
        var test = await _engine.TestAsync(archive, "S3cret!Pass", null, Ct);
        Assert.True(test.Success);
        Assert.Equal(3, test.FilesProcessed);
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.TestAsync(archive, null, null, Ct));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.TestAsync(archive, "wrong-password", null, Ct));
    }

    [Fact]
    public async Task Encrypted_zip_supports_split_volumes()
    {
        using var dir = new TempDir("scencvol");
        var big = dir.Combine("src", "random.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(big)!);
        var data = new byte[360_000];
        new Random(99).NextBytes(data);
        File.WriteAllBytes(big, data);
        WriteText(dir.Combine("src", "note.txt"), "secret note");
        var archive = dir.Combine("vault.zip");
        var create = await _engine.CreateOrUpdateAsync(archive, new[] { dir.Combine("src") }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 1, Password = "volume-pw", VolumeSizeBytes = 100_000 }, null, Ct);
        Assert.True(create.ArchivePaths.Count >= 4);
        Assert.False(File.Exists(archive));
        Assert.Equal(archive + ".001", create.ArchivePaths[0]);

        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ListAsync(create.ArchivePaths[0], null, Ct));
        var listing = await _engine.ListAsync(create.ArchivePaths[0], "volume-pw", Ct);
        Assert.Contains(listing.Entries, e => e.Path == "src/random.bin" && e.IsEncrypted && e.Size == data.Length);

        var dest = dir.Combine("out");
        var extract = await _engine.ExtractAsync(create.ArchivePaths[0], new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "volume-pw" }, null, Ct);
        Assert.Equal(2, extract.EntriesExtracted);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dest, "src", "random.bin")));
        Assert.Equal("secret note", File.ReadAllText(Path.Combine(dest, "src", "note.txt")));
        Assert.True((await _engine.TestAsync(create.ArchivePaths[0], "volume-pw", null, Ct)).Success);
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ExtractAsync(create.ArchivePaths[0], new ArchiveExtractOptions { DestinationFolder = dir.Combine("bad"), Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "nope" }, null, Ct));
    }

    [Fact]
    public async Task Updating_renaming_and_deleting_in_an_encrypted_zip_keeps_it_encrypted()
    {
        using var dir = new TempDir("scencupd");
        var a = dir.Combine("a.txt"); var b = dir.Combine("b.txt");
        WriteText(a, "first secret"); WriteText(b, "second secret");
        var archive = dir.Combine("vault.zip");
        await _engine.CreateOrUpdateAsync(archive, new[] { a }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, Password = "pw-1" }, null, Ct);

        // Adding without the password is refused.
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.CreateOrUpdateAsync(archive, new[] { b }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip }, null, Ct));
        // Adding with a wrong password is refused too and leaves the original archive intact.
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.CreateOrUpdateAsync(archive, new[] { b }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, Password = "bad" }, null, Ct));
        var still = await _engine.ListAsync(archive, "pw-1", Ct);
        Assert.DoesNotContain(still.Entries, e => e.Path == "b.txt");

        // Adding with the password keeps every entry (old and new) encrypted under the same password.
        await _engine.CreateOrUpdateAsync(archive, new[] { b }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, Password = "pw-1" }, null, Ct);
        var listing = await _engine.ListAsync(archive, "pw-1", Ct);
        Assert.Contains(listing.Entries, e => e.Path == "a.txt" && e.IsEncrypted);
        Assert.Contains(listing.Entries, e => e.Path == "b.txt" && e.IsEncrypted);
        var dest = dir.Combine("out");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "pw-1" }, null, Ct);
        Assert.Equal("first secret", File.ReadAllText(Path.Combine(dest, "a.txt")));
        Assert.Equal("second secret", File.ReadAllText(Path.Combine(dest, "b.txt")));

        // Rename and delete on the encrypted archive with its password.
        await _engine.RenameEntryAsync(archive, "b.txt", "renamed.txt", "pw-1", null, Ct);
        listing = await _engine.ListAsync(archive, "pw-1", Ct);
        Assert.Contains(listing.Entries, e => e.Path == "renamed.txt" && e.IsEncrypted);
        await _engine.DeleteEntriesAsync(archive, new[] { "a.txt" }, "pw-1", null, Ct);
        listing = await _engine.ListAsync(archive, "pw-1", Ct);
        Assert.Equal(new[] { "renamed.txt" }, listing.Entries.Where(e => !e.IsDirectory).Select(e => e.Path).ToArray());
        await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.RenameEntryAsync(archive, "renamed.txt", "x.txt", null, null, Ct));
        var dest2 = dir.Combine("out2");
        await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest2, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "pw-1" }, null, Ct);
        Assert.Equal("second secret", File.ReadAllText(Path.Combine(dest2, "renamed.txt")));
    }

    [Fact]
    public async Task Password_is_only_accepted_for_zip_creation()
    {
        using var dir = new TempDir("scencother");
        var f = dir.Combine("a.txt"); WriteText(f, "data");
        foreach (var fmt in new[] { ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarGz, ArchiveFormat.TarBz2, ArchiveFormat.Gzip })
        {
            var ex = await Assert.ThrowsAsync<ArchiveOperationException>(() => _engine.CreateOrUpdateAsync(dir.Combine("x." + ArchiveFormats.FormatToken(fmt)), new[] { f }, new ArchiveCreateOptions { Format = fmt, Password = "pw" }, null, Ct));
            Assert.Contains("ZIP", ex.Message);
            Assert.Contains("Password", ex.Message);
        }
        // Without a password the same formats still work.
        await _engine.CreateOrUpdateAsync(dir.Combine("plain.7z"), new[] { f }, new ArchiveCreateOptions { Format = ArchiveFormat.SevenZip }, null, Ct);
        Assert.True(File.Exists(dir.Combine("plain.7z")));
    }

    [Fact]
    public async Task Reads_encrypted_zips_created_by_other_tools_aes_and_zipcrypto()
    {
        using var dir = new TempDir("scencforeign");
        var payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("foreign encrypted payload\n", 500)));

        // WinZip AES-128, WinZip AES-256 and legacy ZipCrypto, each with an unencrypted folder entry followed by the encrypted file.
        foreach (var (name, aesBits) in new[] { ("aes128.zip", 128), ("aes256.zip", 256), ("zipcrypto.zip", 0) })
        {
            var archive = dir.Combine(name);
            using (var fs = File.Create(archive))
            using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(fs) { IsStreamOwner = false })
            {
                zip.SetLevel(5);
                zip.Password = "foreign-pw";
                var folder = new ICSharpCode.SharpZipLib.Zip.ZipEntry("docs/") { DateTime = DateTime.Now };
                var pw = zip.Password; zip.Password = null; zip.PutNextEntry(folder); zip.CloseEntry(); zip.Password = pw;
                var entry = new ICSharpCode.SharpZipLib.Zip.ZipEntry("docs/notes.txt") { DateTime = DateTime.Now, AESKeySize = aesBits };
                zip.PutNextEntry(entry);
                zip.Write(payload, 0, payload.Length);
                zip.CloseEntry();
                zip.Finish();
            }

            var listing = await _engine.ListAsync(archive, "foreign-pw", Ct);
            Assert.Contains(listing.Entries, e => e.Path == "docs/notes.txt" && e.IsEncrypted);
            Assert.True(listing.IsEncrypted);
            await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ListAsync(archive, null, Ct));

            var dest = dir.Combine("out-" + Path.GetFileNameWithoutExtension(name));
            var result = await _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = dest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "foreign-pw" }, null, Ct);
            Assert.Equal(1, result.EntriesExtracted);
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dest, "docs", "notes.txt")));
            Assert.True((await _engine.TestAsync(archive, "foreign-pw", null, Ct)).Success);

            // A wrong password never yields data and is reported as a password problem, not as silent corruption.
            var badDest = dir.Combine("bad-" + Path.GetFileNameWithoutExtension(name));
            await Assert.ThrowsAsync<ArchivePasswordException>(() => _engine.ExtractAsync(archive, new ArchiveExtractOptions { DestinationFolder = badDest, Overwrite = ArchiveOverwritePolicy.Overwrite, Password = "wrong" }, null, Ct));
            Assert.Empty(Directory.GetFiles(badDest, "*", SearchOption.AllDirectories));
        }
    }
}

