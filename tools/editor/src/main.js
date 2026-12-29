// SessionCTRL in-app text editor front end (CodeMirror 6, bundled locally by tools/editor/build.mjs).
// The WPF host talks to this page through window.chrome.webview.postMessage only; the page has no network access.
import { EditorState, Compartment, StateEffect, StateField, RangeSetBuilder } from "@codemirror/state";
import {
  EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter, highlightSpecialChars,
  drawSelection, dropCursor, rectangularSelection, crosshairCursor, Decoration, ViewPlugin, showPanel,
} from "@codemirror/view";
import { defaultKeymap, history, historyKeymap, indentWithTab, undo, redo, undoDepth, redoDepth } from "@codemirror/commands";
import { searchKeymap, highlightSelectionMatches, search, openSearchPanel } from "@codemirror/search";
import {
  syntaxHighlighting, HighlightStyle, bracketMatching, indentOnInput, foldGutter, foldKeymap, indentUnit, StreamLanguage,
} from "@codemirror/language";
import { closeBrackets, closeBracketsKeymap, autocompletion, completionKeymap } from "@codemirror/autocomplete";
import { tags as t } from "@lezer/highlight";

import { javascript } from "@codemirror/lang-javascript";
import { json } from "@codemirror/lang-json";
import { xml } from "@codemirror/lang-xml";
import { html } from "@codemirror/lang-html";
import { css } from "@codemirror/lang-css";
import { python } from "@codemirror/lang-python";
import { markdown } from "@codemirror/lang-markdown";
import { sql } from "@codemirror/lang-sql";
import { yaml } from "@codemirror/lang-yaml";
import { cpp } from "@codemirror/lang-cpp";
import { java } from "@codemirror/lang-java";
import { php } from "@codemirror/lang-php";
import { rust } from "@codemirror/lang-rust";
import { go } from "@codemirror/lang-go";
import { shell } from "@codemirror/legacy-modes/mode/shell";
import { powerShell } from "@codemirror/legacy-modes/mode/powershell";
import { properties } from "@codemirror/legacy-modes/mode/properties";
import { toml } from "@codemirror/legacy-modes/mode/toml";
import { dockerFile } from "@codemirror/legacy-modes/mode/dockerfile";
import { ruby } from "@codemirror/legacy-modes/mode/ruby";
import { lua } from "@codemirror/legacy-modes/mode/lua";
import { perl } from "@codemirror/legacy-modes/mode/perl";
import { swift } from "@codemirror/legacy-modes/mode/swift";
import { csharp } from "@codemirror/legacy-modes/mode/clike";

const host = window.chrome && window.chrome.webview;
const post = (msg) => { try { if (host) host.postMessage(msg); } catch (_) { /* host disposed */ } };
const sendCommand = (name, extra) => post(Object.assign({ t: "command", name }, extra || {}));

// ------------------------------------------------------------------ languages

function languageExtension(id) {
  switch (id) {
    case "csharp": return StreamLanguage.define(csharp);
    case "json": return json();
    case "xml": return xml();
    case "yaml": return yaml();
    case "ini": return StreamLanguage.define(properties);
    case "toml": return StreamLanguage.define(toml);
    case "powershell": return StreamLanguage.define(powerShell);
    case "shell": return StreamLanguage.define(shell);
    case "python": return python();
    case "javascript": return javascript({ jsx: true });
    case "typescript": return javascript({ jsx: true, typescript: true });
    case "html": return html();
    case "css": return css();
    case "markdown": return markdown();
    case "sql": return sql();
    case "cpp": return cpp();
    case "java": return java();
    case "php": return php();
    case "rust": return rust();
    case "go": return go();
    case "ruby": return StreamLanguage.define(ruby);
    case "lua": return StreamLanguage.define(lua);
    case "perl": return StreamLanguage.define(perl);
    case "swift": return StreamLanguage.define(swift);
    case "dockerfile": return StreamLanguage.define(dockerFile);
    default: return [];
  }
}

