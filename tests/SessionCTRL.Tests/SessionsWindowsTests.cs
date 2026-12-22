using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class SessionsWindowsTests
{
    // ---------------------------------------------------------------- workspace persistence

    [Fact]
    public void WorkspacePersistsDetachedWindowsWithPlacementAndTabs()
    {
        using var env = new TestEnv();
        var s1 = new Session { Name = "web", Host = "web.example.com", Protocol = ConnectionProtocol.Ssh };
        var s2 = new Session { Name = "rdp", Host = "10.0.0.9", Protocol = ConnectionProtocol.Rdp };
        env.Store.SaveSessions(new[] { s1, s2 });

        var workspace = new WorkspaceState
        {
            Tabs = new() { new WorkspaceTab { SessionId = s1.Id, Kind = "ssh" } },
            SelectedIndex = 0,
            DetachedWindows = new()
            {
                new DetachedWindowState { Tabs = new() { new WorkspaceTab { SessionId = s2.Id, Kind = "rdp" } }, Left = 1400, Top = 120, Width = 1024, Height = 700, Maximized = true },
            },
        };
        env.Settings.SaveWorkspace(workspace);

        var fresh = new SettingsService(new DataStore(new Database(env.DbPath)));
        var reopened = fresh.LoadWorkspace();
        var main = Assert.Single(reopened.Tabs);
        Assert.Equal(s1.Id, main.SessionId);
        Assert.Equal("ssh", main.Kind);
        var detached = Assert.Single(reopened.DetachedWindows);
        Assert.Equal(1400, detached.Left);
        Assert.Equal(120, detached.Top);
        Assert.Equal(1024, detached.Width);
        Assert.Equal(700, detached.Height);
        Assert.True(detached.Maximized);
        var tab = Assert.Single(detached.Tabs);
        Assert.Equal(s2.Id, tab.SessionId);
        Assert.Equal("rdp", tab.Kind);
    }

    [Fact]
    public void OldWorkspaceJsonWithoutDetachedWindowsStillLoads()
    {
        using var env = new TestEnv();
        env.Store.SetState("settings.workspace", "{\"Tabs\":[],\"SelectedIndex\":0,\"WindowWidth\":1320}");
        var ws = env.Settings.LoadWorkspace();
        Assert.Empty(ws.Tabs);
        Assert.NotNull(ws.DetachedWindows);
        Assert.Empty(ws.DetachedWindows);
    }

    [Fact]
    public void ShowTrayIconSettingDefaultsOn()
    {
        Assert.True(new AppSettings().ShowTrayIcon);
        var clone = SettingsService.Clone(new AppSettings { ShowTrayIcon = false });
        Assert.False(clone.ShowTrayIcon);
    }

    // ---------------------------------------------------------------- PuTTY

    [Fact]
    public void PuttyImportReadsSshSessionsAndSkipsOthers()
    {
        static Dictionary<string, string> V(params (string Key, string Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var entries = new[]
        {
            new PuttyRegistryEntry("web%20server", V(("HostName", "10.0.0.5"), ("PortNumber", "2222"), ("UserName", "admin"), ("PublicKeyFile", @"C:\keys\web.ppk"))),
            new PuttyRegistryEntry("Default%20Settings", V(("HostName", "example.invalid"), ("Protocol", "ssh"))),
            new PuttyRegistryEntry("db", V(("HostName", "db.example.com"), ("Protocol", "ssh"), ("PortNumber", "22"), ("UserName", "dba"))),
            new PuttyRegistryEntry("switch", V(("HostName", "10.0.0.9"), ("Protocol", "telnet"))),
            new PuttyRegistryEntry("serial", V(("HostName", "COM3"), ("Protocol", "serial"))),
            new PuttyRegistryEntry("bad%20host", V(("HostName", "not a host!"))),
        };

        var result = PuttyImport.Parse(entries);
        Assert.Equal(2, result.Connections.Count);
        var web = Assert.Single(result.Connections, c => c.Name == "web server");
        Assert.Equal(ConnectionProtocol.Ssh, web.Protocol);
        Assert.Equal("10.0.0.5", web.Host);
        Assert.Equal(2222, web.Port);
        Assert.Equal("admin", web.Username);
        Assert.Equal(@"C:\keys\web.ppk", web.IdentityFile);
        var db = Assert.Single(result.Connections, c => c.Name == "db");
        Assert.Null(db.Port); // default 22 is normalized to null
        Assert.Equal("dba", db.Username);
        Assert.Equal(3, result.Skipped); // telnet + serial + invalid host; default settings is silently ignored
        Assert.Contains(result.Warnings, w => w.Contains("not SSH", StringComparison.OrdinalIgnoreCase) && w.Contains("TELNET", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Contains("bad host", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- MobaXterm

    private const string MobaSample = """
        [Bookmarks]
        SubRep=
        ImgNum=42
        root ssh=#109#0%root.example.com%22%root%%0%0%%%%%0%0%0%%%%0#MobaFont#0# #-1
        my__PIPE__box=#109#0%pipe.example.com%2200%[creduser]%%0%0%%%%
        [Bookmarks_1]
        SubRep=Prod\Linux
        ImgNum=41
        edge rdp=#109#4%10.0.0.20%3389%admin%%0%0%%%%
        sftp box=#109#7%files.example.com%2222%user%%0%0%%%%
        telnet box=#109#1%10.0.0.5%23%%%%%
        broken=not a session
        [Bookmarks_2]
        SubRep=Prod
        ImgNum=41
        dup folder=#109#0%dup.example.com%22%%%%%
        """;

    [Fact]
    public void MobaXtermImportParsesBookmarksFoldersAndSessionTypes()
    {
        Assert.True(MobaXtermImport.LooksLikeMobaXterm(MobaSample));
        Assert.False(MobaXtermImport.LooksLikeMobaXterm("Host web\n  HostName web.example.com\n"));
        Assert.Equal("a|b#c%d;e\"f", MobaXtermImport.Decode("a__PIPE__b__DIEZE__c__PERCENT__d__PTVIRG__e__DBLQUO__f"));

        var result = MobaXtermImport.Parse(MobaSample);
        Assert.Equal(5, result.Connections.Count);
        Assert.Equal(2, result.Skipped); // telnet + broken line

        var root = Assert.Single(result.Connections, c => c.Name == "root ssh");
        Assert.Equal(ConnectionProtocol.Ssh, root.Protocol);
        Assert.Equal("root.example.com", root.Host);
        Assert.Null(root.Port);
        Assert.Equal("root", root.Username);
        Assert.Empty(root.FolderPath);

        var pipe = Assert.Single(result.Connections, c => c.Name == "my|box");
        Assert.Equal(2200, pipe.Port);
        Assert.Equal("creduser", pipe.Username);
        Assert.Empty(pipe.FolderPath);

        var edge = Assert.Single(result.Connections, c => c.Name == "edge rdp");
        Assert.Equal(ConnectionProtocol.Rdp, edge.Protocol);
        Assert.Equal("10.0.0.20", edge.Host);
        Assert.Null(edge.Port);
        Assert.Equal("admin", edge.Username);
        Assert.Equal(new[] { "Prod", "Linux" }, edge.FolderPath);

        var sftp = Assert.Single(result.Connections, c => c.Name == "sftp box");
        Assert.Equal(ConnectionProtocol.Sftp, sftp.Protocol);
        Assert.Equal(2222, sftp.Port);
        Assert.Equal(new[] { "Prod", "Linux" }, sftp.FolderPath);

        var dup = Assert.Single(result.Connections, c => c.Name == "dup folder");
        Assert.Equal(new[] { "Prod" }, dup.FolderPath);
        Assert.Contains(result.Warnings, w => w.Contains("unsupported types", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Contains("broken", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MobaXtermImportAcceptsSingleSessionFileAndLatin1Bytes()
    {
        var single = "only=#109#0%single.example.com%22%me%%0%0%%";
        var result = MobaXtermImport.Parse(single);
        var c = Assert.Single(result.Connections);
        Assert.Equal("only", c.Name);
        Assert.Equal("single.example.com", c.Host);
        Assert.Equal("me", c.Username);

        var text = MobaXtermImport.DecodeBytes(new byte[] { (byte)'[', (byte)'B', (byte)'o', (byte)'o', (byte)'k', (byte)'m', (byte)'a', (byte)'r', (byte)'k', (byte)'s', (byte)']', (byte)'\r', (byte)'\n', 0x80 });
        Assert.Contains("[Bookmarks]", text);
        Assert.StartsWith("caf", MobaXtermImport.DecodeBytes(System.Text.Encoding.UTF8.GetBytes("café")));
        var none = MobaXtermImport.Parse("[Other]\nKey=Value\n");
        Assert.Empty(none.Connections);
        Assert.NotEmpty(none.Warnings);
    }

    // ---------------------------------------------------------------- mRemoteNG

    private const string MRemoteSample = """
        <?xml version="1.0" encoding="utf-8"?>
        <mrng:Connections xmlns:mrng="http://mremoteng.org" Name="Connections" ConfVersion="2.6">
          <Node Name="Prod" Type="Container" Expanded="true">
            <Node Name="web1" Type="Connection" Hostname="10.0.0.1" Username="admin" Protocol="SSH2" Port="22" />
            <Node Name="db" Type="Connection" Hostname="db.example.com" Protocol="SSH2" Port="2222" Username="dba" Descr="Primary database" />
            <Node Name="Nested" Type="Container">
              <Node Name="sftp" Type="Connection" Hostname="sftp.example.com" Protocol="SFTP" Port="22" />
            </Node>
          </Node>
          <Node Name="win" Type="Connection" Hostname="10.0.0.20" Protocol="RDP" Port="3389" Username="Administrator" Domain="CORP" Password="AESblob" />
          <Node Name="vnc" Type="Connection" Hostname="10.0.0.30" Protocol="VNC" Port="5900" />
        </mrng:Connections>
        """;

    [Fact]
    public void MRemoteNgImportParsesContainersConnectionsAndWarnings()
    {
        Assert.True(MRemoteNgImport.LooksLikeMRemoteNg(MRemoteSample));
        Assert.False(MRemoteNgImport.LooksLikeMRemoteNg("Host web\n  HostName web\n"));

        var result = MRemoteNgImport.Parse(MRemoteSample);
        Assert.Equal(4, result.Connections.Count);
        Assert.Equal(1, result.Skipped);
        var web = Assert.Single(result.Connections, c => c.Name == "web1");
        Assert.Equal(ConnectionProtocol.Ssh, web.Protocol);
        Assert.Equal("10.0.0.1", web.Host);
        Assert.Null(web.Port);
        Assert.Equal("admin", web.Username);
        Assert.Equal(new[] { "Prod" }, web.FolderPath);
        var db = Assert.Single(result.Connections, c => c.Name == "db");
        Assert.Equal(2222, db.Port);
        Assert.Equal("Primary database", db.Description);
        var sftp = Assert.Single(result.Connections, c => c.Name == "sftp");
        Assert.Equal(ConnectionProtocol.Sftp, sftp.Protocol);
        Assert.Equal(new[] { "Prod", "Nested" }, sftp.FolderPath);
        var win = Assert.Single(result.Connections, c => c.Name == "win");
        Assert.Equal(ConnectionProtocol.Rdp, win.Protocol);
        Assert.Null(win.Port); // default 3389 for RDP is normalized to null
        Assert.Equal("CORP", win.Domain);
        Assert.Empty(win.FolderPath);
        Assert.Contains(result.Warnings, w => w.Contains("Passwords", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, w => w.Contains("VNC", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MRemoteNgImportRejectsNonMRemoteXml()
    {
        Assert.Throws<FormatException>(() => MRemoteNgImport.Parse("<configuration><x/></configuration>"));
        Assert.Throws<FormatException>(() => MRemoteNgImport.Parse("not xml at all"));
    }

    // ---------------------------------------------------------------- import service integration

    [Fact]
    public void ImportServiceCreatesFoldersSessionsAndReusesFolders()
    {
        using var env = new TestEnv();
        var root = new Folder { Name = "Imported" };
        env.Store.SaveFolder(root);
        var svc = env.CreateImportExport();

        var moba = svc.ImportMobaXtermText(MobaSample, root.Id);
        Assert.Equal(5, moba.Sessions);
        Assert.Equal(2, moba.Folders); // Prod and Prod\Linux (the second Prod section reuses the existing folder)
        var byName = env.Store.Sessions.ToDictionary(s => s.Name);
        Assert.Equal(ConnectionProtocol.Rdp, byName["edge rdp"].Protocol);
        Assert.Equal(2222, byName["sftp box"].Port);
        Assert.NotNull(byName["edge rdp"].FolderId);
        var linuxFolder = env.Store.GetFolder(byName["edge rdp"].FolderId!.Value)!;
        Assert.Equal("Linux", linuxFolder.Name);
        Assert.Equal(root.Id, env.Store.GetFolder(linuxFolder.ParentId!.Value)!.ParentId);
        var prodFolder = env.Store.GetFolder(linuxFolder.ParentId!.Value)!;
        Assert.Equal("Prod", prodFolder.Name);
        Assert.Equal(root.Id, prodFolder.ParentId);
        Assert.Contains(byName.Values, s => s.Name == "dup folder" && s.FolderId == prodFolder.Id);

        // Importing again reuses the existing Prod / Prod\Linux folders instead of duplicating them.
        var again = svc.ImportMobaXtermText(MobaSample, root.Id);
        Assert.Equal(0, again.Folders);
        Assert.Equal(10, env.Store.Sessions.Count);

        var putty = svc.ImportPuttySessions(new[]
        {
            new PuttyRegistryEntry("box", new Dictionary<string, string> { ["HostName"] = "box.example.com", ["UserName"] = "ops", ["PortNumber"] = "2200" }),
        }, root.Id);
        Assert.Equal(1, putty.Sessions);
        var box = Assert.Single(env.Store.Sessions, s => s.Name == "box");
        Assert.Equal(root.Id, box.FolderId);
        Assert.Equal(2200, box.Port);
        Assert.Equal("ops", box.Settings.Username);

        var mremote = svc.ImportMRemoteNgXml(MRemoteSample, root.Id);
        Assert.Equal(4, mremote.Sessions);
        Assert.Equal(1, mremote.Folders); // Prod already exists under the root and is reused; Nested is created
        var win = Assert.Single(env.Store.Sessions, s => s.Name == "win");
        Assert.Equal(ConnectionProtocol.Rdp, win.Protocol);
        Assert.Equal("CORP", win.Settings.Domain);
        Assert.Equal(root.Id, win.FolderId);
    }

    [Fact]
    public void ImportServicePuttyHandlesMissingIdentityFileWithWarning()
    {
        using var env = new TestEnv();
        var svc = env.CreateImportExport();
        var missing = Path.Combine(env.Dir.Path, "does-not-exist.ppk");
        var report = svc.ImportPuttySessions(new[]
        {
            new PuttyRegistryEntry("keyed", new Dictionary<string, string> { ["HostName"] = "keyed.example.com", ["PublicKeyFile"] = missing }),
        }, null);
        Assert.Equal(1, report.Sessions);
        Assert.Contains(report.Warnings, w => w.Contains("Identity file", StringComparison.OrdinalIgnoreCase));
    }
}
