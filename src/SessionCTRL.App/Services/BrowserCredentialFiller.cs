using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using SessionCTRL.Core.Browser;

namespace SessionCTRL.App.Services;

/// <summary>Result of one credential fill. Never contains the password or any part of it.</summary>
public sealed record CredentialFillOutcome(bool FilledUsername, bool FilledPassword, bool OriginMatched, string Message)
{
    public bool Success => FilledUsername || FilledPassword;
    public static CredentialFillOutcome Mismatch(string message) => new(false, false, false, message);
}

/// <summary>
/// Fills a top-level login form with a saved SessionCTRL credential when the user asks for it.
/// Security properties:
///  - The live top-level page origin is re-checked immediately before every field is filled and must equal the
///    credential's saved origin; a navigation in between stops the fill.
///  - Only the top-level document is inspected (document.querySelector...), never iframes.
///  - Secrets never appear in injected script: a tiny constant script focuses and selects the field, then the
///    text is typed with the DevTools Input.insertText command so no credential is placed in a JS literal, global,
///    web message or log.
///  - Nothing is submitted, clicked or pressed: the user reviews the form and chooses Sign in themselves.
/// </summary>
public static class BrowserCredentialFiller
{
    public static async Task<CredentialFillOutcome> FillAsync(CoreWebView2 core, string credentialUrl, string? username, string? password)
    {
        if (core == null) return CredentialFillOutcome.Mismatch("The browser surface is not ready.");

        var hasUser = !string.IsNullOrEmpty(username);
        var hasPassword = !string.IsNullOrEmpty(password);
        if (!hasUser && !hasPassword) return new CredentialFillOutcome(false, false, true, "This saved credential has no user name or password to fill.");

        var filledUser = false;
        var filledPassword = false;
        try
        {
            if (!await IsLiveOriginAsync(core, credentialUrl).ConfigureAwait(true))
                return CredentialFillOutcome.Mismatch("The page's site no longer matches this saved credential. Nothing was filled.");

            if (hasUser && await FocusFieldAsync(core, "username").ConfigureAwait(true))
            {
                if (!await IsLiveOriginAsync(core, credentialUrl).ConfigureAwait(true))
                    return CredentialFillOutcome.Mismatch("The page changed to a different site before the user name could be filled. Stopped.");
                await InsertTextAsync(core, username!).ConfigureAwait(true);
                filledUser = true;
            }

            if (hasPassword)
            {
                if (!await IsLiveOriginAsync(core, credentialUrl).ConfigureAwait(true))
                    return CredentialFillOutcome.Mismatch(filledUser
                        ? "The page changed to a different site before the password could be filled. Only the user name was filled."
                        : "The page changed to a different site before the password could be filled. Nothing was filled.");
                if (await FocusFieldAsync(core, "password").ConfigureAwait(true))
                {
                    if (!await IsLiveOriginAsync(core, credentialUrl).ConfigureAwait(true))
                        return CredentialFillOutcome.Mismatch(filledUser
                            ? "The page changed to a different site before the password could be filled. Only the user name was filled."
                            : "The page changed to a different site before the password could be filled. Nothing was filled.");
                    await InsertTextAsync(core, password!).ConfigureAwait(true);
                    filledPassword = true;
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or System.Text.Json.JsonException)
        {
            return new CredentialFillOutcome(filledUser, filledPassword, true, filledUser || filledPassword
                ? "The page changed while filling. Review the fields before signing in."
                : "The login form could not be filled right now. Wait for the page to finish loading and try again.");
        }

        if (filledUser && filledPassword)
            return new CredentialFillOutcome(true, true, true, "User name and password filled. Nothing was submitted — review the form and click Sign in yourself.");
        if (filledPassword)
            return new CredentialFillOutcome(false, true, true, "Password filled. Nothing was submitted — review the form and click Sign in yourself.");
        if (filledUser)
            return new CredentialFillOutcome(true, false, true, "User name filled. If a password step comes next, choose Fill login again. Nothing was submitted.");
        return new CredentialFillOutcome(false, false, true, "No login fields were found on this page. Only forms in the main page are filled, never iframes.");
    }

    private static async Task<bool> FocusFieldAsync(CoreWebView2 core, string which)
    {
        var raw = await core.ExecuteScriptAsync(BuildFocusScript(which)).ConfigureAwait(true);
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task InsertTextAsync(CoreWebView2 core, string text)
    {
        var args = JsonSerializer.Serialize(new { text });
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", args).ConfigureAwait(true);
    }

    /// <summary>
    /// Reads the actual top-level document URL with a constant script and compares its origin to the credential's.
    /// core.Source alone is not trusted here because a canceled cross-origin download navigation can leave it
    /// pointing at a different site than the document that is really on screen.
    /// </summary>
    private static async Task<bool> IsLiveOriginAsync(CoreWebView2 core, string credentialUrl)
    {
        var raw = await core.ExecuteScriptAsync("location.href").ConfigureAwait(true);
        string? liveUrl;
        try { liveUrl = JsonSerializer.Deserialize<string>(raw); }
        catch (JsonException) { return false; }
        return BrowserRules.IsSameOrigin(credentialUrl, liveUrl);
    }

    /// <summary>
    /// Constant script (no credentials): finds the visible top-level user name or password input, focuses it and
    /// selects its existing text so Input.insertText replaces it. Returns true only when that field has focus.
    /// </summary>
    internal static string BuildFocusScript(string which) => which == "password" ? PasswordFocusScript : UsernameFocusScript;

    private const string CommonPrefix = """
(() => {
  const isVisible = (el) => {
    if (!el || el.disabled || el.readOnly) return false;
    const style = window.getComputedStyle(el);
    if (!style || style.display === 'none' || style.visibility === 'hidden') return false;
    const rect = el.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0;
  };
  const typeOf = (el) => (el.getAttribute('type') || 'text').toLowerCase();
  const passwordFields = Array.from(document.querySelectorAll('input[type="password"]')).filter(isVisible);
  const password = passwordFields[0] || null;
  const scope = password && password.form ? password.form : document;
  const textLike = Array.from(scope.querySelectorAll('input')).filter(el => {
    if (el === password || !isVisible(el)) return false;
    const t = typeOf(el);
    return t === 'text' || t === 'email' || t === 'tel';
  });
  const hints = (el) => {
    const ac = (el.getAttribute('autocomplete') || '').toLowerCase();
    const meta = ((el.getAttribute('name') || '') + ' ' + (el.id || '') + ' ' + (el.getAttribute('placeholder') || '') + ' ' + (el.getAttribute('aria-label') || '')).toLowerCase();
    return { ac, meta };
  };
  let username = null;
  for (const el of textLike) {
    const h = hints(el);
    if (h.ac.includes('username') || h.ac.includes('email') || /user|email|login|mail|account|identifier/.test(h.meta)) { username = el; break; }
  }
  if (!username && password) {
    const preceding = textLike.filter(el => (el.compareDocumentPosition(password) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0);
    if (preceding.length) username = preceding[preceding.length - 1];
  }
  if (!username && textLike.length) username = textLike[0];
  const field = FIELD_KIND;
  if (!field) return false;
  try { field.focus(); } catch (e) { return false; }
  try { if (typeof field.select === 'function') field.select(); } catch (e) { }
  return document.activeElement === field;
})()
""";

    private static readonly string UsernameFocusScript = CommonPrefix.Replace("FIELD_KIND", "username");
    private static readonly string PasswordFocusScript = CommonPrefix.Replace("FIELD_KIND", "password");
}