// ------------------------------------------------------------------ highlight & theme

const highlightStyle = HighlightStyle.define([
  { tag: [t.comment, t.lineComment, t.blockComment, t.docComment], color: "var(--cm-comment)", fontStyle: "italic" },
  { tag: [t.keyword, t.controlKeyword, t.moduleKeyword, t.operatorKeyword, t.definitionKeyword, t.modifier], color: "var(--cm-keyword)" },
  { tag: [t.string, t.special(t.string), t.regexp, t.character, t.escape], color: "var(--cm-string)" },
  { tag: [t.number, t.integer, t.float, t.bool, t.null, t.atom], color: "var(--cm-number)" },
  { tag: [t.variableName, t.definition(t.variableName)], color: "var(--cm-variable)" },
  { tag: [t.function(t.variableName), t.function(t.propertyName), t.function(t.definition(t.variableName)), t.labelName, t.macroName], color: "var(--cm-function)" },
  { tag: [t.typeName, t.className, t.namespace, t.standard(t.typeName), t.standard(t.variableName)], color: "var(--cm-type)" },
  { tag: [t.tagName, t.standard(t.tagName)], color: "var(--cm-tag)" },
  { tag: [t.attributeName, t.propertyName, t.definition(t.propertyName)], color: "var(--cm-attribute)" },
  { tag: [t.meta, t.processingInstruction, t.documentMeta, t.annotation], color: "var(--cm-meta)" },
  { tag: [t.operator, t.punctuation, t.bracket, t.separator, t.derefOperator], color: "var(--cm-operator)" },
  { tag: [t.heading], color: "var(--cm-heading)", fontWeight: "700" },
  { tag: [t.emphasis], fontStyle: "italic" },
  { tag: [t.strong], fontWeight: "700" },
  { tag: [t.strikethrough], textDecoration: "line-through" },
  { tag: [t.link, t.url], color: "var(--cm-link)", textDecoration: "underline" },
  { tag: [t.quote], color: "var(--cm-comment)" },
  { tag: [t.invalid], color: "var(--cm-invalid)" },
]);

