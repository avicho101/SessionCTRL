namespace SessionCTRL.Core.Editor;

/// <summary>One syntax highlighting language offered by the built-in text editor.</summary>
public sealed record EditorLanguageInfo(string Id, string Label);

/// <summary>
/// Automatic language detection for the built-in text editor: file extension, well-known file names and
/// <c>#!</c> shebangs. The ids match the languages bundled into the local CodeMirror page.
/// </summary>
public static class EditorLanguages
{
    public const string PlainText = "plaintext";

    private sealed record Definition(string Id, string Label, string[] Extensions, string[] Names, string[] ShebangWords);

    private static readonly Definition[] Definitions =
    {
        new("csharp", "C#", new[] { ".cs", ".csx" }, Array.Empty<string>(), new[] { "csharp" }),
        new("json", "JSON", new[] { ".json", ".jsonc", ".json5", ".webmanifest" }, Array.Empty<string>(), Array.Empty<string>()),
        new("xml", "XML", new[] { ".xml", ".xaml", ".xsd", ".xsl", ".xslt", ".svg", ".csproj", ".vbproj", ".fsproj", ".props", ".targets", ".resx", ".plist", ".wxs", ".nuspec", ".xshd" }, Array.Empty<string>(), Array.Empty<string>()),
        new("yaml", "YAML", new[] { ".yml", ".yaml" }, Array.Empty<string>(), Array.Empty<string>()),
        new("ini", "INI / Config / Properties", new[] { ".ini", ".cfg", ".conf", ".config", ".properties", ".env", ".editorconfig", ".gitconfig", ".htaccess", ".npmrc", ".inf", ".service", ".timer", ".socket", ".mount" },
            new[] { "ssh_config", "sshd_config", "authorized_keys", "known_hosts", "hosts", "fstab", "crontab", "sudoers", "gitconfig", ".gitconfig", ".npmrc", ".editorconfig", ".env" }, Array.Empty<string>()),
        new("toml", "TOML", new[] { ".toml" }, new[] { "cargo.lock" }, Array.Empty<string>()),
        new("powershell", "PowerShell", new[] { ".ps1", ".psm1", ".psd1", ".ps1xml" }, Array.Empty<string>(), new[] { "pwsh", "powershell" }),
        new("shell", "Shell / Bash", new[] { ".sh", ".bash", ".zsh", ".ksh", ".dash", ".ash", ".profile", ".bashrc", ".bash_profile", ".bash_login", ".bash_logout", ".zshrc", ".zprofile", ".zshenv" },
            new[] { ".bashrc", ".bash_profile", ".bash_login", ".bash_logout", ".zshrc", ".zprofile", ".profile", "bashrc", "zshrc", "profile" }, new[] { "bash", "sh", "zsh", "dash", "ksh", "ash", "busybox" }),
        new("python", "Python", new[] { ".py", ".pyw", ".pyi" }, Array.Empty<string>(), new[] { "python", "python3", "pypy" }),
        new("javascript", "JavaScript", new[] { ".js", ".mjs", ".cjs", ".jsx" }, Array.Empty<string>(), new[] { "node", "deno", "bun" }),
        new("typescript", "TypeScript", new[] { ".ts", ".mts", ".cts", ".tsx" }, Array.Empty<string>(), new[] { "ts-node", "tsx" }),
        new("html", "HTML", new[] { ".html", ".htm", ".xhtml", ".shtml" }, Array.Empty<string>(), Array.Empty<string>()),
        new("css", "CSS", new[] { ".css", ".scss", ".less" }, Array.Empty<string>(), Array.Empty<string>()),
        new("markdown", "Markdown", new[] { ".md", ".markdown", ".mdown", ".mkd" }, Array.Empty<string>(), Array.Empty<string>()),
        new("sql", "SQL", new[] { ".sql", ".ddl", ".dml" }, Array.Empty<string>(), Array.Empty<string>()),
        new("cpp", "C / C++", new[] { ".c", ".h", ".cc", ".cpp", ".cxx", ".hh", ".hpp", ".hxx", ".ino" }, Array.Empty<string>(), Array.Empty<string>()),
        new("java", "Java", new[] { ".java" }, Array.Empty<string>(), Array.Empty<string>()),
        new("php", "PHP", new[] { ".php", ".phtml", ".php3", ".php4", ".php5" }, Array.Empty<string>(), new[] { "php" }),
        new("rust", "Rust", new[] { ".rs" }, Array.Empty<string>(), Array.Empty<string>()),
        new("go", "Go", new[] { ".go" }, Array.Empty<string>(), Array.Empty<string>()),
        new("ruby", "Ruby", new[] { ".rb", ".rake", ".gemspec" }, new[] { "gemfile", "rakefile", "vagrantfile", "podfile" }, new[] { "ruby" }),
        new("lua", "Lua", new[] { ".lua" }, Array.Empty<string>(), new[] { "lua" }),
        new("perl", "Perl", new[] { ".pl", ".pm" }, Array.Empty<string>(), new[] { "perl" }),
        new("swift", "Swift", new[] { ".swift" }, Array.Empty<string>(), Array.Empty<string>()),
        new("dockerfile", "Dockerfile", new[] { ".dockerfile" }, new[] { "dockerfile", "containerfile" }, Array.Empty<string>()),
    };

