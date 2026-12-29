using System.Text;
using SessionCTRL.Core.Editor;

namespace SessionCTRL.Tests;

public class EditorTests
{
    // ---------------------------------------------------------------- language detection

    [Theory]
    [InlineData("Program.cs", "csharp")]
    [InlineData("settings.json", "json")]
    [InlineData("layout.xaml", "xml")]
    [InlineData("app.config", "xml")]
    [InlineData("app.config", "ini")]
    [InlineData("deploy.yaml", "yaml")]
    [InlineData("ssh_config", "ini")]
    [InlineData("Cargo.toml", "toml")]
    [InlineData("deploy.ps1", "powershell")]
    [InlineData("backup.sh", "shell")]
    [InlineData(".bashrc", "shell")]
    [InlineData("script.py", "python")]
    [InlineData("app.js", "javascript")]
    [InlineData("app.ts", "typescript")]
    [InlineData("page.html", "html")]
    [InlineData("site.css", "css")]
    [InlineData("README.md", "markdown")]
    [InlineData("query.sql", "sql")]
    [InlineData("main.cpp", "cpp")]
    [InlineData("Main.java", "java")]
    [InlineData("index.php", "php")]
    [InlineData("lib.rs", "rust")]
    [InlineData("main.go", "go")]
    [InlineData("Dockerfile", "dockerfile")]
    [InlineData("Gemfile", "ruby")]
    [InlineData("notes.txt", "plaintext")]
    [InlineData("photo.png", "plaintext")]
    [InlineData("", "plaintext")]
    public void DetectLanguageByExtensionAndFileName(string fileName, string expected)
    {
        var content = expected == "xml" && fileName == "app.config" ? "<?xml version=\"1.0\"?><configuration/>" : null;
        Assert.Equal(expected, EditorLanguages.Detect(fileName, content));
    }

    [Theory]
    [InlineData("#!/usr/bin/env python3\nprint('hi')", "python")]
    [InlineData("#!/bin/bash\nls", "shell")]
    [InlineData("#!/usr/bin/env pwsh\nGet-ChildItem", "powershell")]
    [InlineData("#!/usr/bin/env node\nconsole.log(1)", "javascript")]
    [InlineData("#!/usr/bin/env ruby\nputs 1", "ruby")]
    [InlineData("#!/usr/bin/env -S perl -w\nprint 1", "perl")]
    [InlineData("no shebang here", "plaintext")]
    public void DetectLanguageByShebangWhenFileNameHasNoKnownExtension(string content, string expected)
    {
        Assert.Equal(expected, EditorLanguages.Detect("script-without-extension", content));
        Assert.Equal(expected, EditorLanguages.Detect("", content));
    }

    [Fact]
    public void KnownExtensionWinsOverShebangAndLabelsExistForEveryLanguage()
    {
        Assert.Equal("javascript", EditorLanguages.Detect("app.js", "#!/usr/bin/env python3\n"));
        Assert.Equal("xml", EditorLanguages.Detect("web.config", "  <configuration />"));
        Assert.Equal("xml", EditorLanguages.Detect("module.config", "\uFEFF<?xml version=\"1.0\"?>"));
        foreach (var lang in EditorLanguages.All)
        {
            Assert.True(EditorLanguages.IsKnown(lang.Id));
            Assert.Equal(lang.Label, EditorLanguages.LabelFor(lang.Id));
            Assert.False(string.IsNullOrWhiteSpace(lang.Label));
        }
        Assert.Equal("Plain text", EditorLanguages.LabelFor("unknown-id"));
        Assert.Contains(EditorLanguages.All, l => l.Id == EditorLanguages.PlainText);
    }

    // ---------------------------------------------------------------- encoding & line endings

