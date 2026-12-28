using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.Tests;

/// <summary>Validation of exporting the Links and Shortcuts deck and importing it on another SessionCTRL installation.</summary>
public sealed class ShortcutExportTests
{
    // A real 1x1 PNG (decodes with WPF and is accepted by the PNG signature check).
    private static readonly byte[] Png1 = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
    private static readonly byte[] Png2 = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static Shortcut Url(string name, string target, string? category = null, bool favorite = false, string? description = null, bool auto = false, int sort = 0) => new()
    {
        Name = name, Target = target, Kind = ShortcutKind.Url, Category = category, IsFavorite = favorite, Description = description, NameIsAuto = auto, SortOrder = sort,
    };

    /// <summary>Builds a mixed deck on "machine A" and returns the export text plus the shortcuts in store order.</summary>
    private static (string Text, List<Shortcut> Source) ExportSampleDeck(TestEnv machineA)
    {
        var store = machineA.Store;
        var link = Url("Pages", "https://example.com/pages", "Work", favorite: true, description: "Main portal", auto: true, sort: 1);
        link.IconPng = Png1;
        link.ThumbnailPng = Png2;
        link.OpenCount = 7;
        link.LastOpenedUtc = DateTimeOffset.UtcNow;
        store.SaveShortcut(link);
        store.SaveShortcut(Url("Hebrew link", "https://example.org/עברית?x=1", "Personal", description: "קישור בדיקה 🚀", sort: 2));
        store.SaveShortcut(new Shortcut { Name = "Report", Target = @"C:\Docs\report.pdf", Kind = ShortcutKind.File, Category = "Work", SortOrder = 3 });
        store.SaveShortcut(new Shortcut { Name = "Projects", Target = @"D:\Projects", Kind = ShortcutKind.Folder, SortOrder = 4 });
        store.SaveShortcut(new Shortcut { Name = "Top CPU", Target = "Get-Process | Sort-Object CPU -Descending | Select-Object -First 10", Kind = ShortcutKind.Command, Description = "Processes", SortOrder = 5 });
        var source = store.Shortcuts.ToList();
        return (machineA.CreateImportExport().ExportShortcuts(), source);
    }

