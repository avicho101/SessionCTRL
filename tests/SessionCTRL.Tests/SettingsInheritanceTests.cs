using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.Tests;

public class SettingsInheritanceTests
{
    private readonly Dictionary<Guid, Folder> _folders = new();
    private readonly SettingsBag _global = SettingsBag.CreateBuiltInDefaults();

    private SettingsResolver Resolver() => new(() => _global, id => _folders.TryGetValue(id, out var f) ? f : null);

    private Folder AddFolder(string name, Folder? parent = null)
    {
        var f = new Folder { Name = name, ParentId = parent?.Id };
        _folders[f.Id] = f;
        return f;
    }

    [Fact]
    public void BuiltInDefaultsHaveEveryNonGuidValueSet()
    {
        var d = SettingsBag.CreateBuiltInDefaults();
        foreach (var p in SettingsBag.Properties.Where(p => p.PropertyType != typeof(Guid?)))
            Assert.True(p.GetValue(d) != null, $"{p.Name} has no built-in default");
        Assert.True(new SettingsBag().IsEmpty);
        Assert.False(d.IsEmpty);
    }

    [Fact]
    public void GlobalThenNestedFoldersThenSessionMostSpecificWins()
    {
        var root = AddFolder("Root");
        var mid = AddFolder("Mid", root);
        var leaf = AddFolder("Leaf", mid);
        _global.KeepAliveSeconds = 30;
        _global.TerminalType = "xterm-256color";
        _global.ConnectTimeoutSeconds = 15;
        root.Defaults.KeepAliveSeconds = 60;
        root.Defaults.TerminalType = "vt100";
        mid.Defaults.KeepAliveSeconds = 90;
        var session = new Session { Name = "s", Host = "h", FolderId = leaf.Id };
        session.Settings.ConnectTimeoutSeconds = 5;

        var r = Resolver().Resolve(session);
        Assert.Equal(90, r.KeepAliveSeconds);          // mid beats root and global
        Assert.Equal("vt100", r.TerminalType);         // root beats global
        Assert.Equal(5, r.ConnectTimeoutSeconds);      // session beats everything
        Assert.Equal(_global.TerminalFontFamily, r.TerminalFontFamily); // untouched: global

        session.Settings.KeepAliveSeconds = 120;
        Assert.Equal(120, Resolver().Resolve(session).KeepAliveSeconds);

        leaf.Defaults.TerminalType = "screen";
        Assert.Equal("screen", Resolver().Resolve(session).TerminalType);
    }

    [Fact]
    public void ResolveDetailedAttributesEachValueToItsSource()
    {
        var root = AddFolder("Root");
        var child = AddFolder("Child", root);
        root.Defaults.KeepAliveSeconds = 60;
        child.Defaults.TerminalType = "vt220";
        var own = new SettingsBag { ConnectTimeoutSeconds = 7 };

        var d = Resolver().ResolveDetailed(child.Id, own);
        Assert.Equal(SettingSourceKind.Folder, d["KeepAliveSeconds"].Source.Kind);
        Assert.Equal(root.Id, d["KeepAliveSeconds"].Source.Id);
        Assert.Equal("Root", d["KeepAliveSeconds"].Source.Name);
        Assert.Equal(60, d["KeepAliveSeconds"].Value);

        Assert.Equal(child.Id, d["TerminalType"].Source.Id);
        Assert.Equal("vt220", d["TerminalType"].Value);

        Assert.Equal(SettingSourceKind.Session, d["ConnectTimeoutSeconds"].Source.Kind);
        Assert.Equal(7, d["ConnectTimeoutSeconds"].Value);

        Assert.Equal(SettingSourceKind.Global, d["ScrollbackLines"].Source.Kind);
        Assert.Null(d["ScrollbackLines"].Source.Id);
        Assert.Equal("Global default", d["ScrollbackLines"].Source.ToString());
        Assert.Equal("This session", d["ConnectTimeoutSeconds"].Source.ToString());
        Assert.Contains("Root", d["KeepAliveSeconds"].Source.ToString());

        // Every attributed setting is reported.
        Assert.Equal(SettingsBag.Properties.Count, d.Count);
    }

