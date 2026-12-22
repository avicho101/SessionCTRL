namespace SessionCTRL.App.Services;

/// <summary>Product facts shown in the interface (version from the assembly, set in Directory.Build.props).</summary>
public static class AppInfo
{
    public const string Author = "Avraham Chocron";

    /// <summary>"0.89", or "0.89.1" when a patch number is set.</summary>
    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version ?? new System.Version(0, 0);
            return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
        }
    }

    public static string Credit => $"Version {Version} · Created by {Author}";
}
