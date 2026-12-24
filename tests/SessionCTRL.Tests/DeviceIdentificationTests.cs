using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class DeviceIdentificationTests
{
    [Theory]
    [InlineData("SSH-2.0-Cisco-1.25", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-1.99-Cisco-1.25", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-2.0-CISCO-1.5", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.5", DetectedDeviceKind.Linux)]
    [InlineData("SSH-2.0-OpenSSH_8.4p1 Debian-5+deb11u3", DetectedDeviceKind.Linux)]
    [InlineData("SSH-2.0-OpenSSH_8.9 (Cisco-like comment)", DetectedDeviceKind.Linux)]
    [InlineData("SSH-2.0-OpenSSH_8.7", DetectedDeviceKind.Linux)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Rocky-1", DetectedDeviceKind.Linux)]
    [InlineData("SSH-2.0-OpenSSH_for_Windows_9.5", DetectedDeviceKind.Windows)]
    [InlineData("SSH-2.0-OpenSSH_for_Windows_8.1p1, LibreSSL 3.0.2", DetectedDeviceKind.Windows)]
    [InlineData("SSH-2.0-Win32-OpenSSH_8.9", DetectedDeviceKind.Windows)]
    [InlineData("SSH-2.0-OpenSSH_9.5p1, OpenSSL 3.0.13, Microsoft Windows [Version 10.0.20348]", DetectedDeviceKind.Windows)]
    [InlineData("SSH-2.0-OpenSSH_9.3 FreeBSD-20231004", DetectedDeviceKind.None)]
    [InlineData("SSH-2.0-OpenSSH_9.8 (macOS)", DetectedDeviceKind.None)]
    [InlineData("SSH-2.0", DetectedDeviceKind.None)]
    [InlineData("Cisco-1.25", DetectedDeviceKind.None)]
    [InlineData("", DetectedDeviceKind.None)]
    [InlineData(null, DetectedDeviceKind.None)]
    public void SshBannerDetectionRecognizesCiscoWindowsAndLinuxHosts(string? banner, DetectedDeviceKind expected)
        => Assert.Equal(expected, DeviceIdentification.FromSshBanner(banner));

    [Fact]
    public void CiscoInACommentNeverOverridesTheSoftwareToken()
    {
        Assert.Equal(DetectedDeviceKind.Linux, DeviceIdentification.FromSshBanner("SSH-2.0-OpenSSH_9.6p1 (Cisco-1.25 comment)"));
        Assert.NotEqual(DetectedDeviceKind.Cisco, DeviceIdentification.FromSshBanner("SSH-2.0-OpenSSH_8.9 (Cisco-like comment)"));
    }

    [Fact]
    public void AutoSettingFollowsDetectionAndManualChoicesOverrideIt()
    {
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.None));
        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco));
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.Windows));
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.Linux));
        Assert.Equal("", DeviceIdentification.Label(SessionDeviceKind.Auto, DetectedDeviceKind.None));
        Assert.Contains("detected", DeviceIdentification.Label(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco), StringComparison.OrdinalIgnoreCase);

        // Auto resolves whatever the SSH banner detected into the matching row badge.
        Assert.Equal(DeviceBadgeKind.Cisco, DeviceIdentification.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco, ConnectionProtocol.Ssh));
        Assert.Equal(DeviceBadgeKind.Windows, DeviceIdentification.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.Windows, ConnectionProtocol.Ssh));
        Assert.Equal(DeviceBadgeKind.Linux, DeviceIdentification.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Equal(DeviceBadgeKind.None, DeviceIdentification.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Cisco", DeviceIdentification.IconKey(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Windows", DeviceIdentification.IconKey(SessionDeviceKind.Auto, DetectedDeviceKind.Windows, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Linux", DeviceIdentification.IconKey(SessionDeviceKind.Auto, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Null(DeviceIdentification.IconKey(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Equal("Brush.Protocol.Rdp", DeviceIdentification.BrushKey(DeviceBadgeKind.Windows));
        Assert.Equal("Brush.Protocol.Sftp", DeviceIdentification.BrushKey(DeviceBadgeKind.Linux));
        Assert.Equal("Brush.Accent", DeviceIdentification.BrushKey(DeviceBadgeKind.Cisco));

        // Remote Desktop is Windows on Auto even before any SSH banner is seen.
        Assert.Equal(DeviceBadgeKind.Windows, DeviceIdentification.Resolve(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Rdp));
        Assert.Equal("Icon.Windows", DeviceIdentification.IconKey(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Rdp));
        Assert.Contains("Remote Desktop", DeviceIdentification.Label(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Rdp));

        // Manual choices work before connecting and override a conflicting detection.
        Assert.Equal("Icon.Cisco", DeviceIdentification.IconKey(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Windows", DeviceIdentification.IconKey(SessionDeviceKind.Windows, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Linux", DeviceIdentification.IconKey(SessionDeviceKind.Linux, DetectedDeviceKind.Windows, ConnectionProtocol.Ssh));
        Assert.Equal("Icon.Linux", DeviceIdentification.IconKey(SessionDeviceKind.Linux, DetectedDeviceKind.None, ConnectionProtocol.Rdp));
        Assert.Contains("set in the session editor", DeviceIdentification.Label(SessionDeviceKind.Windows, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Contains("set in the session editor", DeviceIdentification.Label(SessionDeviceKind.Linux, DetectedDeviceKind.Windows, ConnectionProtocol.Ssh));

        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None));
        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.None));
        Assert.Contains("Cisco router", DeviceIdentification.Label(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None));
        Assert.Contains("Cisco switch", DeviceIdentification.Label(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.Cisco));
        Assert.Contains("set in the session editor", DeviceIdentification.Label(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.Cisco));

        // Manual "No device icon" hides a detected device or RDP's Windows badge.
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.None, DetectedDeviceKind.Cisco));
        Assert.Null(DeviceIdentification.IconKey(SessionDeviceKind.None, DetectedDeviceKind.Windows, ConnectionProtocol.Ssh));
        Assert.Null(DeviceIdentification.IconKey(SessionDeviceKind.None, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Null(DeviceIdentification.IconKey(SessionDeviceKind.None, DetectedDeviceKind.None, ConnectionProtocol.Rdp));
        Assert.Equal("", DeviceIdentification.Label(SessionDeviceKind.None, DetectedDeviceKind.Cisco));

        // Short details-row names stay concise and follow the same manual/auto resolution.
        Assert.Equal("", DeviceIdentification.Summary(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Equal("Cisco router / switch", DeviceIdentification.Summary(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco, ConnectionProtocol.Ssh));
        Assert.Equal("Windows machine", DeviceIdentification.Summary(SessionDeviceKind.Auto, DetectedDeviceKind.None, ConnectionProtocol.Rdp));
        Assert.Equal("Linux machine", DeviceIdentification.Summary(SessionDeviceKind.Auto, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Equal("Cisco switch", DeviceIdentification.Summary(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.Cisco, ConnectionProtocol.Ssh));
        Assert.Equal("Cisco router", DeviceIdentification.Summary(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None, ConnectionProtocol.Ssh));
        Assert.Equal("Windows machine", DeviceIdentification.Summary(SessionDeviceKind.Windows, DetectedDeviceKind.Linux, ConnectionProtocol.Ssh));
        Assert.Equal("", DeviceIdentification.Summary(SessionDeviceKind.None, DetectedDeviceKind.Cisco, ConnectionProtocol.Ssh));

        Assert.Contains("Cisco", DeviceIdentification.DetectedText(DetectedDeviceKind.Cisco));
        Assert.Contains("Windows", DeviceIdentification.DetectedText(DetectedDeviceKind.Windows));
        Assert.Contains("Linux", DeviceIdentification.DetectedText(DetectedDeviceKind.Linux));
        Assert.Equal("", DeviceIdentification.DetectedText(DetectedDeviceKind.None));
    }

    [Fact]
    public void DeviceKindPersistsAndDetectionIsCachedWithoutTouchingManualChoice()
    {
        using var env = new TestEnv();
        var router = new Session { Name = "core-rtr", Host = "10.0.0.1", Protocol = ConnectionProtocol.Ssh, DeviceKind = SessionDeviceKind.CiscoRouter };
        var auto = new Session { Name = "access-sw", Host = "10.0.0.2", Protocol = ConnectionProtocol.Ssh };
        var hidden = new Session { Name = "asa", Host = "10.0.0.3", Protocol = ConnectionProtocol.Ssh, DeviceKind = SessionDeviceKind.None };
        env.Store.SaveSessions(new[] { router, auto, hidden });

        env.Store.RecordDetectedDevice(auto.Id, DetectedDeviceKind.Cisco);
        env.Store.RecordDetectedDevice(router.Id, DetectedDeviceKind.Cisco);
        env.Store.RecordDetectedDevice(hidden.Id, DetectedDeviceKind.Cisco);

        Assert.Equal(SessionDeviceKind.CiscoRouter, env.Store.GetSession(router.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Cisco, env.Store.GetSession(router.Id)!.DetectedDevice);
        Assert.Equal(SessionDeviceKind.Auto, env.Store.GetSession(auto.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Cisco, env.Store.GetSession(auto.Id)!.DetectedDevice);
        Assert.Equal(SessionDeviceKind.None, env.Store.GetSession(hidden.Id)!.DeviceKind);

        // Reload from disk: both columns survive.
        var reloaded = new DataStore(env.Db);
        reloaded.Load();
        Assert.Equal(SessionDeviceKind.CiscoRouter, reloaded.GetSession(router.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Cisco, reloaded.GetSession(auto.Id)!.DetectedDevice);
        Assert.Equal(SessionDeviceKind.None, reloaded.GetSession(hidden.Id)!.DeviceKind);

        // A manual edit to a session keeps the cached detection.
        var edited = reloaded.GetSession(auto.Id)!;
        edited.Name = "access-sw renamed";
        edited.DeviceKind = SessionDeviceKind.CiscoSwitch;
        reloaded.SaveSession(edited);
        var saved = reloaded.GetSession(auto.Id)!;
        Assert.Equal("access-sw renamed", saved.Name);
        Assert.Equal(SessionDeviceKind.CiscoSwitch, saved.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Cisco, saved.DetectedDevice);

        // Clone copies both fields.
        var clone = saved.Clone();
        Assert.Equal(SessionDeviceKind.CiscoSwitch, clone.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Cisco, clone.DetectedDevice);
    }

    [Fact]
    public void WindowsAndLinuxDeviceKindsPersistAndUpdateDetection()
    {
        using var env = new TestEnv();
        var win = new Session { Name = "win-srv", Host = "10.0.0.4", Protocol = ConnectionProtocol.Ssh, DeviceKind = SessionDeviceKind.Windows };
        var lin = new Session { Name = "lin-srv", Host = "10.0.0.5", Protocol = ConnectionProtocol.Ssh, DeviceKind = SessionDeviceKind.Linux };
        var auto = new Session { Name = "auto-win", Host = "10.0.0.6", Protocol = ConnectionProtocol.Ssh };
        var rdp = new Session { Name = "rdp-win", Host = "10.0.0.7", Protocol = ConnectionProtocol.Rdp };
        env.Store.SaveSessions(new[] { win, lin, auto, rdp });

        env.Store.RecordDetectedDevice(auto.Id, DetectedDeviceKind.Windows);
        env.Store.RecordDetectedDevice(win.Id, DetectedDeviceKind.Linux);
        env.Store.RecordDetectedDevice(rdp.Id, DetectedDeviceKind.None);

        Assert.Equal(SessionDeviceKind.Windows, env.Store.GetSession(win.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Linux, env.Store.GetSession(win.Id)!.DetectedDevice);

        var reloaded = new DataStore(env.Db);
        reloaded.Load();
        Assert.Equal(SessionDeviceKind.Windows, reloaded.GetSession(win.Id)!.DeviceKind);
        Assert.Equal(SessionDeviceKind.Linux, reloaded.GetSession(lin.Id)!.DeviceKind);
        Assert.Equal(SessionDeviceKind.Auto, reloaded.GetSession(auto.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Windows, reloaded.GetSession(auto.Id)!.DetectedDevice);
        Assert.Equal(DetectedDeviceKind.None, reloaded.GetSession(rdp.Id)!.DetectedDevice);

        // Auto follows the cached Windows detection; the manual Linux choice ignores the Windows detection; RDP Auto is Windows.
        Assert.Equal(DeviceBadgeKind.Windows, DeviceIdentification.Resolve(reloaded.GetSession(auto.Id)!.DeviceKind, reloaded.GetSession(auto.Id)!.DetectedDevice, ConnectionProtocol.Ssh));
        Assert.Equal(DeviceBadgeKind.Linux, DeviceIdentification.Resolve(reloaded.GetSession(lin.Id)!.DeviceKind, reloaded.GetSession(lin.Id)!.DetectedDevice, ConnectionProtocol.Ssh));
        Assert.Equal(DeviceBadgeKind.Windows, DeviceIdentification.Resolve(reloaded.GetSession(rdp.Id)!.DeviceKind, reloaded.GetSession(rdp.Id)!.DetectedDevice, reloaded.GetSession(rdp.Id)!.Protocol));

        // A later connection updates the cached detection from Windows to Linux; the Auto setting itself is untouched.
        env.Store.RecordDetectedDevice(auto.Id, DetectedDeviceKind.Linux);
        Assert.Equal(SessionDeviceKind.Auto, env.Store.GetSession(auto.Id)!.DeviceKind);
        Assert.Equal(DetectedDeviceKind.Linux, env.Store.GetSession(auto.Id)!.DetectedDevice);
    }
}
