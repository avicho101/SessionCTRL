using SessionCTRL.Core.Settings;

namespace SessionCTRL.Tests;

public class AppearanceAndLinksTests
{
    [Fact]
    public void FontSizeSettingDefaultsToNormalAndScalesEachLevel()
    {
        var settings = new AppSettings();
        Assert.Equal(UiFontSize.Normal, settings.FontSize);
        Assert.Equal(1.0, UiFontSize.Normal.Scale());
        Assert.Equal(0.90, UiFontSize.Smaller.Scale());
        Assert.Equal(1.15, UiFontSize.Larger.Scale());
        Assert.Equal(1.30, UiFontSize.Largest.Scale());
        Assert.True(UiFontSize.Smaller.Scale() < UiFontSize.Normal.Scale());
        Assert.True(UiFontSize.Larger.Scale() < UiFontSize.Largest.Scale());
        Assert.Contains(AppSettings.Properties, p => p.Name == nameof(AppSettings.FontSize));
        Assert.Contains(AppSettings.Properties, p => p.Name == nameof(AppSettings.Density));
    }

    [Fact]
    public void InterfaceModeDefaultsToSimpleAndRoundTrips()
    {
        var settings = new AppSettings();
        Assert.Equal(InterfaceMode.Simple, settings.UiMode);
        Assert.Contains(AppSettings.Properties, p => p.Name == nameof(AppSettings.UiMode));

        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { UiMode = InterfaceMode.Advanced }, SessionCTRL.Core.ImportExport.Json.Options);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, SessionCTRL.Core.ImportExport.Json.Options)!;
        Assert.Equal(InterfaceMode.Advanced, loaded.UiMode);

        loaded.UiMode = (InterfaceMode)99;
        loaded.Normalize();
        Assert.Equal(InterfaceMode.Simple, loaded.UiMode);
    }

    [Fact]
    public void FontSizeSettingRoundTripsThroughJsonAndNormalizesInvalidValues()
    {
        using var env = new TestEnv();
        env.Settings.Update(s => s.FontSize = UiFontSize.Largest);
        Assert.Equal(UiFontSize.Largest, env.Settings.Current.FontSize);
        var json = System.Text.Json.JsonSerializer.Serialize(env.Settings.Current, SessionCTRL.Core.ImportExport.Json.Options);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, SessionCTRL.Core.ImportExport.Json.Options)!;
        Assert.Equal(UiFontSize.Largest, loaded.FontSize);
        loaded.FontSize = (UiFontSize)99;
        loaded.Normalize();
        Assert.Equal(UiFontSize.Normal, loaded.FontSize);
    }
}
