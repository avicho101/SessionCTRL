namespace SessionCTRL.Core.Browser;

/// <summary>
/// Safe file naming for downloads from the built-in browser. Downloads go next to WebView2's suggested file
/// (normally the user's Downloads folder); an existing file is never overwritten - the new copy is renamed.
/// </summary>
public static class BrowserDownloads
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string DefaultDownloadsFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? Path.GetTempPath() : Path.Combine(profile, "Downloads");
    }

    public static string SanitizeFileName(string? name)
    {
        var raw = (name ?? "").Trim();
        string leaf;
        try { leaf = Path.GetFileName(raw); } catch (ArgumentException) { leaf = raw; }
        if (string.IsNullOrWhiteSpace(leaf)) leaf = "download";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(leaf.Select(c => c < 32 || invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (clean.Length == 0 || clean == "." || clean == "..") clean = "download";
        var stem = Path.GetFileNameWithoutExtension(clean);
        if (ReservedNames.Contains(stem)) clean = "_" + clean;
        if (clean.Length > 200)
        {
            var ext = Path.GetExtension(clean);
            if (ext.Length > 20) ext = "";
            clean = clean[..Math.Min(clean.Length - ext.Length, 200 - ext.Length)] + ext;
        }
        return clean;
    }

    /// <summary>
    /// Returns a full path that does not exist yet. An absolute suggestion keeps its folder; a bare file name
    /// goes to the user's Downloads folder. Conflicts become "name (1).ext", "name (2).ext" and so on.
    /// </summary>
    public static string ChooseUniqueFilePath(string? suggestedPath)
    {
        string folder;
        string fileName;
        if (!string.IsNullOrWhiteSpace(suggestedPath) && Path.IsPathRooted(suggestedPath))
        {
            var full = Path.GetFullPath(suggestedPath);
            folder = Path.GetDirectoryName(full) is { Length: > 0 } dir ? dir : DefaultDownloadsFolder();
            fileName = SanitizeFileName(Path.GetFileName(full));
        }
        else
        {
            folder = DefaultDownloadsFolder();
            fileName = SanitizeFileName(suggestedPath);
        }
        Directory.CreateDirectory(folder);
        var first = Path.Combine(folder, fileName);
        if (!File.Exists(first)) return first;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(folder, $"{stem} ({Guid.NewGuid():N}){ext}");
    }
}
