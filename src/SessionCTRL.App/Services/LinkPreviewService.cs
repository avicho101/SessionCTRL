using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.App.Services;

public sealed record LinkPreviewResult(string Title, byte[]? IconPng, byte[]? ThumbnailPng);

/// <summary>
/// Captures a page title, favicon and thumbnail screenshot for URL shortcuts with an off-screen WebView2.
/// Requests are serialized; failures (offline, blocked, no WebView2) simply return null so shortcuts still work.
/// </summary>
public sealed class LinkPreviewService : IDisposable
{
    private readonly TerminalEnvironment _terminals;
    private readonly AppLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public LinkPreviewService(TerminalEnvironment terminals, AppLog log)
    {
        _terminals = terminals;
        _log = log;
    }

    public async Task<LinkPreviewResult?> CaptureAsync(string url, CancellationToken ct = default)
    {
        if (_disposed || TerminalEnvironment.RuntimeVersion == null) return null;
        if (!Core.Shortcuts.ShortcutRules.TryNormalizeUrl(url, out var uri)) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed) return null;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return null;
            var op = dispatcher.InvokeAsync(() => CaptureOnUiAsync(uri.ToString(), ct));
            return await await op.Task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn("shortcuts", $"Preview capture failed for {url}: {ex.Message}");
            return null;
        }
        finally { _gate.Release(); }
    }

    private async Task<LinkPreviewResult?> CaptureOnUiAsync(string url, CancellationToken ct)
    {
        var environment = await _terminals.GetAsync();
        Window? window = null;
        WebView2? web = null;
        try
        {
            web = new WebView2
            {
                Width = 640,
                Height = 360,
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 216, 59, 1),
            };
            window = new Window
            {
                Width = 640,
                Height = 360,
                Left = -32000,
                Top = -32000,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                Focusable = false,
                Background = Brushes.Black,
                Content = web,
            };
            window.Show();
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            if (core == null) return null;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDefaultScriptDialogsEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsWebMessageEnabled = false;
            // Use the app's WebView2 profile so no extra user-data folder is created.
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;

            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNav(object? sender, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult(e.IsSuccess);
            core.NavigationCompleted += OnNav;
            try
            {
                core.Navigate(url);
                var finished = await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(18), ct));
                if (finished != loaded.Task) return null;
                try { await loaded.Task; } catch (Exception) { return null; }
            }
            finally { core.NavigationCompleted -= OnNav; }

            // Give images, web fonts and the first paint a moment to settle before taking the screenshot.
            await Task.Delay(TimeSpan.FromMilliseconds(2200), ct);
            string title = "";
            try
            {
                var raw = await core.ExecuteScriptAsync("document.title || ''");
                if (!string.IsNullOrWhiteSpace(raw)) title = JsonSerializer.Deserialize<string>(raw) ?? "";
                title = Core.Shortcuts.ShortcutRules.CleanText(title);
            }
            catch (Exception) { }

            byte[]? icon = null;
            try
            {
                await using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream != null)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    if (ms.Length > 0 && ms.Length < 512 * 1024) icon = ms.ToArray();
                }
            }
            catch (Exception) { }

            byte[]? thumbnail = null;
            try
            {
                using var ms = new MemoryStream();
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                if (ms.Length > 0 && ms.Length < 2 * 1024 * 1024) thumbnail = ms.ToArray();
            }
            catch (Exception) { }
            return new LinkPreviewResult(title, icon, thumbnail);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn("shortcuts", $"Preview window failed for {url}: {ex.Message}");
            return null;
        }
        finally
        {
            try { web?.Dispose(); } catch (Exception) { }
            try { window?.Close(); } catch (Exception) { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _gate.Dispose(); } catch (Exception) { }
    }
}
