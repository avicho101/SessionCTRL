namespace RemoteHub.Infrastructure.Storage;

/// <summary>Locations of application data. The data folder can be relocated (Settings → Advanced).</summary>
public sealed class AppPaths
{
    public AppPaths(string? dataRoot = null)
    {
        DefaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteHub");
        IsPortable = dataRoot != null;
        DataRoot = dataRoot ?? ResolveDataRoot(DefaultRoot);
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(LogsFolder);
        Directory.CreateDirectory(SessionLogsFolder);
        Directory.CreateDirectory(BackupsFolder);
    }

    public string DefaultRoot { get; }
    public string DataRoot { get; }
    public string DatabasePath => Path.Combine(DataRoot, "remotehub.db");
    public string LogsFolder => Path.Combine(DataRoot, "logs");
    public string SessionLogsFolder => Path.Combine(DataRoot, "session-logs");
    public string BackupsFolder => Path.Combine(DataRoot, "backups");
    /// <summary>True when started with an explicit data folder (--data-dir): nothing is written outside it.</summary>
    public bool IsPortable { get; }
    /// <summary>WebView2 profile: a cache, so it stays local even when the data folder is relocated (but not in portable mode).</summary>
    public string WebViewFolder => Path.Combine(IsPortable ? DataRoot : DefaultRoot, "webview");
    public string PointerFile => Path.Combine(DefaultRoot, "datafolder.txt");

    private static string ResolveDataRoot(string defaultRoot)
    {
        try
        {
            var pointer = Path.Combine(defaultRoot, "datafolder.txt");
            if (File.Exists(pointer))
            {
                var custom = File.ReadAllText(pointer).Trim();
                if (custom.Length > 0 && Path.IsPathFullyQualified(custom))
                {
                    Directory.CreateDirectory(custom);
                    return custom;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return defaultRoot;
    }

    /// <summary>Points future launches at a different data folder. The database is copied when the target has none.</summary>
    public void Relocate(string newRoot)
    {
        if (!Path.IsPathFullyQualified(newRoot)) throw new ArgumentException("Choose a full folder path.");
        Directory.CreateDirectory(newRoot);
        var target = Path.Combine(newRoot, "remotehub.db");
        if (!File.Exists(target) && File.Exists(DatabasePath))
            File.Copy(DatabasePath, target);
        Directory.CreateDirectory(DefaultRoot);
        if (string.Equals(Path.GetFullPath(newRoot).TrimEnd('\\'), Path.GetFullPath(DefaultRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            File.Delete(PointerFile);
        else
            File.WriteAllText(PointerFile, newRoot);
    }
}
