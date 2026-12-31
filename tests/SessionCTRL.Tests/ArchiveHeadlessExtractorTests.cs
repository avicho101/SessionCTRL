using SessionCTRL.Core.Archives;
using SessionCTRL.Infrastructure.Archives;

namespace SessionCTRL.Tests;

public sealed class ArchiveHeadlessExtractorTests
{
    [Fact]
    public void FolderName_strips_archive_extensions_including_split_parts()
    {
        Assert.Equal("report", ArchiveHeadlessExtractor.FolderNameForArchive(@"C:\docs\report.zip"));
        Assert.Equal("backup", ArchiveHeadlessExtractor.FolderNameForArchive(@"C:\docs\backup.7z.001"));
        Assert.Equal("logs", ArchiveHeadlessExtractor.FolderNameForArchive(@"C:\docs\logs.tar.gz"));
        Assert.Equal("archive", ArchiveHeadlessExtractor.FolderNameForArchive(@"C:\docs\.zip"));
    }

    [Fact]
    public async Task Extract_here_places_files_next_to_the_archive_without_a_window()
    {
        using var dir = new TempDir("scheadless");
        var src = dir.Combine("src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "hello.txt"), "hello headless");
        var archive = dir.Combine("bundle.zip");
        await new ArchiveEngine().CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 1 });

        var outcome = await ArchiveHeadlessExtractor.ExtractAsync(archive, intoFolder: false);

        Assert.True(outcome.Result.Success);
        Assert.Equal(dir.Path, outcome.DestinationFolder);
        Assert.Equal("hello headless", File.ReadAllText(Path.Combine(dir.Path, "src", "hello.txt")));
    }

    [Fact]
    public async Task Extract_to_folder_creates_a_named_subfolder_and_keeps_existing_files()
    {
        using var dir = new TempDir("scheadless");
        var src = dir.Combine("src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "data.txt"), "new content");
        var archive = dir.Combine("photos.zip");
        await new ArchiveEngine().CreateOrUpdateAsync(archive, new[] { src }, new ArchiveCreateOptions { Format = ArchiveFormat.Zip, CompressionLevel = 1 });

        // Existing file in the destination: Extract to folder must never overwrite it silently.
        var dest = dir.Combine("photos");
        Directory.CreateDirectory(Path.Combine(dest, "src"));
        File.WriteAllText(Path.Combine(dest, "src", "data.txt"), "old content");

        var outcome = await ArchiveHeadlessExtractor.ExtractAsync(archive, intoFolder: true);

        Assert.True(outcome.Result.Success);
        Assert.Equal(dest, outcome.DestinationFolder);
        Assert.Equal("old content", File.ReadAllText(Path.Combine(dest, "src", "data.txt")));
        Assert.Contains(Directory.GetFiles(Path.Combine(dest, "src")), f => File.ReadAllText(f) == "new content");
    }
}
