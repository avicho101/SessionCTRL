using SessionCTRL.Core.Archives;
using SessionCTRL.Infrastructure.Archives;

namespace SessionCTRL.Tests;

/// <summary>Tests for the File Explorer context-menu registration (written under an isolated HKCU test key, cleaned up afterwards).</summary>
public sealed class ArchiveShellIntegrationTests
{
    private const string Exe = @"C:\Program Files\SessionCTRL\SessionCTRL.exe";
    private const string LegacyAddToVerb = "SessionCTRL.AddToAnotherArchive";
    private const string LegacyMenuLabel = "Add to another archive with SessionCTRL\u2026";

    private static string NewBaseKey() => @"Software\SessionCTRL.Tests\" + Guid.NewGuid().ToString("N");

    private static void Cleanup(string baseKey)
    {
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(baseKey, throwOnMissingSubKey: false); } catch (Exception) { }
        var parent = baseKey[..baseKey.LastIndexOf('\\')];
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(parent, throwOnMissingSubKey: false); } catch (Exception) { }
    }

    [Fact]
    public void Plan_contains_create_verbs_for_files_folders_and_folder_background()
    {
        var plan = ArchiveShellIntegration.BuildPlan(Exe);
        var byKey = plan.ToLookup(v => v.RelativeKey);
        var fileVerb = $@"*\shell\{ArchiveShellIntegration.AddVerb}";
        Assert.Equal(ArchiveShellIntegration.MenuAdd, byKey[fileVerb].Single(v => v.ValueName == "").Data);
        Assert.Equal("Player", byKey[fileVerb].Single(v => v.ValueName == "MultiSelectModel").Data);
        Assert.Equal($"\"{Exe}\" --archive-create \"%1\"", byKey[fileVerb + @"\command"].Single(v => v.ValueName == "").Data);

        var dirVerb = $@"Directory\shell\{ArchiveShellIntegration.AddVerb}";
        Assert.Equal($"\"{Exe}\" --archive-create \"%1\"", byKey[dirVerb + @"\command"].Single(v => v.ValueName == "").Data);

        var bgVerb = $@"Directory\Background\shell\{ArchiveShellIntegration.AddVerb}";
        Assert.Equal(ArchiveShellIntegration.MenuAddFolder, byKey[bgVerb].Single(v => v.ValueName == "").Data);
        Assert.Equal($"\"{Exe}\" --archive-create \"%V\"", byKey[bgVerb + @"\command"].Single(v => v.ValueName == "").Data);

        // The old "Add to another archive" Explorer verb must not be registered any more.
        Assert.DoesNotContain(plan, v => v.RelativeKey.Contains(LegacyAddToVerb, StringComparison.Ordinal));
        Assert.DoesNotContain(plan, v => v.Data.Contains("--archive-add-to", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Plan_registers_open_and_extract_verbs_for_every_supported_archive_extension()
    {
        var plan = ArchiveShellIntegration.BuildPlan(Exe);
        var commands = plan.Where(v => v.RelativeKey.EndsWith(@"\command")).ToDictionary(v => v.RelativeKey, v => v.Data);
        foreach (var ext in new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".bz2", ".xz", ".zst", ".lz", ".001" })
        {
            Assert.Contains(ext, ArchiveShellIntegration.ArchiveExtensions);
            var root = $@"SystemFileAssociations\{ext}\shell";
            Assert.DoesNotContain(commands.Keys, k => k.Contains(LegacyAddToVerb, StringComparison.Ordinal));
            Assert.Equal($"\"{Exe}\" --archive-open \"%1\"", commands[$@"{root}\{ArchiveShellIntegration.OpenVerb}\command"]);
            Assert.Equal($"\"{Exe}\" --archive-extract-here \"%1\"", commands[$@"{root}\{ArchiveShellIntegration.ExtractHereVerb}\command"]);
            Assert.Equal($"\"{Exe}\" --archive-extract-to \"%1\"", commands[$@"{root}\{ArchiveShellIntegration.ExtractToVerb}\command"]);
            Assert.Equal($"\"{Exe}\" --archive-extract \"%1\"", commands[$@"{root}\{ArchiveShellIntegration.ExtractVerb}\command"]);
        }
        // Every command line produced by the plan parses back into the matching operation.
        var create = ArchiveCommandLine.TryParse(new[] { "--archive-create", @"C:\docs\file with spaces.txt", @"C:\docs\More Files" });
        Assert.Equal(ArchiveCommandKind.Create, create!.Kind);
        Assert.Equal(2, create.SourcePaths.Count);
        Assert.Equal(ArchiveCommandKind.ExtractHere, ArchiveCommandLine.TryParse(new[] { "--archive-extract-here", @"C:\docs\a b.zip" })!.Kind);
        Assert.Equal(ArchiveCommandKind.ExtractToFolder, ArchiveCommandLine.TryParse(new[] { "--archive-extract-to", @"C:\docs\a b.7z" })!.Kind);
        Assert.Equal(ArchiveCommandKind.ExtractPrompt, ArchiveCommandLine.TryParse(new[] { "--archive-extract", @"C:\docs\a.rar" })!.Kind);
        Assert.Equal(ArchiveCommandKind.Open, ArchiveCommandLine.TryParse(new[] { "--archive-open", @"C:\docs\a.tar.gz" })!.Kind);
    }

    [Fact]
    public void Icon_points_at_the_application_and_labels_are_user_friendly()
    {
        var plan = ArchiveShellIntegration.BuildPlan(Exe);
        Assert.All(plan.Where(v => v.ValueName == "Icon"), v => Assert.Equal($"\"{Exe}\",0", v.Data));
        var labels = plan.Where(v => v.ValueName == "").Select(v => v.Data).ToList();
        Assert.Contains(ArchiveShellIntegration.MenuAdd, labels);
        Assert.Contains(ArchiveShellIntegration.MenuAddFolder, labels);
        Assert.DoesNotContain(LegacyMenuLabel, labels);
        Assert.DoesNotContain(labels, l => l.Contains("another archive", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ArchiveShellIntegration.MenuOpen, labels);
        Assert.Contains(ArchiveShellIntegration.MenuExtractHere, labels);
        Assert.Contains(ArchiveShellIntegration.MenuExtractTo, labels);
        Assert.Contains(ArchiveShellIntegration.MenuExtract, labels);
        Assert.Throws<ArgumentException>(() => ArchiveShellIntegration.BuildPlan(" "));
    }

    [Fact]
    public void Install_writes_the_plan_cleans_the_removed_verb_and_uninstall_removes_only_our_keys()
    {
        var baseKey = NewBaseKey();
        try
        {
            // An unrelated verb under the same tree must survive install and uninstall.
            using (var other = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(baseKey + @"\*\shell\OtherApp\command"))
                other.SetValue("", "other.exe %1");

            Assert.False(ArchiveShellIntegration.IsInstalled(Exe, baseKey));
            Assert.False(ArchiveShellIntegration.IsAnyInstalled(baseKey));
            var written = ArchiveShellIntegration.Install(Exe, baseKey);
            Assert.Equal(ArchiveShellIntegration.BuildPlan(Exe).Count, written);
            Assert.True(ArchiveShellIntegration.IsInstalled(Exe, baseKey));
            Assert.True(ArchiveShellIntegration.IsAnyInstalled(baseKey));
            Assert.Equal($"\"{Exe}\" --archive-open \"%1\"", ArchiveShellIntegration.GetRegisteredCommand($@"SystemFileAssociations\.zip\shell\{ArchiveShellIntegration.OpenVerb}", baseKey));
            Assert.Equal($"\"{Exe}\" --archive-create \"%1\"", ArchiveShellIntegration.GetRegisteredCommand($@"*\shell\{ArchiveShellIntegration.AddVerb}", baseKey));
            Assert.Null(ArchiveShellIntegration.GetRegisteredCommand($@"SystemFileAssociations\.zip\shell\{LegacyAddToVerb}", baseKey));

            // An old installation may still have the removed "Add to another archive" verb; it must be treated as
            // needing repair and cleaned up by Install.
            using (var legacy = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(baseKey + $@"\SystemFileAssociations\.zip\shell\{LegacyAddToVerb}\command"))
                legacy.SetValue("", $"\"{Exe}\" --archive-add-to \"%1\"");
            Assert.False(ArchiveShellIntegration.IsInstalled(Exe, baseKey));
            ArchiveShellIntegration.Install(Exe, baseKey);
            Assert.True(ArchiveShellIntegration.IsInstalled(Exe, baseKey));
            Assert.Null(ArchiveShellIntegration.GetRegisteredCommand($@"SystemFileAssociations\.zip\shell\{LegacyAddToVerb}", baseKey));

            // Re-installing for a different exe path repairs the commands.
            const string otherExe = @"D:\Tools\SessionCTRL\SessionCTRL.exe";
            ArchiveShellIntegration.Install(otherExe, baseKey);
            Assert.True(ArchiveShellIntegration.IsInstalled(otherExe, baseKey));
            Assert.False(ArchiveShellIntegration.IsInstalled(Exe, baseKey));

            var removed = ArchiveShellIntegration.Uninstall(baseKey);
            Assert.Equal(ArchiveShellIntegration.OwnedKeys().Count, removed);
            Assert.False(ArchiveShellIntegration.IsAnyInstalled(baseKey));
            using var otherKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(baseKey + @"\*\shell\OtherApp\command");
            Assert.NotNull(otherKey);
            Assert.Equal("other.exe %1", otherKey!.GetValue(""));
            Assert.Equal(0, ArchiveShellIntegration.Uninstall(baseKey)); // idempotent
        }
        finally { Cleanup(baseKey); }
    }
}
