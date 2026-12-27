// SessionCTRL terminal bridge. Hosts xterm.js inside WebView2 and talks to the WPF host with JSON messages.
// Host → page: init, out, opts, focus, clear, clearScrollback, reset, search, copy, selectAll, paste, write, fit, dump, zoom
// Page → host: ready, in, bin, resize, key, paste, copy, link, title, cwd, osc52, menu, focus, bell, dump
(function () {
  'use strict';

  const host = window.chrome && window.chrome.webview;
  const send = (msg) => { if (host) host.postMessage(msg); };

  let term = null;
  let fit = null;
  let search = null;
  let shortcuts = new Set();
  let copyOnSelect = false;
  let middleClickPaste = false;
  let pendingResize = 0;
  let zoomTimer = 0;

  function decode(b64) {
    const bin = atob(b64);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return bytes;
  }

  const codeNames = {
    Equal: 'OemPlus', Minus: 'OemMinus', Comma: 'OemComma', Period: 'OemPeriod', Slash: 'OemQuestion',
    Backquote: 'OemTilde', BracketLeft: 'OemOpenBrackets', BracketRight: 'OemCloseBrackets', Backslash: 'OemPipe',
    Semicolon: 'OemSemicolon', Quote: 'OemQuotes', Tab: 'Tab', Enter: 'Enter', Escape: 'Escape', Space: 'Space',
    PageUp: 'PageUp', PageDown: 'PageDown', Home: 'Home', End: 'End', Insert: 'Insert', Delete: 'Delete',
    ArrowLeft: 'Left', ArrowRight: 'Right', ArrowUp: 'Up', ArrowDown: 'Down', NumpadAdd: 'Add', NumpadSubtract: 'Subtract',
    Numpad0: 'D0', NumpadEnter: 'Enter',
  };

  function gestureOf(e) {
    let key;
    if (/^Key[A-Z]$/.test(e.code)) key = e.code.substring(3);
    else if (/^Digit[0-9]$/.test(e.code)) key = 'D' + e.code.substring(5);
    else if (/^F[0-9]{1,2}$/.test(e.code)) key = e.code;
    else key = codeNames[e.code];
    if (!key) return null;
    const parts = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');
    parts.push(key);
    return parts.join('+');
  }

  function themeFrom(o) {
    return o.theme || {};
  }

  function applyCssVars(o) {
    const t = themeFrom(o);
    const root = document.documentElement.style;
    root.setProperty('--bg', t.background || '#0f1117');
    root.setProperty('--fg', t.foreground || '#e6e9ef');
    root.setProperty('--panel', o.panel || '#1d2029');
    root.setProperty('--border', o.border || '#313644');
    root.setProperty('--accent', o.accent || '#4f8cff');
    root.setProperty('--muted', t.brightBlack || '#7b8494');
  }

  // ---------------- link status hint (bottom-left) ----------------
  const linkStatus = document.getElementById('link-status');

  function showLinkHint(uri) {
    if (!linkStatus) return;
    const text = String(uri || '');
    linkStatus.textContent = 'Ctrl+Click: open or copy link  ·  ' + (text.length > 120 ? text.substring(0, 120) + '…' : text);
    linkStatus.title = text;
    linkStatus.classList.remove('hidden');
  }

  function hideLinkHint() {
    if (linkStatus) linkStatus.classList.add('hidden');
  }

  // ---------------- zoom HUD (top-center, transient) ----------------
  const zoomHud = document.getElementById('zoom-hud');
  const zoomPercent = document.getElementById('zoom-percent');
  const zoomSize = document.getElementById('zoom-size');

  function showZoom(percent, fontSize) {
    if (!zoomHud) return;
    zoomPercent.textContent = percent + '%';
    zoomSize.textContent = fontSize ? 'Font ' + fontSize + ' pt' : '';
    zoomHud.classList.remove('hidden');
    zoomHud.classList.remove('fade');
    void zoomHud.offsetWidth;
    zoomHud.classList.add('show');
    clearTimeout(zoomTimer);
    zoomTimer = setTimeout(() => {
      zoomHud.classList.add('fade');
      zoomTimer = setTimeout(() => { zoomHud.classList.add('hidden'); zoomHud.classList.remove('show', 'fade'); }, 260);
    }, 1100);
  }

  // ---------------- request the native context menu ----------------
  function requestMenu() {
    if (!term) return;
    const buf = term.buffer.active;
    send({
      t: 'menu',
      selection: term.hasSelection(),
      scrollback: Math.max(0, buf.baseY || 0) > 0,
      content: buf.length > 0,
    });
  }

  function create(o) {
    applyCssVars(o);
    term = new Terminal({
      allowProposedApi: true,
      fontFamily: o.fontFamily,
      fontSize: o.fontSize,
      lineHeight: 1.12,
      scrollback: o.scrollback,
      cursorStyle: o.cursorStyle,
      cursorBlink: !o.reduceMotion,
      theme: themeFrom(o),
      allowTransparency: false,
      macOptionIsMeta: true,
      rightClickSelectsWord: false,
      convertEol: false,
      smoothScrollDuration: o.reduceMotion ? 0 : 80,
      screenReaderMode: !!o.screenReader,
      scrollOnUserInput: true,
      linkHandler: {
        allowNonHttpProtocols: false,
        activate: (ev, uri) => {
          if (ev && (ev.ctrlKey || ev.metaKey)) send({ t: 'link', url: uri });
        },
        hover: (ev, uri) => showLinkHint(uri),
        leave: () => hideLinkHint(),
      },
    });
    copyOnSelect = !!o.copyOnSelect;
    middleClickPaste = !!o.middleClickPaste;
    shortcuts = new Set(o.shortcuts || []);

    fit = new FitAddon.FitAddon();
    term.loadAddon(fit);
    search = new SearchAddon.SearchAddon();
    term.loadAddon(search);
    try {
      term.loadAddon(new Unicode11Addon.Unicode11Addon());
      term.unicode.activeVersion = '11';
    } catch (e) { /* optional */ }
    term.loadAddon(new WebLinksAddon.WebLinksAddon(
      (ev, uri) => { if (ev && (ev.ctrlKey || ev.metaKey)) send({ t: 'link', url: uri }); },
      { hover: (ev, uri) => showLinkHint(uri), leave: () => hideLinkHint() }));

    // OSC 7: working-directory reports (shown in the tab toolbar).
    try {
      term.parser.registerOscHandler(7, data => {
        send({ t: 'cwd', d: String(data || '').substring(0, 1024) });
        return true;
      });
    } catch (e) { /* optional */ }

    // OSC 52: remote clipboard writes (the host applies the confirmation policy; reads are denied).
    try {
      term.parser.registerOscHandler(52, data => {
        send({ t: 'osc52', d: String(data || '').substring(0, 300000) });
        return true;
      });
    } catch (e) { /* optional */ }

    term.open(document.getElementById('terminal'));
    fit.fit();

    term.onData(d => send({ t: 'in', d: d }));
    term.onBinary(d => send({ t: 'bin', d: btoa(d) }));
    term.onResize(s => send({ t: 'resize', cols: s.cols, rows: s.rows }));
    term.onTitleChange(title => send({ t: 'title', d: String(title).substring(0, 200) }));
    term.onBell(() => send({ t: 'bell' }));
    term.onSelectionChange(() => {
      if (copyOnSelect && term.hasSelection()) send({ t: 'copy', d: term.getSelection() });
    });
    term.textarea && term.textarea.addEventListener('focus', () => send({ t: 'focus' }));

    // Route paste through the host so it can warn about multi-line commands.
    term.textarea && term.textarea.addEventListener('paste', ev => {
      ev.preventDefault();
      ev.stopImmediatePropagation();
      send({ t: 'paste' });
    }, true);

    term.attachCustomKeyEventHandler(e => {
      if (e.type !== 'keydown') return true;
      const g = gestureOf(e);

      // Context-menu key and Shift+F10 open the same menu as right-click.
      if (e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) {
        requestMenu();
        e.preventDefault();
        return false;
      }

      // Terminal zoom: Ctrl+= (plus Ctrl+Shift+= and numpad +), Ctrl+-, Ctrl+0. Routed through the
      // app command registry so the palette/toolbar actions and customizable shortcuts stay in sync.
      let canonical = g;
      if (g === 'Ctrl+Shift+OemPlus' || g === 'Ctrl+Add') canonical = 'Ctrl+OemPlus';
      else if (g === 'Ctrl+Shift+OemMinus' || g === 'Ctrl+Subtract') canonical = 'Ctrl+OemMinus';
      if (canonical && (canonical === 'Ctrl+OemPlus' || canonical === 'Ctrl+OemMinus' || canonical === 'Ctrl+D0')
          && (shortcuts.has(canonical) || (g && shortcuts.has(g)))) {
        send({ t: 'key', g: canonical });
        e.preventDefault();
        return false;
      }

      // Scrollback navigation (Shift+PageUp/PageDown, Ctrl+Shift+Home/End, Ctrl+Shift+Up/Down).
      if (g === 'Shift+PageUp') { term.scrollPages(-1); e.preventDefault(); return false; }
      if (g === 'Shift+PageDown') { term.scrollPages(1); e.preventDefault(); return false; }
      if (g === 'Ctrl+Shift+Home') { term.scrollToTop(); e.preventDefault(); return false; }
      if (g === 'Ctrl+Shift+End') { term.scrollToBottom(); e.preventDefault(); return false; }
      if (g === 'Ctrl+Shift+Up') { term.scrollLines(-1); e.preventDefault(); return false; }
      if (g === 'Ctrl+Shift+Down') { term.scrollLines(1); e.preventDefault(); return false; }

      // Copy / paste shortcuts. Without a selection Ctrl+C passes through to the remote shell (SIGINT).
      if (g === 'Ctrl+Shift+C' || g === 'Ctrl+Insert') {
        if (term.hasSelection()) send({ t: 'copy', d: term.getSelection() });
        e.preventDefault();
        return false;
      }
      if (g === 'Ctrl+C' && term.hasSelection()) {
        send({ t: 'copy', d: term.getSelection() });
        term.clearSelection();
        e.preventDefault();
        return false;
      }
      if (g === 'Ctrl+Shift+V' || g === 'Shift+Insert' || g === 'Ctrl+V') {
        send({ t: 'paste' });
        e.preventDefault();
        return false;
      }
      if (g === 'Ctrl+Shift+F') { openSearch(); e.preventDefault(); return false; }
      if (g === 'Ctrl+Shift+A') { term.selectAll(); e.preventDefault(); return false; }
      if (g && shortcuts.has(g)) {
        send({ t: 'key', g: g });
        e.preventDefault();
        return false;
      }
      return true;
    });

    const container = document.getElementById('terminal');

    // Right-click opens the terminal context menu (Copy, Paste, Select all, Find, Clear scrollback,
    // Reset, Save output, Split) rendered as a native accessible menu by the host.
    container.addEventListener('contextmenu', ev => {
      ev.preventDefault();
      ev.stopPropagation();
      send({ t: 'focus' });
      requestMenu();
    }, true);

    // Middle-click paste is opt-in (Settings › Terminal). Always swallow the browser autoscroll.
    container.addEventListener('mousedown', ev => {
      if (ev.button !== 1) return;
      ev.preventDefault();
      if (middleClickPaste) {
        send({ t: 'focus' });
        send({ t: 'paste' });
      }
    }, true);

    new ResizeObserver(() => {
      cancelAnimationFrame(pendingResize);
      pendingResize = requestAnimationFrame(() => { try { fit.fit(); } catch (e) { } });
    }).observe(container);

    send({ t: 'ready', cols: term.cols, rows: term.rows });
    term.focus();
  }

  function applyOptions(o) {
    if (!term) return;
    applyCssVars(o);
    const fontChanged = term.options.fontSize !== o.fontSize || term.options.fontFamily !== o.fontFamily;
    term.options.fontFamily = o.fontFamily;
    term.options.fontSize = o.fontSize;
    term.options.theme = themeFrom(o);
    term.options.cursorStyle = o.cursorStyle;
    term.options.cursorBlink = !o.reduceMotion;
    term.options.scrollback = o.scrollback;
    term.options.screenReaderMode = !!o.screenReader;
    term.options.smoothScrollDuration = o.reduceMotion ? 0 : 80;
    copyOnSelect = !!o.copyOnSelect;
    middleClickPaste = !!o.middleClickPaste;
    shortcuts = new Set(o.shortcuts || []);
    try { fit.fit(); } catch (e) { }
    if (fontChanged) {
      requestAnimationFrame(() => { try { fit.fit(); } catch (e) { } });
    }
  }

  // ---------------- search ----------------
  const bar = document.getElementById('search');
  const input = document.getElementById('search-input');
  const count = document.getElementById('search-count');
  const caseBox = document.getElementById('search-case');
  const regexBox = document.getElementById('search-regex');

  function searchOptions() {
    return {
      caseSensitive: caseBox.checked,
      regex: regexBox.checked,
      decorations: { matchOverviewRuler: '#d6a300', activeMatchColorOverviewRuler: '#ff8c00', matchBackground: '#6b5600', activeMatchBackground: '#a86b00' },
    };
  }

  function openSearch() {
    if (!term) return;
    bar.classList.remove('hidden');
    const sel = term.hasSelection() ? term.getSelection() : '';
    if (sel && sel.indexOf('\n') < 0) input.value = sel;
    input.focus();
    input.select();
    if (input.value) search.findNext(input.value, searchOptions());
  }

  function closeSearch() {
    bar.classList.add('hidden');
    search && search.clearDecorations();
    term && term.focus();
  }

  input.addEventListener('keydown', e => {
    if (e.key === 'Enter') { e.preventDefault(); e.shiftKey ? search.findPrevious(input.value, searchOptions()) : search.findNext(input.value, searchOptions()); }
    else if (e.key === 'Escape') { e.preventDefault(); closeSearch(); }
  });
  input.addEventListener('input', () => { if (input.value) search.findNext(input.value, { ...searchOptions(), incremental: true }); else { search.clearDecorations(); count.textContent = ''; } });
  document.getElementById('search-next').addEventListener('click', () => search.findNext(input.value, searchOptions()));
  document.getElementById('search-prev').addEventListener('click', () => search.findPrevious(input.value, searchOptions()));
  document.getElementById('search-close').addEventListener('click', closeSearch);
  [caseBox, regexBox].forEach(b => b.addEventListener('change', () => { if (input.value) search.findNext(input.value, searchOptions()); }));

  function hookSearchResults() {
    if (search && search.onDidChangeResults) {
      search.onDidChangeResults(r => {
        count.textContent = r.resultCount === 0 ? 'No results' : (r.resultIndex >= 0 ? (r.resultIndex + 1) + ' of ' + r.resultCount : r.resultCount + ' found');
      });
    }
  }

  // ---------------- host messages ----------------
  if (host) {
    host.addEventListener('message', ev => {
      const m = ev.data;
      if (!m || typeof m !== 'object') return;
      switch (m.t) {
        case 'init': if (!term) { create(m.opts); hookSearchResults(); } break;
        case 'out': term && term.write(decode(m.d)); break;
        case 'write': term && term.write(String(m.d)); break;
        case 'opts': applyOptions(m.opts); break;
        case 'focus': term && term.focus(); break;
        case 'clear': term && term.clear(); break;
        case 'clearScrollback': term && term.write('\x1b[3J'); break;
        case 'reset': term && term.reset(); break;
        case 'search': term && openSearch(); break;
        case 'selectAll': term && term.selectAll(); break;
        case 'copy': if (term && term.hasSelection()) send({ t: 'copy', d: term.getSelection() }); break;
        case 'paste': if (term) { term.paste(String(m.d)); if (m.enter) send({ t: 'in', d: '\r' }); term.focus(); } break;
        case 'fit': try { fit && fit.fit(); } catch (e) { } break;
        case 'zoom': showZoom(m.percent, m.fontSize); break;
        case 'dump': {
          // Plain text of the whole buffer (scrollback + screen); wrapped rows are joined back into one line.
          const lines = [];
          if (term) {
            const b = term.buffer.active;
            let cur = '';
            for (let i = 0; i < b.length; i++) {
              const line = b.getLine(i);
              if (!line) continue;
              const text = line.translateToString(true);
              if (line.isWrapped) cur += text;
              else { if (i > 0) lines.push(cur); cur = text; }
            }
            lines.push(cur);
            while (lines.length && lines[lines.length - 1].trim() === '') lines.pop();
          }
          send({ t: 'dump', id: m.id, d: lines.join('\r\n') });
          break;
        }
      }
    });
    send({ t: 'loaded' });
  }
})();