    [Fact]
    public void DecodeAndSerializePreserveUtf8BomAndUtf16Encodings()
    {
        const string text = "hello שלום";
        var encodings = new[]
        {
            EditorTextEncoding.Utf8, EditorTextEncoding.Utf8Bom, EditorTextEncoding.Utf16Le, EditorTextEncoding.Utf16Be, EditorTextEncoding.Latin1,
        };
        foreach (var encoding in encodings)
        {
            var body = encoding == EditorTextEncoding.Latin1 ? "caf\u00E9 \u00FF" : text;
            var bytes = EditorFileService.Serialize(body, encoding, EditorLineEnding.Lf);
            var result = EditorFileService.Decode(bytes);
            Assert.True(result.Success, $"{encoding}: {result.Error}");
            Assert.Equal(encoding, result.Content!.Encoding);
            Assert.Equal(body, result.Content.Text);
            Assert.Equal(bytes, EditorFileService.Serialize(result.Content.Text, result.Content.Encoding, result.Content.LineEnding));
        }
    }

    [Fact]
    public void DecodeHandlesInvalidUtf8AsLosslessLatin1()
    {
        var bytes = new byte[] { (byte)'c', (byte)'a', (byte)'f', (byte)'e', (byte)' ', 0xE9, 0xFF };
        var result = EditorFileService.Decode(bytes);
        Assert.True(result.Success);
        Assert.Equal(EditorTextEncoding.Latin1, result.Content!.Encoding);
        Assert.Equal("cafe \u00E9\u00FF", result.Content.Text);
        Assert.Equal(bytes, EditorFileService.Serialize(result.Content.Text, result.Content.Encoding, EditorLineEnding.Lf));
    }

    [Fact]
    public void LineEndingsAreDetectedNormalizedAndRestored()
    {
        var crlf = EditorFileService.Decode(Encoding.UTF8.GetBytes("a\r\nb\r\n"));
        Assert.Equal("a\nb\n", crlf.Content!.Text);
        Assert.Equal(EditorLineEnding.CrLf, crlf.Content.LineEnding);
        Assert.False(crlf.Content.MixedLineEndings);
        Assert.Equal("a\r\nb\r\n", EditorFileService.ApplyLineEndings(crlf.Content.Text, crlf.Content.LineEnding));

        var lf = EditorFileService.Decode(Encoding.UTF8.GetBytes("a\nb\n"));
        Assert.Equal("a\nb\n", lf.Content!.Text);
        Assert.Equal(EditorLineEnding.Lf, lf.Content.LineEnding);
        Assert.Equal("a\nb\n", Encoding.UTF8.GetString(EditorFileService.Serialize(lf.Content.Text, lf.Content.Encoding, lf.Content.LineEnding)));

        var cr = EditorFileService.Decode(Encoding.UTF8.GetBytes("a\rb\r"));
        Assert.Equal(EditorLineEnding.Cr, cr.Content!.LineEnding);
        Assert.Equal("a\nb\n", cr.Content.Text);

        var mixed = EditorFileService.Decode(Encoding.UTF8.GetBytes("a\r\nb\r\nc\nd"));
        Assert.True(mixed.Content!.MixedLineEndings);
        Assert.Equal(EditorLineEnding.CrLf, mixed.Content.LineEnding);
        Assert.Equal("a\nb\nc\nd", mixed.Content.Text);

        var single = EditorFileService.Decode(Encoding.UTF8.GetBytes("no line break"));
        Assert.Equal(EditorLineEnding.CrLf, single.Content!.LineEnding);
        Assert.False(single.Content.MixedLineEndings);
    }

    // ---------------------------------------------------------------- safety guards

    [Fact]
    public void DecodeRefusesBinaryData()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
        var result = EditorFileService.Decode(png);
        Assert.False(result.Success);
        Assert.Null(result.Content);
        Assert.Equal(EditorFileProblem.Binary, result.Problem);
        Assert.Contains("binary", result.Error, StringComparison.OrdinalIgnoreCase);

