using System.IO;
using Microsoft.Web.WebView2.Core;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.Services;

/// <summary>Shared WebView2 environment for all terminals (one browser process, local assets only).</summary>
public sealed class TerminalEnvironment
{
    public const string HostName = "terminal.sessionctrl.local";
    private readonly AppPaths _paths;
    private Task<CoreWebView2Environment>? _env;

    public TerminalEnvironment(AppPaths paths) { _paths = paths; }

    public string AssetsFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "terminal");

    public string StartUrl => $"https://{HostName}/index.html";

    public static string? RuntimeVersion
    {
        get
        {
            try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch (WebView2RuntimeNotFoundException) { return null; }
        }
    }

    public Task<CoreWebView2Environment> GetAsync()
    {
        return _env ??= Create();

        async Task<CoreWebView2Environment> Create()
        {
            Directory.CreateDirectory(_paths.WebViewFolder);
            var options = new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection --disable-background-networking")
            {
                AllowSingleSignOnUsingOSPrimaryAccount = false,
            };
            return await CoreWebView2Environment.CreateAsync(null, _paths.WebViewFolder, options);
        }
    }
}