const editorTheme = EditorView.theme({
  "&": { height: "100%", backgroundColor: "var(--cm-bg)", color: "var(--cm-fg)", fontSize: "var(--cm-font-size)" },
  "&.cm-focused": { outline: "none" },
  ".cm-scroller": { fontFamily: "var(--cm-font-family)", lineHeight: "1.55", overflow: "auto" },
  ".cm-content": { caretColor: "var(--cm-cursor)", padding: "10px 0 24px" },
  ".cm-line": { padding: "0 14px 0 8px" },
  ".cm-gutters": { backgroundColor: "var(--cm-gutter-bg)", color: "var(--cm-gutter-fg)", border: "none", borderRight: "1px solid var(--cm-gutter-border)" },
  ".cm-lineNumbers .cm-gutterElement": { padding: "0 10px 0 14px", minWidth: "42px" },
  ".cm-activeLine": { backgroundColor: "var(--cm-active-line)" },
  ".cm-activeLineGutter": { backgroundColor: "var(--cm-active-gutter)", color: "var(--cm-gutter-active)" },
  "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection": { backgroundColor: "var(--cm-selection) !important" },
  "&.cm-focused > .cm-scroller > .cm-cursorLayer .cm-cursor": { borderLeftColor: "var(--cm-cursor)" },
  ".cm-selectionMatch": { backgroundColor: "var(--cm-match)", outline: "1px solid var(--cm-match-border)", borderRadius: "2px" },
  ".cm-searchMatch": { backgroundColor: "var(--cm-match)", outline: "1px solid var(--cm-match-border)", borderRadius: "2px" },
  ".cm-searchMatch.cm-searchMatch-selected": { backgroundColor: "var(--cm-match-selected)", outline: "1px solid var(--cm-accent)" },
  ".cm-matchingBracket, &.cm-focused .cm-matchingBracket": { backgroundColor: "var(--cm-bracket)", outline: "1px solid var(--cm-match-border)" },
  ".cm-nonmatchingBracket": { color: "var(--cm-invalid)" },
  ".cm-foldGutter .cm-gutterElement": { color: "var(--cm-gutter-fg)", cursor: "pointer", padding: "0 4px" },
  ".cm-foldPlaceholder": { backgroundColor: "var(--cm-panel-bg)", border: "1px solid var(--cm-border)", color: "var(--cm-muted)", padding: "0 5px", borderRadius: "4px", margin: "0 2px" },
  ".cm-panels": { backgroundColor: "var(--cm-panel-bg)", color: "var(--cm-panel-fg)", borderColor: "var(--cm-border)" },
  ".cm-panels.cm-panels-top": { borderBottom: "1px solid var(--cm-border)" },
  ".cm-panels.cm-panels-bottom": { borderTop: "1px solid var(--cm-border)" },
  ".cm-panel.cm-search": { padding: "6px 34px 6px 8px", fontFamily: "var(--cm-ui-font)", fontSize: "12px", lineHeight: "1.8" },
  ".cm-panel.cm-search input[type=text]": { backgroundColor: "var(--cm-input-bg)", color: "var(--cm-fg)", border: "1px solid var(--cm-border)", borderRadius: "6px", padding: "3px 8px", fontSize: "12px", fontFamily: "inherit", outline: "none" },
  ".cm-panel.cm-search input[type=text]:focus": { borderColor: "var(--cm-accent)" },
  ".cm-panel.cm-search label": { color: "var(--cm-muted)", fontSize: "11.5px" },
  ".cm-panel.cm-search [name=close]": { color: "var(--cm-muted)", fontSize: "17px", right: "8px", top: "4px", cursor: "pointer" },
  ".cm-button": { backgroundImage: "none", backgroundColor: "var(--cm-button-bg)", color: "var(--cm-fg)", border: "1px solid var(--cm-border)", borderRadius: "6px", padding: "2px 9px", fontSize: "12px", fontFamily: "inherit", cursor: "pointer" },
  ".cm-button:hover": { backgroundColor: "var(--cm-button-hover)" },
  ".cm-goto-panel": { display: "flex", alignItems: "center", gap: "6px", padding: "6px 8px", fontFamily: "var(--cm-ui-font)", fontSize: "12px", flexWrap: "wrap" },
  ".cm-goto-panel label": { color: "var(--cm-muted)" },
  ".cm-goto-panel input": { backgroundColor: "var(--cm-input-bg)", color: "var(--cm-fg)", border: "1px solid var(--cm-border)", borderRadius: "6px", padding: "3px 8px", fontSize: "12px", fontFamily: "inherit", width: "110px", outline: "none" },
  ".cm-goto-panel input:focus": { borderColor: "var(--cm-accent)" },
  ".cm-goto-panel .cm-goto-error": { color: "var(--cm-invalid)", fontSize: "11.5px" },
  ".cm-tooltip": { backgroundColor: "var(--cm-panel-bg)", color: "var(--cm-panel-fg)", border: "1px solid var(--cm-border)", borderRadius: "8px", boxShadow: "0 6px 22px rgba(0,0,0,.28)" },
  ".cm-tooltip-autocomplete ul li[aria-selected]": { backgroundColor: "var(--cm-accent)", color: "var(--cm-accent-fg)" },
  ".cm-tooltip-autocomplete ul li": { fontFamily: "var(--cm-font-family)", fontSize: "12.5px" },
  ".cm-completionIcon": { opacity: ".7" },
});

