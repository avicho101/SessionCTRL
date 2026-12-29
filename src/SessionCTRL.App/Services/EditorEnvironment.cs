using System.IO;
using Microsoft.Web.WebView2.Core;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.Services;

/// <summary>
/// Shared WebView2 environment for the in-app text editor. It has its own profile folder (separate from terminals
/// and the built-in browser), disables OS single sign-on and serves only the bundled CodeMirror page from the app
/// folder over a virtual host; no network resources are used at runtime.
/// </summary>
public sealed class EditorEnvironment
{
    public const string HostName = "editor.sessionctrl.local";
    private readonly AppPaths _paths;
    private Task<CoreWebView2Environment>? _env;

    public EditorEnvironment(AppPaths paths) { _paths = paths; }

    public string AssetsFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "editor");
    public string StartUrl => $"https://{HostName}/index.html";

    public Task<CoreWebView2Environment> GetAsync() => _env ??= CreateAsync();

    private async Task<CoreWebView2Environment> CreateAsync()
    {
        Directory.CreateDirectory(_paths.EditorWebViewFolder);
        // Explicit browser arguments replace the standard WebView2 environment override, so keep honouring it when set.
        var extra = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS");
        var args = "--disable-features=msSmartScreenProtection --disable-background-networking";
        if (!string.IsNullOrWhiteSpace(extra)) args += " " + extra.Trim();
        var options = new CoreWebView2EnvironmentOptions(args)
        {
            AllowSingleSignOnUsingOSPrimaryAccount = false,
        };
        return await CoreWebView2Environment.CreateAsync(null, _paths.EditorWebViewFolder, options);
    }
}