    [Fact]
    public void ResolveInheritedIgnoresOwnValues()
    {
        var folder = AddFolder("F");
        folder.Defaults.KeepAliveSeconds = 45;
        var own = new SettingsBag { KeepAliveSeconds = 1 };
        Assert.Equal(1, Resolver().ResolveDetailed(folder.Id, own)["KeepAliveSeconds"].Value);
        var inherited = Resolver().ResolveInherited(folder.Id);
        Assert.Equal(45, inherited["KeepAliveSeconds"].Value);
        Assert.Equal(SettingSourceKind.Folder, inherited["KeepAliveSeconds"].Source.Kind);
    }

    [Fact]
    public void GuidEmptyMeansExplicitNone()
    {
        var credA = Guid.NewGuid();
        var folder = AddFolder("F");
        folder.Defaults.CredentialId = credA;
        folder.Defaults.JumpHostSessionId = Guid.NewGuid();
        var session = new Session { Name = "s", Host = "h", FolderId = folder.Id };

        Assert.Equal(credA, Resolver().Resolve(session).CredentialId);

        session.Settings.CredentialId = Guid.Empty;
        session.Settings.JumpHostSessionId = Guid.Empty;
        var r = Resolver().Resolve(session);
        Assert.Null(r.CredentialId);
        Assert.Null(r.JumpHostSessionId);

        // Detailed view keeps the explicit marker so the UI can show "none (this session)".
        var d = Resolver().ResolveDetailed(folder.Id, session.Settings);
        Assert.Equal(Guid.Empty, d["CredentialId"].Value);
        Assert.Equal(SettingSourceKind.Session, d["CredentialId"].Source.Kind);
    }

    [Fact]
    public void FolderGuidEmptyOverridesGlobalCredential()
    {
        _global.CredentialId = Guid.NewGuid();
        var folder = AddFolder("F");
        folder.Defaults.CredentialId = Guid.Empty;
        Assert.Null(Resolver().Resolve(folder.Id, null).CredentialId);
        Assert.Equal(_global.CredentialId, Resolver().Resolve(null, null).CredentialId);
    }

    [Fact]
    public void FolderCycleIsBrokenSafely()
    {
        var a = AddFolder("A");
        var b = AddFolder("B", a);
        a.ParentId = b.Id; // corrupt data: A -> B -> A
        a.Defaults.KeepAliveSeconds = 11;
        b.Defaults.TerminalType = "cyc";

        var chain = Resolver().GetFolderChain(a.Id);
        Assert.Equal(2, chain.Count);
        Assert.Equal(a.Id, chain[^1].Id);

        var r = Resolver().Resolve(a.Id, null);
        Assert.Equal(11, r.KeepAliveSeconds);
        Assert.Equal("cyc", r.TerminalType);

        var self = AddFolder("Self");
        self.ParentId = self.Id;
        Assert.Single(Resolver().GetFolderChain(self.Id));
    }

    [Fact]
    public void MissingFolderFallsBackToGlobal()
    {
        var chain = Resolver().GetFolderChain(Guid.NewGuid());
        Assert.Empty(chain);
        Assert.Equal(_global.KeepAliveSeconds, Resolver().Resolve(Guid.NewGuid(), null).KeepAliveSeconds);
        Assert.Empty(Resolver().GetFolderChain(null));
    }

    [Fact]
    public void FolderChainIsRootFirst()
    {
        var root = AddFolder("Root");
        var mid = AddFolder("Mid", root);
        var leaf = AddFolder("Leaf", mid);
        Assert.Equal(new[] { "Root", "Mid", "Leaf" }, Resolver().GetFolderChain(leaf.Id).Select(f => f.Name));
    }
}

public class AppSettingsNormalizeTests
{
    [Fact]
    public void ClampsIntegerRanges()
    {
        var s = new AppSettings
        {
            TransferConcurrency = 100,
            TransferRetries = -3,
            RecentCount = 51,
            BandwidthLimitKBps = -1,
            TransferHistoryDays = 0,
            LockAfterIdleMinutes = 5000,
            SessionLogMaxMb = 0,
        }.Normalize();
        Assert.Equal(8, s.TransferConcurrency);
        Assert.Equal(0, s.TransferRetries);
        Assert.Equal(50, s.RecentCount);
        Assert.Equal(0, s.BandwidthLimitKBps);
        Assert.Equal(1, s.TransferHistoryDays);
        Assert.Equal(1440, s.LockAfterIdleMinutes);
        Assert.Equal(1, s.SessionLogMaxMb);

        var low = new AppSettings { TransferConcurrency = 0 }.Normalize();
        Assert.Equal(1, low.TransferConcurrency);
        var ok = new AppSettings { TransferConcurrency = 5 }.Normalize();
        Assert.Equal(5, ok.TransferConcurrency);
    }

