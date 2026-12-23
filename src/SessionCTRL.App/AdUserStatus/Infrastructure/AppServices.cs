using System.IO;
using System.Text.Json;
using ADUserStatus.Core;
using ADUserStatus.Core.Models;
using ADUserStatus.Core.Services;

namespace ADUserStatus.Infrastructure;

public sealed class AppSettings
{
    public string? Server { get; set; }
    public string? UserName { get; set; }
    public int EventLookBackDays { get; set; } = 7;
    public ScanScope DefaultScope { get; set; } = ScanScope.ServersInDomain;
    public string CustomComputers { get; set; } = "";
    public int ScanParallelism { get; set; } = 32;
    public bool IncludeFileShareSessions { get; set; } = true;
    public bool IncludeLockoutSources { get; set; } = true;
    public int StaleComputerDays { get; set; } = 45;
    /// <summary>"en" or "he"; null = follow the Windows display language.</summary>
    public string? Language { get; set; }

    // Users with issues
    public bool IssuesLocked { get; set; } = true;
    public bool IssuesExpired { get; set; } = true;
    public bool IssuesDisabled { get; set; } = true;
    public bool IssuesIdle { get; set; } = true;
    public int IssuesIdleHours { get; set; } = 8;
    public int IssuesDisabledWithinDays { get; set; }
    public bool IssuesHideSystemAccounts { get; set; } = true;
    public ScanScope IssuesSessionScope { get; set; } = ScanScope.ServersInDomain;

    private static string FilePath => AppPaths.File("settings.json");

    public static AppSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Live service implementations for the integrated AD-UserStatus feature (directory + remote sessions + audit log).</summary>
public sealed class AppServices
{
    public AppSettings Settings { get; }
    public AuditLog Audit { get; }
    public IDirectoryService Directory { get; private set; } = null!;
    public ISessionService Sessions { get; private set; } = null!;

    /// <summary>Alternate-credential password; kept in memory only, never saved.</summary>
    public string? Password { get; set; }

    public event Action? Reconnected;

    public AppServices()
    {
        Settings = AppSettings.Load();
        Audit = new AuditLog();
        Rebuild();
    }

    public void Rebuild()
    {
        Directory = new ActiveDirectoryService(new AdConnectionOptions
        {
            Server = string.IsNullOrWhiteSpace(Settings.Server) ? null : Settings.Server,
            UserName = string.IsNullOrWhiteSpace(Settings.UserName) ? null : Settings.UserName,
            Password = Password,
            StaleComputerAge = TimeSpan.FromDays(Math.Max(1, Settings.StaleComputerDays)),
        });
        Sessions = new RemoteSessionService
        {
            MaxParallelism = Math.Clamp(Settings.ScanParallelism, 1, 128),
            IncludeFileShareSessions = Settings.IncludeFileShareSessions,
        };
        Reconnected?.Invoke();
    }
}