const syntaxPalettes = {
  dark: {
    comment: "#8B98A9", keyword: "#C792EA", string: "#C3E88D", number: "#F78C6C", variable: "#E6EDF3",
    function: "#82AAFF", type: "#FFCB6B", tag: "#F07178", attribute: "#FFCB6B", meta: "#89DDFF",
    operator: "#89DDFF", heading: "#82AAFF", link: "#7FD4FF", invalid: "#FF5370",
  },
  light: {
    comment: "#5C6B7A", keyword: "#7C3AED", string: "#1A7F37", number: "#B45309", variable: "#1F2328",
    function: "#0B5FBE", type: "#8A4B08", tag: "#B42318", attribute: "#8A4B08", meta: "#0E7490",
    operator: "#0E7490", heading: "#0B5FBE", link: "#0B63CE", invalid: "#C62828",
  },
};

const prefs = {
  wrap: false,
  direction: "auto",
  fontSize: 14,
  fontFamily: 'Cascadia Mono, Consolas, "Courier New", "Segoe UI", Arial, monospace',
  uiFontFamily: '"Segoe UI Variable Text", "Segoe UI", Arial, sans-serif',
  indentMode: "spaces",
  indentSize: 4,
};

function applyTheme(o) {
  if (!o) return;
  const r = document.documentElement.style;
  const set = (k, v) => { if (v) r.setProperty(k, v); };
  const alpha = (hex, a) => /^#[0-9a-fA-F]{6}$/.test(hex) ? hex + a : hex;
  set("--cm-bg", o.bg);
  set("--cm-fg", o.fg);
  set("--cm-muted", o.muted);
  set("--cm-gutter-bg", o.gutterBg || o.bg);
  set("--cm-gutter-fg", o.gutterFg || o.muted);
  set("--cm-gutter-active", o.fg);
  set("--cm-gutter-border", o.border);
  set("--cm-active-line", o.activeLine);
  set("--cm-active-gutter", o.activeGutter);
  set("--cm-selection", o.selection || alpha(o.accent, "55"));
  set("--cm-cursor", o.cursor || o.accent);
  set("--cm-accent", o.accent);
  set("--cm-accent-fg", o.accentFg || "#ffffff");
  set("--cm-match", o.match || alpha(o.warning || "#E8B84B", "44"));
  set("--cm-match-border", o.matchBorder || alpha(o.warning || "#E8B84B", "99"));
  set("--cm-match-selected", o.matchSelected || alpha(o.warning || "#E8B84B", "99"));
  set("--cm-bracket", o.bracket || alpha(o.accent, "33"));
  set("--cm-border", o.border);
  set("--cm-panel-bg", o.panelBg || o.bg);
  set("--cm-panel-fg", o.fg);
  set("--cm-input-bg", o.inputBg || o.bg);
  set("--cm-button-bg", o.buttonBg || o.bg);
  set("--cm-button-hover", o.buttonHover || o.border);
  set("--cm-font-size", prefs.fontSize + "px");
  set("--cm-font-family", prefs.fontFamily);
  set("--cm-ui-font", prefs.uiFontFamily);
  const syn = o.dark ? syntaxPalettes.dark : syntaxPalettes.light;
  for (const [k, v] of Object.entries(syn)) set("--cm-" + k, o.syntax && o.syntax[k] ? o.syntax[k] : v);
  document.body.classList.toggle("cm-dark", !!o.dark);
  if (web != null) {
    try { web.style.backgroundColor = o.bg || ""; } catch (_) { }
  }
}

// ------------------------------------------------------------------ compartments

const languageConf = new Compartment();
const wrapConf = new Compartment();
const dirConf = new Compartment();
const indentConf = new Compartment();

function wrapExtension() { return prefs.wrap ? EditorView.lineWrapping : []; }

function indentExtension() {
  const unit = prefs.indentMode === "tabs" ? "\t" : " ".repeat(Math.max(1, prefs.indentSize || 4));
  return [indentUnit.of(unit), EditorState.tabSize.of(Math.max(1, prefs.indentSize || 4))];
}

