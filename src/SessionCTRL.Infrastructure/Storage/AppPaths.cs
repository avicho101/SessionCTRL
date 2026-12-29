namespace SessionCTRL.Infrastructure.Storage;

/// <summary>Locations of application data. The data folder can be relocated (Settings › Advanced).</summary>
public sealed class AppPaths
{
    /// <summary>Folder name used by releases up to 0.90.0; migrated automatically on first start of SessionCTRL.</summary>
    internal const string LegacyFolderName = "RemoteHub";
    /// <summary>Database file name used by releases up to 0.90.0.</summary>
    internal const string LegacyDbFileName = "remotehub.db";
    public const string DbFileName = "sessionctrl.db";

    public AppPaths(string? dataRoot = null)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        LegacyRoot = Path.Combine(local, LegacyFolderName);
        DefaultRoot = Path.Combine(local, "SessionCTRL");
        IsPortable = dataRoot != null;
        if (dataRoot == null)
        {
            try { MigrateLegacyData(LegacyRoot, DefaultRoot); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* keep starting with whatever is available */ }
        }
        DataRoot = dataRoot ?? ResolveDataRoot(DefaultRoot);
        if (dataRoot == null)
        {
            try { MigrateDatabaseFile(DataRoot, deleteOld: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(LogsFolder);
        Directory.CreateDirectory(SessionLogsFolder);
        Directory.CreateDirectory(BackupsFolder);
    }

    public string DefaultRoot { get; }
    /// <summary>The old RemoteHub data folder (%LOCALAPPDATA%\RemoteHub); never written to, only read for migration.</summary>
    public string LegacyRoot { get; }
    public string DataRoot { get; }
    public string DatabasePath => Path.Combine(DataRoot, DbFileName);
    public string LogsFolder => Path.Combine(DataRoot, "logs");
    public string SessionLogsFolder => Path.Combine(DataRoot, "session-logs");
    public string BackupsFolder => Path.Combine(DataRoot, "backups");
    /// <summary>True when started with an explicit data folder (--data-dir): nothing is written outside it.</summary>
    public bool IsPortable { get; }
    /// <summary>WebView2 profile: a cache, so it stays local even when the data folder is relocated (but not in portable mode).</summary>
    public string WebViewFolder => Path.Combine(IsPortable ? DataRoot : DefaultRoot, "webview");
    /// <summary>Separate WebView2 profile for the built-in browser so web cookies and storage stay apart from the app's terminal/preview profile.</summary>
    public string BrowserWebViewFolder => Path.Combine(IsPortable ? DataRoot : DefaultRoot, "webview-browser");
    /// <summary>Separate WebView2 profile for the in-app text editor (local CodeMirror page only; no shared browser data).</summary>
    public string EditorWebViewFolder => Path.Combine(IsPortable ? DataRoot : DefaultRoot, "webview-editor");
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

    /// <summary>
    /// First-run migration from the former product name: copies the old %LOCALAPPDATA%\RemoteHub folder
    /// (sessions, credentials, settings, logs — everything except the WebView2 cache) into %LOCALAPPDATA%\SessionCTRL
    /// and renames the database file to sessionctrl.db. The old folder is left in place as a backup.
    /// </summary>
    internal static bool MigrateLegacyData(string legacyRoot, string defaultRoot)
    {
        try
        {
            if (!Directory.Exists(legacyRoot)) return false;
            var newDb = Path.Combine(defaultRoot, DbFileName);
            var pointer = Path.Combine(defaultRoot, "datafolder.txt");
            var legacyDb = Path.Combine(legacyRoot, LegacyDbFileName);
            var legacyPointer = Path.Combine(legacyRoot, "datafolder.txt");
            // Only migrate when the new location has no data yet.
            if (File.Exists(newDb) || File.Exists(pointer)) return false;
            if (!File.Exists(legacyDb) && !File.Exists(legacyPointer) && !Directory.Exists(Path.Combine(legacyRoot, "backups"))) return false;

            Directory.CreateDirectory(defaultRoot);
            CopyFolder(legacyRoot, defaultRoot, skipFolders: new[] { "webview" });
            MigrateDatabaseFile(defaultRoot, deleteOld: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static void CopyFolder(string source, string target, string[] skipFolders)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (skipFolders.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) continue;
            CopyFolder(dir, Path.Combine(target, name), Array.Empty<string>());
        }
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var dest = Path.Combine(target, Path.GetFileName(file));
            if (File.Exists(dest)) continue;
            File.Copy(file, dest, overwrite: false);
        }
    }

    /// <summary>Renames remotehub.db (and its -wal/-shm sidecars) to sessionctrl.db in a data folder.</summary>
    internal static bool MigrateDatabaseFile(string folder, bool deleteOld)
    {
        var newDb = Path.Combine(folder, DbFileName);
        var oldDb = Path.Combine(folder, LegacyDbFileName);
        if (!File.Exists(oldDb)) return false;
        if (!File.Exists(newDb))
        {
            if (deleteOld) File.Move(oldDb, newDb);
            else File.Copy(oldDb, newDb);
        }
        var copied = !File.Exists(oldDb);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var oldSide = oldDb + suffix;
            var newSide = newDb + suffix;
            if (!File.Exists(oldSide)) continue;
            if (!File.Exists(newSide))
            {
                if (deleteOld) File.Move(oldSide, newSide); else File.Copy(oldSide, newSide);
            }
            else if (deleteOld)
            {
                try { File.Delete(oldSide); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        if (deleteOld && File.Exists(oldDb) && File.Exists(newDb))
        {
            try { File.Delete(oldDb); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return true;
    }

    /// <summary>Points future launches at a different data folder. The database is copied when the target has none.</summary>
    public void Relocate(string newRoot)
    {
        if (!Path.IsPathFullyQualified(newRoot)) throw new ArgumentException("Choose a full folder path.");
        Directory.CreateDirectory(newRoot);
        var target = Path.Combine(newRoot, DbFileName);
        if (!File.Exists(target) && File.Exists(DatabasePath))
            File.Copy(DatabasePath, target);
        Directory.CreateDirectory(DefaultRoot);
        if (string.Equals(Path.GetFullPath(newRoot).TrimEnd('\\'), Path.GetFullPath(DefaultRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            File.Delete(PointerFile);
        else
            File.WriteAllText(PointerFile, newRoot);
    }
}