    [Fact]
    public void RepairsUndefinedEnumsNullsAndMissingDefaults()
    {
        var s = new AppSettings
        {
            Theme = (ThemeMode)99,
            ConflictPolicy = (ConflictPolicy)(-1),
            Language = null!,
            ConnectionDefaults = null!,
            Shortcuts = null!,
            Version = 0,
        }.Normalize();
        Assert.Equal(ThemeMode.System, s.Theme);
        Assert.Equal(ConflictPolicy.Ask, s.ConflictPolicy);
        Assert.Equal("en-US", s.Language);
        Assert.NotNull(s.ConnectionDefaults);
        Assert.Equal(30, s.ConnectionDefaults.KeepAliveSeconds);
        Assert.NotNull(s.Shortcuts);
        Assert.Equal(AppSettings.CurrentVersion, s.Version);
    }

    [Fact]
    public void FillsMissingConnectionDefaultsButNotCredentialReferences()
    {
        var s = new AppSettings();
        s.ConnectionDefaults = new SettingsBag { KeepAliveSeconds = 99 };
        s.Normalize();
        Assert.Equal(99, s.ConnectionDefaults.KeepAliveSeconds);   // kept
        Assert.Equal("xterm-256color", s.ConnectionDefaults.TerminalType); // filled
        Assert.Null(s.ConnectionDefaults.CredentialId);            // Guid? references are not invented
        Assert.Null(s.ConnectionDefaults.JumpHostSessionId);
    }
}

public class SettingsServiceTests
{
    [Fact]
    public void SaveLoadRoundTripAndResolveThroughStore()
    {
        using var env = new TestEnv();
        env.Settings.Update(s =>
        {
            s.TransferConcurrency = 50;
            s.Theme = ThemeMode.Dark;
            s.ConnectionDefaults.KeepAliveSeconds = 42;
        });
        Assert.Equal(8, env.Settings.Current.TransferConcurrency); // normalized on save

        var folder = new Folder { Name = "Prod" };
        folder.Defaults.TerminalType = "vt100";
        env.Store.SaveFolder(folder);

        var fresh = new Infrastructure.Services.SettingsService(env.Store);
        fresh.Load();
        Assert.Null(fresh.LoadProblem);
        Assert.Equal(ThemeMode.Dark, fresh.Current.Theme);
        Assert.Equal(8, fresh.Current.TransferConcurrency);

        var r = fresh.Resolve(new Session { Name = "s", Host = "h", FolderId = folder.Id });
        Assert.Equal(42, r.KeepAliveSeconds);
        Assert.Equal("vt100", r.TerminalType);
    }

    [Fact]
    public void FreshInstallStartsInSimpleUiWithCurrentDesignGeneration()
    {
        using var env = new TestEnv();
        Assert.Equal(InterfaceMode.Simple, env.Settings.Current.UiMode);
        Assert.Equal(4, env.Settings.Current.DesignVersion);
    }

    [Fact]
    public void CorruptSettingsFallBackToDefaultsAndKeepTheBadCopy()
    {
        using var env = new TestEnv();
        env.Store.SetState("settings.app", "{ this is not json");
        var svc = new Infrastructure.Services.SettingsService(env.Store);
        svc.Load();
        Assert.NotNull(svc.LoadProblem);
        Assert.Equal(new AppSettings().TransferConcurrency, svc.Current.TransferConcurrency);
        var kept = env.Db.Read(c => Infrastructure.Storage.Database.Scalar(c, "SELECT COUNT(*) FROM app_state WHERE key LIKE 'settings.app.corrupt-%';"));
        Assert.Equal(1L, kept);
    }

    [Fact]
    public void ImportSettingsDropsUnknownCredentialReference()
    {
        using var env = new TestEnv();
        var s = new AppSettings();
        s.ConnectionDefaults.CredentialId = Guid.NewGuid();
        s.RecentCount = 7;
        env.Settings.ImportSettingsJson(System.Text.Json.JsonSerializer.Serialize(s, Core.ImportExport.Json.Options));
        Assert.Null(env.Settings.Current.ConnectionDefaults.CredentialId);
        Assert.Equal(7, env.Settings.Current.RecentCount);
        Assert.Throws<InvalidDataException>(() => env.Settings.ImportSettingsJson("not json"));
    }
}