    /// <summary>Every language that can be selected manually, Plain text first.</summary>
    public static IReadOnlyList<EditorLanguageInfo> All { get; } =
        new[] { new EditorLanguageInfo(PlainText, "Plain text") }
            .Concat(Definitions.Select(d => new EditorLanguageInfo(d.Id, d.Label)))
            .ToArray();

    public static bool IsKnown(string? id) => All.Any(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string LabelFor(string? id) =>
        All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase))?.Label ?? "Plain text";

    /// <summary>Returns the language id for a file name and optional starting content (used for shebangs and XML-like .config files).</summary>
    public static string Detect(string? fileName, string? contentStart = null)
    {
        var name = Path.GetFileName(fileName ?? "").Trim();
        var lowerName = name.ToLowerInvariant();
        var ext = Path.GetExtension(lowerName);

        // Content-aware cases: .config/.conf files can be XML (web.config, app.config) or plain key/value text.
        if ((ext == ".config" || ext == ".conf") && LooksLikeXml(contentStart)) return "xml";

        // Well-known file names win over extensions (Dockerfile, Gemfile, .bashrc, ssh_config ...).
        foreach (var def in Definitions)
        {
            if (lowerName.Length > 0 && def.Names.Any(n => string.Equals(n, lowerName, StringComparison.Ordinal))) return def.Id;
        }

        if (ext.Length > 0)
        {
            foreach (var def in Definitions)
                if (def.Extensions.Any(e => string.Equals(e, ext, StringComparison.Ordinal))) return def.Id;
        }

        // Shebang line, e.g. #!/usr/bin/env python3 or #!/bin/bash.
        var shebangWord = ReadShebangCommand(contentStart);
        if (shebangWord != null)
        {
            foreach (var def in Definitions)
                if (def.ShebangWords.Any(w => MatchesInterpreter(shebangWord, w))) return def.Id;
        }

        return PlainText;
    }

    private static bool LooksLikeXml(string? contentStart)
    {
        var trimmed = (contentStart ?? "").TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith('<');
    }

    /// <summary>Extracts the interpreter name from a leading shebang line (following env), or null.</summary>
    private static string? ReadShebangCommand(string? contentStart)
    {
        if (string.IsNullOrEmpty(contentStart)) return null;
        var text = contentStart;
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        if (!text.StartsWith("#!", StringComparison.Ordinal)) return null;
        var end = text.IndexOfAny(new[] { '\r', '\n' });
        var line = (end >= 0 ? text[2..end] : text[2..]).Trim();
        if (line.Length == 0) return null;
        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var exe = Path.GetFileName(parts[0]).ToLowerInvariant();
        // #!/usr/bin/env [-S] python3
        if (exe == "env")
        {
            var i = 1;
            while (i < parts.Length && parts[i].StartsWith('-')) i++;
            if (i >= parts.Length) return null;
            exe = Path.GetFileName(parts[i]).ToLowerInvariant();
        }
        return exe;
    }

    private static bool MatchesInterpreter(string exe, string word)
    {
        if (string.Equals(exe, word, StringComparison.Ordinal)) return true;
        // python3.12 -> python, python3 matches the "python" entry too
        return exe.StartsWith(word, StringComparison.Ordinal) && exe.Length > word.Length && (char.IsDigit(exe[word.Length]) || exe[word.Length] == '.' || exe[word.Length] == '-');
    }
}
