using System.IO;
using Microsoft.Web.WebView2.Core;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.App.Services;

/// <summary>
/// Shared WebView2 environment for the built-in browser. It uses its own user-data folder (separate from the
/// terminal/preview profile) and never enables OS single sign-on, so web content gets no app or Windows identity.
/// </summary>
public sealed class BrowserEnvironment
{
    private readonly AppPaths _paths;
    private Task<CoreWebView2Environment>? _env;

    public BrowserEnvironment(AppPaths paths) { _paths = paths; }

    public Task<CoreWebView2Environment> GetAsync() => _env ??= CreateAsync();

    private async Task<CoreWebView2Environment> CreateAsync()
    {
        Directory.CreateDirectory(_paths.BrowserWebViewFolder);
        var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = false };
        return await CoreWebView2Environment.CreateAsync(null, _paths.BrowserWebViewFolder, options);
    }
}