// Auto (per line): every visible line gets dir="auto" and CSS unicode-bidi: plaintext, so the browser resolves
// each line's base direction from its first strong character (Hebrew/Arabic -> RTL, English -> LTR). Enabling
// CodeMirror's perLineTextDirection makes cursor movement, selection and search highlights follow those lines.
function buildAutoDir(view) {
  const b = new RangeSetBuilder();
  const doc = view.state.doc;
  let last = -1;
  for (const range of view.visibleRanges) {
    let pos = range.from;
    while (pos <= range.to) {
      const line = doc.lineAt(pos);
      if (line.from !== last) {
        b.add(line.from, line.from, Decoration.line({ attributes: { dir: "auto" } }));
        last = line.from;
      }
      if (line.to >= doc.length) break;
      pos = line.to + 1;
    }
  }
  return b.finish();
}

const autoDirPlugin = ViewPlugin.fromClass(class {
  constructor(view) { this.decorations = buildAutoDir(view); }
  update(u) {
    if (u.docChanged || u.viewportChanged || u.transactions.some((tr) => tr.reconfigured)) this.decorations = buildAutoDir(u.view);
  }
}, { decorations: (v) => v.decorations });

function directionExtension() {
  if (prefs.direction === "rtl") return [EditorView.contentAttributes.of({ dir: "rtl" }), EditorView.perLineTextDirection.of(false)];
  if (prefs.direction === "ltr") return [EditorView.contentAttributes.of({ dir: "ltr" }), EditorView.perLineTextDirection.of(false)];
  return [EditorView.contentAttributes.of({ dir: "ltr" }), EditorView.perLineTextDirection.of(true), autoDirPlugin];
}

function chromeExtensions(languageId) {
  return [
    wrapConf.of(wrapExtension()),
    dirConf.of(directionExtension()),
    indentConf.of(indentExtension()),
    languageConf.of(languageExtension(languageId)),
  ];
}

// ------------------------------------------------------------------ go-to-line panel

const setGotoOpen = StateEffect.define();

function gotoPanel(view) {
  const input = document.createElement("input");
  input.type = "text";
  input.className = "cm-goto";
  input.placeholder = "Line number";
  input.setAttribute("aria-label", "Line number");
  input.setAttribute("inputmode", "numeric");
  input.dir = "ltr";
  const label = document.createElement("label");
  label.textContent = "Go to line";
  const go = document.createElement("button");
  go.type = "button";
  go.className = "cm-button";
  go.textContent = "Go";
  const cancel = document.createElement("button");
  cancel.type = "button";
  cancel.className = "cm-button";
  cancel.textContent = "Cancel";
  const error = document.createElement("span");
  error.className = "cm-goto-error";
  const dom = document.createElement("div");
  dom.className = "cm-panel cm-goto-panel";
  dom.setAttribute("role", "search");
  dom.setAttribute("aria-label", "Go to line");
  dom.append(label, input, go, cancel, error);

  const close = () => { view.dispatch({ effects: setGotoOpen.of(false) }); view.focus(); };
  const submit = () => {
    const n = parseInt(input.value.trim(), 10);
    if (!Number.isFinite(n)) { error.textContent = "Enter a line number"; input.focus(); return; }
    const total = view.state.doc.lines;
    const target = view.state.doc.line(Math.max(1, Math.min(total, n)));
    view.dispatch({
      selection: { anchor: target.from },
      effects: [setGotoOpen.of(false), EditorView.scrollIntoView(target.from, { y: "center" })],
    });
    view.focus();
  };
  go.addEventListener("click", submit);
  cancel.addEventListener("click", close);
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); submit(); }
    else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); close(); }
  });
  return { dom, mount() { input.focus(); input.select(); } };
}

const gotoField = StateField.define({
  create: () => false,
  update(value, tr) {
    for (const e of tr.effects) if (e.is(setGotoOpen)) value = e.value;
    return value;
  },
  provide: (f) => showPanel.from(f, (open) => (open ? gotoPanel : null)),
});

// ------------------------------------------------------------------ keymaps and state

const hostKeymap = keymap.of([
  { key: "Mod-g", preventDefault: true, run: (view) => { view.dispatch({ effects: setGotoOpen.of(true) }); return true; } },
]);