        var controls = EditorFileService.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        Assert.Equal(EditorFileProblem.Binary, controls.Problem);
        Assert.False(EditorFileService.LooksBinary(Encoding.UTF8.GetBytes("key=value\t# comment\r\n")));
    }

    [Fact]
    public void DecodeRejectsUtf32AndOversizedContentButAcceptsUtf16Bom()
    {
        var utf32 = new byte[] { 0xFF, 0xFE, 0x00, 0x00, (byte)'A', 0x00, 0x00, 0x00 };
        Assert.Equal(EditorFileProblem.UnsupportedEncoding, EditorFileService.Decode(utf32).Problem);

        var utf16 = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("hello")).ToArray();
        Assert.False(EditorFileService.LooksBinary(utf16.AsSpan(0, 8)));
        var decoded = EditorFileService.Decode(utf16);
        Assert.True(decoded.Success);
        Assert.Equal("hello", decoded.Content!.Text);
        Assert.Equal(EditorTextEncoding.Utf16Le, decoded.Content.Encoding);

        var big = UTF8("0123456789");
        var tooLarge = EditorFileService.Decode(big, maxBytes: 5);
        Assert.False(tooLarge.Success);
        Assert.Equal(EditorFileProblem.TooLarge, tooLarge.Problem);
        Assert.Contains("up to", tooLarge.Error);
        Assert.True(EditorFileService.Decode(big, maxBytes: big.Length).Success);
    }

    [Fact]
    public void LoadRefusesBinaryTooLargeAndMissingFilesWithoutChangingThem()
    {
        using var dir = new TempDir("editor");
        var binary = dir.Combine("picture.png");
        var binaryBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02, 0x03 };
        File.WriteAllBytes(binary, binaryBytes);
        var loadedBinary = EditorFileService.Load(binary);
        Assert.Equal(EditorFileProblem.Binary, loadedBinary.Problem);
        Assert.Equal(binaryBytes, File.ReadAllBytes(binary));

        var big = dir.Combine("huge.log");
        File.WriteAllText(big, new string('x', 200));
        var loadedBig = EditorFileService.Load(big, maxBytes: 100);
        Assert.Equal(EditorFileProblem.TooLarge, loadedBig.Problem);
        Assert.Equal(200, File.ReadAllText(big).Length);

        Assert.Equal(EditorFileProblem.NotFound, EditorFileService.Load(dir.Combine("missing.txt")).Problem);
        Assert.Equal(EditorFileProblem.AccessDenied, EditorFileService.Load(dir.Path).Problem);
    }

    // ---------------------------------------------------------------- saving

    [Fact]
    public void SaveAtomicReplacesContentAndLeavesNoTemporaryFiles()
    {
        using var dir = new TempDir("editor");
        var path = dir.Combine("notes.txt");
        File.WriteAllText(path, "old");
        var content = EditorFileService.Decode(Encoding.UTF8.GetBytes("first\r\nsecond\r\n"));
        var bytes = EditorFileService.Serialize(content.Content!.Text, content.Content.Encoding, content.Content.LineEnding);
        EditorFileService.SaveAtomic(path, bytes);
        Assert.Equal("first\r\nsecond\r\n", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(dir.Path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.sessionctrl-tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(dir.Path, ".*", SearchOption.TopDirectoryOnly));

        // Saving to a new file in an existing folder creates it.
        var created = dir.Combine("created.txt");
        EditorFileService.SaveAtomic(created, Encoding.UTF8.GetBytes("new"));
        Assert.Equal("new", File.ReadAllText(created));
    }

    [Fact]
    public void SaveAtomicReportsReadOnlyAndMissingFoldersWithoutTouchingTheOriginal()
    {
        using var dir = new TempDir("editor");
        var readOnly = dir.Combine("locked.txt");
        File.WriteAllText(readOnly, "protected");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var ex = Assert.Throws<EditorFileException>(() => EditorFileService.SaveAtomic(readOnly, Encoding.UTF8.GetBytes("changed")));
        Assert.Equal(EditorFileProblem.ReadOnly, ex.Problem);
        Assert.Contains("read-only", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("protected", File.ReadAllText(readOnly));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.sessionctrl-tmp", SearchOption.AllDirectories));

        var missing = Path.Combine(dir.Path, "no-such-folder", "file.txt");
        var missingEx = Assert.Throws<EditorFileException>(() => EditorFileService.SaveAtomic(missing, Encoding.UTF8.GetBytes("x")));
        Assert.Equal(EditorFileProblem.NotFound, missingEx.Problem);
        Assert.Contains("folder", missingEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocalRoundTripWithHebrewFileNameMixedContentAndFormatting()
    {
        using var dir = new TempDir("editor");
        var path = dir.Combine("הגדרות-שרת.conf");
        var original = "# כותרת\r\nname=שלום עולם\r\nport=2222\r\n";
        File.WriteAllBytes(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble().Concat(Encoding.UTF8.GetBytes(original)).ToArray());

        var loaded = EditorFileService.Load(path);
        Assert.True(loaded.Success, loaded.Error);
        var content = loaded.Content!;
        Assert.Equal(EditorTextEncoding.Utf8Bom, content.Encoding);
        Assert.Equal(EditorLineEnding.CrLf, content.LineEnding);
        Assert.Equal("# כותרת\nname=שלום עולם\nport=2222\n", content.Text);

        var edited = content.Text.Replace("2222", "443");
        var bytes = EditorFileService.Serialize(edited, content.Encoding, content.LineEnding);
        EditorFileService.SaveAtomic(path, bytes);

        var reloaded = EditorFileService.Load(path);
        Assert.True(reloaded.Success);
        Assert.Equal("# כותרת\r\nname=שלום עולם\r\nport=443\r\n", File.ReadAllText(path, Encoding.UTF8));
        Assert.Equal(EditorTextEncoding.Utf8Bom, reloaded.Content!.Encoding);
        Assert.Equal(EditorLineEnding.CrLf, reloaded.Content.LineEnding);

        // The Hebrew file name survives a directory scan and the stamp API.
        Assert.Contains("שלום", reloaded.Content.Text);
        Assert.NotNull(EditorFileService.TryStamp(path));
    }

    [Fact]
    public void ChangedSinceDetectsExternalEditsAndMissingFiles()
    {
        using var dir = new TempDir("editor");
        var path = dir.Combine("config.ini");
        File.WriteAllText(path, "a=1\n");
        var loaded = EditorFileService.Load(path);
        var baseline = new EditorFileStamp(DateTime.UtcNow, loaded.Content!.ByteSize, loaded.Content.Sha256);
        Assert.False(EditorFileService.ChangedSince(path, baseline));
        Assert.False(EditorFileService.ChangedSince(path, loaded.Content));

        File.WriteAllText(path, "a=2\n");
        Assert.True(EditorFileService.ChangedSince(path, baseline));

        var afterEdit = EditorFileService.Load(path);
        Assert.False(EditorFileService.ChangedSince(path, afterEdit.Content!));
        File.Delete(path);
        Assert.True(EditorFileService.ChangedSince(path, afterEdit.Content!));
    }

    // ---------------------------------------------------------------- Hebrew / RTL helpers

    [Fact]
    public void RtlHelpersDetectDirectionByFirstStrongCharacter()
    {
        Assert.Equal(TextDirection.Rtl, RtlText.DetectBaseDirection("שלום עולם"));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection("hello world"));
        Assert.Equal(TextDirection.Rtl, RtlText.DetectBaseDirection("  שלום hello"));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection("  hello שלום"));
        Assert.Equal(TextDirection.Rtl, RtlText.DetectBaseDirection("123 : שלום"));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection("123 : hello"));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection("  123 !!!  "));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection(""));
        Assert.Equal(TextDirection.Ltr, RtlText.DetectBaseDirection((string?)null));
        Assert.Equal(TextDirection.Rtl, RtlText.DetectBaseDirection("\u200Fhello"));
        Assert.Equal(TextDirection.Rtl, RtlText.DetectBaseDirection("مرحبا"));
    }

    [Fact]
    public void RtlHelpersComputeLineDirectionsForMixedDocuments()
    {
        var mixed = "const label = \"שלום\";\r\nשלום hello\r\n\r\nplain english\r\n# הערה\r\n";
        var directions = RtlText.DetectLineDirections(mixed);
        Assert.Equal(new[] { TextDirection.Ltr, TextDirection.Rtl, TextDirection.Ltr, TextDirection.Ltr, TextDirection.Rtl, TextDirection.Ltr }, directions);
        Assert.True(RtlText.ContainsRtl(mixed));
        Assert.False(RtlText.ContainsRtl("only ascii 123"));
        Assert.Equal(new[] { TextDirection.Ltr }, RtlText.DetectLineDirections(""));
        Assert.Equal("RTL", RtlText.Label(TextDirection.Rtl));
        Assert.Equal("LTR", RtlText.Label(TextDirection.Ltr));
    }

    private static byte[] UTF8(string text) => Encoding.UTF8.GetBytes(text);
}
