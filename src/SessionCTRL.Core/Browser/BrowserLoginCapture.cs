using System.Text.Json;

namespace SessionCTRL.Core.Browser;

public enum BrowserLoginMessageKind
{
    LoginForm,
    LoginSubmitted,
}

/// <summary>One validated message from the narrow page-to-host login observer. Never logged or persisted.</summary>
public sealed record BrowserLoginMessage(BrowserLoginMessageKind Kind, string Username, string Password);

/// <summary>
/// Builds the constant login-form observer injected into the built-in browser and parses its messages.
/// The observer only reports that a sign-in form is present, or captures the credentials the user just
/// submitted on the top-level page. The host validates the sender origin, then always asks the user before
/// saving anything to the Vault. Messages cannot execute app actions.
/// </summary>
public static class BrowserLoginCapture
{
    public const string LoginFormType = "sessionctrl.login-form";
    public const string LoginSubmittedType = "sessionctrl.login-submitted";
    public const int MaxMessageLength = 32 * 1024;
    public const int MaxUsernameLength = 512;
    public const int MaxPasswordLength = 4096;

    private const string ScriptTemplate = """
(() => {
  let isTop = false;
  try { isTop = window.top === window; } catch (e) { return; }
  if (!isTop) {
    try { if (!window.top || !window.top.location || window.top.location.origin !== window.location.origin) return; } catch (e) { return; }
  }
  const TOKEN = __TOKEN__;
  const FORM_TYPE = "sessionctrl.login-form";
  const SUBMIT_TYPE = "sessionctrl.login-submitted";
  let lastSubmitAt = 0;
  let formReported = false;
  const post = (data) => {
    try {
      if (!window.chrome || !window.chrome.webview) return;
      data.token = TOKEN;
      window.chrome.webview.postMessage(data);
    } catch (e) { }
  };
  const roots = () => {
    const list = [document];
    const scan = (root) => {
      if (!root || !root.querySelectorAll) return;
      let elements;
      try { elements = root.querySelectorAll('*'); } catch (e) { return; }
      for (const el of elements) {
        if (el.shadowRoot && !list.includes(el.shadowRoot)) { list.push(el.shadowRoot); scan(el.shadowRoot); }
      }
    };
    scan(document);
    return list;
  };
  const allInputs = (scope) => {
    const out = [];
    if (!scope || scope === document) {
      for (const root of roots()) {
        try { out.push(...root.querySelectorAll('input')); } catch (e) { }
      }
    } else {
      try { out.push(...scope.querySelectorAll('input')); } catch (e) { }
    }
    return out;
  };
  const viewOf = (el) => {
    try { return (el.ownerDocument && el.ownerDocument.defaultView) || window; } catch (e) { return window; }
  };
  const isVisible = (el) => {
    if (!el || el.disabled) return false;
    const view = viewOf(el);
    let style;
    try { style = view.getComputedStyle(el); } catch (e) { return false; }
    if (!style || style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') return false;
    const rect = el.getBoundingClientRect();
    if (!(rect.width > 0 && rect.height > 0)) return false;
    if (rect.right <= 0 || rect.bottom <= 0 || rect.left >= (view.innerWidth || 0) || rect.top >= (view.innerHeight || 0)) return false;
    return true;
  };
  const isPasswordInput = (el) => {
    if (!el || (el.tagName || '').toLowerCase() !== 'input') return false;
    const t = (el.getAttribute('type') || 'text').toLowerCase();
    if (t === 'password') return true;
    const ac = (el.getAttribute('autocomplete') || '').toLowerCase();
    if (t !== 'text') return false;
    const meta = ((el.getAttribute('name') || '') + ' ' + (el.id || '') + ' ' + (el.getAttribute('placeholder') || '') + ' ' + (el.getAttribute('aria-label') || '')).toLowerCase();
    return ac.includes('password') || /password|passwd|passcode/.test(meta);
  };
  const visiblePasswords = (scope) => allInputs(scope).filter(el => isPasswordInput(el) && isVisible(el));
  const usernameFor = (password) => {
    let scope = null;
    try { scope = password.form || (password.closest ? password.closest('form') : null); } catch (e) { }
    if (!scope) {
      try { scope = password.getRootNode ? password.getRootNode() : null; } catch (e) { }
    }
    if (!scope || !scope.querySelectorAll) scope = document;
    const textLike = allInputs(scope).filter(el => {
      if (el === password || !isVisible(el)) return false;
      const t = (el.getAttribute('type') || 'text').toLowerCase();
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
      const preceding = textLike.filter(el => {
        try { return (el.compareDocumentPosition(password) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0; } catch (e) { return false; }
      });
      if (preceding.length) username = preceding[preceding.length - 1];
    }
    if (!username && textLike.length) username = textLike[0];
    return username;
  };
  const reportLoginForm = () => {
    try {
      if (formReported) return;
      if (visiblePasswords(document).length > 0) {
        formReported = true;
        post({ type: FORM_TYPE });
      }
    } catch (e) { }
  };
  const capture = () => {
    try {
      const now = Date.now();
      if (now - lastSubmitAt < 1500) return;
      const candidates = visiblePasswords(document).filter(p => p.value && p.value.length > 0);
      if (!candidates.length) return;
      const pwd = candidates[0];
      // Sign-up / change-password forms have two different password values; login pages may repeat the same value.
      for (const other of candidates) if (other.value !== pwd.value) return;
      const user = usernameFor(pwd);
      lastSubmitAt = now;
      post({ type: SUBMIT_TYPE, username: user && user.value ? user.value : "", password: pwd.value });
    } catch (e) { }
  };
  document.addEventListener('submit', () => { capture(); }, true);
  const clickableFor = (path) => {
    for (const raw of path) {
      if (!raw || raw.nodeType !== 1) continue;
      const tag = (raw.tagName || '').toLowerCase();
      const role = (raw.getAttribute && (raw.getAttribute('role') || '')).toLowerCase();
      if (tag === 'button' || tag === 'a' || tag === 'input' || role === 'button' || role === 'link' || (raw.hasAttribute && raw.hasAttribute('onclick'))) return raw;
    }
    return null;
  };
  const skipLabel = /show|hide|reveal|toggle|eye|forgot|reset|register|sign\s*-?\s*up|create\s+account|help|privacy|terms|remember|cancel|close|back|language|הצג|הסתר|שכחת|איפוס|הרשמה|עזרה/i;
  const labelOf = (el) => {
    if (!el) return '';
    try { return ((el.innerText || el.value || el.getAttribute('aria-label') || el.getAttribute('title') || '') + ' ').toLowerCase(); } catch (e) { return ''; }
  };
  document.addEventListener('click', (e) => {
    try {
      const raw = e.target;
      const target = raw && raw.nodeType === 1 ? raw : raw && raw.parentElement;
      if (!target) return;
      const tag = (target.tagName || '').toLowerCase();
      if (tag === 'input' || tag === 'textarea' || tag === 'select' || tag === 'label') {
        const it = (target.getAttribute('type') || '').toLowerCase();
        if (tag !== 'input' || (it !== 'submit' && it !== 'button' && it !== 'image')) return;
      }
      if (!visiblePasswords(document).some(p => p.value)) return;
      let path = [];
      try { path = typeof e.composedPath === 'function' ? e.composedPath() : []; } catch (err) { }
      const btn = clickableFor(path) || (target.closest ? target.closest('button, input[type="submit"], input[type="button"], input[type="image"], a, [role="button"], [role="link"], [onclick]') : null) || target;
      const label = labelOf(btn) + ' ' + labelOf(target);
      if (skipLabel.test(label)) return;
      const btag = (btn.tagName || '').toLowerCase();
      const isInteractive = btag === 'button' || btag === 'a' || btag === 'input'
        || (btn.getAttribute && ((btn.getAttribute('role') || '').toLowerCase() === 'button' || (btn.getAttribute('role') || '').toLowerCase() === 'link' || btn.hasAttribute('onclick')));
      if (!isInteractive) {
        try { if (viewOf(btn).getComputedStyle(btn).cursor !== 'pointer') return; } catch (err) { return; }
      }
      capture();
      setTimeout(capture, 150);
    } catch (err) { }
  }, true);
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter') return;
    try { if (visiblePasswords(document).some(p => p.value)) capture(); } catch (err) { }
  }, true);
  const scheduleFormCheck = () => { setTimeout(reportLoginForm, 400); setTimeout(reportLoginForm, 1500); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', scheduleFormCheck, { once: true });
  else scheduleFormCheck();
  try {
    const mo = new MutationObserver(() => { if (!formReported) setTimeout(reportLoginForm, 300); });
    mo.observe(document.documentElement || document, { childList: true, subtree: true });
    setTimeout(() => { try { mo.disconnect(); } catch (e) { } }, 20000);
  } catch (e) { }
})();
""";