function baseExtensions(languageId) {
  return [
    lineNumbers(),
    highlightActiveLineGutter(),
    highlightSpecialChars(),
    history(),
    foldGutter(),
    drawSelection(),
    dropCursor(),
    EditorState.allowMultipleSelections.of(true),
    indentOnInput(),
    bracketMatching(),
    closeBrackets(),
    autocompletion({ activateOnTyping: true, maxRenderedOptions: 60 }),
    rectangularSelection(),
    crosshairCursor(),
    highlightActiveLine(),
    highlightSelectionMatches(),
    search({ top: true }),
    gotoField,
    hostKeymap,
    keymap.of([
      ...closeBracketsKeymap,
      ...defaultKeymap,
      ...searchKeymap,
      ...historyKeymap,
      ...foldKeymap,
      ...completionKeymap,
      indentWithTab,
    ]),
    syntaxHighlighting(highlightStyle),
    editorTheme,
    chromeExtensions(languageId),
  ];
}

// ------------------------------------------------------------------ documents and view

/** id -> { state, savedText, language, dirty } */
const docs = new Map();
let activeId = null;
let web = null;

const view = new EditorView({
  state: EditorState.create({ doc: "", extensions: [EditorView.editable.of(false), editorTheme] }),
  parent: document.getElementById("editor"),
});
web = document.getElementById("editor");

function createState(text, languageId) {
  return EditorState.create({ doc: text, extensions: [...baseExtensions(languageId), EditorView.updateListener.of(onUpdate)] });
}

function computeDirty(entry, doc) {
  if (entry.savedText == null) return true;
  if (doc.length !== entry.savedText.length) return true;
  return doc.toString() !== entry.savedText;
}

function onUpdate(u) {
  // The update listener is shared by all document states; activeId identifies which document is in the view.
  if (activeId == null) return;
  const entry = docs.get(activeId);
  if (!entry) return;
  if (u.docChanged || u.selectionSet || u.focusChanged) {
    entry.state = u.state;
    entry.dirty = computeDirty(entry, u.state.doc);
    reportState();
  }
}

function reportState() {
  if (activeId == null) return;
  const entry = docs.get(activeId);
  if (!entry) return;
  const state = view.state;
  const head = state.selection.main.head;
  const line = state.doc.lineAt(head);
  reportFor(activeId, entry, state, head, line);
}

function reportFor(id, entry, state, head, line) {
  post({
    t: "state", id,
    line: line.number, col: head - line.from + 1, lines: state.doc.lines,
    selected: Math.abs(state.selection.main.to - state.selection.main.from),
    dirty: entry.dirty, canUndo: undoDepth(state) > 0, canRedo: redoDepth(state) > 0,
  });
}

function activate(id) {
  const entry = docs.get(id);
  if (!entry) return;
  if (activeId && docs.has(activeId)) docs.get(activeId).state = view.state;
  activeId = id;
  view.setState(entry.state);
  // Global preferences (wrap, per-line direction, indentation, language) may have changed while this document was hidden.
  view.dispatch({
    effects: [
      wrapConf.reconfigure(wrapExtension()),
      dirConf.reconfigure(directionExtension()),
      indentConf.reconfigure(indentExtension()),
      languageConf.reconfigure(languageExtension(entry.language)),
    ],
  });
  entry.state = view.state;
  entry.dirty = computeDirty(entry, view.state.doc);
  view.focus();
  reportState();
}

function openDoc(m) {
  if (docs.has(m.id)) docs.delete(m.id);
  const entry = {
    state: createState(m.text || "", m.language || "plaintext"),
    savedText: m.text || "",
    language: m.language || "plaintext",
    dirty: false,
  };
  docs.set(m.id, entry);
  if (m.active) activate(m.id);
}

function closeDoc(id) {
  if (activeId === id) activeId = null;
  docs.delete(id);
}