    [Fact]
    public void Export_then_import_on_another_machine_restores_every_shortcut()
    {
        using var a = new TestEnv();
        using var b = new TestEnv();
        var (text, source) = ExportSampleDeck(a);

        Assert.True(ShortcutExportFormat.LooksLikeShortcutsExport(text));
        Assert.False(NativeFormat.LooksLikeNativeExport(text));
        Assert.Contains("\"format\": \"sessionctrl-shortcuts\"", text);
        Assert.Contains("\"version\": 1", text);
        Assert.Contains("example.org", text);
        Assert.DoesNotContain("\"id\":", text); // source ids are not part of the portable file

        var doc = ShortcutExportFormat.Deserialize(text);
        Assert.Equal(5, doc.Shortcuts.Count);
        var report = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(5, report.Shortcuts);
        Assert.Equal(0, report.ShortcutsSkipped);
        Assert.Empty(report.Warnings);
        Assert.Contains("5 links and shortcuts imported", report.ShortcutSummary);
        Assert.Contains("5 links / shortcuts", report.Summary);

        var imported = b.Store.Shortcuts;
        Assert.Equal(5, imported.Count);
        Assert.Equal(source.Select(s => s.Name).ToArray(), imported.Select(s => s.Name).ToArray()); // same order
        Assert.Empty(imported.Select(s => s.Id).Intersect(source.Select(s => s.Id))); // fresh ids on the target machine
        Assert.All(imported, s => Assert.Equal(0, s.OpenCount));
        Assert.All(imported, s => Assert.Null(s.LastOpenedUtc));

        var linkA = source[0]; var linkB = imported[0];
        Assert.Equal(linkA.Target, linkB.Target);
        Assert.Equal(linkA.Kind, linkB.Kind);
        Assert.Equal("Work", linkB.Category);
        Assert.Equal("Main portal", linkB.Description);
        Assert.True(linkB.IsFavorite);
        Assert.True(linkB.NameIsAuto);
        Assert.Equal(Png1, linkB.IconPng);
        Assert.Equal(Png2, linkB.ThumbnailPng);

        var hebrew = imported[1];
        Assert.Equal("https://example.org/עברית?x=1", hebrew.Target);
        Assert.Equal("קישור בדיקה 🚀", hebrew.Description);
        Assert.Equal("Personal", hebrew.Category);

        Assert.Equal(ShortcutKind.File, imported[2].Kind);
        Assert.Equal(@"C:\Docs\report.pdf", imported[2].Target);
        Assert.Equal(ShortcutKind.Folder, imported[3].Kind);
        Assert.Equal(@"D:\Projects", imported[3].Target);
        Assert.Equal(ShortcutKind.Command, imported[4].Kind);
        Assert.Equal("Get-Process | Sort-Object CPU -Descending | Select-Object -First 10", imported[4].Target);
        // Contiguous sort order after import, so cards keep their relative order in the deck.
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, imported.Select(s => s.SortOrder).ToArray());
    }

    [Fact]
    public void Import_is_idempotent_and_skips_existing_or_duplicate_shortcuts()
    {
        using var a = new TestEnv();
        using var b = new TestEnv();
        var (text, _) = ExportSampleDeck(a);
        var doc = ShortcutExportFormat.Deserialize(text);

        // Pre-existing cards on machine B that match by target even with different formatting.
        b.Store.SaveShortcut(Url("Old pages", "https://example.com/pages/", "Old"));
        b.Store.SaveShortcut(new Shortcut { Name = "Old report", Target = @"c:\docs\REPORT.pdf", Kind = ShortcutKind.File });

        var first = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(3, first.Shortcuts);       // Hebrew link, folder and command are new
        Assert.Equal(2, first.ShortcutsSkipped); // Pages and Report already exist
        Assert.Empty(first.Warnings);
        Assert.Equal(5, b.Store.Shortcuts.Count);

        var second = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(0, second.Shortcuts);
        Assert.Equal(5, second.ShortcutsSkipped);
        Assert.Contains("5 already existed", second.ShortcutSummary);
        Assert.Equal(5, b.Store.Shortcuts.Count);
        // The existing cards were not overwritten.
        Assert.Equal("Old pages", b.Store.Shortcuts.Single(s => s.Kind == ShortcutKind.Url && s.Target.StartsWith("https://example.com/pages")).Name);
    }

    [Fact]
    public void Duplicates_inside_the_same_file_are_added_once()
    {
        using var b = new TestEnv();
        var doc = new ShortcutExportDocument
        {
            Shortcuts =
            {
                new ShortcutExportItem { Name = "One", Target = "https://example.com/a", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Again", Target = "https://EXAMPLE.com/a/", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Bare host", Target = "example.com", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Https", Target = "https://example.com", Kind = ShortcutKind.Url },
            },
        };
        var report = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(2, report.Shortcuts);
        Assert.Equal(2, report.ShortcutsSkipped);
        Assert.Equal(new[] { "https://example.com/a", "https://example.com/" }, b.Store.Shortcuts.Select(s => s.Target).ToArray());
    }

    [Fact]
    public void Import_normalizes_text_limits_and_skips_invalid_items_with_warnings()
    {
        using var b = new TestEnv();
        var bigBase64 = Convert.ToBase64String(new byte[ShortcutExportFormat.MaxImageBytes + 1]);
        var doc = new ShortcutExportDocument
        {
            Shortcuts =
            {
                new ShortcutExportItem { Name = "  Bare host  ", Target = "example.org/docs", Kind = ShortcutKind.Url, Category = "  New   Category  " },
                new ShortcutExportItem { Name = new string('n', 200), Target = @"C:\Tools\app.exe", Kind = ShortcutKind.File, Description = new string('d', 2000), Category = new string('c', 100) },
                new ShortcutExportItem { Name = "Bad icon", Target = "https://example.net", Kind = ShortcutKind.Url, IconPngBase64 = "not-base64!!!", ThumbnailPngBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("hello world")) },
                new ShortcutExportItem { Name = "Huge icon", Target = "https://example.info", Kind = ShortcutKind.Url, IconPngBase64 = bigBase64 },
                new ShortcutExportItem { Name = "", Target = @"C:\Data\note.txt", Kind = ShortcutKind.File },
                // Invalid entries:
                new ShortcutExportItem { Name = "FTP", Target = "ftp://example.com/x", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Empty", Target = "   ", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Unknown kind", Target = "whatever", Kind = (ShortcutKind)99 },
                null!,
            },
        };
        var report = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(5, report.Shortcuts);
        Assert.Equal(0, report.ShortcutsSkipped);
        Assert.Equal(4, report.Warnings.Count);
        Assert.Contains(report.Warnings, w => w.Contains("FTP") && w.Contains("http"));
        Assert.Contains(report.Warnings, w => w.Contains("empty"));
        Assert.Contains(report.Warnings, w => w.Contains("Unknown kind") && w.Contains("kind"));
        Assert.Contains("4 skipped as invalid", report.ShortcutSummary);

        var byName = b.Store.Shortcuts.ToDictionary(s => s.Target);
        Assert.Equal("https://example.org/docs", b.Store.Shortcuts[0].Target);
        Assert.Equal("Bare host", b.Store.Shortcuts[0].Name);
        Assert.Equal("New Category", b.Store.Shortcuts[0].Category);
        Assert.Equal("https://example.org/docs", byName.Keys.First(k => k.Contains("example.org")));

        var longOne = b.Store.Shortcuts[1];
        Assert.Equal(ShortcutExportFormat.MaxNameLength, longOne.Name.Length);
        Assert.Equal(ShortcutExportFormat.MaxDescriptionLength, longOne.Description!.Length);
        Assert.Equal(ShortcutExportFormat.MaxCategoryLength, longOne.Category!.Length);

        var badIcon = b.Store.Shortcuts.Single(s => s.Name == "Bad icon");
        Assert.Null(badIcon.IconPng);
        Assert.Null(badIcon.ThumbnailPng);
        Assert.Null(b.Store.Shortcuts.Single(s => s.Name == "Huge icon").IconPng);

        // A missing name falls back to a readable default from the target.
        var fallback = b.Store.Shortcuts.Single(s => s.Target == @"C:\Data\note.txt");
        Assert.Equal("note.txt", fallback.Name);
    }

    [Fact]
    public void Deserialize_rejects_other_files_newer_versions_and_oversized_documents()
    {
        using var a = new TestEnv();
        using var b = new TestEnv();

        Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(""));
        Assert.Contains("not a SessionCTRL Links and Shortcuts export", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize("hello world")).Message);
        Assert.Contains("not a SessionCTRL Links and Shortcuts export", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize("{\"format\":\"something-else\"}")).Message);

        // A full SessionCTRL export is not a Links and Shortcuts export; the message points the user to the right place.
        var native = a.CreateImportExport().Export(new ExportOptions(null, null, false, null));
        Assert.True(NativeFormat.LooksLikeNativeExport(native));
        var nativeError = Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(native));
        Assert.Contains("full SessionCTRL export", nativeError.Message);
        Assert.Contains("Export all", nativeError.Message);

        // Newer format version.
        var doc = ShortcutExportFormat.FromShortcuts(new[] { Url("A", "https://example.com") });
        var newer = ShortcutExportFormat.Serialize(doc).Replace("\"version\": 1", "\"version\": 99");
        Assert.Contains("newer SessionCTRL", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(newer)).Message);

        // Too many shortcuts.
        var tooMany = new ShortcutExportDocument();
        for (var i = 0; i <= ShortcutExportFormat.MaxShortcuts; i++) tooMany.Shortcuts.Add(new ShortcutExportItem { Name = "x", Target = "https://example.com/" + i, Kind = ShortcutKind.Url });
        Assert.Contains("too many shortcuts", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(ShortcutExportFormat.Serialize(tooMany))).Message);

        // Oversized text is rejected before parsing.
        var huge = new string(' ', ShortcutExportFormat.MaxImportBytes + 16);
        Assert.Contains("too large", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(huge)).Message);

        // Damaged JSON with the right marker.
        var broken = "{\"format\":\"sessionctrl-shortcuts\",\"version\":1,\"shortcuts\":[{\"name\":\"x\",\"target\":}]}";
        Assert.Contains("not a valid Links and Shortcuts export", Assert.Throws<ExportFormatException>(() => ShortcutExportFormat.Deserialize(broken)).Message);

        Assert.False(ShortcutExportFormat.LooksLikeShortcutsExport(null));
        Assert.False(ShortcutExportFormat.LooksLikeShortcutsExport("not json"));
        Assert.False(ShortcutExportFormat.LooksLikeShortcutsExport(native));
        Assert.True(ShortcutExportFormat.LooksLikeShortcutsExport(ShortcutExportFormat.Serialize(doc)));
        Assert.Empty(b.Store.Shortcuts);
    }

    [Fact]
    public void Exporting_an_empty_deck_produces_a_valid_file_that_imports_nothing()
    {
        using var a = new TestEnv();
        using var b = new TestEnv();
        var text = a.CreateImportExport().ExportShortcuts();
        Assert.True(ShortcutExportFormat.LooksLikeShortcutsExport(text));
        var doc = ShortcutExportFormat.Deserialize(text);
        Assert.Empty(doc.Shortcuts);
        var report = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(0, report.Shortcuts);
        Assert.Equal(0, report.ShortcutsSkipped);
        Assert.Empty(report.Warnings);
        Assert.Contains("Nothing was imported", report.ShortcutSummary);
        Assert.Empty(b.Store.Shortcuts);
    }

    [Fact]
    public void Import_appends_after_existing_cards_keeping_relative_order()
    {
        using var b = new TestEnv();
        b.Store.SaveShortcut(new Shortcut { Name = "Existing", Target = "https://existing.example", Kind = ShortcutKind.Url, SortOrder = 42 });
        var doc = new ShortcutExportDocument
        {
            Shortcuts =
            {
                new ShortcutExportItem { Name = "First", Target = "https://first.example", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Second", Target = "https://second.example", Kind = ShortcutKind.Url },
                new ShortcutExportItem { Name = "Third", Target = "https://third.example", Kind = ShortcutKind.Url },
            },
        };
        var report = b.CreateImportExport().ImportShortcuts(doc);
        Assert.Equal(3, report.Shortcuts);
        Assert.Equal(new[] { "Existing", "First", "Second", "Third" }, b.Store.Shortcuts.Select(s => s.Name).ToArray());
        Assert.True(b.Store.Shortcuts.Select(s => s.SortOrder).SequenceEqual(new[] { 42, 43, 44, 45 }));
    }

    [Fact]
    public void Imported_shortcuts_are_stored_in_the_database_and_survive_a_reload()
    {
        using var dir = new TempDir("scshortcutexport");
        using (var env = new TestEnv(dir))
        {
            var doc = ShortcutExportFormat.FromShortcuts(new[]
            {
                Url("Portal", "https://portal.example.com", "Work", favorite: true),
                new Shortcut { Name = "Build", Target = "dotnet build", Kind = ShortcutKind.Command, Category = "Dev" },
            });
            Assert.Equal(2, env.CreateImportExport().ImportShortcuts(doc).Shortcuts);
        }
        // Reopen the same database (a fresh application start) and verify the cards are really persisted.
        using var reopened = new TestEnv(dir);
        Assert.Equal(2, reopened.Store.Shortcuts.Count);
        Assert.Contains(reopened.Store.Shortcuts, s => s.Name == "Portal" && s.Category == "Work" && s.IsFavorite);
        Assert.Contains(reopened.Store.Shortcuts, s => s.Name == "Build" && s.Kind == ShortcutKind.Command);
    }
}
