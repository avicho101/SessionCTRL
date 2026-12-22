using SessionCTRL.Core;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Networking;

namespace SessionCTRL.Tests;

public sealed class WakeOnLanTests
{
    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF")]
    [InlineData("aa-bb-cc-dd-ee-ff")]
    [InlineData("AABB.CCDD.EEFF")]
    [InlineData("AABBCCDDEEFF")]
    [InlineData("  AA BB CC DD EE FF  ")]
    public void ParsesCommonMacFormats(string input)
    {
        Assert.True(WakeOnLan.TryParseMac(input, out var mac));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, mac);
        Assert.Equal("AA:BB:CC:DD:EE:FF", WakeOnLan.FormatMac(mac));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AA:BB:CC:DD:EE")]
    [InlineData("AA:BB:CC:DD:EE:FF:00")]
    [InlineData("GG:BB:CC:DD:EE:FF")]
    [InlineData("hello")]
    [InlineData("00:00:00:00:00:00")]
    [InlineData("FF:FF:FF:FF:FF:FF")]
    [InlineData("AA:BB:CC:DD:EE:FZ")]
    public void RejectsInvalidMacs(string? input)
    {
        Assert.False(WakeOnLan.TryParseMac(input, out _));
    }

    [Fact]
    public void BuildsTheStandardMagicPacket()
    {
        Assert.True(WakeOnLan.TryParseMac("01:02:03:04:05:06", out var mac));
        var packet = WakeOnLan.MagicPacket(mac);
        Assert.Equal(102, packet.Length);
        Assert.All(packet.Take(6), b => Assert.Equal(0xFF, b));
        for (var repeat = 0; repeat < 16; repeat++)
            Assert.Equal(mac, packet.Skip(6 + repeat * 6).Take(6).ToArray());
    }

    [Fact]
    public void MagicPacketRejectsWrongLength()
    {
        Assert.Throws<ArgumentException>(() => WakeOnLan.MagicPacket(new byte[] { 1, 2, 3 }));
        Assert.Equal("", WakeOnLan.FormatMac(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void SessionValidatorChecksTheMacAddress()
    {
        var s = new Session { Name = "PC", Host = "10.0.0.5", Protocol = ConnectionProtocol.Rdp, MacAddress = "not-a-mac" };
        Assert.Contains(SessionValidator.Validate(s), i => i.Field == "MacAddress");

        s.MacAddress = "aa:bb:cc:dd:ee:ff";
        Assert.DoesNotContain(SessionValidator.Validate(s), i => i.Field == "MacAddress");

        s.MacAddress = null;
        Assert.DoesNotContain(SessionValidator.Validate(s), i => i.Field == "MacAddress");
    }

    [Fact]
    public void MacAddressRoundTripsThroughTheDataStore()
    {
        using var env = new TestEnv();
        var s = new Session { Name = "Wake target", Host = "10.0.0.9", Protocol = ConnectionProtocol.Rdp, MacAddress = "AA:BB:CC:DD:EE:FF" };
        env.Store.SaveSession(s);

        var loaded = env.Store.GetSession(s.Id);
        Assert.NotNull(loaded);
        Assert.Equal("AA:BB:CC:DD:EE:FF", loaded!.MacAddress);

        // A session saved without a MAC keeps it null (older exports and the JSON round-trip both omit it).
        var plain = new Session { Name = "Plain", Host = "10.0.0.10", Protocol = ConnectionProtocol.Ssh };
        env.Store.SaveSession(plain);
        Assert.Null(env.Store.GetSession(plain.Id)!.MacAddress);
    }

    [Fact]
    public void BroadcastTargetsIncludeLimitedBroadcast()
    {
        var targets = SessionCTRL.Infrastructure.Networking.WakeOnLanService.GetBroadcastTargets();
        Assert.Contains(System.Net.IPAddress.Broadcast, targets);
    }
}
