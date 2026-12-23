namespace ADUserStatus.Core;

/// <summary>
/// Per-user data folder for the integrated AD-UserStatus feature. SessionCTRL configures this to
/// &lt;data folder&gt;\ad-userstatus (so portable and --data-dir runs stay isolated); the standalone
/// %LOCALAPPDATA%\AD-UserStatus folder is used only when nothing configured it (for example unit tests).
/// </summary>
public static class AppPaths
{
    public const string ProductName = "AD-UserStatus";
    private static readonly object Sync = new();
    private static string? _override;

    /// <summary>Points settings.json and audit.log at &lt;sessionCtrlDataRoot&gt;\ad-userstatus.</summary>
    public static void Configure(string? sessionCtrlDataRoot)
    {
        lock (Sync)
        {
            _override = string.IsNullOrWhiteSpace(sessionCtrlDataRoot)
                ? null
                : Path.Combine(sessionCtrlDataRoot, "ad-userstatus");
            if (_override != null) Directory.CreateDirectory(_override);
        }
    }

    public static string DataFolder
    {
        get
        {
            string folder;
            lock (Sync)
            {
                folder = _override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);
            }
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public static string File(string name) => Path.Combine(DataFolder, name);
}