function replaceText(id, text) {
  const entry = docs.get(id);
  if (!entry) return;
  entry.state = createState(text || "", entry.language);
  entry.savedText = text || "";
  entry.dirty = false;
  if (activeId === id) {
    view.setState(entry.state);
    view.dispatch({
      effects: [
        wrapConf.reconfigure(wrapExtension()),
        dirConf.reconfigure(directionExtension()),
        indentConf.reconfigure(indentExtension()),
        languageConf.reconfigure(languageExtension(entry.language)),
      ],
    });
    entry.state = view.state;
    view.focus();
    reportState();
  }
}

function applyPrefs(next) {
  if (!next) return;
  Object.assign(prefs, next);
  const r = document.documentElement.style;
  r.setProperty("--cm-font-size", prefs.fontSize + "px");
  r.setProperty("--cm-font-family", prefs.fontFamily);
  r.setProperty("--cm-ui-font", prefs.uiFontFamily);
  if (activeId && docs.has(activeId)) {
    view.dispatch({
      effects: [
        wrapConf.reconfigure(wrapExtension()),
        dirConf.reconfigure(directionExtension()),
        indentConf.reconfigure(indentExtension()),
      ],
    });
    const entry = docs.get(activeId);
    entry.state = view.state;
  }
}

function handleCommand(m) {
  switch ((m.name || "").toLowerCase()) {
    case "undo": undo(view); view.focus(); break;
    case "redo": redo(view); view.focus(); break;
    case "find": openSearchPanel(view); break;
    case "goto": view.dispatch({ effects: setGotoOpen.of(true) }); break;
  }
}

const pendingText = new Map();

// Host -> page messages
if (host) host.addEventListener("message", (event) => {
  let m = event.data;
  if (typeof m === "string") { try { m = JSON.parse(m); } catch (_) { return; } }
  if (!m || typeof m !== "object") return;
  switch (m.t) {
    case "theme": applyTheme(m.opts); break;
    case "prefs": applyPrefs(m.prefs); break;
    case "docOpen": openDoc(m); break;
    case "docActivate": activate(m.id); break;
    case "docClose": closeDoc(m.id); break;
    case "setText": replaceText(m.id, m.text); break;
    case "markSaved": {
      const e = docs.get(m.id);
      if (e) { e.savedText = m.text == null ? e.state.doc.toString() : m.text; e.dirty = false; view.dispatch({ effects: [] }); if (m.id === activeId) reportState(); }
      break;
    }
    case "setLanguage": {
      const e = docs.get(m.id);
      if (!e) break;
      e.language = m.language || "plaintext";
      if (m.id === activeId) {
        view.dispatch({ effects: languageConf.reconfigure(languageExtension(e.language)) });
        e.state = view.state;
      }
      break;
    }
    case "getText": {
      const e = docs.get(m.id);
      if (e) post({ t: "text", reqId: m.reqId, text: (m.id === activeId ? view.state : e.state).doc.toString() });
      else post({ t: "text", reqId: m.reqId, text: null });
      break;
    }
    case "cmd": handleCommand(m); break;
    case "focus": view.focus(); break;
    default: break;
  }
});

// Page -> host commands: save/open/new/close/zoom work from any focused element (including the search panel).
document.addEventListener("keydown", (e) => {
  if (!(e.ctrlKey || e.metaKey) || e.altKey) return;
  const k = (e.key || "").toLowerCase();
  let name = null;
  if (k === "s") name = e.shiftKey ? "saveAs" : "save";
  else if (k === "o" && !e.shiftKey) name = "open";
  else if (k === "w" && !e.shiftKey) name = "closeDoc";
  else if (k === "n" && !e.shiftKey) name = "new";
  else if (e.key === "=" || e.key === "+") name = "zoomIn";
  else if (e.key === "-") name = "zoomOut";
  else if (e.key === "0") name = "zoomReset";
  if (!name) return;
  e.preventDefault();
  e.stopPropagation();
  sendCommand(name);
}, true);

// Keep the editor focused when the WebView regains focus from the WPF toolbar.
window.addEventListener("focus", () => { if (activeId) view.focus(); });

post({ t: "ready" });
