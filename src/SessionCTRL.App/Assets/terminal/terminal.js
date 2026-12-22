// SessionCTRL terminal bridge. Hosts xterm.js inside WebView2 and talks to the WPF host with JSON messages.
// Host → page: init, out, opts, focus, clear, search, copy, selectAll, write, reset
// Page → host: ready, in, resize, key, paste, copy, link, title, focus, bell
(function () {
  'use strict';

  const host = window.chrome && window.chrome.webview;
  const send = (msg) => { if (host) host.postMessage(msg); };

  let term = null;
  let fit = null;
  let search = null;
  let shortcuts = new Set();
  let copyOnSelect = false;
  let pendingResize = 0;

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
    });
    copyOnSelect = !!o.copyOnSelect;
    shortcuts = new Set(o.shortcuts || []);

    fit = new FitAddon.FitAddon();
    term.loadAddon(fit);
    search = new SearchAddon.SearchAddon();
    term.loadAddon(search);
    try {
      term.loadAddon(new Unicode11Addon.Unicode11Addon());
      term.unicode.activeVersion = '11';
    } catch (e) { /* optional */ }
    term.loadAddon(new WebLinksAddon.WebLinksAddon((ev, uri) => {
      if (ev.ctrlKey) send({ t: 'link', url: uri });
    }));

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

    document.getElementById('terminal').addEventListener('contextmenu', ev => {
      ev.preventDefault();
      if (term.hasSelection()) {
        send({ t: 'copy', d: term.getSelection() });
        term.clearSelection();
      } else {
        send({ t: 'paste' });
      }
    });

    new ResizeObserver(() => {
      cancelAnimationFrame(pendingResize);
      pendingResize = requestAnimationFrame(() => { try { fit.fit(); } catch (e) { } });
    }).observe(document.getElementById('terminal'));

    send({ t: 'ready', cols: term.cols, rows: term.rows });
    term.focus();
  }

  function applyOptions(o) {
    if (!term) return;
    applyCssVars(o);
    term.options.fontFamily = o.fontFamily;
    term.options.fontSize = o.fontSize;
    term.options.theme = themeFrom(o);
    term.options.cursorStyle = o.cursorStyle;
    term.options.cursorBlink = !o.reduceMotion;
    term.options.scrollback = o.scrollback;
    term.options.screenReaderMode = !!o.screenReader;
    copyOnSelect = !!o.copyOnSelect;
    shortcuts = new Set(o.shortcuts || []);
    try { fit.fit(); } catch (e) { }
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
    bar.classList.remove('hidden');
    const sel = term && term.hasSelection() ? term.getSelection() : '';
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
        case 'reset': term && term.reset(); break;
        case 'search': term && openSearch(); break;
        case 'selectAll': term && term.selectAll(); break;
        case 'copy': if (term && term.hasSelection()) send({ t: 'copy', d: term.getSelection() }); break;
        case 'paste': if (term) { term.paste(String(m.d)); if (m.enter) send({ t: 'in', d: '\r' }); term.focus(); } break;
        case 'fit': try { fit && fit.fit(); } catch (e) { } break;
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