    /// <summary>Builds the observer script for one browser view. The token is random metadata, never a secret.</summary>
    public static string BuildScript(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("A capture token is required.", nameof(token));
        return ScriptTemplate.Replace("__TOKEN__", JsonSerializer.Serialize(token), StringComparison.Ordinal);
    }

    /// <summary>Parses and bounds one page message. Wrong types, tokens, empty passwords and oversized values are ignored.</summary>
    public static bool TryParseMessage(string? json, string? expectedToken, out BrowserLoginMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(expectedToken)) return false;
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxMessageLength) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("token", out var token) || token.ValueKind != JsonValueKind.String
                || !string.Equals(token.GetString(), expectedToken, StringComparison.Ordinal)) return false;
            if (!root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return false;
            var typeName = type.GetString();
            if (typeName == LoginFormType)
            {
                message = new BrowserLoginMessage(BrowserLoginMessageKind.LoginForm, "", "");
                return true;
            }
            if (typeName != LoginSubmittedType) return false;
            var username = "";
            if (root.TryGetProperty("username", out var userEl))
            {
                if (userEl.ValueKind == JsonValueKind.String) username = (userEl.GetString() ?? "").Trim();
                else if (userEl.ValueKind != JsonValueKind.Null) return false;
            }
            if (username.Length > MaxUsernameLength) return false;
            if (!root.TryGetProperty("password", out var passEl) || passEl.ValueKind != JsonValueKind.String) return false;
            var password = passEl.GetString() ?? "";
            if (password.Length == 0 || password.Length > MaxPasswordLength) return false;
            message = new BrowserLoginMessage(BrowserLoginMessageKind.LoginSubmitted, username, password);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Only real http(s) pages may use the login observer. The origin saved or offered is always this sender URL's origin.</summary>
    public static bool IsHttpOrigin(string? senderUrl)
        => !string.IsNullOrWhiteSpace(senderUrl) && BrowserRules.TryGetOrigin(senderUrl, out _);

    /// <summary>A friendly, unique Vault profile name such as "alice @ example.com" or "example.com".</summary>
    public static string SuggestName(string? username, string? pageUrl, IEnumerable<string>? existingNames = null)
    {
        var host = BrowserRules.DisplayHost(pageUrl);
        if (string.IsNullOrWhiteSpace(host)) host = "web login";
        var user = (username ?? "").Trim();
        if (user.Length > 60) user = user[..60].TrimEnd();
        var baseName = user.Length > 0 ? $"{user} @ {host}" : host;
        if (baseName.Length > 180) baseName = baseName[..180].TrimEnd();
        var existing = new HashSet<string>((existingNames ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(baseName)) return baseName;
        for (var i = 2; i < 10_000; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!existing.Contains(candidate)) return candidate;
        }
        return baseName + " " + Guid.NewGuid().ToString("N")[..4];
    }
}
