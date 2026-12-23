using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

public class DeviceIdentificationTests
{
    [Theory]
    [InlineData("SSH-2.0-Cisco-1.25", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-1.99-Cisco-1.25", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-2.0-CISCO-1.5", DetectedDeviceKind.Cisco)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13.5", DetectedDeviceKind.None)]
    [InlineData("SSH-2.0-OpenSSH_8.9 (Cisco-like comment)", DetectedDeviceKind.None)]
    [InlineData("SSH-2.0", DetectedDeviceKind.None)]
    [InlineData("Cisco-1.25", DetectedDeviceKind.None)]
    [InlineData("", DetectedDeviceKind.None)]
    [InlineData(null, DetectedDeviceKind.None)]
    public void SshBannerDetectionRecognizesCiscoDevices(string? banner, DetectedDeviceKind expected)
        => Assert.Equal(expected, DeviceIdentification.FromSshBanner(banner));

    [Fact]
    public void AutoSettingFollowsDetectionAndManualChoicesOverrideIt()
    {
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.None));
        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco));
        Assert.Equal("", DeviceIdentification.Label(SessionDeviceKind.Auto, DetectedDeviceKind.None));
        Assert.Contains("detected", DeviceIdentification.Label(SessionDeviceKind.Auto, DetectedDeviceKind.Cisco), StringComparison.OrdinalIgnoreCase);

        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None));
        Assert.True(DeviceIdentification.IsCisco(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.None));
        Assert.Contains("Cisco router", DeviceIdentification.Label(SessionDeviceKind.CiscoRouter, DetectedDeviceKind.None));
        Assert.Contains("Cisco switch", DeviceIdentification.Label(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.Cisco));
        Assert.Contains("set in the session editor", DeviceIdentification.Label(SessionDeviceKind.CiscoSwitch, DetectedDeviceKind.Cisco));

        // Manual "No device icon" hides a detected Cisco device.
        Assert.False(DeviceIdentification.IsCisco(SessionDeviceKind.None, DetectedDeviceKind.Cisco));
        Assert.Equal("", DeviceIdentification.Label(SessionDeviceKind.None, DetectedDeviceKind.Cisco));
        Assert.Contains("Cisco", DeviceIdentification.DetectedText(DetectedDeviceKind.Cisco));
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
}
