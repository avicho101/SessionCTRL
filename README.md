# SessionCTRL

<p align="center">
  <a href="https://github.com/avicho101/SessionCTRL/releases/latest"><img src="https://img.shields.io/github/v/release/avicho101/SessionCTRL?style=flat&amp;label=release&amp;labelColor=3f3f3f&amp;color=2ea44f" alt="release"></a>
  <a href="https://github.com/avicho101/SessionCTRL#2-build-from-source"><img src="https://img.shields.io/badge/engine-.NET%208-0078d4?style=flat&amp;labelColor=3f3f3f" alt="engine .NET 8"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-2ea44f?style=flat&amp;labelColor=3f3f3f" alt="license MIT"></a>
  <a href="https://paypal.me/avicho101"><img src="https://img.shields.io/badge/%E2%99%A5%20Sponsor-e05daf?style=flat&amp;logo=paypal&amp;logoColor=white" alt="Sponsor via PayPal"></a>
  <a href="https://paypal.me/avicho101"><img src="https://img.shields.io/badge/Buy%20me%20a%20coffee-ffdd00?style=flat&amp;logo=paypal&amp;logoColor=003087" alt="Buy me a coffee via PayPal"></a>
</p>

SessionCTRL is an offline-first Windows desktop app for **Remote Desktop (RDP)**, **SSH** and **SFTP/SCP** sessions in one tabbed workspace, with built-in **PowerShell consoles**, a **rich text/code editor** (with Hebrew and RTL support), a **Chromium browser**, **archive management**, **network and Windows administration tools**, **a professional password vault** and visual **shortcuts** - now with a calm **Simple UI** for everyday use and the full **Advanced UI** one colourful click away. Everything stays on your PC: no account, cloud service or telemetry, and secrets stay encrypted.

**Website:** [sessionctrl.pages.dev](https://sessionctrl.pages.dev) - what SessionCTRL does, screenshots and feature tour.  
**Download:** [Latest release](https://github.com/avicho101/SessionCTRL/releases/latest) (currently **1.0.5**) - Windows installer (`.msi`) or standalone portable `.exe`. Free and open source under the [MIT license](LICENSE).

**New in 1.0.5:** **editor selection fix + searchable credentials + browser downloads + leaner Explorer menu and silent extraction**
- **Text editor selection fixed (especially the active line):** the active-line highlight used an opaque background color that sat over CodeMirror's selection layer, so selecting the current line (for example the second line of a TXT file) looked like it did nothing. The active-line and active-gutter tints are now translucent, and the selection highlight is clearly visible on every line in light and dark themes while Ctrl+C copies normally.
- **Searchable Credential profile in Quick Create:** the **Credential profile (optional)** field in the Quick create form is now a search field - type part of a profile name, user name or type (for example `prod`) to filter the list inside the field, choose with Down/Enter or the mouse, or click the chevron to show every profile. **Default** remains the first option.
- **Downloads in the built-in browser:** pages opened in the SessionCTRL Chromium browser can now download files. Downloads are saved automatically to your Downloads folder with unique names (`name (1).ext`, ...; existing files are never overwritten), show live status in the browser's status bar, and raise a toast with **Show in folder** when finished (with clear cancelled/failed notices).
- **"Add to another archive with SessionCTRL." removed from File Explorer:** only **Add to archive with SessionCTRL.** (plus the Open / Extract verbs) stays in the right-click menu; the old verb's registry keys are cleaned automatically on upgrade.
- **Silent Extract here / Extract to folder from File Explorer:** both verbs now extract in a short-lived helper process without opening the SessionCTRL window or bringing a running instance forward. Existing files are kept (new copies are renamed), errors or password-protected archives show a short native message, and the command exits immediately on success.
- All 1.0.4 features (Simple UI + Advanced UI with the big colourful switch, fresh installs start in Simple UI while existing installs keep Advanced UI) and every earlier feature remain.

**New in 1.0.4:** **Simple UI + Advanced UI - the same app, two focused workspaces**
- **Simple UI - a calm home for everyday use:** designed for people who don't want to be overwhelmed by dozens of tools and options. It opens to a friendly launcher with four large visual action cards - **Remote Desktop**, **SSH Terminal**, **File Transfer** and **Links & Shortcuts** - plus secondary **Settings** and **Open browser** buttons. Below them, **Saved connections** shows every saved session as a card with a search box, favorite star, one-click connect, and small edit/delete buttons; an empty state explains how to add the first connection. The clutter is gone: no session explorer tree, no bottom panels, no details panel, no status bar, no command palette/Tools menu and no tab category filter. Tabs still open normally (a clean strip with a **Home** button returns to the Simple Home); nothing is lost when you switch.
- **Advanced UI - the complete existing workspace:** the full SessionCTRL experience with the session library tree, folders/tags/filters, New menu, Quick connect search, Tools menu, command palette, details panel, Transfers/Tunnels/Activity panels, status bar and every tool - unchanged. Existing installations keep the Advanced UI after updating.
- **Big colourful Advanced UI button:** in Simple UI a large vivid magenta-violet-blue gradient **Advanced UI** button sits at the top right of the window (and a larger **Switch to Advanced UI** button appears in the Simple Home hero). One click switches to Advanced UI without closing tabs, dropping connections or touching your data. In Advanced UI switch back to Simple via **Tools > Simple UI**, **Settings > Appearance > Interface mode**, the command palette (*Switch to Simple UI* / *Switch to Advanced UI*) or their commands.
- **Interface mode is a first-class setting:** **Settings > Appearance > Interface mode** chooses *Simple UI* or *Advanced UI*; the choice is saved with your settings and included in settings export/import. Fresh installations start in Simple UI so new users meet a calm launcher; installations with existing settings are migrated once to Advanced UI so the update never surprises current users.
- All 0.7.2 features (URL links open in SessionCTRL's browser by default, enlarged link screenshot hover preview, duplicate browser tabs) and every earlier feature remain available in Advanced UI.

**New in 0.7.2:** **links open inside SessionCTRL by default + enlarged link preview on hover + browser tab duplication**
- **SessionCTRL browser is now the default for URL links:** clicking a URL card in **Links and Shortcuts** opens it in the built-in Chromium browser tab. The secondary action - the external button on the card, **Open in default browser** in the right-click menu, in the Vault URL section and in the terminal link dialog - opens it in the Windows default browser. Vault credential URLs and terminal links also default to the built-in browser.
- **Enlarged saved image preview on hover:** hovering a link/shortcut card in **Links and Shortcuts** shows its saved site screenshot enlarged (up to 420x250) in a styled tooltip with the URL and click hints; cards without a screenshot keep the text tooltip.
- **Duplicate browser/web tabs:** `Ctrl+Shift+D`, the command palette *Duplicate tab* and the tab right-click **Duplicate** item now work for browser tabs too, opening a new tab with the current page URL - not only for SSH/RDP/SFTP connections.
- All 0.7.1 features (FreeDOS file system option in USB bootable media) and 0.7.0 features (Start page Sessions / Tools split, Rufus-style USB tool, pin tabs, saved browser logins, smart top-bar search, reopen closed tabs, Cisco SSH keep-alive, credential picker, editor and Quick create) remain.

**New in 0.7.1:** **FreeDOS file system in USB bootable media**
- **FreeDOS option:** the USB bootable media tool's **File system** selector now includes **FreeDOS (FAT32 compatible, 8.3 label)**. It formats the USB partition as FAT32 under the hood (FreeDOS's native file system family) with an 11-character DOS label (blank becomes `FREEDOS`), the FAT32 4 GB per-file limit, and the MBR partition marked active. FreeDOS requires **BIOS or UEFI (MBR)**; selecting GPT is switched back to MBR and a GPT + FreeDOS request is refused by validation.
- A hint under the format options explains that FreeDOS uses FAT32 and that FreeDOS system files (`KERNEL.SYS`, `COMMAND.COM`, etc.) can be supplied through an ISO or DD image if a bootable FreeDOS disk is needed.
- All 0.7.0 features (Start page Sessions / Tools split, Rufus-style USB bootable media tool, pin tabs, saved browser logins, smart top-bar search, reopen closed tabs, Cisco SSH keep-alive, sign-in credential picker, tab filters, editor and Quick create) remain.

**New in 0.7.0:** **Start page Sessions / Tools split + Rufus-style USB bootable media tool**
- **Start page split:** the main page now has two clear sections switched by **Sessions** and **Tools** buttons. **Sessions** shows Quick connect, New SSH / Remote Desktop / File transfer, Active sessions, Recent and Favorites. **Tools** shows the workspace tools, including the new USB bootable media tool.
- **USB bootable media (Rufus-style):** a new tool tab (Start page > Tools, *New* menu, *Tools* menu, command palette `open.usb`) creates bootable USB drives and formats USB media:
  - **Non bootable (format only)**, **ISO image (extract files)** for ISO 9660 / UDF images (Windows setup, UEFI Linux ISOs), and **DD image (raw write)** for hybrid ISOs and raw `.img` / `.bin` / `.raw` files.
  - **Target system:** BIOS or UEFI (MBR) / UEFI only (GPT); **File system:** FAT32, FreeDOS (FAT32-compatible with an 11-character DOS label, requires MBR), NTFS or exFAT; custom volume label; quick or full format.
  - Only safe non-system, non-boot, writable USB/removable disks are listed and accepted. Internal disks are hidden by default and refused again inside the elevated helper (`SessionCTRL.exe --usb-helper` via UAC) before any destructive step.
  - Shows detected image type (ISO 9660, UDF, raw, El Torito boot record), warns before erasing, checks FAT32's 4 GB per-file limit and available capacity, mounts ISO images through Windows, copies with progress and Cancel, writes DD images byte-for-byte to the physical USB disk, logs each operation, and asks for a final destructive-action confirmation.
  - All 0.6.3 features (pin tabs, improved browser login saving, saved browser logins, smart top-bar search, reopen closed tabs, Cisco keep-alive, sign-in credential picker, tab filters), 0.5.2 editor/Quick create and earlier tools remain.

**New in 0.6.3:** **pin tabs + more reliable browser login saving**
- **Pin tab:** right-click any tab and choose **Pin tab** (or run `Pin or unpin tab` from the command palette). Pinned tabs move to the left of the tab strip, show a pin marker, hide their close button, stay pinned across workspace save/restore, and new tabs open after the pinned group. Dragging respects the pinned group.
- **Browser login saving improvements:** the built-in browser's login observer now catches modern single-page sign-in forms that submit from `type="button"`, `role="button"` or clickable elements (not only native form submits), captures immediately before the page can remove the form, supports Shadow DOM and same-origin iframes, handles hidden/duplicated password fields and password-autocomplete inputs, and recognises more English/Hebrew sign-in buttons. Saving still works only in SessionCTRL's built-in browser (open a URL shortcut with its globe button, from the smart top-bar search, or via *New > Browser tab*); credentials entered in an external browser cannot be captured.
- All 0.6.2 features (saved browser logins with Fill login offers, smart top-bar search, reopen closed tabs, Cisco keep-alive, sign-in credential picker, tab filters) remain.

**New in 0.6.2:** **saved browser logins, smart top-bar search, reopen closed tabs, Cisco keep-alive, sign-in credential picker, tab filters and archive/browser fixes**
- **Save browser logins to the Vault:** after you sign in on a website in the built-in Chromium browser, SessionCTRL offers **Save login to Vault?** (or **Update saved login** when the same site and user already exist). The origin, user name and a masked hint are shown for confirmation; the password is stored encrypted in the Vault and is never logged. On future visits to that exact site's sign-in page, a non-intrusive bar offers **Fill login** / **Not now** - nothing is filled or submitted automatically. Only a narrow, token-checked, same-origin page-to-host login observer is accepted; no page can invoke app actions or read stored passwords.
- **Smarter top-bar search:** the quick-connect box now searches saved sessions (name, host, user name, tags, notes, protocol), **saved websites and Links and Shortcuts** (name, address, description, category, kind) and recent hosts. URL shortcuts open in the built-in browser, files/folders with Windows, and commands in PowerShell. Typing an exact session or shortcut name shows a clear hint and Enter opens it directly; `Down`/`Up`/`Tab`/`Enter` work across all suggestion types.
- **Reopen closed tabs:** `Ctrl+Shift+T`, the new tab-strip Reopen button, the tab right-click menu (**Reopen closed tab**) and the **All open tabs** menu restore up to the last 20 closed tabs in memory - SSH/RDP/SFTP connections, browser tabs with their last URL, the text editor, session/folder editors and workspace tools. New browser tab is still `Ctrl+T` inside the browser and `Ctrl+Alt+T` globally (`browser.newtab`).
- **Cisco SSH sessions:** every SSH terminal toolbar has a permanent **Reconnect** button (also `Ctrl+Shift+R` / tab quick reconnect) that works while connected, disconnected or reconnecting. A new **Settings > Terminal > Keep Cisco sessions alive** toggle (on by default) sends a harmless space + backspace every 30 seconds to Cisco IOS/IOS-XE sessions detected from the SSH banner or marked as Cisco, resetting `exec-timeout` without running a command; the toggle applies to already-connected sessions.
- **Sign-in credential picker for RDP and SSH:** when a session has no saved password, the sign-in dialog lists saved Password credentials with fast fuzzy/type-ahead search across name, user, site, folder and tags, host/user ranking, `Up`/`Down`/`Enter` keyboard selection, and a **New credential...** button that creates and immediately uses a new Vault record. The chosen credential is linked to the session (RDP uses the RDP credential field) and nothing is logged in plain text.
- **Also in 0.6.2:** tab-strip category filter (All / RDP / SSH-SCP / Web / Tools) with grouped **All open tabs** menu; browser tabs support Detach and Full screen and reload their current URL after reattaching; split-volume archives can delete leftover volume parts after extraction; the full-screen top bar follows the touched monitor's top edge. All 0.5.2 editor and Quick create features remain.

**New in 0.5.2:** **in-app rich text/code editor with Hebrew & RTL support + minimal Quick create for new sessions**
- **Built-in text and code editor (CodeMirror 6, fully offline):** open the **Text editor** workspace tab from the Start page *Text editor* card, *New › Text file*, *Tools › Text editor*, or the command palette (`open.editor`, `editor.new` on `Ctrl+Alt+N`, `editor.open` on `Ctrl+O`, `editor.save`). Drop files from File Explorer onto the editor tab, or pass file paths on the command line / Windows *Open with* to open them straight in the editor. Remote SFTP/SCP text files open in the same editor from the Files tab (double-click a small text file or right-click → *Edit text file…*), and **Save** writes back over SFTP with the previous server version kept as `<file>.bak`. The editor page is served from a bundled, locally built CodeMirror 6 bundle inside the app (`Assets/editor/editor.bundle.js`, built by `tools/editor`) — there is no CDN or runtime network dependency. CodeMirror 6 was chosen over Monaco because it is modular and lightweight, has first-class bidi/per-line direction support (cursor movement, selection and search highlights follow right-to-left lines) and its MIT-licensed packages fit the existing WebView2 + offline architecture; attribution is in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Multi-file editor tab:** one **Text editor** workspace tab holds multiple file tabs (`Untitled-1`, local files and remote files) with New, Open, Save, Save As, Reload and Close per file. Unsaved files show a dot on their file tab and a `•` on the workspace tab title. Closing a modified file asks **Save / Don't save / Cancel**; closing the tab or exiting the app asks before discarding unsaved files. Local files reopen with the workspace when *Restore previous tabs* is on, and editor preferences (word wrap, font size, direction mode, indentation) are remembered per data folder.
- **Rich editing:** syntax highlighting for C#, JSON, XML/XAML, YAML, INI/config/properties, TOML, PowerShell, shell/bash, Python, JavaScript/TypeScript (JSX/TSX), HTML, CSS/SCSS/LESS, Markdown, SQL, C/C++, Java, PHP, Rust, Go, Ruby, Lua, Perl, Swift and Dockerfile — detected automatically from the file extension, well-known file name (Dockerfile, `.bashrc`, `ssh_config`, `Gemfile`, …) or `#!` shebang (`.config`/`.conf` picks XML or key/value syntax by content), with a manual **Language** selector. Line numbers, active-line highlight, bracket matching, auto-indent and auto-closing brackets, code folding, undo/redo, multi-cursor (Alt+click, Ctrl+D selects the next occurrence), find & replace with **regex**, match-case, whole-word and selection options, **go to line** (`Ctrl+G`), word wrap, font zoom (`Ctrl+=` / `Ctrl+-` / `Ctrl+0`), spaces/tabs indentation, and a status bar with cursor line/column, selection length, encoding, line ending and read-only state.
- **File safety:** binary files (NUL/control bytes) and too-large files (over 5 MB locally, over 1.5 MB remotely) are refused before anything opens, so binary files can never be corrupted. Text is decoded as UTF-8 (with or without BOM), UTF-16 LE/BE (BOM) or a lossless Latin-1 fallback, and the detected encoding and line ending (CRLF, LF or CR) are preserved when saving; mixed line endings are flagged. Saves are atomic (temporary file in the same folder, flushed, then renamed into place), read-only files and permission errors produce clear messages and **Save As** remains available, and a banner warns when a local file changed on disk since it was loaded (with *Reload from disk*, and an overwrite confirmation before saving). File contents and secrets are never logged.
- **Hebrew and RTL:** **Auto (per line)** is the default direction mode — every line is laid out with its own base direction from its first strong character (`dir="auto"` + `unicode-bidi: plaintext`, with CodeMirror's per-line bidi measurement), so Hebrew lines start on the right while English code lines and mixed lines such as `const label = "שלום עולם";` stay readable and editable in place. The **Text direction** selector can also force **Left to right** or **Right to left**; cursor movement, selection, search/replace highlights and folding work with bi-directional text, and Hebrew file names work for Open/Save/Save As. No bidi control characters are inserted into the file.
- **All 0.4.4 features remain:** the built-in Chromium browser with saved-login fill and every 0.4.3/0.4 archive, terminal and session feature are unchanged.
- **Minimal Quick create for new sessions:** every new-session entry point — *New › SSH session / Remote Desktop session / File transfer session*, the **New session** button, Start page cards, command palette (`session.new`, `session.newssh`, `session.newrdp`, `session.newsftp`), *New session here* and *From template* — now opens a small **Quick create** form instead of the large editor. It shows only **Host or IP address** (focused first), optional **Port** (blank uses the type default: 22 for SSH/SFTP, 3389 for RDP), optional **Name** (blank derives the session name from the host and a non-default port, e.g. `server.example.com:2222`), **Type** (SSH terminal / Remote Desktop / SFTP-SCP) and the sign-in fields: optional **Credential profile** (type to search saved logins inside the field by name, user name or type; pick one or keep the inherited/folder default), optional **User name** and **Password**. A typed password is saved as a new encrypted credential profile (`user@host`) linked to this session without changing the picked profile; **Test connection** uses it from memory only. Press **Enter** in a quick field to save and connect, **Ctrl+S** to save, **Esc** to cancel. Every other option - folder, favorite, tags, Wake-on-LAN MAC, device icon, color, template, port forwards, proxy, jump host, terminal/display/RDP settings, notes and all inheritable settings - stays available behind the prominent **Advanced settings** button, which switches to the complete editor while keeping everything already typed; **Back to quick create** returns to the minimal form. Editing an existing session (and editing an unsaved quick-connect tab) still opens the full editor directly. Protocol-specific menu items now always create their matching type, while the generic *New session* button follows the default protocol setting. Quick-created sessions use the selected folder and existing folder/global defaults for all hidden settings.

**New in 0.4.4:** **built-in Chromium browser with saved SessionCTRL login fill**
- **Two ways to open a Link:** clicking a URL card in **Links and Shortcuts** still opens it in your machine's default browser exactly as before. Each URL card now also has an **Open in SessionCTRL browser** button (globe icon on the card and a right-click menu with *Open in default browser* / *Open in SessionCTRL browser*) that opens the link in a new in-app browser tab.
- **Real browser tabs:** open the browser from *New › Browser tab*, *Tools › Browser*, the Start page **Browser** card, the command palette (`open.browser`, `browser.newtab` on `Ctrl+Alt+T`; `Ctrl+T` inside the browser page), or any URL shortcut. Every in-app browser tab is a normal SessionCTRL tab with its own Chromium (WebView2) surface, toolbar with **Back**, **Forward**, **Reload/Stop**, **Home/New tab**, address bar with Go button (Enter or Alt+D to focus, F5 to reload), **Open in default browser**, and **New browser tab**. Typing a web address or host navigates; anything else searches with DuckDuckGo. Open browser tabs are saved in the workspace and restored when *Restore previous tabs* is on.
- **Saved SessionCTRL credentials on login pages:** when a page's exact website origin (scheme + host + port) matches a Vault **Password** credential's saved URL, the toolbar **Fill login** button lights up with the number of matching logins. Pick a credential from the list to fill the top-level login form's user name and password. Only exact-origin credentials are offered (no subdomain, other-port or http/https mismatch; credentials without a URL never match), nothing is auto-filled, and nothing is submitted, clicked or pressed — you review the form and click Sign in yourself. The password is read from the encrypted vault only at that moment, is typed into the focused field through Chromium's DevTools `Input.insertText` (never placed in injected script, web messages, URL, clipboard or logs), and the live document origin is re-checked before every field; only the top-level document is touched, never iframes. Vault-unavailable credentials fail safely with a message.
- **Isolation and safe browsing:** the browser uses its own WebView2 profile (separate cookies/storage from terminals and link previews) with OS single sign-on disabled. There is **no privileged app bridge**: host objects, DevTools, default context menus, script dialogs and Edge password autofill/autosave are all off; from 0.6.2 the only page-to-host channel is the narrow token-checked login observer described in the 0.6.2 notes (it can only trigger a fill offer or a save confirmation for the sender's http(s) origin and cannot execute app actions). Only `http://`, `https://` and the internal blank new-tab page can load; `file:`, `javascript:`, `data:`, `mailto:`, `ms-*` and other protocols are blocked with a notice. User-clicked `target=_blank` / `window.open` links open as new SessionCTRL browser tabs; automatic pop-ups are blocked. Downloads are saved to your Downloads folder without overwriting existing files (the new copy is renamed with (1), (2) and so on), site permission requests (camera, microphone, location, notifications, clipboard, MIDI, window management) are denied, and web pages cannot close SessionCTRL tabs or windows (`window.close` is neutralized and `WindowCloseRequested` is never honored). Each tab disposes its WebView2 surface when closed; the browser requires the Microsoft Edge WebView2 Runtime.
- **All 0.4.3 features remain:** Archive manager (ZIP/7z/RAR/TAR, encrypted ZIP, split volumes), pause/resume/cancel archive operations, File Explorer archive menu, session export/import and the 0.3 SSH terminal improvements are unchanged.

**New in 0.4.3:** **Cancel now stops archive operations mid-file + new Pause / Resume button**
- **Cancel stops promptly, even inside one huge file:** archive creation, adding/updating, extraction, testing and rename/delete rewrites now check for cancellation on every data chunk instead of only between files. Clicking **Cancel** while a single multi-GB file is being compressed (for example a 7z at Ultra or a ZIP at level 9) stops within a moment: the temporary archive is deleted, any existing archive stays untouched and the status reports "Cancelled.".
- **Pause / Resume:** the progress card now has a **Pause** button next to **Cancel** for create/add/update, extract, test and rename/delete rewrites. Pausing parks the worker mid-file: the bar stops, a **Paused** badge appears and the button turns into **Resume**; **Resume** continues exactly where it left off (archives are byte-identical) and **Cancel** while paused stops the operation. Operations that do not support pausing (opening/listing an archive, previewing a file) show only **Cancel**.
- **Current file while it is being processed:** progress reports now name the file being compressed or verified for the whole duration of that file (not only after it finishes).

**New in 0.4.2:** **Add a zip (or any archive) to another archive from the File Explorer menu** *(this Explorer menu entry was later removed in favor of Add to archive with SessionCTRL.)*
- **Add to another archive with SessionCTRL…**: right-click a `.zip`, `.7z`, `.rar`, `.tar`, `.tar.gz`, `.gz`, `.001`… archive in File Explorer and choose **Add to another archive with SessionCTRL…** (also registered automatically; Windows 11: *Show more options* if it is not in the first menu). SessionCTRL asks which archive to add it to: pick an existing archive and it is updated with *Add or replace files* — the selected archive is stored inside it as a file while its other entries stay (an encrypted target asks for its password first). Or type a new archive name in the picker to create an archive that contains the selected archive. Selecting several archives opens one dialog with all of them, and the Add dialog keeps the target path/format, update modes, compression level, split volumes, new-ZIP encryption and the progress card.

**New in 0.4.1:** **Archive progress bar while creating, adding to or updating archives + File Explorer menu on by default**
- **Progress bar for archive creation and updates:** creating a new archive, adding files to it or updating an existing archive now shows a progress card (title, archive name, current file, a progress bar with percentage and `files done of total · bytes done of total`, plus **Cancel**) — also when you start a brand-new archive from the empty Archive manager page where no workspace is open yet. The same card covers extract, test, rename/delete rewrites and opening an archive, and it floats over both the empty state and the workspace.
- **File Explorer right-click menu on by default:** the per-user Explorer verbs (*Add to archive with SessionCTRL…*, *Add folder to archive…*, *Open in SessionCTRL Archive Manager*, *Extract here*, *Extract to folder*, *Extract…*) are registered automatically at startup; the toggle is in *Settings › Archives* and the Archive manager header button shows the current state (with its label filled in from startup).

**New in 0.4:** **Archive manager — a 7-Zip-style ZIP, 7z, RAR and TAR workspace with File Explorer integration** —
- **Archive manager tab:** a dedicated workspace (Start page *Tools & workspace* card, *Tools* and *New* menus, command palette `open.archive`, `archive.new`, `archive.open`, `archive.test`) with an archive details strip (format, entry and folder counts, total and packed size, ratio, volumes, encryption), folder navigation with clickable breadcrumbs and *Up*, live entry filtering, and a list showing name, size, packed size, compression ratio, modified time and kind, with an encrypted badge for password-protected entries.
- **Extract:** *Extract all* or *Extract selected* into any folder with a destination picker, conflict policy (*Replace existing files*, *Skip files that already exist*, or *Keep both (rename new files)*), optional folder-structure flattening, timestamp preservation and password entry for encrypted archives; files are written atomically through `.sessionctrl-part` temp files and progress can be cancelled mid-way.
- **Create, add and update:** create archives in **7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ** with a compression level from *Store* to *Ultra*, add files or folders to an open archive with *Add files*, and update existing archives with *Add or replace files*, *Update existing files only* or *Synchronize (mirror)*. Adding to an archive rewrites it atomically and replaces the old file only when the new archive is complete.
- **Encrypted ZIP:** tick **Encrypt with password (AES-256)** when creating a ZIP and enter the password twice — entries are written with WinZip AES-256 encryption (HMAC-SHA1 authenticated, readable by 7-Zip, WinRAR, Windows archivers and SessionCTRL). Encrypted archives show an `encrypted` badge, ask for the password when opened, and keep their encryption when files are added, renamed or deleted.
- **Split volumes:** tick *Split into volumes* and enter a size such as `700m`, `4480m` or `4g` to produce `name.001`, `name.002`, … parts. Opening any part (or the base name) reads the whole set; updating or re-splitting removes stale parts; saving without splitting merges back to a single file.
- **Many formats:** opens ZIP, 7z, RAR/RAR5, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, BZ2, XZ, ZST, LZ/LZIP and numbered split archives. Entry rows can be opened (folders navigate, files open from a temporary copy after an executable warning), tested (*Test archive* reads every entry and verifies CRCs), renamed or deleted for writable formats.
- **Zip-slip protection:** every entry path is sanitised before extraction — `..` traversal, absolute/UNC/drive-letter paths, invalid characters, reserved DOS device names and symbolic links are neutralised or skipped with a warning; the destination is verified to stay under the extraction root.
- **File Explorer integration (on by default):** SessionCTRL registers per-user right-click verbs automatically when it starts (no administrator rights; toggle under *Settings > Archives* or the *Explorer menu* button in the Archive manager header) - **Add to archive with SessionCTRL.** for files and folders, **Add folder to archive with SessionCTRL.** on folder backgrounds, and **Open in SessionCTRL Archive Manager**, **Extract here with SessionCTRL**, **Extract to folder with SessionCTRL** and **Extract with SessionCTRL.** for every supported archive type. The old *Add to another archive* verb is removed and cleaned up automatically on upgrade. Multi-selection launches one process per item which hands its path to the running SessionCTRL instance over a per-user named pipe; rapid *Add to archive* requests merge into one Create dialog. Quick *Extract here / to folder* run silently in a short-lived helper process without opening the SessionCTRL window (even while the app is running); existing files are never overwritten - the new copy is renamed with a `(1)`, `(2)` suffix.
- **Export all sessions & folders to another PC:** the Sessions pane header has a new **Export all** button (next to Import) that packs the entire sessions directory — every folder and nested sub-folder, every session and template, folder settings/defaults, notes, tags, jump hosts, credentials referenced, keys, snippets and known hosts — into one SessionCTRL JSON file. The dialog offers **Without credentials** (default: a plain file with no passwords, passphrases or private keys; enter them once on the new PC) or **With credentials** (saved passwords, passphrases and SSH private keys included, encrypted with a passphrase you choose). The folder hierarchy is kept: on the other PC, *New › Import sessions…* recreates the same tree (names, nesting, order, notes and folder defaults) with every session in its folder. Also available as *New › Export all sessions & folders for another PC…* and the command palette (`session.exportall`).
- **RDP credential profile in Connection defaults:** Settings › Connection defaults (and each folder's defaults or an RDP session's editor) can now pick a separate **RDP credential profile** that Remote Desktop sessions use for sign-in, while the general Credential profile stays in use for SSH, SFTP and the remote Windows tools. The setting inherits like every other connection default (global → folders → session), so one credential can cover every RDP host, a single folder, or one session; *None* falls back to the general credential profile. Embedded RDP sign-in, *Save password*, *Sign out*, *Export .rdp file* and the external Remote Desktop fallback use it, and it survives export/import and is included in credential usage counts.
- **Settings & diagnostics:** a new *Archives* settings group (default format, compression level, split volume size, Explorer right-click menu toggle, on by default); every archive create/extract/update/test and the Explorer install/remove is logged in the application log.
- **Links and Shortcuts export / import:** the Links and Shortcuts header now has **Export all** and **Import…** buttons. *Export all* writes every link, file, folder and command card — with names, targets, categories, favorites, descriptions and captured icons/screenshots — to one portable `sessionctrl-shortcuts` JSON file. *Import…* on another PC merges such a file into the deck, skipping cards whose kind and target already exist (importing twice or merging two machines never duplicates) and reporting how many cards were added, already existed or were skipped as invalid. The regular **Import sessions…** dialog recognises the same file too.

**New in 0.3:** **richer SSH terminal and Cisco-aware Quick commands** —
- **Richer SSH terminal:** live **terminal zoom** (`Ctrl+=` / `Ctrl+-` / `Ctrl+0`, toolbar `− 100% +` control and command palette actions, saved in the terminal font setting, with a transient percentage indicator), a native theme-aware **right-click menu** (Copy, Paste, Select all, Find…, Clear scrollback, Reset terminal, Save output, Split right/down) with clear disabled states and accessible labels, **OSC 8 hyperlinks** plus plain-URL links (Ctrl+Click opens a confirmation with *Open in browser* / *Copy link* and a hover hint), optional **OSC 52 remote clipboard** with a safe policy (Ask by default, Allow, or Off; reads are always denied; 64 KB limit), **scrollback shortcuts** (`Shift+PageUp/PageDown`, `Ctrl+Shift+Home/End`, `Ctrl+Shift+Up/Down`), optional **middle-click paste**, and **OSC 7 working-directory** + title + split-pane position in the tab toolbar. Bracketed paste, the multi-line paste warning, copy-on-select, word/line selection and true-color / Unicode 11 stay intact.
- **Cisco IOS / IOS-XE Quick commands:** when an SSH session is Cisco — auto-detected from the banner (`SSH-2.0-Cisco-1.25`) or set to *Cisco router* / *Cisco switch* in the session editor — the terminal's Quick commands pane switches automatically to read-only Cisco **show** diagnostics grouped into *Device & health*, *Interfaces & switching*, *Routing*, *Neighbors & discovery* and *Logs & diagnostics*, with a **CISCO IOS COMMANDS** header, a **Cisco switch** / **Cisco router** / **Cisco device (detected)** badge and a short note explaining why the list changed. Manual switch and router profiles emphasise switch or router commands; Linux, Windows, generic SSH and the manual *No device icon* override keep the existing generic quick commands. Detection recorded while connecting refreshes the pane live without reconnecting or losing pane state.

**New in 0.2:** **permanent SMB remote agent, taskbar-safe window bounds and a larger taskbar icon** —
- **Permanent SMB agent:** wherever SessionCTRL uses the SMB remote agent (elevated remote PowerShell, remote Services, RDP Sign out and the Ping Monitor proxy), it now installs the agent permanently on the remote PC as the automatic LocalSystem service **SessionCTRLRemoteAgent** at `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe`. The service stays installed and running across sessions and restarts, answers new sessions through its control pipe (`SessionCTRL-Agent-ctl`), and closing a tab or connection only ends that client session instead of deleting the service or executable.
- **Window stays above the taskbar:** maximized windows now fit the display's work area exactly (no resize-border overhang or fixed 7 px compensation), re-fit when the taskbar or display layout changes, and restored windows are clamped into the work area so the status bar and bottom panel never drop under the taskbar. Saved window size and maximized state are also restored correctly on startup.
- **Taskbar icon:** regenerated `SessionCTRL.ico` with a larger, clearer logo mark inside the rounded tile (bigger at 16–64 px) and a brighter glow so it reads well on dark and light taskbars.

**New in 0.114.5:** **documentation and test cleanup** - replaced illustrative domain/account examples with generic fictional names; no functional change from 0.114.4.

**New in 0.114.4:** **RDP Sign out matches DNS and NetBIOS domain names** - fixed SMB-agent sign out failing with *"No signed-in Remote Desktop session for user ... was found"* when the RDP account is stored with a DNS domain or UPN such as `corp.example\alice` (or `alice@corp.example`) while Windows Terminal Services reports the NetBIOS domain `CORP`. Domain matching now treats `corp.example` and `CORP` as equivalent in every direction, applied consistently to the **SMB remote agent**, the **WinRM logoff script** and the local WTS logoff path.

**New in 0.114.3:** **RDP Sign out and remote Services work on Windows PowerShell 5.1** — fixed the credential bootstrap error *"Cannot add type. One or more required assemblies are missing."* that could break remote WinRM scripts on PCs without PowerShell 7. Windows PowerShell 5.1 has no `System.Security.Cryptography.ProtectedData` assembly (`ProtectedData` lives in `System.Security`), so the helper now checks for the type and loads `System.Security` first, falling back to the PowerShell 7 assembly name, without weakening `$ErrorActionPreference = 'Stop'`. Applied to **RDP Sign out**, **remote Services** (list/start/stop/restart), elevated remote PowerShell and the WinRM ping proxy. A failed local PowerShell script preparation is also treated as a WinRM connectivity error, so **Auto** can still fall back to the SMB remote agent.

**New in 0.114.2:** **selected hosts are easier to read** — clicking a session in the left pane now enlarges its name and every line of its expanded details (IP/host address in larger monospace, state, protocol, device, folder, tags and notes); Favorites and Recent cards temporarily grow just enough to show the full enlarged details without clipping, then return to their compact height when another row is selected.

**New in 0.114.1:** **click-to-expand host details** — the IP/host address is no longer shown on every session row, keeping the list clean and spreadsheet-like. **Click a host** (in Workspace, Favorites, Recent or search results) to expand a compact detail row underneath it with the IP/host address and port, protocol, machine/device type, folder path, tags, live state and notes. Clicking another row closes the previous details, clears stale selections in the other lists, and scrolls the expanded row into view; long metadata wraps cleanly at every Font size.

**New in 0.114.0:** **spreadsheet-like host list and drag auto-scroll** — every saved host in the Sessions pane is now a dense single-line row with aligned columns for the protocol icon, host name, machine/device icon (Cisco, Windows, Linux), color tag, favorite star and live status dot; Favorites, Recent and folder rows use the same compact minimalist styling. Dragging a host near the top or bottom of the Workspace tree auto-scrolls the list smoothly, and dropping it on another host shows an accent insertion line and places it before/after that row (switching to Manual sort while keeping the current visual order); dropping on a folder or empty root area still moves it into that folder.

**New in 0.113.0:** **Windows and Linux machine icons in the Sessions panel** — alongside the Cisco device badge, session rows now show a blue Windows logo for Windows servers and RDP desktops and an amber Linux (Tux) icon for Linux hosts. SSH/SFTP connections auto-detect the operating system from the SSH server banner (`OpenSSH_for_Windows` / `Win32-OpenSSH` for Windows, distribution names such as Ubuntu/Debian or a generic OpenSSH server for Linux, with BSD/macOS left unbadged); Remote Desktop sessions are treated as Windows automatically. The session editor's **Device type** selector adds *Windows machine* and *Linux machine* manual choices, and *No device icon* still hides everything.

**New in 0.112.0:** **cleaner title bar with clear window-move handles** — the eleven workspace/tool shortcut icons on the right are consolidated into one **Tools** menu (PowerShell, Services, AD-UserStatus, Ping monitor, Network tools, Folder sync, Links and Shortcuts, Vault, Application logs), leaving much more free space at the top; the SessionCTRL brand area and a visible grip handle next to it are explicit drag regions (**drag to move**, **double-click to maximize/restore**, and dragging a maximized window restores it under the pointer).

**New in 0.111.0:** **Export sanitized logs** from the Application logs tab — choose specific log files or only the visible/filtered lines and replace IP addresses, host/computer names, user names/domains/e-mails, session and credential names, paths/URLs, MAC addresses and any extra words with consistent numbered placeholders ([IP-1], [HOST-1], [USER-1]…) before sharing; and a running **TFTP server now appears in the Start page Active sessions section** with its address/port/folder, an Open action and Stop server.

**New in 0.110.0:** **in-app Application logs viewer** — open *Application logs* from the Start page, *New* menu, command palette or Settings to read the redacted daily log files with live tail, text and level filters, copy and save; plus a **readable Services error** when WinRM produces PowerShell CLIXML output, with automatic SMB-agent fallback detection working on the cleaned message.

**New in 0.109.0:** **RDP Sign out in addition to Disconnect** — connected Remote Desktop tabs now show both **Disconnect** (leaves you signed in with your apps running on the remote computer) and **Sign out** (ends the session completely and logs you off, after a confirmation prompt explaining the difference, with a clear explanation whenever Sign out is unavailable). **SMB copy destination path suggestions** — while typing a destination such as `10.5.45.7/c$/`, matching shares and existing folders appear asynchronously in a selectable list (mouse or keyboard, updating at every slash and hiding quietly when the path is unreachable), without ever blocking typing.

**New in 0.108.0:** **per-task ping routing** in the Ping monitor: every task card now shows and chooses its own route — **Direct · this PC** (local ICMP) or **Proxy · via &lt;proxy PC&gt;** — so proxied and direct ping tasks can run side by side, fully isolated with their own session. Each task's route is saved with the task across restarts; existing proxy configurations and newly added tasks keep the previous default (Proxy when a proxy PC is configured, otherwise Direct).

**Fixed in 0.107.1:** the SMB remote agent used by remote PowerShell, Services and Ping Monitor’s proxy fallback now compiles reliably when SessionCTRL runs from its installed or published folder. The compiler is invoked with /noconfig and absolute .NET Framework reference paths from its own directory (System.dll, System.Core.dll, System.ServiceProcess.dll) and a clean working directory, so .NET 8 facade assemblies in the app folder can no longer shadow the framework assemblies and cause CS1070 errors (ServiceBase, NamedPipeServerStream, ServiceController, HashSet). The cache key was revised to force a fresh, validated agent build and failed builds no longer leave files behind.

**New in 0.107.0:** a **Font size** setting (Smaller 90%, Normal 100%, Larger 115%, Largest 130%) that scales all interface text without breaking layouts, and the renamed **Links and Shortcuts** section with categories, category filtering and reliable link classification when you drag a browser link or a Windows `.url` shortcut into the app. See the [release notes](https://github.com/avicho101/SessionCTRL/releases/latest) for details.

<p align="center">
  <img src="docs/screenshots/start-page-frost.png" alt="SessionCTRL 0.107 Start page with the Sessions library, Cisco device icons and the Frost color scheme" width="92%">
  <br>
  <em>SessionCTRL 0.107 - Start page and Sessions library with folders, favorites, live status and Cisco device icons (Frost scheme)</em>
</p>

<p align="center">
  <img src="docs/screenshots/device-icons.png" alt="SessionCTRL 0.113 Start page and Sessions library showing Cisco, Windows and Linux device icons beside session hosts" width="92%">
  <br>
  <em>SessionCTRL 0.113 - Cisco, Windows and Linux icons beside session hosts in the sidebar, Recent sessions and Favorites</em>
</p>

<p align="center">
  <img src="docs/screenshots/archive-manager.png" alt="SessionCTRL 0.4 Archive manager showing the details strip with format, counts, sizes, ratio and volumes, breadcrumb navigation, entry filtering, extract/add/rename/delete/test actions and the file list with size, packed size, ratio, modified time and kind" width="92%">
  <br>
  <em>SessionCTRL 0.4 - Archive manager: 7-Zip-style browsing, details strip, filtering, extraction, updating, testing and split-volume archives</em>
</p>

<p align="center">
  <img src="docs/screenshots/archive-manager-create.png" alt="SessionCTRL 0.4 Create archive dialog with source files and folders, archive path, format and compression level, split into volumes and AES-256 password encryption options" width="92%">
  <br>
  <em>SessionCTRL 0.4 - Create archive dialog: 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ, compression levels, update modes and split volumes (.001, .002, …)</em>
</p>

<p align="center">
  <img src="docs/screenshots/rich-ssh-terminal.png" alt="SessionCTRL 0.3 rich SSH terminal with a colored Linux shell, search bar, zoom indicator, 115% zoom toolbar and right-click context menu" width="92%">
  <br>
  <em>SessionCTRL 0.3 - rich SSH terminal: 115% zoom, search with highlighted matches, OSC 8 / URL links and the right-click action menu</em>
</p>

<p align="center">
  <img src="docs/screenshots/cisco-quick-commands.png" alt="SessionCTRL 0.3 Cisco switch session showing CISCO IOS COMMANDS with a Cisco device (detected) badge and read-only show commands after running show version" width="92%">
  <br>
  <em>SessionCTRL 0.3 - Cisco IOS commands appear automatically for a detected Cisco device, with read-only show commands grouped by category</em>
</p>

## Features

### Sessions, terminals and files
- **Quick create new sessions:** creating a session opens a minimal form with Host or IP address (focused first), optional Port, optional Name (defaults to the host and any non-default port), Type (SSH, Remote Desktop or SFTP/SCP), optional Credential profile picker (saved logins plus the inherited default), optional User name and Password, plus a one-line note about the selected type's default port and credentials. A typed password is stored as a new encrypted credential profile for this session (the picked profile is unchanged), and Test connection uses the typed password without saving it. Enter in a quick field saves and connects, Ctrl+S saves and Esc cancels. **Advanced settings** opens the full editor with every option - folder, tags, Wake-on-LAN, device icon, color, template, port forwards, proxy, jump host, terminal/display/RDP settings, notes, credentials and inherited settings - while preserving what was already typed; **Back to quick create** returns to the minimal form. Editing an existing session keeps the full editor.
- **Refined session library sidebar:** compact header with live session/folder/activity overview and saved count, a prominent **New session** action, search with a Ctrl+F hint, grouped protocol chips plus favorite/connected/tag filters, collapsible **Favorites** and **Recent** cards with counts, and a carded **Workspace** folder tree with minimalist single-line **Excel-style host rows** — aligned columns for the protocol tile, host name, device/machine icon, color tag, favorite star and live status dot (empty icon slots stay aligned so every row lines up); IP addresses stay hidden until you click a host, which expands a compact detail row underneath with the IP/host address, protocol, device, folder path, tags, live state and notes; compact folder rows and one-line Favorites/Recent rows; polished empty, no-results and search-results states with a one-click **Clear filters** action, plus larger rounded minimize/maximize/restore/close buttons with crisp custom glyphs. Drag-and-drop in the Workspace tree auto-scrolls smoothly near the top or bottom edge, shows an accent insertion line between rows, reorders hosts before/after a target row, and moves hosts or folders into folders
- Folder defaults that sessions inherit, with every inherited and overridden value labelled
- **Device icons for Cisco, Windows and Linux in the Sessions panel**: when a saved session is identified as a Cisco router/switch, Windows server/desktop or Linux machine, its row in the Sessions library (Workspace tree, Favorites, Recent and Start page Recent/Favorites) shows the matching badge next to the color tag and favorite star, with a tooltip naming the device. Cisco IOS / IOS-XE / ASA devices are detected from the SSH server banner (`SSH-2.0-Cisco-1.25`), Windows OpenSSH servers from `OpenSSH_for_Windows` / `Win32-OpenSSH`, and Linux hosts from distribution comments (Ubuntu, Debian, Fedora, Rocky, etc.) or generic OpenSSH; Remote Desktop sessions are Windows automatically. Detection is cached on the session, and the editor's **Device type** selector (Auto-detect, Cisco router, Cisco switch, Windows machine, Linux machine, No device icon) overrides or hides it.
- Embedded RDP tabs that use the Windows Remote Desktop control, with clear **Disconnect** (leave the remote session signed in) and **Sign out** (end the remote session and close its apps after confirmation) actions
- SSH terminal (xterm.js in WebView2) with split panes, search, logging, snippets, **live zoom** (Ctrl+= / Ctrl+- / Ctrl+0, toolbar control, command palette, saved in terminal font settings), a **right-click context menu** (Copy, Paste, Select all, Find…, Clear scrollback, Reset terminal, Save output, Split right/down), **OSC 8 links** with confirmation + copy link, optional **OSC 52 remote clipboard** (Ask/Allow/Off, reads denied), scrollback shortcuts, bracketed paste + multi-line paste warning, copy-on-select, optional middle-click paste, OSC 7 current-directory display, **foldable Quick commands** (the whole menu can be hidden), a **pinned snippets bar**, **drag & drop SFTP upload** and a **quick-connect dropdown** of saved sessions and recent hosts, broadcast input, color schemes and **Save output**
- **Archive manager (7-Zip-style ZIP, 7z, RAR, TAR, GZ and split-volume workspace)**: browse archives with folder navigation, breadcrumbs, filtering and a details strip; extract all or selected entries with overwrite/skip/rename policies, password support, timestamp preservation and cancellable progress; create 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ archives with compression levels, add or update existing archives (add/replace, update existing, synchronize), test archives for damage, rename or delete entries, and split archives into numbered `.001`, `.002`, … volumes. Reads ZIP, 7z, RAR/RAR5, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, BZ2, XZ, ZST and LZ/LZIP. Per-user File Explorer right-click verbs (*Add to archive with SessionCTRL…*, *Open in SessionCTRL Archive Manager*, *Extract here*, *Extract to folder*, *Extract…*), installed automatically on startup (on by default; toggle in *Settings › Archives*) with named-pipe forwarding and multi-select coalescing.
- **SSH Quick commands & pinned snippets**: a foldable, category-grouped command pane in every SSH terminal tab with a Hide button (and toolbar toggle); **Cisco IOS / IOS-XE devices** (detected from the SSH banner or set as Cisco router / Cisco switch) automatically get a read-only Cisco **show** command library with a header badge explaining the detected/selected type, while Linux, Windows, generic SSH and *No device icon* sessions keep the generic commands. Pinned snippets appear as one-click chips at the bottom of every SSH tab, and dropping local files onto a terminal uploads them over SFTP and inserts the remote path
- Dual-pane SFTP browser with a persistent transfer queue (SCP fallback), optional **SHA-256 verification after every upload/download**, **folder sync / mirror jobs** with preview and optional deletion of extras, a **built-in text & code editor** (CodeMirror 6, syntax highlighting, find/replace, Hebrew/RTL, automatic `.bak` backups when saving remote files), **recursive remote file search** and **Open with default app** with change detection and upload-back
- Host-key verification and RDP certificate checks; local, remote and dynamic (SOCKS) port forwarding
- **Wake-on-LAN**: optional MAC address per session; **Wake PC and connect** sends the magic packet and connects as soon as the host answers
- **Quick Reconnect** button on the title of any tab whose session is disconnected or failed
- **Detachable tabs** for SSH terminals, file browsers and Remote Desktop, plus **full screen sessions** on the current or any other display, with an auto-hiding bar. Full screen never drops an RDP session: it resizes live when the server supports it and otherwise scales the picture
- **Uncluttered title bar with explicit move handles:** workspace and tool shortcuts (PowerShell sessions, Services, AD-UserStatus, Ping monitor, Network tools, Folder sync / mirror, Links and Shortcuts, Vault and Application logs) live in one **Tools** dropdown next to the command palette, Start page and Settings icons, so the right side no longer fills with icons. The SessionCTRL logo/wordmark area and a visible grip handle right beside it are dedicated drag handles: drag them to move the window, double-click to maximize or restore, and dragging while maximized restores the window under the pointer. The remaining space around Quick connect is also draggable caption area.
- **Tear-off tabs and saved detached windows**: drag a session tab out of the tab strip to detach it at the pointer; drag the detached window's header back onto the main window to reattach it. Detached windows remember their position, size and session across restarts
- **Two-screen extended mode for RDP**: true multi-monitor RDP inside SessionCTRL's full screen, where each connected display becomes its own extended remote monitor (toolbar button when 2+ displays are attached, display menus, and a per-session *Open on all displays (extended)* setting). Using two-screen mode remembers it for that session, so the next connect opens on both displays directly
- **RDP “Send keys” menu**: one-click Ctrl+Alt+Del, Ctrl+Esc, Alt+Tab, Alt+Shift+Tab, Windows key, Win+D, Win+E, Win+R and Print Screen sent straight to the remote session
- **RDP Sign out:** choose **Disconnect** to leave the session active and signed in on the remote computer, or **Sign out** to log the remote user off completely (with a confirmation dialog first); unavailable states explain why
- Import and export: SessionCTRL JSON (optionally encrypted, with secrets), `.rdp` files, OpenSSH `config`, plus import from **PuTTY** (Windows registry), **mRemoteNG** XML exports and **MobaXterm** session exports / `MobaXterm.ini`

### Built-in tools and remote administration
- Built-in tools: **Network tools** (ping, traceroute, TCP port check, DNS lookup and Wake-on-LAN in one diagnostics page), a **TFTP server with a built-in GET/PUT client**, **Application logs** (in-app viewer for the redacted daily logs), and **fast SMB file copy** to, from or between Windows PCs with live destination path folder/share suggestions, SHA-256 verification, retry of failed files, recent path history and a Sync/mirror mode
- **Ping monitor**: continuously ping several hosts or IP addresses in parallel (like many ping -t windows in one list), with live reply time, packet loss, min/max/average latency, consecutive-reply streak and a history strip per target, plus notifications when a host that was replying drops and when it recovers. **Per-task Direct or Proxy routing**: each target card shows and chooses its own route — **Direct · this PC** or **Proxy · via <proxy PC>** — so proxied and direct tasks can run concurrently without affecting each other, and each task's route is saved across restarts. A proxy PC runs pings over WinRM or over the SessionCTRL SMB agent (TCP 445 + administrator credentials), with automatic WinRM -> SMB agent fallback, and reply times, loss, history and drop/recovery alerts still appear here
- **Services section**: lists and controls Windows services on this PC or a saved remote PC over **WinRM** or the **SMB remote agent** (TCP 445 + saved administrator password, no WinRM needed; Auto falls back from WinRM to the SMB agent), with an explicit LOCAL/REMOTE computer-name badge plus the transport used (*via WinRM* / *via SMB agent*) and search, status filters, details and Start/Stop/Restart
- **Application logs viewer**: a dedicated in-app tab showing the redacted daily log files with live tail, text and level filters, copy/save, **Export sanitized** (choose specific log files or visible lines and hide IP addresses, host names, users, names, paths/URLs, MAC addresses and custom words with numbered placeholders), open-folder actions, plus a one-click *View application logs* link from Services errors and Settings › Advanced
- **PowerShell sessions section**: interactive ConPTY PowerShell consoles rendered with xterm.js and PSReadLine (colours, history, Tab completion menu, inline suggestions, Ctrl+C) plus an ISE-style script editor with PowerShell syntax highlighting, word completion (Ctrl+Space / Tab) and F5/F8 run; foldable quick-command categories, saved scripts, working-folder picker, embedded elevated sessions through UAC with no external PowerShell window, clear LOCAL/REMOTE location badges, and remote PowerShell from any session's context menu (elevated saved credential via the SessionCTRL SMB remote agent, non-elevated current user over WinRM)
- **AD-UserStatus** (the Active Directory account inspector, built in as a workspace tab): account lookup with lockout/disabled/password state, who disabled it and when, lockout source computer, per-DC non-replicated values, signed-in console/RDP/SMB sessions and safe actions (unlock, enable, reset password, sign off); a domain-wide **Users with issues** scan (locked, expired passwords, disabled, long-idle sessions) with filtering, sorting and CSV export; an audit log and connection settings. The header has a live **English / עברית** switch with full right-to-left layout; self-test/demo modes are not included.
- **Links and Shortcuts**: visual card deck for links, files, folders and PowerShell commands with captured page screenshots, favicons, and **categories** (assign a category in the editor, see its badge on the card and filter the deck by category); drag a real link from a browser's address bar or a Windows `.url` shortcut onto the page and it is recognized as a **Link** (UTF-16 browser drag formats, HTML anchors and `text/uri-list` are decoded correctly); click a URL card to open it in the default browser as before, or use its globe button / right-click menu to open it in the built-in Chromium browser as a new in-app tab
- **Built-in Chromium browser**: multi-tab WebView2 browser tabs with address/search bar, Back/Forward/Reload/Home, open-in-default-browser, saved workspace tabs, strict exact-origin **Fill login** from Vault password credentials (user-initiated only, top-level forms only, never submits, secrets typed via DevTools so they never enter script text/messages/logs), separate browser profile, blocked non-web protocols, auto pop-ups, downloads and permission prompts, and a `window.close` guard so pages cannot close app tabs or windows
- **Text & code editor (CodeMirror 6, offline)**: a first-class **Text editor** workspace tab with multiple file tabs (local, untitled and remote SFTP/SCP files), New/Open/Save/Save As/Reload/Close with unsaved-change prompts, syntax highlighting for 25 code and configuration languages plus plain text (auto-detected or manual), line numbers, active line, bracket matching, auto-indent/auto-close, folding, undo/redo, multi-cursor, regex find & replace, go-to-line, word wrap, font zoom, spaces/tabs, binary and too-large file guards, encoding and line-ending preservation, atomic saves, read-only/error messages and external-change warnings. **Hebrew and RTL** are first-class: automatic per-line base direction plus manual LTR/RTL modes, with correct cursor movement, selection and search highlights. Remote SFTP/SCP text files open in the same editor and save back atomically with a `.bak` backup and server-change confirmation. The CodeMirror bundle is local (no CDN or runtime network).

### Workspace, notifications and appearance
- **Tray quick menu and Active sessions**: right-click the notification-area icon for active sessions, recent sessions, TFTP start/stop, Connect to… and Disconnect all; the Start page shows an **Active sessions** panel with live status and Go to / Detach / Disconnect actions for every connected tab — and, while the built-in **TFTP server** is running, a *TFTP server* row there showing its bind address/UDP port and folder with *Go to* (opens the TFTP tab) and *Stop server* actions
- **Background notifications**: toasts (and an optional sound, on by default) when a background session drops, disconnects, reconnects or fails, and when a long transfer (15 s or more) finishes or fails
- **Color schemes with scheme-aware panes**: the chosen scheme tints the session library sidebar, title bar, Start page hero banner and workspace together; eleven added schemes - the light schemes Sunrise, Rosewater, Glacier, Seafoam, Buttercream, Orchid, Cloud, Terracotta, Frost (white, grey & light blue, with blue accents) and **Pure White** (a crisp white workspace with near-white surfaces, light grey sidebar and ink-black accent) plus the dark **Monochrome** (black & white, all status and protocol colors in grayscale) - join Arctic, Sandstone, Mint, Pearl, Blossom, Lavender, Ocean and Sage as well as the built-in dark schemes, each with a matching accent and six curated swatches; *Use scheme accent* returns to the scheme default
- **Font size:** *Settings → Appearance → Font size* enlarges or reduces interface text across the whole app — Smaller (90%), Normal (100%), Larger (115%) or Largest (130%) — applying instantly to the title bar, sidebar, lists, forms, dialogs and editors. Row and quick-list sizes scale too so text does not clip, and the terminal keeps its own font size.
- Optional **Stay signed in while a session is connected** (Settings → General): keeps Windows from locking or signing out for inactivity mid-session, even under a domain inactivity policy

### Security and vault
- **Professional password vault**: credential profiles with folder/category, tags, website URL, favorite pin, notes, created/changed/last-used dates; multi-term search across all fields, folder/tag/health filters, sorting (name, folder, type, recently used/changed, weakest first, favorites), multi-select bulk actions (move to folder, add tags, favorite, delete), details pane with masked password reveal, one-click copy user/password/URL with 30-second clipboard clearing, a **password health dashboard** (weak, reused, old >180 days, missing) with drill-down filters, a standalone **password generator / passphrase generator** dialog plus generator/reveal/strength meter in the credential editor, **KeePass (.kdbx) import and two-way KeePass sync** (add new credentials and metadata to a KeePass database or create one, update linked entries, optionally pull new entries back), encrypted JSON backup export/import, plaintext CSV import/export with explicit warnings, and automatic **clipboard clearing after 30 seconds** for copied secrets

---

## Screenshots

<p align="center">
  <img src="docs/screenshots/tour-0.107.gif" alt="SessionCTRL 0.107 quick tour — Start page, Links and Shortcuts, Ping monitor, Vault, Services, Network tools, session editor, Pure White and Monochrome" width="82%">
  <br>
  <em>Quick tour: Start page, Links and Shortcuts, Ping monitor, Vault, Services, Network tools, Cisco device editor and color schemes (v0.107.0)</em>
</p>

<p align="center">
  <img src="docs/screenshots/ping-monitor.png" alt="Ping monitor — parallel continuous pings with latency, loss and history strips" width="62%">
  <img src="docs/screenshots/ping-proxy-dialog.png" alt="Ping proxy PC dialog — run Proxy-routed ping tasks through another Windows PC over WinRM or the SMB agent" width="33%">
  <br>
  <em>Ping monitor — parallel pings with live latency, loss and history</em> &nbsp;·&nbsp; <em>Ping proxy PC (WinRM or SMB agent)</em>
</p>

<p align="center">
  <img src="docs/screenshots/clean-title-bar.png" alt="SessionCTRL 0.112 title bar with drag grip handle, brand move area, Quick connect and a single Tools menu instead of many tool icons" width="92%">
  <br>
  <em>Clean title bar — explicit grip and brand drag area, one Tools menu, and free draggable space around Quick connect</em>
</p>

<p align="center">
  <img src="docs/screenshots/tftp-active-session.png" alt="Start page Active sessions section listing the running TFTP server with address, port, folder, Go to and Stop server" width="49%">
  <img src="docs/screenshots/sanitized-log-export.png" alt="Export sanitized logs dialog with log file selection, sensitive-data categories and extra words to hide" width="49%">
  <br>
  <em>Active sessions — running TFTP server row</em> &nbsp;·&nbsp; <em>Export sanitized logs — file choices and categories to hide</em>
</p>

<p align="center">
  <img src="docs/screenshots/application-logs.png" alt="Application logs tab — live daily log with text and level filters showing redacted services warnings" width="49%">
  <img src="docs/screenshots/services-error.png" alt="Services error banner — readable WinRM failure message with fallback hint and View application logs button instead of CLIXML" width="49%">
  <br>
  <em>Application logs — filterable, live, redacted daily log viewer</em> &nbsp;·&nbsp; <em>Services — readable WinRM error and log shortcut</em>
</p>

<p align="center">
  <img src="docs/screenshots/rdp-signout.png" alt="RDP toolbar with labelled Disconnect and Sign out actions and the Sign out unavailable explanation dialog" width="49%">
  <img src="docs/screenshots/smb-copy-suggestions.png" alt="SMB copy destination path suggestions listing real folders under a share" width="49%">
  <br>
  <em>RDP — Disconnect vs Sign out with a clear unavailable explanation</em> &nbsp;·&nbsp; <em>SMB copy — live destination folder suggestions</em>
</p>

<p align="center">
  <img src="docs/screenshots/vault.png" alt="Password vault — health dashboard, folders, tags, details pane and masked passwords" width="49%">
  <img src="docs/screenshots/services.png" alt="Services — local and remote Windows services over WinRM or the SMB remote agent" width="49%">
  <br>
  <em>Vault — password health dashboard, folders, tags and details pane</em> &nbsp;·&nbsp; <em>Services — WinRM or SMB remote agent transport</em>
</p>

<p align="center">
  <img src="docs/screenshots/links-and-shortcuts.png" alt="Links and Shortcuts — categorized link cards with category badges and category filter" width="49%">
  <img src="docs/screenshots/font-size-comparison.png" alt="Font size setting — Normal 100% compared with Largest 130%" width="49%">
  <br>
  <em>Links and Shortcuts — categorized cards and link recognition</em> &nbsp;·&nbsp; <em>Font size — Normal (100%) vs Largest (130%)</em>
</p>

<p align="center">
  <img src="docs/screenshots/network-tools.png" alt="Network tools — ping, traceroute, TCP port check, DNS lookup and Wake-on-LAN" width="49%">
  <img src="docs/screenshots/session-editor-cisco.png" alt="Session editor — device type selector with Cisco auto-detection from the SSH banner" width="49%">
  <br>
  <em>Network tools — ping, traceroute, port check, DNS and Wake-on-LAN</em> &nbsp;·&nbsp; <em>Session editor — Cisco device type and SSH-banner detection</em>
</p>

<p align="center">
  <img src="docs/screenshots/ad-userstatus.png" alt="AD-UserStatus — Active Directory account inspector with English and Hebrew switch" width="49%">
  <img src="docs/screenshots/settings-appearance.png" alt="Settings — color schemes, accent colors, density, interface font and font size" width="49%">
  <br>
  <em>AD-UserStatus — Active Directory account inspector (English / עברית)</em> &nbsp;·&nbsp; <em>Settings — color schemes, accent colors and density</em>
</p>

<p align="center">
  <img src="docs/screenshots/scheme-pure-white.png" alt="Pure White color scheme — pure white workspace and cards with light grey borders and ink-black accent" width="49%">
  <img src="docs/screenshots/scheme-monochrome.png" alt="Monochrome color scheme — dark black and white with grayscale status and protocol colors" width="49%">
  <br>
  <em>Pure White — light scheme with pure white surfaces and an ink-black accent</em> &nbsp;·&nbsp; <em>Monochrome — dark black &amp; white scheme</em>
</p>

---

## 1. Install and run

**Requirements:** Windows 10 version 2004 (build 19041) or later, 64-bit (Windows 10 22H2 and Windows 11
are supported), and the Microsoft Edge WebView2 Runtime. WebView2 ships with Windows 11 and current
Windows 10 builds. Without it, RDP and file transfer still work, but terminals and the built-in browser
tell you to install the runtime from <https://go.microsoft.com/fwlink/p/?LinkId=2124703>.

**Installer:** run `SessionCTRL-<version>-x64.msi`. It installs per machine into
`C:\Program Files\SessionCTRL`, adds a **SessionCTRL** Start menu entry, and appears in
*Settings → Apps* for uninstall. Uninstalling leaves your data in `%LOCALAPPDATA%\SessionCTRL`; delete
that folder too to remove everything. The vault key is a Credential Manager entry named
`SessionCTRL/VaultKey/<id>`; you can delete it from *Settings → Advanced → Reset secret vault* before
uninstalling, or in Windows Credential Manager.

**Upgrading from an earlier version:** run the new `SessionCTRL-<version>-x64.msi`; the installer upgrades in place (same `UpgradeCode`, new ProductCode). Your sessions, credentials, keys, settings and vault data in `%LOCALAPPDATA%\SessionCTRL` keep working, and the database migrates automatically to the current schema.

**Standalone exe (no install):** `artifacts\portable\SessionCTRL.exe` is one self-contained file, with
.NET included. Copy it anywhere and double-click it; no admin rights are needed. On first start it
unpacks its runtime files to `%TEMP%\.net\SessionCTRL\`, so the first launch takes a few seconds longer.
It uses the same data folder as the installed app (`%LOCALAPPDATA%\SessionCTRL`) unless you pass
`--data-dir`.

**Portable / side-by-side:** `SessionCTRL.exe --data-dir D:\SessionCTRLData` keeps the database, logs,
backups and WebView2 cache in that folder. Each data folder runs as its own instance. The vault key still
lives in Credential Manager, because Windows DPAPI protects it for your account.

## 2. Build from source

Prerequisites: .NET 8 SDK (x64) and Windows. The WiX Toolset 5 comes in automatically as an MSBuild SDK
from NuGet.

```powershell
dotnet build SessionCTRL.sln
```

```powershell
dotnet test tests\SessionCTRL.Tests\SessionCTRL.Tests.csproj
```

```powershell
dotnet run --project src\SessionCTRL.App
```

```powershell
.\build.ps1
```

`build.ps1` runs the tests, makes a self-contained ReadyToRun publish in `artifacts\publish`, builds
the standalone single-file `artifacts\portable\SessionCTRL.exe`, and builds
`artifacts\installer\SessionCTRL-<version>-x64.msi`. The MSI's Windows version check reads the real build
number from the registry, because Windows Installer reports Windows 10 and 11 as build 9600. Options: `-SkipTests`, `-Version 1.2.0` and `-ZipDestination H:\`.
It also writes `artifacts\installer\SHA256SUMS.txt`, packs the `installer` and `portable` folders into
`artifacts\sessionctrl<version digits>.zip` (for example `sessionctrl070.zip` for 0.7.0), and copies
that zip to `H:\` for the automatic test hand-off when the drive is available (set `-ZipDestination ""`
to skip the copy).

**SSH integration tests** start a real, throwaway OpenSSH server on 127.0.0.1 with generated keys.
They need the Windows OpenSSH server binaries (`C:\Program Files\OpenSSH\sshd.exe`) and
`ssh-keygen.exe`, and are skipped with a clear reason when those are missing. No admin rights or
installed service are required.

### Signed builds

1. Get an Authenticode code-signing certificate (an OV or EV certificate from a public CA, or an
   Azure Trusted Signing profile) and install it in `CurrentUser\My`, or use a hardware token.
2. Install the Windows SDK, which provides `signtool.exe`.
3. Run `$env:SESSIONCTRL_SIGN_THUMBPRINT = "<certificate thumbprint>"; .\build.ps1`.
   The script signs `SessionCTRL.exe` before packaging and signs the MSI afterwards (SHA-256, RFC 3161
   timestamp).
4. For CI, keep the certificate in a secret store (Azure Key Vault plus AzureSignTool, or Trusted
   Signing) and replace the `Sign` function in `build.ps1` with the matching call. Never commit
   certificates or passwords.

---

## 3. Architecture

```
SessionCTRL.Core            (net8.0, no UI, no I/O)
  Models, SettingsBag + SettingsResolver (inheritance), validation, quick-connect parser,
  .rdp / OpenSSH config / native JSON formats, fuzzy search, redaction, snippet expansion,
  transfer conflict resolution, connection state model, browser address/origin/navigation and credential-match rules
SessionCTRL.Infrastructure  (net8.0-windows)
  Storage: SQLite database with migrations, DataStore (in-memory cache + change events), AppPaths
  Security: SecretVault (AES-256-GCM, DPAPI-protected key in Credential Manager)
  Services: settings, credentials, audit history, app log, import/export
  Ssh: SshConnector (jump hosts, proxies, auth, host keys), terminal sessions, tunnels, session logs, agent
  Transfers: SFTP and SCP file systems, persistent TransferQueue
  Tftp: TFTP server (RFC 1350, blksize/windowsize/tsize options)
  Smb: SMB copy engine (UNC/local paths, temporary WNet credentials, conflict policies, progress, cancel)
  AdUserStatus: Active Directory LDAP/replication/event-log inspection, actions, remote session scan/sign-off, JSON-lines audit log
  Connections: ConnectionRegistry (single lifecycle and state for every open connection)
SessionCTRL.App             (WPF, net8.0-windows10.0.19041)
  MVVM (CommunityToolkit.Mvvm) + Microsoft.Extensions.DependencyInjection
  Views, themes, terminal host (WebView2 + xterm.js), built-in browser host (WebView2), RDP host (ActiveX),
  detached/full screen windows, tool tabs (TFTP server, SMB copy, AD-UserStatus account inspector,
  Archive manager, browser), dialogs, toasts, palette, lock
```

- **Layering.** Core has no dependencies on Windows or the UI and is fully unit-tested. Infrastructure
  does all I/O behind interfaces. The App layer only composes and presents.
- **Connection lifecycle.** Every connection (terminal, file browser, RDP) registers a
  `ConnectionHandle` with the `ConnectionRegistry`. The handle reports a single state:
  Idle → Connecting → Connected → Reconnecting → Disconnected or Failed (with a `FailureKind` and a
  suggested fix). The explorer, tab strip, details panel and status bar all read that state.
- **Async everywhere.** Network and file work runs off the UI thread with `CancellationToken`s and
  timeouts. Every connect screen has a Cancel button, and transfers can be paused and cancelled.
- **Settings inheritance.** A session's effective settings are resolved as global defaults, then each
  folder from the root down, then the session itself. The first explicit value wins. Editors show
  where each inherited value comes from, and a Reset button returns it to inherited.
- **Persistence.** One SQLite database, `sessionctrl.db`, in WAL mode. Schema migrations run at startup
  and take a backup first. Workspace state (open tabs, layout, window position) is saved as you go and
  restored at the next start.
- **Airspace.** WebView2 and the RDP ActiveX control are native windows, so WPF content can't be drawn
  over them. Dialogs, toasts, the command palette and the lock screen are separate owned windows. Tab
  toolbars and status bars sit next to the native surface, never on top of it.
- **Tabs host.** Every open tab's view stays alive, and only the selected one is visible. Switching
  tabs therefore never reconnects or reloads a terminal. A 2 MB replay buffer lets a terminal that
  moves to its own window redraw its history.
- **Built-in browser.** `BrowserTabViewModel` is a regular workspace tab backed by `BrowserTabView`
  (WPF toolbar + placeholder around a WebView2). Each tab has its own `CoreWebView2`, created from a
  shared `BrowserEnvironment` that uses a separate `webview-browser` user-data folder and disables OS
  single sign-on. Web content has no host objects and no web-message channel, so there is no bridge to
  allow-list or leak. `CoreWebView2.NavigationStarting` allows only http(s) and `about:blank`;
  `NewWindowRequested` opens user-initiated http(s) pop-ups as new `BrowserTabViewModel` tabs and blocks
  automatic ones; `DownloadStarting` saves downloads to the user's Downloads folder with unique names (no overwrite), reports start/completion/interruption in the tab status bar and raises a completion toast with *Show in folder*;
  `PermissionRequested` always denies; a document-created guard makes `window.close()` a no-op so the
  WPF WebView2 control's parent-window close handler can never be triggered by a page. The toolbar
  offers saved logins from `BrowserRules.FindMatchingCredentials`, which compares the credential URL's
  normalized scheme + IDN host + non-default port with the page origin (no subdomains/ports/scheme
  mismatches; non-Password profiles and entries without a URL never match). On an explicit pick,
  `BrowserTabViewModel.FillCredentialAsync` reads the password from `CredentialService` only for that
  call, and `BrowserCredentialFiller` re-reads the live top-level `location.href` (not just
  `CoreWebView2.Source`, which a canceled cross-origin download can skew), checks origin before every
  field, focuses inputs with a constant script, types through DevTools `Input.insertText`, and never
  submits. Browser tabs persist as `WorkspaceTab { Kind = "browser", Url = ... }` and restore only
  http(s) URLs, otherwise opening a blank new tab; closing a tab disposes its WebView2.
- **Detach and full screen.** SSH terminal, file browser and Remote Desktop tabs can move to a
  dedicated window (the connection stays open) and be reattached to the tab strip later; closing the
  detached window closes the session. Drag a session tab below/outside the tab strip to tear it off
  into a new window at the pointer; drag a detached window's header bar back onto the main window (its
  tab strip places it at the drop position, anywhere else docks it at the end). SaveWorkspace stores
  every detached window in `WorkspaceState.DetachedWindows` with its session/kind, Left/Top/Width/Height
  and Maximized flag, and RestoreWorkspace reopens each one at its saved placement (clamped so its title
  bar stays reachable) when *On startup* is *Restore previous tabs*. A new detached window opens near the main window (clamped inside
  the desktop), is brought to the front and is not minimized by spurious minimize requests the RDP
  control sends while it is being re-parented. Any connection tab can go full screen on the monitor it
  is on or on a chosen display, at that monitor's real resolution. A small top-edge bar (separate
  top-most window, because native surfaces cannot be overlapped) shows the session title, display
  picker, Pin, Minimize and Exit full screen; F11 or Ctrl+Alt+Break also leaves full screen. RDP tabs
  re-parent the live ActiveX host, so the session survives detach, full screen and reattach. Entering
  or leaving full screen never reconnects an RDP session: the remote desktop is resized live when the
  server supports dynamic resolution (`UpdateSessionDisplaySettings`), and when it doesn't the
  picture is scaled with SmartSizing to fill the screen (and kept scaled in the tab while the remote
  size differs), so the session stays connected throughout.
- **Two screens (extended).** When two or more displays are connected, RDP tabs show a second
  toolbar button that turns the session into true extended multi-monitor RDP across every display.
  SessionCTRL places one borderless window over the combined bounds of all displays and enables the
  Remote Desktop control's multi-monitor mode (`IMsRdpClientNonScriptable5.UseMultimon`), so Windows
  on the remote side sees each local display as its own monitor: separate wallpapers and taskbars,
  and windows maximize per screen instead of one giant stretched desktop. The full screen bar stays
  centred on one display (the primary screen inside the area) so it never straddles the seam between
  monitors. Multi-monitor is a connection-time setting, so switching an already connected session
  into or out of two-screen mode reconnects it once with a fresh control (using the saved credential,
  or asking for the password when it isn't saved). It is also in the RDP full-screen icon's
  right-click menu, the tab context menu (*Full screen on → All displays (extended)*), the full
  screen bar's Display menu and the command palette (*Full screen across all displays (extended)*).
  Leaving full screen returns the tab to the tab strip and reconnects once to a single-monitor view.
  On a control that doesn't support multi-monitor, SessionCTRL falls back to one wide desktop at the
  combined resolution (SmartSizing if the server can't resize live). The external client's *Use all
  monitors* RDP option remains available per session as *Open in Remote Desktop Connection*.
  **Remembered per session:** entering two-screen mode (toolbar, tab menu or the full-screen bar's
  Display menu) stores *Open on all displays (extended)* on the session, so its next connect opens
  directly on both displays without another click; choosing a single display from the bar clears the
  preference, while simply leaving full screen keeps it. The same option can be set explicitly in
  the session editor (RDP settings, inherited like every other setting) and falls back to the normal
  Display mode when only one display is connected.
- **Send keys (RDP).** The keyboard button in the RDP toolbar opens a menu of key combinations that
  are awkward or impossible to send from the local keyboard: Ctrl+Alt+Del (secure attention),
  Ctrl+Esc, Alt+Tab, Alt+Shift+Tab, Windows key, Win+D, Win+E, Win+R and Print Screen. They are sent
  with the control's `IMsRdpClientNonScriptable::SendKeys` as scan-code sequences (up to 20 keys,
  one atomic call), so nothing is sent to the local desktop.
- **Disconnect vs Sign out (RDP).** The RDP toolbar shows two clearly labelled actions while a
  session is open: **Disconnect** closes the Remote Desktop window but leaves the user signed in and
  apps running on the remote computer (reconnect later to resume); **Sign out** ends the Windows
  session completely and closes its apps. Sign out always asks for confirmation in a dialog that
  explains the difference and names the account that will be logged off; cancelling keeps the
  connection as it is. When Sign out cannot run (not connected yet, external Windows Remote Desktop
  client / missing control, or a connection without a user name or password) clicking it shows a
  clear explanation instead of failing silently. Execution uses the RDP connection's own saved (or
  prompted, in-memory) credentials: on the remote computer it enumerates Windows sessions and calls
  `WTSLogoffSession` only for the matching RDP session (never a console session), through WinRM with
  automatic fallback to the SessionCTRL SMB agent (or directly with the local WTS API when the host is
  this PC). The password is kept only in memory for the active connection and cleared on disconnect,
  discard and dispose. The WinRM helper loads DPAPI `ProtectedData` correctly on both Windows PowerShell
  5.1 and PowerShell 7 (plus other WinRM scripts: remote Services, elevated remote PowerShell and the
  ping proxy). Account matching treats DNS domains/UPNs and the NetBIOS domain reported by Terminal
  Services as equivalent (`corp.example\user` matches `CORP\user`), including when sign out falls back to
  the SMB agent.
- **Wake-on-LAN.** Each session can store an optional MAC address (Edit session → Wake-on-LAN MAC
  address; formats like `AA:BB:CC:DD:EE:FF`, `AA-BB-CC-DD-EE-FF`, `AABB.CCDD.EEFF` or plain hex
  are accepted and normalized). The explorer context menu, the command palette
  (*Wake PC and connect (Wake-on-LAN)*) and the `session.wake` command send a 102-byte magic packet to
  the limited broadcast address and each active adapter's subnet broadcast on UDP ports 9 and 7,
  record it in the activity history, then poll the session's host and port every 2 seconds. When the
  PC answers (normally within a few seconds to a minute) the session connects automatically; after
  two minutes without an answer a notification explains what to check. Works for RDP, SFTP and SSH
  sessions.
- **Quick Reconnect.** When a session tab's connection is stopped, failed or idle, a Reconnect button
  appears on the tab title (next to Close). One click reconnects that tab without selecting it first.
- **Maximized window and the taskbar.** SessionCTRL's borderless window fits itself exactly to the work area of
  its display (the part above the taskbar), on every display and DPI, re-fits when the taskbar or display
  layout changes, and restored windows are clamped inside the work area, so the status bar and bottom panel
  are never hidden behind the taskbar. Saved window position, size and maximized state are restored on startup.
- **Terminal color schemes.** Each SSH session inherits a terminal palette from its folder or global
  defaults: SessionCTRL Night, SessionCTRL Day, Paper, Breeze, Ember, Glacier, Midnight or Contrast.
  Schemes are stored in the session settings, so different sessions can use different palettes.
  *Save output* (Ctrl+Shift+S) writes the active pane's scrollback and screen to a plain-text file
  you choose.
- **Brand design (SessionCTRL "Mist" & "Midnight").** The whole interface follows the SessionCTRL brand
  artwork: airy ice-blue **Mist** for the light theme, deep navy **Midnight** for the dark theme, the swirl
  brand mark in the title bar, empty states, lock screen and installer, rounded cards, pill tabs and
  filters, and the SessionCTRL blue gradient for primary actions (New, Connect, Unlock). The start page
  opens with the branded hero banner (light or dark variant matching the theme), quick-action cards with
  icon tiles, tool cards, recent/favorites panels and shortcut pills. Standard is the default scheme; the
  additional fixed colour schemes remain available in Settings > Appearance: dark Midnight blue, Graphite ember, Forest and Plum; light Arctic, Sandstone, Mint, Pearl, Blossom, Lavender, Ocean, Sage and the eight added light schemes Sunrise, Rosewater, Glacier, Seafoam, Buttercream, Orchid, Cloud and Terracotta; and the three mixed sidebar/workspace variants. The chosen scheme's accent tints the workspace, title bar, session library gradient, title-bar brand tile, Start page hero banner and card accents, so both the left sidebar and the main area visibly follow the scheme. Settings saved before the
  redesign are migrated once to Standard so the new brand look applies immediately. By default the app now
  opens on the **Start (home) page**; *Restore previous tabs* is still available in Settings > General.
- **Branded loading screen.** At launch SessionCTRL plays the animated SessionCTRL GIF (swirling mark,
  wordmark and drifting ice ribbons) inside a rounded, shadowed splash card with a version badge, a loading
  caption and a slim brand progress shimmer while the workspace loads (shown for about one full GIF loop, ~3.8 s
  minimum), then fades into the main window.
- **Ping monitor section.** Open it from the title-bar Ping icon, *New › Ping monitor*, the start page or
  the command palette (`open.ping`), or right-click a saved host in the Sessions pane → *Ping host* to
  start monitoring that address immediately. Enter one hostname or IP address and press Enter, or paste
  several separated by commas, spaces or new lines; each target gets its own parallel continuous ping
  loop. The header badge and summary line show how many targets are online, offline, waiting or paused.
  Every target card shows a live state (Online, Offline, Waiting, Paused), the resolved IP address, the
  latest latency in ms with average and min/max, packet loss percentage with received/lost counts and
  the current streak of replies or failures, the last reply detail, and a 60-ping latency history strip
  (green bars scale with latency, red bars are failed pings). The **Interval** picker sets 1, 2 or 5
  seconds between pings for all targets; **Pause all / Resume all** freezes or resumes every loop, and
  each card has a remove button plus **Clear** for all. Alerts: once a target has answered successfully
  and then stops replying, SessionCTRL shows a **Ping drop** warning notification (with the reply count,
  average latency and failure reason), a tray balloon if the tray icon is shown, and logs it; when the
  host replies again a **Ping restored** notification reports how long it was down and the new reply
  time. Targets that never answered stay offline without a drop alert until they answer first.
  **Per-task routing (direct or proxy):** every target card shows a route badge — **Direct · this PC**
  (local ICMP) or **Proxy · via <proxy PC>** — and clicking the badge switches just that task between
  direct and proxy. Multiple tasks can run concurrently with different routes (for example one proxied
  target and one direct target); each task keeps its own isolated ping loop and, when proxied, its own
  proxy session, so changing or stopping one task never affects another. Click **Proxy PC** in the
  header to configure the proxy Windows computer used by Proxy tasks: enter the proxy hostname or IP,
  pick a transport (*Auto: WinRM first, fall back to SMB agent*, *WinRM only* or *SMB agent only*) and
  optionally a user name and password; leave both empty to use your current Windows user over WinRM.
  The SMB agent uses TCP 445 and a local administrator account, permanently installs the SessionCTRL remote
  agent as the automatic LocalSystem service **SessionCTRLRemoteAgent** and keeps it installed and running to
  serve ping requests; closing a proxy session only disconnects that session. WinRM needs PowerShell Remoting
  on the proxy (TCP 5985, `Enable-PSRemoting -Force`).
  Each target's route choice is persisted with the task and restored after restarting SessionCTRL;
  proxy credentials stay in memory only (the password is never saved), and connection settings
  (address, user name, transport) can be remembered across restarts. Changing the proxy PC updates and
  restarts only tasks set to Proxy; direct tasks keep running untouched. If a proxy task cannot reach
  the proxy, its card shows the error (and the header banner shows the reason), while direct tasks
  keep working.
- **Remote PowerShell from the explorer.** Right-click a saved session in the Sessions pane and choose
  *Open remote PowerShell*. *Elevated — saved credential* opens a real console on the remote computer through
  the SessionCTRL **SMB remote agent**: the session's saved username/password (a saved Password credential is
  required) is used only to authenticate SMB (TCP 445) and the Service Control Manager RPC pipe; SessionCTRL
  installs a tiny agent executable permanently at `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe`,
  registers and starts it as the automatic LocalSystem service `SessionCTRLRemoteAgent`, and connects to its
  two one-way named pipes. The agent hosts Windows PowerShell inside ConPTY **on the remote computer** (as
  LocalSystem, so the session is elevated) and stays installed and running; closing the tab or session only
  ends that session. No local PowerShell process is started for this session. *Non-elevated — current Windows
  user* connects over WinRM using integrated authentication (`New-PSSession` without credentials, then
  `Enter-PSSession`), which requires WinRM/PowerShell Remoting on the target (`Enable-PSRemoting -Force` in
  an elevated PowerShell there) and TCP 5985 reachable; if the WinRM connection fails, the script prints the
  hint and closes the local PowerShell process instead of leaving a local prompt that could be mistaken for
  the remote computer. In both cases the tab title, session header badge and session list show **REMOTE PC ·
  name (host)** versus **LOCAL PC · computer-name**, plus the access badge, so it is always clear where a
  console runs; when the remote agent cannot be reached the tab says *Remote · connection failed*, prints the
  error and does not accept input.
- **Services section.** Open it from the title-bar Services icon, *New › Services*, the start page, the
  command palette (`open.services`) or right-click a saved session → *Open Services*. The **Computer**
  picker chooses *This PC — &lt;name&gt; (local)* or any saved remote computer (e.g. *DC01 — host
  (remote)*); the header badge and tab title show **LOCAL PC · name** or **REMOTE PC · name (host)**.
  Services are listed with status, display name, service name, startup type and PID, with All/Running/
  Stopped filter pills and search. Selecting a service shows its description and Start/Stop/Restart
  buttons (Stop/Restart ask first); right-clicking a service row also offers **Start service**, **Stop
  service**, **Restart service** and **Refresh list**. Local queries and actions run through PowerShell locally. Remote queries and actions use the selected
  **Transport**: WinRM (saved credential when present, otherwise the current Windows user), the **SMB agent**
  (TCP 445 + saved administrator password, permanent automatic LocalSystem service `SessionCTRLRemoteAgent`
  at `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe`, no WinRM or current-user elevation needed), or
  **Auto** (WinRM first, automatic SMB agent fallback on connectivity errors). The badge shows which transport
  actually served the request. Starting/stopping local services needs SessionCTRL to run as
  administrator; remote WinRM actions need an administrator token, while SMB agent actions run as LocalSystem.
- **PowerShell section.** Open it from the title-bar PowerShell icon, *New › PowerShell sessions*, the
  start page card or `open.powershell`. It has two panes in every tab: an **ISE-style script editor**
  (PowerShell syntax highlighting, line numbers, word completion popup for cmdlets, functions, aliases,
  keywords, variables and common parameters; F5 runs the whole script, F8 runs the selection or current
  line) above an **interactive PowerShell console** running in a real Windows pseudo console (ConPTY) and
  rendered with the bundled xterm.js terminal. The console is the real PSReadLine experience: coloured
  syntax as you type, history, Tab completion menu, inline predictions (PowerShell 7), Ctrl+C,
  Read-Host prompts and native console programs. Each tab keeps one or more persistent local sessions
  (`pwsh` when installed, otherwise Windows PowerShell 5.1) with a working-folder picker, Restart, Ctrl+C,
  Copy/Save/Clear output and a light-blue "mist" background (not black and not white). The shield button
  in the Sessions header starts a new **elevated** session: SessionCTRL relaunches its own executable with
  `runas` in a hidden `--elevated-pty` helper mode that hosts the ConPTY PowerShell behind a named pipe,
  so after the UAC prompt the administrator console appears inside the same tab, without opening an
  external PowerShell window. The left sidebar offers a built-in **Quick commands** library (computer
  summary, uptime, IP configuration, listening ports, active connections, DNS cache, Wi-Fi profiles, top
  CPU/RAM processes, services, disks, large folders, recent system errors, firewall profiles, local
  administrators) and a **Saved scripts** library stored in the local database (`powershell_scripts`)
  that can be created, edited, deleted and run in one click.
- **Links and Shortcuts.** Open it from the *Tools* menu, *New > Links and Shortcuts*, the start page card or `open.shortcuts`. Links, files, folders and PowerShell commands are shown as rounded cards with a live page screenshot, favicon, title, host/path and kind badge plus an optional **Category** badge; click a card to open it (URL in the default browser as before, file/folder in Explorer or its app, PowerShell command in a new PowerShell session); URL cards also have a globe button and a right-click menu entry **Open in SessionCTRL browser** that opens the link in a new built-in Chromium browser tab. Use the type filter pills, the **Filter by category** picker (All categories, each category, Uncategorized) and the search box, pin favorites, edit or delete cards, assign a category in the editor (pick an existing one or type a new one, up to 60 characters) and refresh a URL's screenshot. **Drag a real link from Chrome, Edge, Firefox or Opera's address bar and drop it anywhere on the page** - plain text, `text/uri-list`, `UniformResourceLocatorW`, Firefox `text/x-moz-url` (UTF-16LE decoded), HTML anchors/`og:title` and a dropped Windows `.url` Internet Shortcut are understood and classified as **Link (URL)** rather than a file or command; a drop overlay highlights the page while dragging. Files and folders can also be dragged in from Explorer, and *Paste link* adds the URL currently on the clipboard. New URL shortcuts are captured off-screen with WebView2 (title, favicon via `GetFaviconAsync` and a 640x360 PNG screenshot via `CapturePreviewAsync`) and stored in `shortcuts` with their category (schema 9); offline pages simply keep the styled initial card until you refresh.

## 4. Security model

| Concern | How it is handled |
|---|---|
| Secret storage | Passwords, key passphrases, private keys and other secrets are encrypted with **AES-256-GCM** and stored in the `secrets` table, separate from sessions and credential profiles, which only hold an opaque id. The 256-bit vault key is protected with **DPAPI (current user)** and stored in **Windows Credential Manager**. Copying the database to another account or PC does not reveal any secret. |
| Plaintext | Secrets never go into settings, normal database rows, logs, crash reports, diagnostics or the secret-free exports. Password boxes are never data-bound; their contents go straight to the vault or the connection and are cleared when the dialog closes. Private key bytes are wiped after use where the library allows. |
| Exports | *Without secrets* (the default) omits every password, passphrase and key. *With secrets* encrypts the whole file with a passphrase you choose (PBKDF2-SHA256 with 600,000 iterations, then AES-256-GCM). `.rdp` and OpenSSH config exports never contain passwords. |
| Logs | Application logs, session logs, audit history and error messages pass through the redactor, which masks `password=`, `token=`, bearer and basic credentials, private-key blocks and similar values. Redaction is always on. Telemetry: none. The in-app Application logs tab only reads these redacted local files; PowerShell CLIXML errors are decoded to readable text before display and logging. |
| SSH host keys | Unknown keys show the SHA-256 fingerprint and key type, with three choices: trust, connect once, or don't connect. A **changed key blocks the connection** and is never accepted automatically. It can only be replaced after you confirm you have verified it. An optional strict policy refuses every unknown host. Known hosts can be edited, imported and exported. |
| RDP certificates | The control's server authentication level is set to *warn* by default, so certificate problems are shown to you. Per session you can choose *block* (refuse on any problem) or *don't verify* (for labs only; it is labelled as unsafe). |
| Risky actions | Deleting sessions or folders, deleting remote files, overwriting files, multi-line pastes, broadcast input and resetting the vault all ask first and say exactly what will happen. Agent forwarding is not offered (see limitations). |
| Untrusted input | Imported files are size-limited, schema-checked and length-truncated, and unknown enum values are skipped. Server-supplied file names are sanitized before any local path is built (no `..`, no device names, no path separators), and downloads are confined to the chosen folder. The terminal page is local-only: navigation away from it is blocked, and links open only after you confirm. |
| App lock | Optional lock after idle time and when Windows locks or resumes. Unlocking requires **Windows Hello** (PIN, face or fingerprint). The lock screen disables the main window and every embedded surface. |
| SMB copy credentials | Optional per-side user names and passwords are used for one copy only. They go straight from the password boxes to Windows (`WNetAddConnection2` with `CONNECT_TEMPORARY`), are never bound, logged or saved, and the boxes are cleared when the copy ends or the tab closes. Connections that Windows already has to a share are reused and left untouched. Destination path suggestions use the same temporary connection per lookup and release it afterwards; they never open dialogs or log the path contents. |
| RDP Sign out | Sign out needs the account and password that opened the Remote Desktop connection; a saved Password credential is read from the vault, or a password typed at the sign-in prompt is kept in memory only for the active connection and cleared on disconnect, discard and dispose. It is passed to the remote logoff through the same DPAPI-protected short-lived credential file as Services (deleted immediately), or through the permanent SMB agent service; only the matching RDP session (`RDP-…` window station) is logged off, never the console session, and only after the confirmation dialog. |
| Built-in tools | The TFTP server has no authentication or encryption by design (the tab warns about this); uploads and overwriting are off by default and clients can only reach files inside the chosen folder. Saved terminal output and SMB copies are user-initiated local actions recorded in the activity history without file contents. |
| Browser login capture | A constant, secret-free observer injected into the built-in browser can only report that a sign-in form is present or pass the credentials the user just submitted on an http(s) page. A random per-surface token and http(s) sender origin are validated; the save/update confirmation always shows the exact origin and user name and nothing is saved without confirmation. Passwords go straight to the encrypted Vault, are never logged, never shown in status text and are not kept after the dialog closes. |
| Staying signed in | Off by default (*Settings → General → Stay signed in while a session is connected*). While enabled and at least one session is connected, SessionCTRL holds the display/system execution state and resets Windows' last-input timer every 25 seconds with a two-step ±1 px mouse nudge (skipped while a mouse button is held; never sends keystrokes). This can defeat screensaver, idle-lock and domain machine-inactivity sign-out policies, so enable it only where that is acceptable. The status bar shows *Staying signed in* while it is active. |

## 5. Keyboard shortcuts

All of these can be changed under *Settings → Shortcuts*, and the editor detects conflicts.

| Action | Default |
|---|---|
| Command palette | Ctrl+K, Ctrl+Shift+P |
| Quick connect / smart search | Ctrl+L (saved sessions, saved websites/links/shortcuts and recent hosts; Enter opens; Shift+Enter connects and saves) |
| Search sessions | Ctrl+F |
| New session / new folder | Ctrl+N / Ctrl+Shift+N |
| Close tab | Ctrl+W, Ctrl+F4 |
| Reopen closed tab | Ctrl+Shift+T (also tab-strip button, tab menu and All open tabs menu) |
| Pin / unpin tab | Right-click a tab -> Pin tab / Unpin tab (or command palette `tab.pin`) |
| Next / previous tab | Ctrl+Tab, Ctrl+PgDn / Ctrl+Shift+Tab, Ctrl+PgUp |
| Go to tab 1–8 / last tab | Ctrl+1 … Ctrl+8 / Ctrl+9 |
| Duplicate tab | Ctrl+Shift+D |
| Reconnect | Ctrl+Shift+R |
| Detach tab to its own window / reattach | Tab menu or tab toolbar button (command palette: *Detach tab to its own window*) |
| Split terminal right / down | Alt+Shift+= / Alt+Shift+- |
| Broadcast input | Ctrl+Shift+B |
| Save terminal output to a file | Ctrl+Shift+S |
| Toggle explorer / bottom panel / details | Ctrl+Shift+E / Ctrl+J / Ctrl+Shift+I |
| Full screen | F11 (main window; a selected Remote Desktop session goes full screen at the monitor's resolution; in a detached window, toggles full screen) |
| Full screen session on this monitor / on display 1–4 | Shift+F11 / command palette, tab menu or the full screen bar |
| Full screen across all displays (extended, 2+ displays) | Two-screen button in the RDP tab toolbar, RDP full-screen icon right-click menu, tab menu → Full screen on → All displays (extended), full screen bar → Display, or command palette |
| Settings | Ctrl+, |
| Lock | Ctrl+Shift+L |
| Explorer: connect / rename / delete / multi-select | Enter / F2 / Delete / Ctrl+click or Ctrl+Space |
| Terminal: copy / paste / find / select all | Ctrl+Shift+C, Ctrl+Insert / Ctrl+Shift+V, Shift+Insert (Ctrl+V also pastes) / Ctrl+Shift+F / Ctrl+Shift+A |
| Terminal: copy on selection (Ctrl+C) | Ctrl+C copies and clears the selection when text is selected; with no selection Ctrl+C goes to the remote shell (SIGINT) |
| Terminal zoom in / out / reset to 100% | Ctrl+= (also Ctrl+Shift+= and numpad +) / Ctrl+- (also numpad −) / Ctrl+0 — or the `− 100% +` toolbar control and command palette (`terminal.zoom.in`, `terminal.zoom.out`, `terminal.zoom.reset`) |
| Terminal right-click menu / keyboard menu | Right-click, Shift+F10 or the Context-menu key → Copy, Paste, Select all, Find…, Clear scrollback, Reset terminal, Save output, Split right/down |
| Terminal scrollback | Shift+PageUp / Shift+PageDown (page), Ctrl+Shift+Home / Ctrl+Shift+End (top / bottom), Ctrl+Shift+Up / Ctrl+Shift+Down (one line); mouse wheel also scrolls |
| Terminal links (plain URL or OSC 8) | Ctrl+Click a link → confirmation with *Open in browser* or *Copy link*; hover shows a hint bar |
| Terminal middle-click paste | Off by default; enable *Settings › Terminal › Middle-click pastes* |
| Terminal clear scrollback | Right-click → Clear scrollback (or command palette `terminal.clearscrollback`) |
| Text editor: new file | Ctrl+Alt+N anywhere; Ctrl+N while the editor page has focus |
| Text editor: open local file | Ctrl+O |
| Text editor: save / save as | Ctrl+S / Ctrl+Shift+S (while the editor page has focus) |
| Text editor: close the active file tab | Ctrl+W (closes the editor tab when focus is outside the page) |
| Text editor: find & replace / go to line | Ctrl+F / Ctrl+G |
| Text editor: zoom in / out / reset | Ctrl+= / Ctrl+- / Ctrl+0 (or the − size + Reset toolbar controls) |
| Text editor: multi-cursor | Alt+click, or Ctrl+D to add the next occurrence of the selection |

Command palette prefixes: `>` commands only, `@` sessions and open tabs, `#` snippets.

When a terminal has focus, **Ctrl+letter and Alt+letter keys still go to the remote shell** (for
example Ctrl+W, Ctrl+L, Ctrl+K and Ctrl+F). The only exceptions are the terminal editing keys listed
above: Ctrl+C (copies only when text is selected), Ctrl+V (paste), Ctrl+Shift+letter shortcuts,
Ctrl+= / Ctrl+- / Ctrl+0 (zoom) and F-keys. Use the Ctrl+Shift variants, F-keys or Ctrl+Tab for
SessionCTRL actions while typing in a terminal.

---

## 6. Built-in tools

These tools open as tabs from **New**, the start page cards, the title-bar icons or the command palette (`open.nettools`, `open.tftp`, `open.smbcopy`).

### Network tools

A local diagnostics tab to test reachability before connecting (title-bar globe icon, Start page **Network tools** card, *New › Network tools* or command palette `open.nettools`).

- **Target host:** one host name or IP address shared by Ping, Traceroute, TCP port check and DNS lookup, with an optional *saved session* picker that fills it in.
- **Ping:** sends 1–20 ICMP echo requests (default 4), lists each reply with address, time and TTL, then a summary with sent/received/lost counts, loss percentage and min/max/average latency.
- **Traceroute:** ICMP traceroute with increasing TTL (up to 30 hops by default) showing each hop's address and round-trip time; stops at the destination or when the maximum hop count is reached.
- **TCP port check:** tries a TCP connection to the host and port (default 443) with a 3-second timeout and reports OPEN with the connect time, or CLOSED/blocked with the reason (refused, timed out, unreachable, blocked).
- **DNS lookup:** resolves a host name to its host name, IPv4/IPv6 addresses and aliases; an IP address performs a reverse (PTR) lookup.
- **Wake-on-LAN:** enter a MAC address (or pick a saved PC that has one) and send a magic packet to the limited broadcast address and every active IPv4 subnet broadcast on UDP ports 9 and 7, with the result and an audit entry.
- **Cancel** stops a running ping/traceroute or lookup; **Clear results** empties all output. Each tool reports errors inline without blocking the others.

### TFTP server

A self-contained TFTP server (RFC 1350) for switches, phones, routers and boot loaders.

- **Folder:** clients can only read (and, when enabled, write) files inside this folder. Empty uses
  `%USERPROFILE%\TFTP`.
- **Listen address and port:** bind to all adapters or one adapter; standard port is 69/UDP.
- **Uploads:** off by default. Uploads can be allowed and can optionally replace existing files.
- **Start with SessionCTRL:** starts the server automatically at launch (a failure shows a toast that
- **Active sessions row:** while the server is running it is listed in the Start page **Active sessions** card as *TFTP server* with a green running dot, its bind address/UDP port and folder, **Go to** (opens the TFTP tab) and **Stop server** (stops it; the row disappears immediately). Starting or stopping the server elsewhere updates the row live.
  opens this tab).
- **Speed:** negotiates `blksize` up to 65464 bytes, RFC 7440 `windowsize` up to 16 blocks for
  downloads, and `tsize`/timeout options. Up to 32 transfers run at once.
- The tab lists transfers with progress, speed and block size, plus a server log. Settings changed
  while the server runs show a *Restart* button. Windows may ask once to allow SessionCTRL through the
  firewall.
- **TFTP client panel (GET / PUT):** the *TFTP client (GET / PUT)* card on the same TFTP tab talks to any TFTP server: enter the server host/IP and UDP port, the remote file name and a local file. **GET — download** asks where to save the file and downloads it to a temporary `.sessionctrl-part` file that is renamed into place only when complete; **PUT — upload** uploads the chosen local file (remote name defaults to the local file name). Client transfers use RFC 1350 octet mode with 512-byte blocks and automatic retransmission, appear in the same **Transfers** list (Direction Download/Upload, remote server address, progress, size, speed) and write to the same **log**, and are recorded in the audit log. Failures show the TFTP error reason (file not found, access denied/uploads disabled, file exists, timeout after retries). **Cancel** stops a running transfer.

### SMB copy

Fast file copy over Windows file sharing (SMB), for moving files between Windows PCs without SSH.

- **Destination path suggestions:** while typing in the *To* box, SessionCTRL lists matching shares
  or existing folders for the typed path — for example `10.5.45.7/` lists the server's shares,
  `10.5.45.7/c$/` lists folders in that share, and deeper folders continue to update as each slash is
  added or letters are typed. Both the shorter `10.5.45.7/c$/folder` form and full UNC paths
  (`\\PC\Share\folder`) work, as do local drive paths (`D:\folder`); the destination copies accept the
  shorter network form too. Pick a suggestion with the mouse or with Up/Down and Enter/Tab (Esc
  hides the list); clicking a folder fills its path and immediately offers its subfolders. Lookups run
  asynchronously on a worker thread with debouncing and cancellation, so the UI and manual typing
  never freeze, and the optional destination sign-in credentials are used only for that lookup and
  released afterwards. If a path is inaccessible or the server does not respond, no error
  dialog appears: the list quietly shows *No suggestions — the folder is not reachable or did not
  respond* (or *No matching folders*).
- **Paths:** *From* and *To* accept UNC paths (`\\PC\Share\folder`, administrative shares such as
  `\\PC\C$`, or `//PC/Share/folder`) and ordinary local paths (`D:\folder`, mapped drives). The
  **This PC** button beside each path opens a menu of this PC's ready drives, User folder, Desktop,
  Documents and Downloads, plus *Browse this PC…* (folder picker); clicking an entry fills that path.
  The folder and file buttons pick any local folder or file. The source can be a file or a folder;
  copying a file into a folder uses the file's name; copying a folder recreates its tree (including
  empty folders) inside the destination. Copying a folder into itself is refused.
- **Sign-in (optional):** each side can take a user name and password when the other PC needs
  different credentials. Leave both empty to use your Windows sign-in or an existing connection to
  that share. A Microsoft account needs its full email address. Credentials are held in memory for
  that copy, connect with `WNetAddConnection2` (`CONNECT_TEMPORARY`), are disconnected afterwards,
  and are never saved.
- **When a file already exists:** ask for each file (with *apply to all*), replace, skip, keep both
  (renames the new copy to `name (1).ext`), or replace only if the source is newer (with two seconds
  of slack for coarse file-system timestamps).
- **Speed and safety:** files stream in 1 MiB sequential asynchronous blocks, which keeps LAN copies
  close to line rate. Each file is written under a temporary `.sessionctrl-part` name in the target
  folder and renamed into place when complete, so cancelling or a dropped connection never leaves a
  half-written destination file. A failed file does not stop the rest; the list shows why it failed.
  *Keep original timestamps* copies the modification and creation times. Read-only destination files
  are replaced when overwrite is chosen.
- **Verify after copy (SHA-256):** when ticked (on by default, follows the transfer verification setting), every copied file is hashed at the source and the server-side `.sessionctrl-part` file is read back and hashed before it is renamed into place. A mismatch fails that file with *Checksum mismatch* and leaves the existing destination untouched; verified files show *Copied · verified (SHA-256)* and are counted as verified in the summary.
- **Retry failed files:** after a copy finishes with errors, **Retry failed** appears next to *Clear list* and re-runs only the files whose state is Failed (reusing the same rows, credentials still in memory for that tab, verify/sync options and progress), leaving completed files as they are.
- **Recent source and destination paths:** the **Recent** button beside *From* and *To* lists the last 8 paths used for that side (persisted in `app_state`, most recent first, duplicates moved to the top) so a repeat copy is one click away; *Clear recent* empties the list. Paths are remembered whenever a copy starts.
- **Sync mode:** tick *Sync: only new or changed files* to reconcile the destination with the source: files that exist at the destination with the same size and modification time (within 2 seconds; size only when timestamps are not preserved) are skipped as *Up to date*, changed files are overwritten without asking, and new files/folders are copied. Tick *Delete extras at destination (mirror)* to also delete files and folders at the destination that do not exist in the source (top-most extra folders are removed recursively; links are skipped; for safety the destination must not be the source or contain it). The summary reports extras deleted and any errors deleting them.
- **Progress:** the summary shows files finished, bytes, live speed and time left; each file row has
  its own bar. *Cancel* stops at the current block and removes the partial file. Closing the tab
  while copying asks first. Finished copies are recorded in the activity history. A successful copy
  shows a toast with *Open* for the destination folder.
- Both PCs need file sharing enabled and reachable. Between two remote PCs the bytes pass through
  this PC (SMB has no client-side server-to-server copy here), so the copy runs at the speed of the
  slowest link. ACLs, alternate data streams and sparse-file attributes are not copied; files are
  copied byte for byte.

### PowerShell sessions

Open the section with the PowerShell icon in the title bar, *New › PowerShell sessions*, the start
page or the command palette (`open.powershell`). It is a regular tab that stays open like TFTP or SMB.

- **Persistent local sessions (ConPTY + xterm.js):** each session is a real interactive PowerShell process
  attached to a Windows pseudo console and displayed by the same xterm.js terminal used for SSH. Variables,
  functions and the current folder persist between commands; the console has PSReadLine colours, history,
  Tab completion menu, inline predictions in PowerShell 7, Ctrl+C, Read-Host prompts and works with native
  console apps. Use the shield button for another independent console, or the close button on a session row.
- **ISE-style script editor:** the top pane is an AvalonEdit-based editor with line numbers, PowerShell
  syntax highlighting, auto-indent/tab-to-spaces and a light-blue background matching the console. While
  you type a word (2+ characters) a completion popup opens with cmdlets, aliases, functions, keywords,
  automatic variables and common parameters discovered from the installed PowerShell; Up/Down selects,
  Tab or Enter inserts, Esc closes. Ctrl+Space opens suggestions anywhere and Tab asks for completion of the
  current word. F5 runs the whole script, F8 runs the selection (or the current line) in the active console
  in the current scope via a temporary .ps1 file, so variables/functions/location persist. *Save as script*
  saves the editor contents into Saved scripts; *New* clears it for a new script.
- **Embedded elevated sessions (no external window):** the shield button in the Sessions header calls
  SessionCTRL with `runas` in a hidden `--elevated-pty` helper mode. After the Windows UAC prompt, that
  elevated helper owns the ConPTY PowerShell and relays input/output/resize frames through a random
  per-launch named pipe to the tab, where the xterm.js console shows the administrator shell. Closing the
  session or tab closes the pipe and the helper exits; no separate PowerShell window is created.
- **Location badge:** the tab title (`PowerShell · HJB834-ZBXG11 (local)` or `PowerShell · DC01 (remote)`),
  the session header badge (`LOCAL PC · HJB834-ZBXG11` / `REMOTE PC · DC01 (10.108.150.200)`) and every
  session row always state where the selected console runs, plus an Elevated / Non-elevated access badge.
- **Quick commands (foldable and hideable):** a curated, read-only library grouped by System, Network,
  Processes, Storage and Security. Both the whole *QUICK COMMANDS* section and each category are
  expanders with chevrons — click to fold or unfold them. The **x** button in the Quick commands header
  (or the lightning button next to *New session*) hides the whole section, showing a *Show quick
  commands* restore button instead; the hidden/visible choice is remembered. Hover a command to see its
  description and exact script; click to run it in the selected console, or the + button to insert it
  into the script editor.
- **Remote PowerShell sessions:** right-click a saved Windows computer in the explorer → *Open remote
  PowerShell* → *Elevated — saved credential* or *Non-elevated — current Windows user*. Each opens a new
  session inside the PowerShell tab; the header badge shows **REMOTE PC · name (host)** with the access
  badge. Elevated sessions run over SMB through the SessionCTRL remote agent (no WinRM needed, only TCP 445
  and an administrator saved credential) and the console prompt is the remote `PS C:\Windows\system32>`; the
  agent stays permanently installed and running on the remote PC as the automatic LocalSystem service
  `SessionCTRLRemoteAgent` (closing a session only ends that session). Non-elevated sessions use WinRM with your current
  Windows user. A failed connection shows the reason in the console and keeps the session stopped, so
  commands can never run on the local computer by mistake.
- **Saved scripts:** *Save as script* in the editor (or + in *Saved scripts*) stores the script name,
  description and body in `powershell_scripts`; use the edit button to load a saved script into the editor
  or the main button to run it in the active console. The editor's *Delete* button removes a saved script
  after confirmation.
- **Session controls:** Restart starts a fresh process in the same folder, Ctrl+C sends an interrupt to the
  current console command without closing the session, Folder changes directory, and Copy/Save/Clear act
  on the console buffer (Copy and Save read the xterm.js buffer as plain text).

### Services

Open with the title-bar Services icon, *New › Services*, the start page or `open.services`, or right-click
a saved session → *Open Services* to start on that remote computer. The header badge and tab title state
**LOCAL PC · &lt;computer&gt;** or **REMOTE PC · &lt;name&gt; (&lt;host&gt;)** at all times.

- **Target picker:** *Computer* lists *This PC — &lt;name&gt; (local)* followed by each saved session as
  *&lt;session name&gt; — &lt;host&gt; (remote)*. Switching targets reloads the list and updates the location badge.
- **Transport:** ***Transport*** selects **Auto: WinRM, fall back to SMB agent**, **WinRM only (PowerShell remoting)** or **SMB agent only (TCP 445 + saved admin password)**. In Auto mode SessionCTRL tries WinRM (TCP 5985) first and, when WinRM is unavailable or fails with a connectivity/remoting error and the session has a saved Password credential, retries over the SMB agent. The SMB agent installs the .NET Framework agent permanently at `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe`, registers it as the automatic LocalSystem service `SessionCTRLRemoteAgent` through the SCM RPC pipe (svcctl), starts it if needed, opens an isolated services session over framed JSON named pipes and sends list/start/stop/restart requests; the permanent service and executable stay installed and running afterwards. It needs only TCP 445, File and Printer Sharing, and a saved administrator password (no WinRM, no current-user elevation). The header badge and tab title show **REMOTE PC · name (host) via WinRM** or **via SMB agent** once a request runs; errors explain whether SMB/TCP 445, the administrator credential, the permanent service, or WinRM/TCP 5985 needs attention.
- **List and filters:** status, display name, service name, startup type and PID for every service, with
  All/Running/Stopped filter pills, search and a running/total summary; errors (for example WinRM not
  enabled on the target) appear in a clear banner with the hint to run `Enable-PSRemoting -Force`.
  PowerShell stderr is decoded from CLIXML (progress records such as *Preparing modules for first use* are
  ignored) so a failed remote load shows the real WinRM/SMB error instead of `#< CLIXML`, the connectivity
  check sees the real message and the Auto fallback to the SMB agent runs when appropriate; the banner also
  has a **View application logs** button. Loading of the DPAPI credential helper works on Windows
  PowerShell 5.1 as well as PowerShell 7, and a local script-preparation failure such as *Cannot add type*
  is treated as a WinRM connectivity error so Auto can try the SMB agent.
- **Details and actions:** selecting a service shows its description and Start/Stop/Restart buttons;
  right-click a service row for the same Start/Stop/Restart options and Refresh list. Stop and Restart ask
  for confirmation; after an action the list refreshes and the status is shown in a notification. Local
  service actions need SessionCTRL to be running as administrator.

### Application logs

Open **Application logs** from the Start page card, *New › Application logs*, the command palette
(`open.logs`), *Settings › Advanced › View application logs*, the bottom Activity panel's *Open log
viewer* button, or the *View application logs* link on a Services error banner. The tab shows the
redacted daily application logs written by SessionCTRL (start-up, connections, remote Windows transports,
services, errors and their stack/message details).

- **Files and live tail:** pick today's log or an earlier day from **Log file**; the selected file loads the
  last 5,000 lines and counts all lines. When the current day's file is selected, new entries appear live
  as they are written; **Follow new lines** scrolls to the newest entry. **Refresh** rereads the file list
  and selected file from disk.
- **Filters:** filter by text (message, category or level) and by level (All levels, Errors only, Warnings
  and errors, Info and above, Debug and above). Errors are red and warnings amber so problems stand out.
- **Copy, save and sanitized export:** **Copy visible** puts the currently filtered lines on the clipboard,
  **Save as…** writes them to a `.log`/`.txt` file, and **Open log folder** opens the folder in File Explorer.
  **Export sanitized…** creates a shareable copy: choose one or more specific log files (All/None) or
  *Only export the currently visible (filtered) lines*, pick which identifying data to replace — IP
  addresses (IPv4/IPv6), host and computer names, user names/domains/e-mails, session/folder/credential
  names, paths and URLs, MAC addresses — and add extra words or names to hide. Values become consistent
  numbered placeholders (`[IP-1]`, `[HOST-1]`, `[USER-1]`, `[NAME-1]`, `[PATH-1]`, `[URL-1]`, `[MAC-1]`,
  `[TERM-1]`) with the same value mapped to the same placeholder across the exported files; product
  versions such as `SessionCTRL 0.111.0.0` stay readable. No original-to-placeholder mapping is included,
  and a notification reports how many values were hidden by category. Logs stay in the data folder
  (`logs\sessionctrl-YYYYMMDD.log`) for 14 days and are always redacted; passwords and tokens are never
  written to them.

### AD-UserStatus (Active Directory account inspector)

Open with the title-bar AD-UserStatus icon, the **AD-UserStatus** card on the Start page, *New > AD-UserStatus*, the command palette (`open.aduserstatus`), or the `AD-UserStatus` toolbar icon. The feature is the AD-UserStatus tool brought into SessionCTRL as a themed workspace tab (the self-test page, simulated demo mode and standalone appearance page are not included; SessionCTRL's own light/dark themes and accent apply).

- **Header:** shows the tool name and localised subtitle, the directory connection (`domain · DOMAIN\user`), a live connection pill (*Connected · N DCs* / *Not connected*), a re-check button and a one-click **English / עברית** language switch. Switching language is instant with no restart, flips the whole feature to right-to-left layout, translates labels, dates and computed values, and is remembered in the feature settings (`<data folder>\ad-userstatus\settings.json`). On first use it follows the Windows display language.
- **Account lookup:** type a user name, `DOMAIN\user`, UPN or display name (with live suggestions), or press Enter. The account header shows initials, display name, SAM/UPN/title/department, DN and status chips (Enabled/Disabled, Locked/Not locked, password state, account expired). Three cards show **Account** (disabled on/by, account expiry, last logon across all DCs, created/modified), **Lockout** (locked at, auto-unlock, lockout source computer from Security event 4740, bad password count, last bad password, domain policy) and **Password** (status, last set, expiry date via `msDS-UserPasswordExpiryTimeComputed`, days remaining, never expires, user can change, max password age). Details tabs list **Signed-in sessions** (console/Remote Desktop sessions plus SMB file-share connections; scope picker, optional lockout-source computers, custom computer list, progress and cancel, sign off one/selected/all), **Lockout sources** (4740 events with source computer and DC) and **Domain controllers** (per-DC bad password count, last bad password, last logon, lockout time, PDC badge, reachability).
- **Actions:** **Unlock**, **Enable**, **Reset password** (themed dialog with generated strong password, strength/complexity check, *must change at next logon* and *unlock* options; Copy clears the clipboard after 30 seconds) and **Sign off**. Every action asks for confirmation, reports success/failure through SessionCTRL notifications, refreshes the account, and appends an entry to the AD-UserStatus audit log; failures from Windows/AD are shown with a permission hint. Permissions are the same as AD-UserStatus: any domain user can read account state; lockout source/disabled-by need Security log read access (Event Log Readers or Domain Admins); unlock/enable/reset need delegated rights; session discovery/sign-off need local admin on the target computers and TCP 445.
- **Users with issues:** one domain-wide scan for **Locked out**, **Expired passwords** (expired or must-change), **Disabled** (optionally changed in the last N days) and **Long idle sessions** (console/RDP sessions idle at least N hours, default 8; all servers, all computers or the custom computer list from Account lookup). Built-in/system accounts (krbtgt, Guest, Exchange mailboxes, …) are hidden unless unticked. Summary tiles (All / Locked / Expired / Idle / Disabled) filter the grid; filter text searches user/name/department/computer; sort by severity, type, user, newest, oldest or department. Rows offer **Open** (or double-click to jump to Account lookup), **Unlock**, **Enable** and **Sign off**; **Export CSV** writes UTF-8 (Excel-friendly, including Hebrew).
- **Audit log and settings:** the audit tab lists every unlock/enable/password reset/sign-off with time, success/failed pill, translated action, target, operator and details, plus *Open folder*. Settings cover domain/DC and alternate user/password (memory only, never saved; used for LDAP and Security-log access while session scans/sign-off use the Windows identity), lockout history days, parallel connections, skip-computers-inactive days, SMB file-share sessions and the interface language. Settings and the audit log are stored under `<data folder>\ad-userstatus\` (so portable and `--data-dir` runs stay isolated).

### Connection defaults and the RDP credential profile

Connection settings are inherited: Settings › Connection defaults → folder defaults (root to leaf) → the session itself. The most specific value wins, and the session/folder editor shows where each value comes from.

- **RDP credential profile (RDP sessions only):** choose it under **Settings › Connection defaults › RDP › RDP credential profile** (also available in a folder's defaults and in an RDP session's editor). When a profile is selected there, Remote Desktop sessions use that credential profile for sign-in instead of the general **Connection › Credential profile**; set it to **None** to keep using the general one. Because it is an ordinary inherited setting it can be set once globally, overridden per folder (for example all RDP hosts under *Windows Servers* use a domain admin profile) or overridden on one session, and selecting **None** at folder or session level falls back to the general credential profile. SSH, SFTP and the remote Windows tools (Services, PowerShell, WinRM ping proxy) ignore the RDP credential profile.
- **How sign-in resolves:** user name and domain come from the RDP credential profile unless the session's own *Username* / *Domain* overrides them; the password is read from the vault; when no password is saved the sign-in prompt appears and **Save password** stores it back into that profile; **Sign out** re-uses the same account. If the selected RDP credential profile was deleted, the session falls back to the general credential profile. *Export .rdp file* and the external Remote Desktop client fallback write the RDP profile's user name. Export/import remaps the RDP credential reference like every other credential reference, encrypted exports include its password, and deleting a credential in the Vault warns when RDP sessions or folder defaults still use it.

### SSH terminal

Every SSH tab renders xterm.js inside WebView2 with all addons bundled locally in the app folder (no CDN, fully offline): Fit, Search, Unicode 11 and WebLinks, plus true-color output, split panes, broadcast input, session logging, pinned snippets and drag & drop SFTP upload.

- **Zoom and font controls:** `Ctrl+=` (also `Ctrl+Shift+=` and numpad `+`) zooms in, `Ctrl+-` (also numpad `−`) zooms out and `Ctrl+0` resets to 100% (13 pt). The terminal toolbar has a compact `− 100% +` control (click the percentage to reset), and the command palette offers *Terminal: increase font size (zoom in)*, *Terminal: decrease font size (zoom out)* and *Terminal: reset font size to 100%* (`terminal.zoom.in`, `terminal.zoom.out`, `terminal.zoom.reset`). Each shortcut is a normal customizable app shortcut (Settings › Shortcuts). Zoom changes the font size live with a transient percentage overlay (for example `115% · Font 15 pt`), re-fits the terminal to the pane, and is saved in the terminal font setting (`Settings › Connection defaults › Terminal › Font size`, or the folder/session override that currently supplies the size). Sizes are clamped to 6–48 pt. Because these use Ctrl+= / Ctrl+- / Ctrl+0 (not Ctrl+letter), **Ctrl+letter and Alt+letter keys still go to the remote shell**.
- **Right-click context menu:** right-clicking a terminal (or pressing `Shift+F10` / the Context-menu key) opens a native, theme-aware and accessible menu: **Copy** (`Ctrl+Shift+C`), **Paste** (`Ctrl+Shift+V`), **Select all** (`Ctrl+Shift+A`), **Find…** (`Ctrl+Shift+F`), **Clear scrollback**, **Reset terminal**, **Save output…** (`Ctrl+Shift+S`), **Split right** (`Alt+Shift+=`) and **Split down** (`Alt+Shift+-`). Unavailable actions are visibly dimmed and their accessible names explain why (for example *Copy — unavailable: select text first*, *Paste — unavailable: the clipboard has no text*, *Clear scrollback — unavailable: there is no scrollback yet*); Save output and the split actions are shown in SSH terminals. `Clear scrollback` removes the history above the screen but keeps what is currently displayed; `Reset terminal` resets the local emulator state. Clicking outside the menu returns focus to the terminal.
- **Links (OSC 8 and plain URLs):** applications can emit OSC 8 hyperlinks, and plain `http(s)://` URLs are detected by the WebLinks addon. Hovering a link shows a small hint bar (`Ctrl+Click: open or copy link · <url>`). Ctrl+Click opens a confirmation dialog with *Open in browser* and *Copy link*; only `http` and `https` links are accepted (other schemes are blocked with a warning), and *Copy link* copies the address without opening the browser.
- **Remote clipboard (OSC 52) with confirmation policy:** remote programs can request a clipboard write with OSC 52 (for example `tmux`/`nvim` copy). The policy is set in **Settings › Connection defaults › Terminal › Remote clipboard (OSC 52)** and can be overridden per folder or session: **Ask first** (default) shows a confirmation dialog with a preview of the incoming text and *Copy to clipboard* / *Cancel*; **Allow** copies immediately; **Off** ignores requests. Clipboard **reads** (`OSC 52 ; c ; ?`) are always denied, malformed requests are ignored, and requests larger than 64 KB are blocked with a notification. Overrides are editable in the session/folder editor under *Terminal*.
- **Paste, selection and clipboard:** double-click selects a word, triple-click selects a line, drag selects, Shift+Click extends the selection. `Ctrl+Shift+C` / `Ctrl+Insert` copy, `Ctrl+Shift+V` / `Shift+Insert` (and `Ctrl+V`) paste, `Ctrl+C` copies and clears the selection when text is selected and otherwise goes to the remote shell as SIGINT, and `Ctrl+Shift+A` selects all. **Copy on select** remains available in terminal settings. **Middle-click paste** is off by default; enable *Settings › Terminal › Middle-click pastes*. Pastes go through xterm.js' paste path so **bracketed paste** mode (`CSI ?2004h`) is respected, and the existing **multi-line paste warning** still previews the lines and asks before multi-line text is pasted (with *Don't warn me about multi-line paste again*).
- **Scrollback:** `Shift+PageUp` / `Shift+PageDown` scroll a page, `Ctrl+Shift+Home` / `Ctrl+Shift+End` jump to the top / bottom, `Ctrl+Shift+Up` / `Ctrl+Shift+Down` scroll one line, and the mouse wheel works as before. Right-click → *Clear scrollback* (or command palette `terminal.clearscrollback`) clears history. The scrollback size remains configurable in *Terminal › Scrollback lines* (100–200,000).
- **Title, directory and panes:** the tab toolbar shows the connection state, the remote title (OSC 0/2, for example `deploy@ubuntu-lab: ~/projects`), the current working directory reported by OSC 7 (folder icon and path, for example `/home/deploy/projects`) and a subtle `Pane 2 of 3` badge when a tab is split. The zoom control and the other terminal actions sit on the right of the same toolbar.
- **Terminal settings:** *Terminal* settings cover font family, font size (6–48 pt), color scheme (all eight schemes plus the light Mist palette for embedded PowerShell), scrollback lines, cursor style (block / bar / underline), copy on select and remote clipboard (OSC 52). App-level *Settings › Terminal* adds *Warn on multi-line paste*, *Middle-click pastes*, session-log retention and max log size.

### SSH terminal quick commands

Every SSH terminal tab has a right-hand **Quick commands** pane, toggled with the lightning button in the
terminal toolbar. It is a foldable expander with foldable categories; click a command to paste it into the
active terminal pane and press Enter. The **x** button in the pane header hides the whole Quick commands menu (and the
lightning button shows it again); the choice is remembered for new SSH tabs and restarts. The same
Hide / lightning toggle hides or shows the whole Quick commands section in the PowerShell tab.

For **Linux, Windows, generic SSH** sessions (including a session whose Device type is manually set to
*No device icon*), the pane keeps the existing *QUICK COMMANDS* library with read-only diagnostic
commands in System, Network, Files & disks, Processes and Logs & users (kernel/OS, uptime, IP addresses,
routes, listening ports, disk usage, top processes, failed/running services and recent logs/users).

**Cisco IOS / IOS-XE quick commands (automatic):** when the session resolves as Cisco — either from the
SSH server banner (`SSH-2.0-Cisco-1.25`; the detected device is cached on the session) or because the
session editor's **Device type** is set to *Cisco router* or *Cisco switch* — the pane switches to the
built-in Cisco library. The header reads **CISCO IOS COMMANDS** with a subtle accent badge and note
explaining the type: *Cisco switch* (set in the session editor), *Cisco router* (set in the session
editor) or *Cisco device (detected)* (SSH banner). Commands are grouped into **Device & health**,
**Interfaces & switching**, **Routing**, **Neighbors & discovery** and **Logs & diagnostics**, with a
description in each tooltip plus the exact command. Every Cisco entry is a safe, read-only `show`
command (for example `show version`, `show inventory`, `show environment`, `show clock`,
`show running-config`, `show ip interface brief`, `show interfaces`, `show interfaces status`,
`show interfaces trunk`, `show VLAN brief`, `show mac address-table`, `show spanning-tree`,
`show etherchannel summary`, `show power inline`, `show interfaces counters errors`, `show ip route`,
`show ip protocols`, `show ip ospf neighbor`, `show ip eigrp neighbors`, `show ip bgp summary`,
`show ip nat translations`, `show standby`, `show ip dhcp binding`, `show ip access-lists`,
`show cdp neighbors`, `show cdp neighbors detail`, `show lldp neighbors`, `show ip arp`,
`show logging`, `show users`); there are **no reload, erase, write erase, format or configuration-changing commands**.

- **Cisco switch profile** (manual *Cisco switch*): emphasises VLANs, port status/trunking, MAC table,
  spanning-tree, EtherChannel, PoE, interface error counters, CDP/LLDP neighbors and IP interface
  brief/route, plus common `show version`, `show running-config`, `show logging` and `show clock`.
- **Cisco router profile** (manual *Cisco router*): emphasises IP interface brief, interfaces, IP route,
  IP protocols, OSPF/EIGRP/BGP neighbors, NAT translations, HSRP standby, DHCP bindings, ACLs, CDP
  neighbors detail, environment, running-config, version, logging and clock.
- **Detected Cisco device** (*Auto-detect* + Cisco SSH banner): shows the full shared Cisco IOS set
  (the common switch and router commands in the five categories) so either device type is covered
  before you pick a more specific manual type.
- **Live refresh without reconnect:** device detection is recorded while connecting; the terminal tab
  listens for session/folder updates and rebuilds the groups as soon as the detected device is saved or
  the session is edited. The connection and panes stay untouched, quick-command open/collapsed state is
  preserved (per category name), and clicking a command still sends it plus Enter to the active pane.

- **Pinned snippets bar:** pin frequently used snippets in the Snippets tab (the pin button on each row,
  or *Pin to the SSH terminal snippet bar* + Save). Every SSH terminal tab then shows a **PINNED
  SNIPPETS** bar at the bottom with one-click chips. Clicking sends the snippet to that terminal with
  the usual `{host}`/`{user}`/`{prompt:…}` expansion and the prompt/secret dialog (hidden values are
  never stored or logged); right-click a chip to run it or unpin it. The bar stays visible when the
  Quick commands pane is hidden.
- **Drag & drop files onto a terminal tab:** drag one or more local files or folders from Explorer onto
  a connected SSH/SFTP terminal tab. A *Drop files to upload via SFTP* overlay appears while dragging.
  The files are uploaded to the session's initial remote folder (or the remote home folder) through the
  SFTP/SCP transfer queue, so progress, conflicts and failures show in the **Transfers** panel. When the
  upload finishes the shell-quoted remote path(s) are inserted at the active prompt (without pressing
  Enter), with a notice in the terminal and a notification. Dropping onto a specific split pane inserts
  the path into that pane. Disconnected tabs show a warning instead of uploading.
- **Quick connect suggestions:** focusing the quick-connect box (Ctrl+L) opens a dropdown of saved
  sessions (favourite/recent first) and **Recent hosts** previously entered in quick connect. Typing
  filters both by fuzzy match; Up/Down highlight an entry, Tab completes a saved session name or recent
  host into the box, and Enter or a click connects to the highlighted saved session (or re-runs a recent
  host through quick connect). Enter without a highlighted suggestion keeps using the typed text as
  before. Recent hosts are stored locally in the database (`quickconnect.history`).

### Archive manager (ZIP, 7z, RAR, TAR, GZ, split volumes)

Open with the **Archive manager** card on the Start page (*Tools & workspace*), the *Tools* or *New* menus, the command palette (`open.archive`, `archive.new`, `archive.open`, `archive.test`), or the File Explorer verbs below. The tab is a 7-Zip-style workspace that stays in the SessionCTRL theme and works completely offline.

- **Formats.** *Opened and extracted:* ZIP (plain, ZipCrypto and WinZip AES-128/AES-256 encrypted), 7z, RAR and RAR5 (including multi-volume RAR sets), TAR, TAR.GZ/TGZ, TAR.BZ2/TBZ2, TAR.XZ/TXZ, TAR.ZST, GZ, BZ2, XZ, ZST and LZ/LZIP, plus split volumes named `name.001`, `name.002`, … (opening any part reads the complete set). *Created and updated:* 7z (LZMA2), ZIP (Deflate or Store, optionally WinZip AES-256 encrypted), TAR, TAR.GZ, TAR.BZ2 and GZ. RAR, TAR.XZ, TAR.ZST, BZ2, XZ, ZST and LZ are read-only — the manager explains this instead of failing.
- **Browse.** The details strip shows the archive format, file and folder counts, original → packed size, ratio, single-file or volume count and encryption state. Folders open on double-click; the breadcrumb bar and *Up* button navigate; the *Filter entries* box lists every matching path in the archive with its folder. Rows show name, size, packed size, ratio, modified time and kind, with an `encrypted` badge on protected entries. Double-clicking a file extracts it to a temporary copy under the data folder and opens it with the default app — executable and script extensions ask for confirmation first.
- **Extract.** *Extract all* or *Extract selected* opens the Extract dialog: destination folder with *Browse…*, conflict policy (*Replace existing files*, *Skip files that already exist*, *Keep both (rename new files)*), *Keep folder structure from the archive* (turn off to flatten everything into the destination), and an archive password field when the archive is encrypted. Folders, timestamps and empty folders are preserved. Files are written to `<name>.sessionctrl-part` and renamed into place when complete; cancelling — checked on every chunk, so it acts mid-file on large entries — leaves no partial files, and the progress card's **Pause**/**Resume** button parks and continues the extraction. Entries with unsafe names are skipped and reported as warnings.
- **Create, add, update.** *New archive* (or dropping files onto the tab) opens the Create dialog: add files and folders with *Add files* / *Add folder* (or drop them onto the window), choose the archive path, format, compression level (*Store*, *Fastest*, *Fast*, *Normal*, *Maximum*, *Ultra*; 0–9), and tick *Split into volumes* with a size such as `700m`, `4480m` or `4g`. From an open archive, *Add files* opens the same dialog as *Add to archive* with three update modes: *Add or replace files*, *Update existing files only* (only names already in the archive are replaced) and *Synchronize (mirror)* (the archive ends up containing only the selected sources). While an archive is being created, added to or updated, a progress card at the bottom of the Archive manager shows the archive name, the file currently being compressed, a progress bar with the percentage, files done and bytes processed, a **Pause**/**Resume** button and a **Cancel** button; pausing parks the operation mid-file and shows a **Paused** badge; cancelling (running or paused) stops within a moment even inside one large file, deletes the temporary file, leaves any existing archive untouched and reports "Cancelled.". Archives are built in a temp file and atomically swapped in; existing files are never half-overwritten. For new ZIP archives, tick **Encrypt with password (AES-256)** and enter the password twice: file data and checksums are written with WinZip AES-256 (HMAC-SHA1 authenticated) while folder entries stay unencrypted so the folder tree can be listed without the password. Updating an existing encrypted ZIP re-encrypts every kept and added entry with the same password; adding to it without the password or with a wrong one is refused and leaves the archive untouched (rename and delete behave the same way). Password-protected ZIPs can also be split into volumes.
- **Split volumes.** Volumes are written as `name.ext.001`, `name.ext.002`, … of the chosen size (the last one may be smaller). Opening any part, or the base name, opens the whole archive. Re-splitting an archive replaces all old parts and removes stale ones beyond the new count; saving with splitting off deletes the parts and writes a single file again. Volumes are plain byte splits of a standard archive, so they can be joined back with any concatenation tool.
- **Test, rename, delete.** *Test archive* reads every entry completely to verify CRCs (like 7-Zip's Test) and reports the count of intact files or lists the damaged entries; progress pauses and cancels mid-file like creation. *Rename* (F2) and *Delete* (Del) work on writable formats by rewriting the archive atomically (with the same progress card, Pause/Resume and Cancel); renaming a folder renames everything under it.
- **Safety.** Archive entry names are treated as untrusted input: `..` segments that would escape the destination, absolute paths, UNC paths, drive letters, reserved device names (`CON`, `NUL`, `COM1`, …) and invalid characters are neutralised or refused, symbolic links stored in archives are never recreated or followed, and every resolved path is checked to remain under the chosen destination folder before anything is written.
- **File Explorer integration (on by default).** SessionCTRL writes per-user registry verbs under `HKCU\Software\Classes` automatically on startup (and repairs them if the executable moved) - no administrator rights and nothing extra in Program Files. The *Explorer menu* button in the Archive manager header shows the current state and the *Settings > Archives > File Explorer right-click menu* toggle (on by default) turns them on or off; switching it off removes them again. The verbs are:
  - for every file: **Add to archive with SessionCTRL.** (`--archive-create "%1"`), and for folders the same, plus **Add folder to archive with SessionCTRL.** on folder backgrounds (`%V`);
  - for `.zip`, `.7z`, `.rar`, `.tar`, `.gz`, `.tgz`, `.tar.gz`, `.tar.bz2`, `.tar.xz`, `.tar.zst`, `.bz2`, `.xz`, `.zst`, `.lz` and `.001`: **Open in SessionCTRL Archive Manager**, **Extract here with SessionCTRL**, **Extract to folder with SessionCTRL** and **Extract with SessionCTRL.**.
  The old **Add to another archive with SessionCTRL.** Explorer verb is no longer registered; Install repairs any existing installation and removes that stale key automatically. Explorer starts one process per selected item; *Add to archive*, *Open* and *Extract* hand their command line to the running SessionCTRL instance through a per-user named pipe (`SessionCTRL.ArchiveCommand.<user>`), so nothing flashes on screen, and rapid *Add to archive* requests (one per selected file) are coalesced over ~0.65 s into one Create dialog containing every selected item. **Extract here** and **Extract to folder** are handled directly by the short-lived process before any window or splash is created: they extract in place (or into a folder named after the archive) with **Keep both** for any existing files, show no SessionCTRL UI, and exit when done - even when the main app is already running. A password-protected archive shows a short native message asking to open it in the Archive Manager for password entry. Removing the toggle deletes exactly the keys it created. On startup SessionCTRL repairs the verbs if the executable moved and removes them when the setting is off.
- **Command line.** `SessionCTRL.exe --archive-open <file>`, `--archive-extract <file>`, `--archive-extract-here <file>`, `--archive-extract-to <file>`, `--archive-create <path>. [--archive-format <fmt>]` - the non-extract verbs are forwarded to the running instance when one is open; `--archive-extract-here` and `--archive-extract-to` always run headless and exit silently on success.
- **Limits to know about.** Password protection can be set when creating ZIP archives only (WinZip AES-256); encrypted 7z/RAR archives can be opened and extracted with a password, but creating encrypted 7z is not offered. RAR and the other read-only formats cannot be updated in place, and multi-volume RAR sets are read as a set. The Explorer verbs are static registry verbs, so the very first item of a multi-selection may briefly start the app if it is not already running.

### File browser: sync, verification, remote editor and search

Folder sync is available from anywhere: the **Folder sync / mirror** card on the Start page (Tools & workspace), the toolbar button next to Ping monitor, the **New** menu, the command palette (`files.sync`), or the remote pane of a file browser session. Open a session as a file browser (double-click an SFTP/SSH session configured for files, or *Open file browser*) to get the remote pane toolbar buttons for **recursive search**, **folder sync / mirror** and new folder; right-click a remote file for **Edit text file…**, **Open with default app**, **Search remote files…** and **Folder sync / mirror…**.

- **Folder sync / mirror jobs (saved and repeatable):** open the window from the Start page card, toolbar sync button, New menu, command palette or the remote pane. Pick the **Session (server to connect to)** — it defaults to the active file-browser session, otherwise the most recently connected session (the list includes every saved SSH/file-transfer session, and saved jobs remember their session). Then fill in a job name, direction (Local folder → Remote folder upload, or Remote folder → Local folder download), local folder, remote folder, and optionally **Delete extra files and folders at the destination (mirror)**. **Save job** stores it in `sync_jobs` so it can be selected and run again at any time (the list shows the last run time and result). **Preview changes** compares both trees without touching anything and lists every planned action — *Copy* (new file), *Folder* (new folder), *Copy* (changed file: different size or modification time more than 2 seconds apart) and *Delete* (extras at the destination, top-most extra folders listed once; type conflicts where a file replaces a folder or vice versa are shown as Delete + Copy). **Run sync** previews first if needed, asks for confirmation (extra warning when deletions are included), then executes deletions, folder creation and atomic file copies with progress and Cancel. Closes the loop with **Already in sync** when nothing differs, records the result, and honours the SHA-256 verification setting. Files are copied one way only; extra deletion is off unless *mirror* is ticked.
- **Verify after transfer (SHA-256):** setting *Settings › Transfers › Verify transfers (SHA-256)* (on by default; also a **Verify SHA-256** checkbox in the file browser toolbar) compares the SHA-256 checksum of the source and destination after every upload and download. Uploads are verified on the server-side temporary file before it is renamed into place; downloads are verified on the local temporary file before it replaces the target. A mismatch marks the transfer **Failed** with both checksums in the error (and the partial file is removed), instead of silently keeping corrupt data. The same check protects drag & drop uploads, editor saves, sync jobs and *Open with default app* uploads.
- **Remote files in the Text editor:** double-click a small text/config file in the remote pane (or right-click → *Edit text file…*) to open it as a file tab in the built-in **Text editor** workspace (SFTP/SCP, limit 1.5 MB; binary files are detected and refused with a clear message). It gets the full CodeMirror editor — syntax highlighting by file name/content (PowerShell, Config/INI/YAML/TOML, Shell, Dockerfile, JSON, XML/XAML, C#, JavaScript/TypeScript, HTML, CSS, Python, SQL, Markdown and more), find/replace, folding, multi-cursor and per-line Hebrew/RTL direction. Text is decoded with the editor's encoding handling (UTF-8 with or without BOM, UTF-16 BOM or lossless Latin-1 fallback; the detected encoding and line ending are preserved on save). **Save** (Ctrl+S or the Save button) opens a fresh SFTP connection, warns if the server file changed since it was loaded, uploads the previous server content to `<file>.bak` (overwritten each save), then writes the edit atomically (temp file + size check + rename). **Reload** discards changes after confirmation; closing with unsaved changes asks **Save / Don't save / Cancel**; unsaved changes are marked on the file tab and the workspace tab title. **Save as…** on a remote file stores a local copy and turns the tab into a local file.
- **Recursive remote file search:** click the magnifier in the remote pane toolbar (or right-click → *Search remote files…*). Enter a name or pattern — plain text matches part of a name case-insensitively, `*` matches any run of characters and `?` matches one character (`*.conf`, `nginx`, `app?.log`). The search walks folders recursively under the current remote folder (skips symlinked folders and unreadable folders, caps at 500 results) and lists Name, Kind, Folder (relative to the search root), Size and Modified. Enter in the box starts the search; **Cancel search** stops a long walk; double-click a result (or Enter on the selected row) navigates the remote pane to its folder (or into it for folders) and closes the overlay. Esc closes the search.
- **Open remote file with default app:** right-click a remote file → *Open with default app*. It downloads the file to a temporary local copy under the SessionCTRL data folder (`temp\opened\<session>\<hash>\<name>`), launches it with the Windows default app for its type and watches the copy. When the local copy changes (hash differs from the uploaded version), a notification **"<file> changed locally"** offers **Upload changes**; clicking it uploads the file back atomically over SFTP with optional SHA-256 verification, refreshes the remote listing and marks the local copy as synced. Editing the file again prompts again; reopening while local edits are pending keeps the edited copy instead of overwriting it with the server version.

### Sessions, windows and navigation

**Device identification (Cisco, Windows and Linux).** When SessionCTRL connects to an SSH/SFTP session (the terminal, a file browser, a sync job or the editor's *Test connection*), the SSH server banner is checked: the software token `Cisco` (`SSH-2.0-Cisco-1.25`, `SSH-1.99-Cisco-1.25`, etc.) marks a Cisco device, `OpenSSH_for_Windows` / `Win32-OpenSSH` (or a Windows/Microsoft comment) marks a Windows host, and a Linux distribution token (`Ubuntu`, `Debian`, `Fedora`, `CentOS`, `Rocky`, `AlmaLinux`, `SUSE`, `Alpine`, etc. or the word Linux) marks a Linux host. A plain OpenSSH / Dropbear banner with no OS comment defaults to Linux; BSD, macOS and Solaris markers stay unbadged. Remote Desktop (RDP) sessions on *Auto-detect* are treated as Windows machines even before they connect. A match caches *Cisco*, *Windows* or *Linux* on that session without changing any manual setting, and every session row (Workspace tree, Favorites, Recent and Start page Recent/Favorites) shows the matching badge — a blue Cisco bridge, a blue four-pane Windows logo or an amber Linux Tux — next to the color tag and favorite star; the row tooltip names the device (for example *Windows machine (detected from SSH banner)*, *Linux machine (detected from SSH banner)* or *Windows machine (Remote Desktop session)*). In the session editor, **Device type** lets you set *Auto-detect (SSH banner / RDP)*, *Cisco router*, *Cisco switch*, *Windows machine*, *Linux machine* or *No device icon*; a manual choice shows the icon even before a connection and overrides detection, and *No device icon* hides a detected device or an RDP badge. The editor also shows the detected device under the selector. The Workspace tree uses a fixed indentation gutter so every host at the same depth starts at the same left position whether or not it is selected, hovered or in a folder.

- **Session library sidebar:** the left pane is organised top-to-bottom as a compact library header (**Sessions**, live `N sessions · M folders · K active` overview and a *saved* count badge), a primary **New session** button with separate New folder, Import and **Export all** (export the whole sessions directory for another PC, with or without credentials) icon buttons, a search box with a `Ctrl+F` key hint, and a grouped filter card (All / SSH / RDP / SFTP chips, favorite and connected toggles, and a tag picker with an *All tags* placeholder). Below it, **Favorites** and **Recent** live in their own rounded cards with count badges, rotating chevrons and **single-line rows** (protocol tile, name, device icon, color tag, favorite star, state dot) capped to the configured visible rows; both sections collapse to a single header. The **Workspace** card holds the folder tree with compact folder rows (tile, name, per-folder session-count pill, synced folder-defaults gear) and **minimalist Excel-like host rows** on a 32px rhythm with fixed columns: 19px protocol tile, flexible host name, and reserved slots for the device/machine icon, color tag bar, favorite star and live status dot. Missing icons leave their column blank so every row stays aligned like a spreadsheet, with compact indentation and subtle rounded hover/selected highlights. **Click a host** to expand a compact detail row right underneath it showing the IP/host address and port in monospace plus the protocol, machine/device type, folder path, tags, live state and notes (wrapped cleanly for narrow panes); the detail row closes when another row is selected, and only the clicked row shows details across Workspace, Favorites, Recent and search results; the selected host name and all of its detail text are displayed one step larger for readability. **Drag a host:** moving near the top/bottom edge of the Workspace tree (or just outside it inside the session pane) auto-scrolls continuously, proportional to how deep into the 40px edge zone the pointer is; hovering over another host shows an accent insertion line above or below it, and dropping reorders or moves the host there (the explorer sorts with the same visible order and switches to *Manual* sort so the drop position is kept). Dropping on a folder moves into that folder, and dropping on empty root area moves to the top level. Selecting a row shows an accent border; search/filter matches appear in a carded **Results** view with the folder path and a result count, an empty library shows a friendly call to action, and no matches show a dedicated state with **Clear filters**. Long names trim cleanly with a full-name tooltip, and all light/dark palettes use the same theme-aware surfaces.
- **Window chrome:** the title bar's minimize, maximize/restore and close controls are 48×44 rounded hover targets with crisp custom-drawn glyphs (an 18 px minimize line, 18 px rounded-square maximize/restore and 17 px close) and a subtle divider before the caption group; the restore icon swaps automatically when maximized, and Close keeps its red hover treatment.
- **Tear-off tabs by dragging:** press a session tab and pull the pointer out of the tab strip (below it, or outside the window) and release — the session moves into its own window positioned where the pointer was, without reconnecting. Dropping it back inside the tab strip reorders tabs as before. To reattach, drag the detached window's header bar (the strip with the icon, title and Full screen/Reattach buttons) onto the main window: over the tab strip it docks at the drop position, anywhere else at the end of the strip. The *Reattach* button and *Detach tab* context menu still work. Only connection tabs (SSH, file browser, Remote Desktop) can be detached; tool tabs stay in the main window.
- **Remember detached windows across restarts:** with *Settings › General › On startup* set to *Restore previous tabs*, each detached window comes back with the same session, position, size and maximized state, alongside the main window's tabs. Saved bounds are clamped to the current displays so a window from a disconnected monitor stays reachable. Closing a detached window closes its session normally; tabs in detached windows are no longer duplicated back into the main tab strip on restart.
- **Import from PuTTY, mRemoteNG and MobaXterm:** *New › Import from PuTTY registry…* reads every session under `HKCU\Software\SimonTatham\PuTTY\Sessions` (64- and 32-bit views). SSH sessions become SSH sessions with host, non-default port, user name and public-key file (imported as an identity credential when unencrypted and present); *Default Settings* is ignored; Telnet/Serial/Raw/Rlogin sessions are skipped and listed in the import summary.
  *New › Import from MobaXterm…* (start folder `%APPDATA%\MobaXterm`) reads `MobaXterm.ini`, `.mxtsessions` exports and single-session `.moba` files: each `[Bookmarks]` / `[Bookmarks_N]` section becomes a folder from `SubRep` (nested `Prod\Linux` paths create nested folders), and lines `Name=#icon#type%host%port%user…` become sessions — type 0 SSH, 4 RDP and 7 SFTP are imported with host, port, user name (`<default>`/blank is skipped, `[credential]` uses the name inside the brackets) and MobaXterm name escapes (`__PIPE__`, `__DIEZE__`, `__PERCENT__`, …). Other session types are skipped with a warning; passwords are never read.
  *New › Import sessions…* additionally recognises **mRemoteNG** XML exports / `confCons.xml` (`.xml`): containers (`Type="Container"`) become folders and `SSH1`/`SSH2`, `RDP` and `SFTP` connections are imported with host, port, user, domain (RDP), description/notes and folder hierarchy; VNC/Telnet/other protocols are skipped, and mRemoteNG passwords are not imported because they are encrypted. The same picker still handles SessionCTRL JSON, `.rdp` files, OpenSSH config and `.mxtsessions`/`.moba`/`MobaXterm.ini` (auto-detected by content). Imported folders are reused by name when they already exist; every import is recorded in the audit log and shows a summary (with up to 30 warnings).
- **Export all sessions & folders (move a setup to another PC):** the **Export all** icon button in the Sessions pane header (*New › Export all sessions & folders for another PC…*, command palette `session.exportall`) exports the complete sessions directory to one SessionCTRL JSON file: every folder and nested sub-folder with its parent/child links, sort order, notes and inherited defaults, every session (and template) with its folder, settings, tags, notes and port forwards, the credential profiles and SSH keys they reference, plus snippets and known hosts. The dialog shows a summary (folders · sessions · credential profiles · keys) and offers two credential modes:
  - **Without credentials** (default) — a plain, safe-to-store JSON file with no passwords, passphrases or private keys. Credential profiles and user names travel so sessions keep their references; on the new PC you type the passwords or add the key files once (the import summary lists which ones are missing secrets).
  - **With credentials** — saved passwords, passphrases and SSH private keys are included and the whole file is encrypted with a passphrase you choose (AES-256-GCM, PBKDF2-SHA256, 600,000 iterations, at least 10 characters). The passphrase is required to import the file on the other PC.
  The folder hierarchy is kept end to end: parents are written before children and every session keeps its folder in the file, so *New › Import sessions…* on the other PC recreates the same tree — same names, nesting, order, notes and folder defaults, with sessions in their folders and root-level sessions/templates at the root. Folders with the same name under different parents (for example `EU/Production` and `US/Production`) stay separate branches. Importing into a library that already has sessions adds the imported folders and sessions as new items and never overwrites existing ones; importing the same file under a target folder nests the whole tree under that folder.
- **Tray quick menu:** the notification-area icon is shown by default (*Settings › General › Show tray icon*) and its right-click menu is rebuilt each time it opens: **Active sessions** (every connecting/connected/reconnecting tab, including detached ones, with its status — click to bring that main tab or detached window to the front), **Recent sessions** (up to 8 recently connected saved sessions — click to connect), **Start TFTP server / Stop TFTP server**, **Connect to…** (restores the window and focuses Quick connect), **Disconnect all** (disconnects every active session, including detached ones, leaving the tabs open so they can reconnect), **Open SessionCTRL** and **Exit**. The tooltip shows the number of active connections.
- **Start page "Active sessions" panel:** the Start page lists every connection tab that is currently connecting, connected or reconnecting, with its protocol icon, live status dot/label, host subtitle and a *Detached* badge when it lives in its own window. Each row has **Go to** (selects the tab or brings its detached window forward), **Detach / Reattach** (moves it between the tab strip and its own window) and **Disconnect** (disconnects the session, leaving the tab open). The panel updates as connections start, change state, detach or disconnect.

### Password vault

The Vault ▸ **Credential vault** tab is a full password manager that keeps the existing AES-256-GCM vault, DPAPI-protected key and session/SSH credential compatibility:

- **Richer entries:** every credential profile can store a folder/category (for example `Work/Production`), tags, a website/URL, notes, a favorite/pin flag, created/updated/password-changed/last-used timestamps, in addition to user name, domain, type and the encrypted secret. Database schema 6 adds these columns with safe defaults for existing rows (`credentials` gains `folder`, `tags_json`, `url`, `is_favorite`, `created_utc`, `password_changed_utc`, `last_used_utc`); schema 7 adds `keepass_uuid` to link synced KeePass entries.
- **Efficient list UX:** multi-term search across name, user name, domain, URL, folder, tags, notes and type; Folder, Tag, Health and Sort pickers (Name, Folder, Type, Recently used, Recently changed, Weakest first, Favorites first); favorite stars in the list; extended multi-select (Ctrl/Shift-click) with a bulk action bar for **Move to folder…**, **Add tags…**, **Favorite**, **Unfavorite** and **Delete selected** (destructive actions ask for confirmation); details/preview pane with masked password and **Reveal/Hide**, **Copy password** (30-second clipboard clearing), **Copy user name**, **Copy URL**, **Open in browser**, folder, tags, notes, health details, age/created/changed/last-used/usage and Edit/Delete. Keyboard shortcuts in the list: Enter edits, Delete deletes (with confirmation), Ctrl+C copies the password, Ctrl+Shift+C copies the user name, Ctrl+F focuses search, Esc clears the search.
- **Password health dashboard:** computes entropy (via the password generator estimator), reuse across vault entries, age (180-day threshold) and missing passwords, shows a 0–100 score with label and summary, and provides clickable filter pills **All / Favorites / Weak / Reused / Old / No password** with live counts. Health results never keep the password; reused and weak entries are flagged in the list and details pane.
- **Generators:** the credential editor has the integrated random password generator (8–128 characters, symbols toggle, cryptographic RNG, live strength/entropy line, Show/Hide reveal, **Copy** with 30-second clear) and the toolbar **Generator** opens a standalone dialog with random-password and **passphrase** modes (3–12 words from a built-in 200-word list, separator, two-digit number), strength meter, Copy and **Use in new credential**.
- **Sync to KeePass (and back):** toolbar **Sync KeePass…** opens a *Sync to KeePass* dialog: choose an existing `.kdbx` (KDBX 3.x/4.x, master password and optional key file) or **New database…** to create one, then press **Sync**. All SessionCTRL password credentials are added to the database or update existing linked entries: name/title, user name, saved password, URL, notes, folder path as nested KeePass groups, tags as KeePass tags, and favorite as the `SessionCTRL.Favorite` custom field. Matching uses the linked KeePass UUID (persisted in SQLite `keepass_uuid` and exported as `SessionCTRL.Id`), or the same title + user name. Credentials without a saved password update metadata but never overwrite an existing KeePass password. With *Also import new KeePass entries into SessionCTRL (two-way sync)* checked, unmatched KeePass entries outside the recycle bin are imported back into the vault (folder, URL, tags, favorite and UUID preserved; duplicates skipped). Deletions are never propagated. The new database is written from a temporary copy and swapped in atomically; the previous file is kept as `<name>.kdbx.sessionctrl.bak`. Wrong passwords, missing key files or locked files leave the original intact and show an actionable error. Sync/import results are audited without secret values.
- **Secure import/export:** KeePass import still works and now also fills folder (KeePass group path) and URL metadata. **Import file…** accepts CSV (SessionCTRL, KeePass, Bitwarden and LastPass column names), plaintext JSON entry arrays or SessionCTRL JSON, and encrypted SessionCTRL vault backups (passphrase prompt). **Export…** writes selected credentials (or all) to an encrypted JSON backup using PBKDF2-SHA256 (300,000 iterations) + AES-256-GCM with a confirmed passphrase; **CSV** exports a readable CSV only after a danger confirmation warning that passwords will be plain text. Duplicate name+user pairs are skipped on import. Sensitive actions (copied passwords, revealed passwords, bulk deletes/moves/tags, imports/exports) are recorded in the audit log without secret values; secrets are never logged and copied secrets still clear from the clipboard after 30 seconds.

### KeePass import, password generator and clipboard safety

- **Import from KeePass:** in *Vault › Credential profiles* click **Import from KeePass…**. Choose a KeePass or KeePassXC database (`.kdbx`, KDBX 3.x or 4.x), optionally a key file, and enter the master password. The database is opened read-only with the MIT-licensed DgNet.Keepass library; entries outside the recycle bin become password credential profiles (title as name, user name, password encrypted into the SessionCTRL vault, and notes combining the KeePass notes, URL and group path). Entries whose name and user name already exist are skipped rather than overwritten. Tick *Also create sessions from entries with ssh://, sftp:// or rdp:// links (or a Host field)* to also create SSH, SFTP or RDP sessions wired to the new credential profile (host, port, user name from the URL/entry). The import summary reports created credentials/sessions and skipped duplicates; a wrong password or damaged file shows a clear error and imports nothing.
- **Sync changes back to KeePass:** after adding or editing credentials in SessionCTRL, use *Vault > Credential vault > Sync KeePass…* to push new entries and updated metadata (folder group, tags, favorite, URL, notes, user name and saved password) into an existing KeePass database or create a new `.kdbx`. The previous database is backed up as `<name>.kdbx.sessionctrl.bak`; deletions in SessionCTRL never delete KeePass entries. Leave *Also import new KeePass entries into SessionCTRL* checked for two-way sync.
- **Strong password generator:** in the credential editor (New credential / Edit credential, password type) the generator row next to the password box has a length field (8–128, default 20), a *Symbols* switch and **Generate**, which fills the password box with a cryptographically random password containing upper case, lower case, digits and (when enabled) symbols while excluding ambiguous characters such as `I l 1 O 0 o`. A strength line shows the estimated entropy and label (Weak / Fair / Strong / Very strong).
- **Clipboard clears after 30 seconds:** **Copy** in the credential editor and *Copy password (clears after 30 s)* in the credential list copy the secret with a toast confirming the countdown; after 30 seconds the clipboard is cleared if it still holds that secret. Copying another secret restarts the countdown and leaves the older one alone.

### Background notifications, sounds and accent presets

- **Connection-drop and reconnect notifications:** a background session (not the selected tab and not the focused detached window) raises a toast — plus a short system sound when *Settings › General › Notification sounds* is on (default) — when a connected or reconnecting tab drops/fails (*"<title> dropped"* or *"<title>: connection failed"*), loses its connection and starts reconnecting, disconnects, or reconnects after a drop/failure (*"<title> reconnected"*). Each toast has a *Show* action that brings that tab or detached window to the front; notifications are not repeated for repeated messages in the same state.
- **Long transfer notifications:** when a non-directory transfer that ran for 15 seconds or more finishes, the *Long upload/download finished* toast shows the file, size, duration and session (or *Long upload/download failed* with the error); each has a *Show transfers* action. A cancelled long transfer shows an info toast. Sound follows the same setting.
- **Saved accent presets per color scheme:** in *Settings › Appearance*, the **Accent color** row shows the color text box plus a row of curated swatches tuned for the active color scheme (Standard follows the current light/dark theme; each named scheme has its own set of 6 colors) and a **Use scheme accent** button that removes the custom accent. Clicking a swatch saves that accent immediately; the current swatch is ringed with a check mark, and changing the color scheme or theme refreshes the swatch set.
- **Font size:** *Settings › Appearance › Font size* offers Smaller (90%), Normal (100%), Larger (115%) and Largest (130%). Every interface font — titles, headings, labels, lists, menus, dialogs, sidebars, cards and editors — scales immediately and persists in settings; the terminal keeps its separate font size. Tree/grid row minimums, the Favorites/Recent list caps and text placeholders scale or trim cleanly so controls wrap and scroll instead of overlapping or clipping.


### Links and Shortcuts

Open with the bookmark icon in the title bar, *New › Links and Shortcuts*, the start page or `open.shortcuts`.

- **Drag real links reliably:** drag the padlock/site icon, the address-bar URL or a link on a page from Chrome, Edge, Firefox or Opera onto the page. SessionCTRL decodes UTF-16LE `UniformResourceLocatorW` and `text/x-moz-url` payloads, `text/uri-list`, HTML anchors and plain-text/HTML drag data, so a dragged link is added as a **Link** card (title from the page/link text when available), not as a file or PowerShell command. A dropped Windows `.url` Internet Shortcut file is also opened and added as a Link using its `URL=` target and file name. While dragging, the page shows a *Drop to add link or shortcut* overlay; duplicates are detected.
- **Categorize links and shortcuts:** in the editor, the **Category** field accepts an existing category or a new one (up to 60 characters). The category appears as a badge on the card, the category picker next to the type pills filters the deck (*All categories*, each category, and *Uncategorized* when needed), search also matches category names, and new links dropped while a category filter is active are filed into that category. Categories are stored in the local database (schema 9).
- **Drag other things:** drop files or folders from Explorer to create file/folder cards, or use *New shortcut* to create a link, file, folder or PowerShell command manually. *Paste link* reads a URL from the clipboard.
- **Visual cards:** each card shows a 640x360 screenshot when available, otherwise a styled initial with the kind icon; a favicon, title, host/path and pin, edit, refresh and delete actions are overlaid on the card. Search and filter pills (All, Links, Files, Folders, Commands) plus the category picker narrow the deck.
- **Opening:** a URL card opens in the default browser (unchanged), a file/folder in its associated app or Explorer, and a command opens a new PowerShell session in the PowerShell section and runs it. Each URL card's **globe** button (or right-click menu) opens it in the **built-in Chromium browser** as a new SessionCTRL tab instead. Open counts and the last-opened time are tracked in the local database.
- **Export all / Import… (portable deck):** **Export all** in the header saves every card — link, file, folder or PowerShell command — with its name, target, kind, category, favorite flag, description and card images (favicon and screenshot, base64 PNG) into one UTF-8 JSON file (`"format": "sessionctrl-shortcuts"`, `"version": 1`). The file is human-readable and contains no secrets. On another PC, **Import…** in Links and Shortcuts (or the regular *Import sessions…* dialog, which recognises the format) merges it into the deck: new cards get fresh ids and are appended after the existing ones in the same order, cards whose kind and target already exist (matching ignores URL host casing/trailing slash, path casing and repeated entries inside the file) are skipped, and entries with invalid targets, unknown kinds or empty fields are listed in a warnings dialog. Imported text is normalised (bare hosts become `https://` URLs; names, categories and descriptions are trimmed to the app's limits), card images must be PNG data under 2 MB each, and a file is capped at 25 MB / 5,000 shortcuts.

### Text and code editor (CodeMirror 6)

The built-in **Text editor** is a first-class workspace tab for code, text and configuration files. Open it from the Start page **Text editor** card, *New › Text file*, *Tools › Text editor*, or the command palette (`open.editor`, `editor.new` on `Ctrl+Alt+N`, `editor.open` on `Ctrl+O`, `editor.save`). Opening the editor with no files starts a new empty file. Local files can be opened with **Open…** (`Ctrl+O`, multi-select), dropped from File Explorer onto the editor tab, passed as command-line paths (including Windows *Open with* and shortcuts, forwarded to a running instance), or restored with the workspace when *Restore previous tabs* is on. Remote SFTP/SCP text files open in the same editor from the Files tab.

- **Engine and offline packaging:** [CodeMirror 6](https://codemirror.net/) runs in a WebView2 page served from the app folder (`Assets/editor/index.html`, `editor.css` and the bundled `editor.bundle.js`) over a private virtual host; the page has a strict CSP, cannot navigate anywhere else, and has no network access. The bundle is built from `tools/editor` (`npm install && npm run build`, esbuild output committed in `src/SessionCTRL.App/Assets/editor`) and includes CodeMirror's view/state/language packages, official language packages, legacy modes for PowerShell, shell, INI/properties, TOML, Dockerfile, Ruby, Lua, Perl, Swift and C#, and the MIT-licensed `@lezer/highlight` tags. Attribution is listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The editor uses its own WebView2 profile (`webview-editor`) with OS single sign-on disabled; navigation and new windows are blocked, the page is never reloaded from its context menu (so unsaved edits cannot be dropped by a stray Reload), and it talks to the host only through JSON messages (document text, state snapshots, save/open/close/zoom shortcuts).
- **Tabs and files:** the tab holds multiple file tabs (`Untitled-1`, `Untitled-2`, local files and remote files), each with its own undo history, cursor, folds and language. The header has **New**, **Open…**, **Undo**, **Redo**, **Find**, **Go to…**, **Wrap**, **Language**, **Text direction**, **Spaces/Tabs**, font zoom (`−`, size, `+`, **Reset**), **Save**, **Save as…**, **Reload** and **Close**; the file-tab strip shows an accent dot for unsaved files and the workspace tab title shows `•` when the active file has unsaved changes. Closing a modified file asks **Save / Don't save / Cancel** (and Save As cancellation keeps the file open); closing the editor tab, **Close all tabs**, or exiting with unsaved files asks before discarding. **Reload** re-reads the file from disk/server after confirmation. The status bar shows cursor line/column, selection length, encoding, line ending (with `mixed` when detected), a **Read-only** badge, font/language state and the last action.
- **Syntax highlighting:** languages can be chosen in the **Language** selector and are detected automatically from the extension, well-known file name or `#!` shebang (for example `.cs`, `.json`, `.xml`/`.xaml`/`.csproj`, `.yaml`/`.yml`, `.ini`/`.cfg`/`.conf`/`.properties`/`.env`, `.toml`, `.ps1`/`.psm1`/`.psd1`, `.sh`/`.bash`/`.zsh`/`.service`, `.py`, `.js`/`.mjs`/`.cjs`/`.jsx`, `.ts`/`.tsx`, `.html`, `.css`/`.scss`/`.less`, `.md`, `.sql`, `.c`/`.h`/`.cpp`/`.hpp`, `.java`, `.php`, `.rs`, `.go`, `.rb`, `.lua`, `.pl`, `.swift`, `Dockerfile`, `.bashrc`, `ssh_config`/`sshd_config`, `Gemfile`, …; `.config`/`.conf` picks XML when the content starts with `<`). Shebangs such as `#!/usr/bin/env python3`, `#!/bin/bash`, `#!/usr/bin/env pwsh` and `#!/usr/bin/env node` are recognised when the name has no known extension. Plain text is always available. The highlighter uses the app's light/dark palette and follows theme changes live.
- **Editing features:** line numbers, active-line highlight, matching-bracket highlight, auto-indent, auto-closing brackets/quotes, code folding gutter, undo/redo history, multi-cursor (`Alt+click`, `Ctrl+D` to select the next occurrence, multiple selections supported by every edit), find & replace panel with **next**, **previous**, **all**, **match case**, **regexp**, **by word**, replace and replace-all, **Go to line** panel (`Ctrl+G`), word wrap toggle, font zoom (8–40 px, also `Ctrl+=`, `Ctrl+-`, `Ctrl+0`) and indent switching between tabs and 4 spaces. Editor preferences persist per data folder in the local database state (`editor.preferences`), not in exported settings.
- **Keyboard:** `Ctrl+S` save, `Ctrl+Shift+S` save as, `Ctrl+O` open, `Ctrl+Alt+N` new file, `Ctrl+N` new file while the editor page has focus, `Ctrl+W` close the active file tab (use the tab's × or the command palette to close the whole workspace tab), `Ctrl+F` find/replace, `Ctrl+G` go to line, `Ctrl+Z`/`Ctrl+Y` undo/redo, `Tab`/`Shift+Tab` indent. Word wrap is toggled with the **Wrap** button. All toolbar buttons and combos have accessible names and visible focus rings; the editor page takes focus when the tab is selected and when switching file tabs.
- **Encoding, line endings and atomic saves:** the editor detects UTF-8 (with or without BOM), UTF-16 LE/BE with BOM and refuses UTF-32 with a clear message; invalid UTF-8 falls back losslessly to Latin-1 (bytes 0..255 round-trip). The document is normalised to `\n` internally; the detected line ending (CRLF, LF or CR) is restored on save, and a file with mixed endings is flagged in the status bar and normalised to the dominant ending when saved. Saves are serialised with the original encoding and line ending and written atomically: a temporary `.sessionctrl-tmp` file in the same folder is written and flushed to disk, then moved over the target; failures remove the temporary file and leave the original untouched. Read-only files open read-only (Save is disabled and Ctrl+S explains how to use Save As or clear the attribute); permission and missing-folder errors are shown as a dismissible banner and never as raw stack traces. Binary files (NUL or excessive control bytes) and files over 5 MB (1.5 MB for remote files) are refused before loading with a clear warning, so binary files are never modified. File contents are never written to the application log, audit log or notifications; only names/paths and generic messages are recorded.
- **External changes:** for local files the editor records a SHA-256/write-time stamp when loading or saving. When the tab is activated or the file is about to be saved, a changed or removed file raises a **"This file changed on disk since it was opened"** banner with **Reload from disk**; saving over it asks for confirmation first, so external edits are not overwritten silently.
- **Hebrew and RTL:** the **Text direction** selector has **Auto (per line)** (default), **Left to right** and **Right to left**. In Auto mode every visible line receives `dir="auto"` and `unicode-bidi: plaintext`, so each line's base direction follows its first strong character: Hebrew/Arabic lines are laid out right-to-left, English code lines stay left-to-right, and mixed lines such as `const label = "שלום עולם";` or `שלום hello` place their runs correctly. CodeMirror's `perLineTextDirection` facet is enabled so cursor movement, selection, bracket matching, folding and the geometry of search/selection highlights follow each line's actual direction; the manual modes set the content direction (useful for reviewing whole RTL documents). The bidi layout is purely visual — no RTL marks or control characters are inserted into the saved file. Hebrew file names, mixed English/Hebrew paths, search/replace with Hebrew text and save/reload round trips are supported.
- **Remote SFTP/SCP files:** opening a remote text file uses the existing SFTP/SCP file service and the 1.5 MB text limit with binary detection. **Save** opens a fresh SFTP connection, compares the server copy with the hash recorded when the file was loaded or last saved, asks before overwriting if it changed on the server (the current server version is kept as `<file>.bak`), uploads the previous server content to `<file>.bak`, then writes the edit atomically (temp file + size check + rename) and records the new hash. If the session was deleted or the connection fails, a clear message explains it and the edited text stays in the editor. **Reload** re-reads from the server; **Save as…** saves a local copy.

### Built-in Chromium browser

Open a browser tab from *New › Browser tab*, *Tools › Browser*, the Start page **Browser** card, the command palette (`open.browser`, `browser.newtab` on `Ctrl+Alt+T`; `Ctrl+T` inside the browser page), or a URL card in Links and Shortcuts.

- **Tabs and navigation:** every browser tab has Back, Forward, Reload/Stop, Home (new tab), an address/search bar with a Go button (Enter opens the address or searches; Alt+D or F6 focuses it; F5 reloads; Alt+Left/Right navigate history; Ctrl+T opens another browser tab), **Open in default browser**, and **New browser tab**. Web addresses and bare hosts navigate (`localhost`/loopback use http, other bare hosts https); anything else searches DuckDuckGo; non-web schemes entered into the address bar are refused with a message. Browser tabs sit in the normal SessionCTRL tab strip (switch, close, reorder) and are saved/restored with the workspace when *Restore previous tabs* is on.
- **Saved logins:** the toolbar key button shows *Fill login (N)* with an accent when the current page's exact origin matches saved Vault **Password** credentials (credential URL must be http/https and have the same scheme, host and non-default port; no subdomains, other ports, http/https swaps, private keys, agent entries or URL-less profiles). Click it and pick a credential to fill the top-level login form; nothing is filled or submitted automatically and only the top-level document is searched (iframes are never touched). The password is decrypted from the vault only at selection time and typed with DevTools `Input.insertText`; it never appears in script text, web messages, URLs, logs or audit entries. The live document origin is re-verified before each field, so a navigation or a cross-origin download link can never cause a credential to be filled on another site. If no login form exists, the status bar says so; if the vault is unavailable, nothing is filled and a warning explains why.
- **Safety:** no host objects or web-message bridge; DevTools, default context menus, script dialogs, Edge password autosave and general autofill are off; only http/https/`about:blank` load. User-clicked pop-ups open as new SessionCTRL browser tabs; automatic pop-ups and non-web pop-ups are blocked. Downloads are cancelled with a notice (and the page URL restored). Permission requests (camera, microphone, location, notifications, clipboard read, MIDI, window management) are denied. Pages cannot close tabs or windows (`window.close` is disabled and close requests from content are never honored). The browser uses its own WebView2 profile with OS SSO off; requires the Microsoft Edge WebView2 Runtime.

---

## 7. Known limitations and fallbacks

- **Text editor:** the editor is a bundled CodeMirror 6 page in WebView2 (the Microsoft Edge WebView2 Runtime is required, like terminals and the built-in browser). Local files are limited to 5 MB and remote SFTP/SCP files to 1.5 MB; larger and binary files are refused rather than truncated. UTF-32 files are not supported. Undo history, unsaved untitled tabs and remote tabs are not persisted across restarts (workspace restoration reopens saved local file paths only); closed files can be reopened with **Open…**. Editor preferences are stored in the local database state. The **Auto (per line)** direction mode follows the browser/Unicode first-strong-character rule; a line with only digits or punctuation is laid out left-to-right. There is no Vim/Emacs keybinding mode and no settings-sync integration beyond the workspace file list.
- **Archive manager:** password protection (WinZip AES-256) is available when creating ZIP archives only; encrypted 7z/RAR archives can be opened and extracted with a password, and creating encrypted 7z is not supported. In encrypted ZIPs the file names stay visible in the listing while file data and checksums are encrypted; folder entries are not encrypted. RAR/RAR5, TAR.XZ, TAR.ZST, BZ2, XZ, ZST and LZ archives are read-only; 7z, ZIP, TAR, TAR.GZ, TAR.BZ2 and GZ can be created and updated. Split volumes are plain `.001`, `.002` byte splits of the finished archive (7-Zip's split-file convention), not PKZIP `.z01` spanned sets; recombine them by concatenating the parts in order. The File Explorer integration is per-user static registry verbs: Explorer launches one process per selected item and SessionCTRL merges *Add to archive* requests while an instance is running, so selecting many archives with *Extract here* opens them one after another. Previewing a file from an archive writes a temporary copy under the data folder.

- **SSH agent forwarding is not available.** SSH.NET has no agent-forwarding support. SessionCTRL can
  *use* keys held by the Windows OpenSSH agent (`openssh-ssh-agent` pipe) for authentication, but it
  can't forward the agent. PuTTY's Pageant is not supported as an agent. Import `.ppk` keys into the
  vault instead.
- **RDP multi-monitor** sessions can't be embedded in a tab. A session set to *Use all monitors* opens
  in Windows Remote Desktop Connection (`mstsc`) with a temporary `.rdp` file. The file contains no
  password and is deleted after two minutes. The same *Open in Remote Desktop Connection* fallback is
  offered whenever the embedded control can't be created.
- **RDP tabs in their own window** are supported: the live Remote Desktop control moves with the tab,
  so detaching, full screening and reattaching keep the session. A session set to *Use all monitors*
  still opens in `mstsc` as described above.
- **RDP dynamic resolution depends on the server.** When the server (or the control) can't resize the
  remote desktop live, full screen scales the picture to the monitor with SmartSizing and leaving full
  screen keeps it scaled while the remote size differs from the tab, so nothing is cropped. SessionCTRL
  never reconnects a session just to change its size; the image may be slightly soft in that case.
- **Two-screen extended mode** uses the bounding rectangle of all connected displays for its window
  and enables the control's multi-monitor mode, so display positions and sizes should match the
  remote layout you want (side-by-side displays work best). Toggling two-screen mode on a connected
  session reconnects it once, because multi-monitor is a connection-time setting. If the installed
  Remote Desktop control or server does not support multi-monitor, SessionCTRL falls back to one wide
  desktop at the combined resolution. True per-monitor RDP through the Windows client (*use multimon*)
  remains available through *Open in Remote Desktop Connection* or the *Use all monitors* session
  setting.
- **Staying signed in** relies on Windows accepting synthetic mouse input; a policy or kiosk setup that
  blocks input injection can still sign the PC out. The status bar indicator shows when it is active.
- **SCP fallback** (for servers without SFTP) can't resume interrupted transfers or change
  permissions, and it quotes paths for POSIX shells.
- **SMB copy** moves files byte for byte through this PC: NTFS ACLs, alternate data streams, sparse
  attributes and EFS settings are not copied, and a copy between two remote PCs is limited by the
  slowest link. Administrative shares (`\\PC\C$`) need an administrator account on that PC, and
  Windows may refuse them when the other account is a Microsoft account protected by remote UAC
  restrictions. Error messages explain rejected credentials, missing shares and credential conflicts.
- **TFTP** has no sign-in or encryption (section 6); use it on trusted networks only.
- **Saved terminal output** is the active pane's plain-text scrollback and screen, written unencrypted
  to the file you pick (protected only by your Windows account and folder permissions).
- **Environment variables** for SSH sessions are applied with an `export` line after login, because
  most servers reject `SendEnv`/`env` requests. They need a POSIX-compatible shell.
- **Drag and drop from the remote pane to Windows Explorer** is not supported. Drag into the local
  pane, or use Download.
- **Windows 11 Snap Layouts** don't appear on hover over the custom maximize button. Win+Z and
  dragging the window to a screen edge still work.
- The interface is **English only** (dates and numbers follow your Windows regional format).
- The installer does not bundle the WebView2 runtime (see Requirements).

## 8. Assumptions made

- The product is MIT-licensed (see `LICENSE`). Change it if your organization needs another license.
- The installer is per machine (UAC prompt), and user data is always per user.
- Telemetry, auto-update and cloud sync are out of scope; the app is fully offline.
- Locking uses Windows Hello. SessionCTRL won't lock if Windows Hello isn't set up. From the lock screen
  you can always choose *Exit SessionCTRL*, which closes every connection.

---

## 9. Manual verification checklist

Run these against real servers before a release. Automated tests already cover parsing, validation,
inheritance, import and export, credential separation, the data store, conflicts, the transfer
queue, redaction, host keys, the TFTP server on loopback, the SMB copy engine (paths, conflict
policies, cancellation, credentials hand-off) and live SSH/SFTP against a local OpenSSH server.

**Install**
- [ ] The MSI installs, the Start menu entry launches SessionCTRL, and *Settings → Apps → Uninstall*
      removes the program files (user data remains).
- [ ] The first start shows the Start page; nothing in the UI is a placeholder or does nothing.

**Sessions**
- [ ] Create folders (nested), sessions of each type, and a credential profile; rename, duplicate,
      delete (with confirmation) and drag sessions and folders between folders.
- [ ] Set a folder default (for example the SSH port). A child session shows it as inherited, and
      overriding it shows *Overridden* with a Reset option.
- [ ] Search by name, host and tag; protocol, favorite, connected and tag filters work.
- [ ] Ctrl+click several sessions and use Bulk edit.
- [ ] Quick connect `user@host:2222` opens a tab; Shift+Enter saves it.
- [ ] Quick create new sessions: each of *New › SSH session*, *New › Remote Desktop session*, *New › File transfer session*, the New session button, Start page cards, the command palette items, folder *New session here* and *From template* opens the small **QUICK CREATE** form (not the full editor). Only Host or IP address (focused), Port (optional, placeholder 22 for SSH/SFTP or 3389 for RDP), Name (optional), Type, Credential profile (optional searchable picker), User name (optional) and Password (optional) are shown; the type-specific hint mentions the default port and Advanced settings. The menu items pre-select SSH / RDP / SFTP; the generic New session button uses the default protocol setting. Type `example.test` in Host, leave Name and Port empty and press Enter (or *Save*): a session named `example.test` is created with folder/global defaults and connects (or opens the sign-in prompt) - blank Port inherits 22/3389 and blank Name is derived from the host. Try Host with a non-default port (for example `example.test:2222` in Port) and *Save*: the derived name includes `:2222`. Check invalid host shows the validation error, Esc cancels (asking before discarding typed text) and Ctrl+S saves.
- [ ] Quick create credentials: pick a saved credential profile in **Credential profile** and save - the session stores that profile; type a User name and Password without picking a profile (or with one picked) and save - a new credential profile named `<user>@<host>` (unique with `(2)`, ...) is created in the vault with an encrypted password, the session is linked to it, the picked profile is unchanged and the password is never shown in logs or plain text. Passwords without a user name show `Enter a user name to save this password.` *Test connection* with a typed password signs in without creating any credential; leaving Password empty uses the picked profile/login or asks at connect as before. Switching to Advanced and back keeps the User name, Password and picked profile. In the **Credential profile** field, type part of a profile name or user name to filter the list inside the field (no need to scroll a long list), pick a result with Down/Enter or the mouse, or click the chevron to show every profile.
- [ ] Quick create → Advanced: click **Advanced settings** — the full editor opens with every option (credentials, folder, favorite, tags, MAC, device, color, template, port forwards, all settings rows and Notes), and the Host/Port/Name/Type already typed are still there. Change a field, click **Back to quick create** and confirm the minimal form still shows your values; switch to Advanced again and save: the changed advanced settings are persisted. Editing an existing saved session still opens the full editor directly with no Quick create form.
- [ ] Edit a session: the *Wake-on-LAN MAC address* field accepts `AA:BB:CC:DD:EE:FF` (and the other
      formats), saves it normalized, and rejects garbage with a clear error.
- [ ] On a PC whose network adapter and BIOS have Wake-on-LAN enabled (currently off or asleep),
      right-click its session → *Wake PC and connect*: a “Wake PC” notification appears, the magic
      packet is recorded in Activity, the PC boots, and the session opens and connects by itself
      when the host answers. A session without a MAC address explains how to add one; a host that
      never answers times out after two minutes with a hint.
- [ ] Session library sidebar: the header shows the session/folder/active overview and *saved* count; New session, New folder and Import buttons work; search shows the Ctrl+F hint and protocol chips, favorite/connected toggles and the *All tags* tag picker filter the list. Favorites and Recent cards show count badges, collapse/expand with a rotating chevron, and one-line rows. The Workspace tree shows compact folder rows with count pills and dense Excel-style single-line host rows whose protocol tile, name, device/machine icon, color tag, favorite star and status dot line up in columns across every row (missing icons leave their column blank) — no IP address appears in the rows. Clicking a host expands a detail row underneath with the IP/host address, protocol, device, folder path, tags, live state and notes in a larger selected font (the selected host name also grows), while the quick Favorites/Recent cards grow just enough to fit the expanded details; selecting another host closes the previous detail row and scrolls the expanded row into view, and the same click-to-expand behavior works in Favorites, Recent and search results. Selecting a row shows the accent border and text stays readable at every Font size. With enough hosts to scroll, drag a host to the bottom or top edge and confirm the list auto-scrolls smoothly while the pointer stays in the edge zone; hover over another host to see the insertion line, drop to place it before/after that host (the explorer switches to Manual sort preserving the order), drag onto a folder to move it in, and drag to empty root space to move it to the top level. A search with no matches shows the friendly empty state and *Clear filters* resets everything.
- [ ] Window chrome: the minimize, maximize/restore and close buttons in the top-right corner are large rounded hover targets with crisp, clearly visible icons; maximizing swaps the square for the overlapping-windows restore glyph and restores cleanly.
- [ ] Title bar move handles and Tools menu: the right side of the title bar shows only Command palette, **Tools**, Start page and Settings icons plus the window buttons (no scattered tool icons). Drag the visible grip handle or the SessionCTRL logo/wordmark: the window moves; double-click either to maximize and double-click again to restore; dragging while maximized restores the window under the pointer. Click **Tools**: the dropdown lists PowerShell sessions, Services, AD-UserStatus, Ping monitor, Network tools, Folder sync / mirror, Browser, Text editor, Links and Shortcuts, Vault, Application logs and Archive manager, and each entry opens its tab (for example Text editor, Vault and Application logs). The free space around Quick connect can also be dragged like a native title bar.
- [ ] Close SessionCTRL with tabs open, reopen it: the tabs, layout and window position come back.
- [ ] Disconnect a session tab: a Reconnect button appears on its tab title next to Close; clicking it
      reconnects that tab directly (also for RDP and file browser tabs, failed or idle sessions).
- [ ] Maximize the window on each display: the status bar stays fully visible above the Windows taskbar.

**SSH**
- [ ] First connection shows the fingerprint. *Trust* saves it, *Connect once* doesn't.
- [ ] Change the server's host key: the connection is **blocked**, and the warning shows both
      fingerprints.
- [ ] Password, key (vault), key with passphrase, certificate and agent authentication work.
- [ ] Resize, scrollback, find, copy and paste, a multi-line paste warning, and split panes work.
- [ ] Jump host (ProxyJump) and a SOCKS5 or HTTP proxy work; local, remote and dynamic forwards
      start and stop from the Tunnels panel.
- [ ] Kill the network: the tab shows *Reconnecting* with backoff, then *Failed* with a reason and
      Reconnect.
- [ ] Session logging writes a redacted log file, and old logs are pruned.
- [ ] Snippets with `{prompt:…}` and `{secret:…}` work; broadcast asks first and lists its targets.
- [ ] Pick a different *Color scheme* in the session or folder settings: the terminal palette changes
      without reconnecting, and each scheme stays readable.
- [ ] *Save output* (Ctrl+Shift+S) writes the active pane's history to a text file; the toast shows it
      in Explorer.
- [ ] Detach an SSH tab into its own window: output keeps streaming while it moves. *Reattach* puts it
      back in the tab strip; closing the detached window closes the session (after confirming if it
      is still connected).
- [ ] Tear-off by dragging: drag a connected session tab down out of the tab strip and release — a new
      window opens at the pointer with the session still running. Drag its header bar back onto the main
      window: it reattaches as a tab at the drop position (and anywhere else at the end). Reordering tabs by
      dragging inside the strip still works.
- [ ] Detached windows across restarts: detach a session, move and resize its window, set *Settings ›
      General › On startup* to *Restore previous tabs*, then exit and restart. The detached window reopens
      with the same session, position and size (and maximized if it was maximized); the main window restores
      its own tabs without duplicating the detached one.
- [ ] Tray quick menu: right-click the notification-area icon (shown by default). Confirm Active sessions
      lists connected/connecting tabs (click brings the tab or detached window forward), Recent sessions
      connects, Start/Stop TFTP server toggles it, Connect to… restores the window and focuses Quick
      connect, and Disconnect all disconnects every active tab (which stays open with Reconnect).
- [ ] Start page Active sessions panel: connect a session and return to the Start tab — a row appears with
      live status (Connecting → Connected; disconnect/reconnect updates it). Go to activates the tab/window,
      Detach/Reattach moves it between the tab strip and its own window, and Disconnect ends the connection
      and removes the row.
- [ ] Import from PuTTY: with sessions saved in PuTTY (`HKCU\Software\SimonTatham\PuTTY\Sessions`), use
      *New › Import from PuTTY registry…*: SSH sessions appear as SSH sessions with host, port, user and key
      (when the key file is unencrypted); Telnet/Serial are skipped and listed.
- [ ] Import from MobaXterm: *New › Import from MobaXterm…* and pick `MobaXterm.ini` or an exported
      `.mxtsessions`/`.moba`: SSH/RDP/SFTP sessions appear under folders matching their SubRep folders;
      other types are skipped.
- [ ] Export all sessions & folders: build a library with nested folders (for example *Company → Datacenter 1 → Linux Servers*, plus two different branches each containing a folder named *Production*), sessions inside different folders, a root-level session, a template, folder notes/defaults, a password credential and an SSH key credential. Click the **Export all** icon in the Sessions pane header: the dialog lists the folders, sessions, credential profiles and keys and starts on *Without credentials*. Pick a file and export: the JSON file is plain text and contains every folder (with `parentId`), every session (with `folderId`), the credential profiles and keys, but no password, passphrase or private key. On a separate PC or a fresh data folder (*--data-dir*), open *New › Import sessions…* and choose the file: the same folder tree appears (names, nesting, order, notes and defaults; both *Production* folders are separate), every session sits in its folder, the root-level session and template stay at the root, and the import summary mentions the credentials that have no password/key in the file. Repeat with **With credentials**: the export file is encrypted (binary-looking `sessionctrl-encrypted` JSON, no folder or host names readable), importing asks for the passphrase, a wrong passphrase is rejected, and the correct one recreates the same tree with saved passwords and SSH keys working. Importing the file again adds copies and never overwrites existing sessions.
- [ ] Import from mRemoteNG: use *New › Import sessions…* with an mRemoteNG XML export/`confCons.xml`:
      containers become folders, SSH/SSH2, RDP and SFTP connections arrive with host/port/user, and the
      password/unsupported-protocol warnings are shown.
- [ ] Full screen an SSH tab with Shift+F11: it covers the monitor at its real resolution, the top-edge
      bar appears, Pin keeps it visible, and *Exit full screen* or F11 returns it to its window.

**SFTP / SCP**
- [ ] Browse, create a folder, rename, chmod (with recursion), and delete (asks first).
- [ ] Upload and download files and folders (drag and drop both ways, plus from Windows Explorer).
- [ ] An existing target triggers the *ask* dialog (overwrite, skip, rename, apply to all).
- [ ] Pause, resume, cancel and retry; a partial download resumes; close the app mid-transfer and
      the job is paused and resumable after restart.
- [ ] Against a server without SFTP, the SCP fallback is used and labelled.
- [ ] SHA-256 verification: *Verify SHA-256* is ticked in the file browser toolbar (Settings › Transfers
      › Verify transfers is on). Upload/download a file: Transfers completes and the local and remote
      SHA-256 match; untick it and transfers still work without the read-back hash.
- [ ] Folder sync preview: click the folder-sync button in the remote pane, pick a local folder with a
      couple of files and a remote folder; *Save job* adds it to Saved jobs (persisted after restart).
      *Preview changes* lists new files/folders and changed files with reasons without modifying the
      server; change the local content and preview again to see the changed item.
- [ ] Folder sync run/mirror: with *Delete extras* unticked, Run sync copies new/changed files and leaves
      extra remote files alone; tick *Delete extras*, preview shows *Delete* rows for extras (and a top-most
      extra folder once), Run sync confirms and deletes them, then a fresh preview reports *Already in sync*.
      Test the reverse direction (Remote → Local) as well.
- [ ] Remote files in the Text editor: double-click a small remote text/config file (e.g. `nginx.conf`) —
      it opens as a file tab in the Text editor workspace with syntax highlighting. Add a line and Save (Ctrl+S):
      the remote file changes, `<file>.bak` contains the previous version, the status shows the backup, and closing
      without saving asks Save / Don't save / Cancel. Change the file on the server externally and Save again:
      the editor asks before overwriting. Try a large (> 1.5 MB) or binary file: the editor explains why it cannot
      edit it and does not modify it.
- [ ] Recursive remote search: click the magnifier in the remote pane, search `*.conf` (or part of a name),
      results list folders relative to the current folder; Cancel stops a long search, double-click/Enter
      navigates to the folder, Esc closes the overlay. Patterns with `/` show a validation message.
- [ ] Open with default app: right-click a remote file → *Open with default app* — it downloads, opens
      locally with a notification; edit and save it in the app, and after a moment "<file> changed locally"
      appears with *Upload changes*; click it and confirm the remote file and listing update.
- [ ] Drag & drop a local file onto an SSH terminal and confirm the SHA-256 verification setting still
      lets it upload and insert the remote path.

**Text & code editor**
- [ ] Entry points: open the editor from the Start page **Text editor** card, *New › Text file*, *Tools › Text editor*, and the command palette (`open.editor`, `editor.new` Ctrl+Alt+N, `editor.open` Ctrl+O). The empty editor shows **New file** / **Open file…** and hints. Opening with no files starts `Untitled-1`. Drop one or more local text/code files from File Explorer onto the editor tab, and start `SessionCTRL.exe <file>` (with no instance running and with one running): the file opens in the Text editor.
- [ ] Tabs & prompts: open at least three files (including a Hebrew-named file such as `הגדרות.txt` and a second untitled file) — they appear as file tabs; switching preserves text, cursor and undo history. Type in two files: both show an accent dot and the workspace tab title shows `•`. Close a modified file with its tab × or **Close**: the dialog offers **Save / Don't save / Cancel**; Cancel and closing the dialog keep it open, Don't save discards, Save writes and closes (Save As cancellation keeps it open). Close the whole editor tab and exit the app with unsaved files: both ask before discarding.
- [ ] Save / Save As / reload / external change: edit a file and press Ctrl+S and the **Save** button — bytes written, dot cleared, status shows `Saved …`. Use **Save as…** (Ctrl+Shift+S) to a new path — title/path update. Change the file in Notepad and return to the editor tab: the amber "changed on disk" banner appears with **Reload from disk**; Reload asks and reloads. With the banner showing, edit and Save: an overwrite confirmation appears; Cancel leaves the disk file untouched. Delete the file externally and Save: confirm recreates it.
- [ ] Safety: try to open a `.png`/`.exe`/`.zip` (binary) and a file larger than 5 MB: a dismissible banner explains refusal, no file tab opens and the original bytes are unchanged (check size/hash). Save an untitled file as `readonly.txt`, mark it Read-only in File Explorer, close and reopen it: the status bar shows **Read-only**, Save is disabled, Ctrl+S explains, and Save As works. Save to a protected folder (for example `C:\Windows\System32\...`) and confirm the clear permission/folder error with the original file untouched and no `.sessionctrl-tmp` files left behind.
- [ ] Encoding & line endings: open UTF-8, UTF-8 with BOM, UTF-16 LE with BOM and a CRLF file; add a line and Save each: the status bar shows the encoding and CRLF/LF, and Notepad/`Format-Hex` confirms the BOM and line endings are preserved. Open a mixed CRLF/LF file: status shows `mixed`, Save normalizes to the dominant ending. Open a Latin-1 file with `é`/`ÿ`: it round-trips unchanged.
- [ ] Languages & rich features: open `.cs`, `.json`, `.xml`, `.yaml`, `.ini`, `.ps1`, `.sh`, `.py`, `.js`, `.ts`, `.html`, `.css`, `.md`, `.sql` and a `.txt` — each shows coloured syntax and the matching **Language** name; change the Language combo manually and confirm highlighting switches. Verify line numbers, active-line highlight, bracket matching, auto-indent and auto-closing as you type, fold/unfold with the gutter chevrons, Undo/Redo (toolbar and Ctrl+Z/Ctrl+Y), multi-cursor via Alt+click and Ctrl+D, **Wrap** toggle, font zoom `−`/`+`/Reset (Ctrl+=, Ctrl+-, Ctrl+0), **Spaces: 4**/Tabs toggle, and the status bar Ln/Col and selection count. Restart the app and confirm preferences persisted.
- [ ] Find & replace + go to line: Ctrl+F opens the top search panel. Search Hebrew and English words with **next/previous/all**; tick **regexp** and search `const\s+\w+`; tick **match case** and **by word**; replace one and replace all; close with × or Esc. Ctrl+G (or **Go to…**) opens the go-to-line panel; enter a line number and press Enter — the cursor moves there and the status bar shows that line; invalid input shows a hint; Esc closes the panel.
- [ ] Hebrew & RTL: paste or open this mixed content (in a `.txt` and in a `.conf` file):
      `// הערה בעברית`, `const label = "שלום עולם";`, `שלום hello world`, `plain english`, `# הערה`, `key=ערך`.
      In **Auto (per line)** the Hebrew-first lines are right-aligned/RTL, the English lines and `const …` line stay LTR, and the Hebrew inside quotes reads correctly. Click into a Hebrew line and move with arrow keys/Home/End, select a Hebrew phrase and search for it — cursor, selection and highlight land on the right characters. Choose **Right to left**: the whole document lays out right-to-left (gutter stays on the left) and typing/selection stay correct; choose **Left to right** to force LTR; return to Auto. Save the Hebrew file under a Hebrew name, close it, reopen it: text and per-line direction are intact and no invisible direction marks were inserted.
- [ ] Themes: switch light/dark and a few colour schemes: editor background, text, gutter, active line, selection, search highlights and syntax colours follow the app palette; the gutter and text stay readable.
- [ ] Workspace: with *Settings › General › On startup → Restore previous tabs*, open two local files in the editor and a browser tab, exit (accepting the prompt if modified after saving) and restart: the editor tab comes back with the local files (unsaved/remote files are not restored, as documented).

**RDP (manual: needs a Windows host with Remote Desktop enabled)**
- [ ] Connect embedded with a saved password credential, then with *ask on connect*. The prompt
      only appears after the host is confirmed reachable.
- [ ] Wrong password shows a readable sign-in error; a closed port shows "refused the connection"
      without asking for a password.
- [ ] Certificate warning: on a host with a self-signed certificate, *warn* shows the warning and
      *block* refuses.
- [ ] Resize the tab: dynamic resolution follows (*Fit to tab*). Smart sizing scales when dynamic
      resize is off. F11 full screen works and returns to the tab.
- [ ] Enter full screen (toolbar button, Shift+F11 or tab menu) on a connected session: the remote
      session stays connected. On a server with dynamic resolution the remote desktop adopts the
      monitor's size and scale; without it the picture scales to fill the screen, and leaving full
      screen keeps the tab usable without a reconnect. The log shows *scaling the picture instead*
      rather than any reconnect.
- [ ] Detach the RDP tab into its own window and reattach it: the remote session stays connected, and
      the new window opens in front and is not minimized.
- [ ] With two displays connected, click the two-screen button on the RDP toolbar: the session
      reconnects once and becomes true extended multi-monitor RDP. Each display shows its own remote
      desktop/wallpaper and taskbar, windows maximize per screen, and the full screen bar sits fully
      on the primary display. *Display* in the bar switches back to a single display; leaving full
      screen docks the tab back, reconnects once, and shows the normal single-monitor desktop in the
      tab. With a single display connected the two-screen button is hidden.
- [ ] Remembered extended mode: after entering two-screen mode once on a session, exit full screen
      and connect that session again (or restart SessionCTRL and reconnect): it opens directly in
      two-screen extended mode without clicking the button. The session editor shows *Open on all
      displays (extended)* as On for that session. Choosing a single display from the full screen
      bar's Display menu turns the setting back off; the setting also works when turned on from the
      session editor or a folder's defaults.
- [ ] Send keys: with an RDP session connected, open the keyboard button in the RDP toolbar. The
      menu lists Ctrl+Alt+Del, Ctrl+Esc, Alt+Tab, Alt+Shift+Tab, Windows key, Win+D, Win+E, Win+R and
      Print Screen. *Windows key* opens the remote Start menu (send it again or Ctrl+Esc to close),
      *Ctrl+Alt+Del* shows the remote security screen (Esc closes it), *Win+D* shows the remote
      desktop, and the local keyboard/mouse keep working normally. The menu is hidden while the
      session is not connected.
- [ ] PowerShell quick commands folding: click *QUICK COMMANDS* to collapse/expand the whole list and
      click a category (System, Network, …) to fold just that category; the chevron rotates and the state
      survives switching sessions inside the tab.
- [ ] Location labels: the PowerShell tab title, session header badge and session row show LOCAL PC · your
      computer name for local sessions, and REMOTE PC · name (host) for remote sessions. The Services tab
      badge/title show the same distinction and update when you switch the Computer picker.
- [ ] Remote PowerShell (elevated / SMB agent): right-click a saved Windows computer → *Open remote
      PowerShell* → *Elevated — saved credential*. A new *Remote Admin · name* session appears with the
      REMOTE PC badge and, once connected, *Remote · Ready*; the prompt is the remote `PS C:\Windows\...>`.
      Type `hostname` and confirm it prints the **remote** computer name (not your local PC). Close the
      session and confirm the permanent `SessionCTRLRemoteAgent` service (and
      `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe`) remains installed and running on the remote PC
      (and the tab shows *Remote · connection failed* with no local prompt if the credential is not a remote
      administrator or SMB port 445 is blocked).
- [ ] Remote PowerShell (non-elevated / WinRM): right-click a saved Windows computer → *Open remote
      PowerShell* → *Non-elevated — current Windows user*. With WinRM/PSRemoting enabled on the target and
      TCP 5985 reachable the prompt becomes `[host]: PS ...>`; otherwise a clear WinRM hint is printed and
      the local shell closes instead of giving you a local prompt under a REMOTE PC badge.
- [ ] Ping monitor: open it from the title-bar Ping icon, *New › Ping monitor*, the start page card,
      command palette or right-click a saved host → *Ping host*. Add several targets at once (e.g.
      `127.0.0.1, 10.108.150.244, no-such-host.invalid`): each card pings in parallel every 1 s with live
      latency, loss, streak, reply detail and a growing history strip; the badge counts online/offline.
      Change Interval and confirm the cadence changes; Pause all freezes all cards (Paused) and Resume
      restarts them. Disconnect a host that was replying (or stop its replies) and confirm one **Ping drop**
      notification appears (plus tray balloon when the tray icon is shown), no repeats while it stays
      down, and one **Ping restored** notification with the downtime when it answers again. Remove clears
      the card and stops pinging.
- [ ] SSH Quick commands: open an SSH tab, click the lightning button in the toolbar to show/hide the Quick
      commands pane, fold *QUICK COMMANDS* and individual categories, and click a command (for example *IP
      addresses*): it is typed into the active terminal pane and executed with Enter.
- [ ] SSH Quick commands hide: click the **x** in the QUICK COMMANDS pane header — the whole pane hides,
      the lightning toolbar button brings it back, and a new SSH tab opens with the same choice remembered.
      On the PowerShell tab, click the lightning button in the sidebar header (or **x** in QUICK COMMANDS):
      the whole section hides with a *Show quick commands* button, and stays hidden across restarts.
- [ ] Rich SSH terminal: connect an SSH session. Press `Ctrl+=` twice (or click `+` in the toolbar
      `− 100% +` control): a transient `115% · Font 15 pt` indicator appears, the terminal re-fits and
      the toolbar readout shows `115%`; reopen Settings › Connection defaults › Terminal and confirm
      Font size is 15 (or the session/folder override was updated). `Ctrl+-` steps back, `Ctrl+0` returns
      to 100% / 13 pt; the command palette lists the three zoom actions. With the terminal focused,
      confirm `Ctrl+W`, `Ctrl+L`, `Ctrl+A` and `Alt+B` still reach the remote shell.
- [ ] Terminal context menu: right-click with no selection and an empty clipboard — Copy and Paste are
      dimmed and their accessible names explain why; select text and copy text to the clipboard — both
      become enabled. Run Copy, Paste, Select all, Find…, Clear scrollback (keeps the visible screen),
      Reset terminal, Save output…, Split right and Split down; `Shift+F10` / the Context-menu key opens
      the same menu. Paste a 2-line clipboard with *Warn on multi-line paste* on: the multi-line preview
      dialog appears; with bracketed paste enabled (`printf '\e[?2004h'`) the pasted text arrives wrapped
      in `ESC[200~ … ESC[201~`.
- [ ] Terminal links and OSC 52: display an OSC 8 link (`printf '\e]8;;https://example.com\e\\example\e]8;;\e\\\n'`)
      and a plain URL; hover shows the hint bar, Ctrl+Click opens the confirmation with *Open in browser*
      and *Copy link*; *Copy link* fills the clipboard, non-http(s) links are blocked. Run
      `printf '\e]52;c;%s\a' "$(printf 'hello' | base64)"`: with the default *Ask first* policy a preview
      dialog appears and *Copy to clipboard* sets the clipboard; *Allow* copies immediately; *Off* ignores
      it; an OSC 52 read (`\e]52;c;?\a`) never returns clipboard contents; a >64 KB payload is blocked.
- [ ] Scrollback and directory: produce more than a screen of output, then `Shift+PageUp`/`Shift+PageDown`,
      `Ctrl+Shift+Home`/`Ctrl+Shift+End` and `Ctrl+Shift+Up`/`Ctrl+Shift+Down` scroll the viewport. In a
      shell that emits OSC 7 (`file://host/path`) and a title, the toolbar shows the title and the
      folder-icon current directory; splitting a tab shows `Pane 1 of 2` / `Pane 2 of 2`. Enable
      *Settings › Terminal › Middle-click pastes* and middle-click a terminal to paste.
- [ ] Cisco quick commands (auto-detected): connect to a Cisco IOS device whose SSH banner is
      `SSH-2.0-Cisco-1.25` (Device type *Auto-detect*). The Quick commands pane changes live — without
      reconnecting — to **CISCO IOS COMMANDS** with the **Cisco device (detected)** badge and the note
      *Detected from the SSH banner · read-only show commands*, showing *Device & health* (`Show version`,
      `Show inventory`, …), *Interfaces & switching* (`Show IP interface brief`, `Show VLAN brief`, …),
      *Routing*, *Neighbors & discovery* and *Logs & diagnostics*; Linux quick commands are gone.
      Click *Show version* — the command is typed and run with Enter. A Linux or Windows SSH session
      still shows the generic categories.
- [ ] Cisco quick commands (manual profiles): set Device type to *Cisco switch* and connect to a
      non-Cisco host: the pane shows **Cisco switch** with `Show VLAN brief`, `Show interfaces trunk`,
      `Show MAC address-table`, `Show spanning-tree`, `Show EtherChannel summary`, `Show power inline`
      and `Show interfaces counters errors` near the top. Set *Cisco router*: the **Cisco router** badge
      shows `Show IP route`, `Show IP protocols`, `Show IP OSPF neighbor`, `Show IP EIGRP neighbors`,
      `Show IP BGP summary`, `Show NAT translations`, `Show standby`, `Show IP DHCP binding` and
      `Show CDP neighbors detail`. Pick *No device icon*: the generic *QUICK COMMANDS* list returns even
      if the banner was Cisco. Edit a session, save, and confirm the pane refreshes while the connection
      and its output stay intact.
- [ ] Pinned snippets: open Snippets (New → Snippets), pin two snippets with the pin button (or tick *Pin
      to the SSH terminal snippet bar* and Save). Open an SSH tab: the bottom bar shows PINNED SNIPPETS
      chips; click one — `{prompt:…}`/`{secret:…}` prompts appear as usual and the command is sent to that
      terminal (or a "not connected" warning when disconnected). Right-click a chip → Unpin removes it.
- [ ] Drag & drop upload: drag local files/folders from Explorer onto a connected SSH terminal tab; the
      "Drop files to upload via SFTP" overlay appears, Transfers shows progress and the remote path is
      inserted at the prompt when the upload completes. Dropping on a split pane targets that pane.
- [ ] Quick connect suggestions: focus Quick connect (Ctrl+L): the dropdown lists saved sessions and
      recent hosts; typing filters them, Up/Down highlights, Tab completes, Enter/click connects. After a
      quick connect with a typed host, the entry appears under Recent hosts next time.
- [ ] Archive manager — create ZIP, 7z, TAR, TAR.GZ and TAR.BZ2 archives from a folder with mixed files,
      empty sub-folders and nested paths. Open each archive: the details strip shows the format, counts,
      sizes, ratio and *Single file*; the list shows folders first with sizes, ratios, dates and kinds;
      double-click folders to navigate, use the breadcrumbs and *Up*, type in *Filter entries* to list
      matching paths anywhere in the archive.
- [ ] Cancel and Pause mid-file: create an archive from one large file (for example a 2–4 GB image/video, or a
      ~500 MB file as 7z with *Ultra* compression). While "Creating archive" is shown, click **Pause**: the
      card shows a **Paused** badge, the button changes to **Resume**, the bar stops moving and nothing more is
      written; click **Resume** and creation finishes with a complete, valid archive (verify by extracting it).
      Create again, click **Pause** and then **Cancel**: creation stops promptly, reports "Cancelled." and no
      `.sessionctrl-archive-*.tmp` file is left next to the target (an existing archive of the same name is
      unchanged). Create again and click **Cancel** without pausing while the large file is still being
      compressed: it stops within a second or two — not only after the file finishes — and leaves no partial
      archive. Repeat Pause/Resume and Cancel during *Add files* on an existing archive, *Extract all*, *Test
      archive* and *Delete*: the Pause button appears for each, pauses and resumes mid-file, and Cancel stops
      promptly with "Cancelled."; the progress card names the file currently being processed while it runs.
      Opening an archive from the empty state shows only Cancel (no Pause button).
- [ ] Archive creation progress: with no archive open (Archive manager empty state) click *New archive…*, add
      a large folder (several hundred MB or many files) and click *Create archive*. A progress card appears at
      the bottom with "Creating archive", the archive name, the file being compressed, a progress bar that
      advances (percentage · files done of total · bytes done of total) and a *Cancel* button — even though no
      archive workspace is open yet. With *Split into volumes* ticked the bar switches to "Splitting into
      volumes…", then the new archive opens at 100%. Click *Cancel* during a large creation: it stops, reports
      "Cancelled." and leaves no partial archive (an existing archive with the same name is untouched). Repeat
      with *Add files* on an open archive ("Adding to archive"), *Extract all* and *Test archive*: the same
      card and progress bar (with Cancel) appear for each.
- [ ] Archive manager — extraction: click *Extract all*, pick a destination and confirm; files match the
      originals byte for byte, empty folders and timestamps are preserved, and no `.sessionctrl-part` file is
      left behind. Extract again with *Skip files that already exist* (originals untouched), *Keep both*
      (`name (2).ext` created) and *Replace existing files*; extract a single selection with *Extract
      selected*; turn off *Keep folder structure* to flatten files into the destination; press *Cancel* during
      a large extraction and confirm the operation stops cleanly.
- [ ] Archive manager — update and test: with an archive open click *Add files*, add another file and press
      *Add to archive* (default *Add or replace files*) — the new file appears and existing entries stay;
      change a file and use *Update existing files only* — only existing names are replaced, new names are
      ignored; use *Synchronize (mirror)* — entries not in the selection disappear. Rename a file (F2) and a
      folder, delete a file (Del); each asks or reports through notifications. *Test archive* reports
      *No errors found*; corrupt a copy of a zip and confirm *Test archive* reports the damaged entry.
- [ ] Archive manager — split volumes: create an archive with *Split into volumes* checked (for example
      `100k` and a large incompressible file). Multiple `name.001`, `name.002`, … files appear, the single
      archive is gone, every part except the last is exactly the volume size. Open `name.001` or the base
      name: listing and extraction reproduce the data; *Test archive* passes. Add another file with the same
      volume size: stale parts beyond the new count disappear. Save again with splitting off: one archive
      file and no `.0xx` files remain.
- [ ] Archive manager — foreign formats: open `tar.xz`, `tar.zst`, `tar.bz2`, `gz`, `xz`, `bz2` and a
      multi-volume `.7z.001` set; list, extract and test them. Open a RAR archive: it lists and extracts,
      and *Add files* / *Rename* / *Delete* explain that RAR is read-only.
- [ ] Archive manager — safety: extract a zip whose entries contain `../evil.txt` and `a/../../evil2.txt`
      (e.g. built with `ZipFile.CreateEntry`): only safe entries are extracted, warnings mention skipped
      entries, and nothing appears outside the destination folder. Encrypted archives ask for a password;
      a wrong password reports a clear error and allows retrying.
- [ ] Archive manager — encrypted ZIP: click *New archive*, choose ZIP, tick *Encrypt with password (AES-256)*, enter
      the same password twice and create the archive. The archive opens right away with an `encrypted` badge on the
      files; close it and reopen with *Open archive*: a *Password required* prompt appears — a wrong password is
      rejected and retrying with the right one opens the archive. *Extract all* asks for the password (or reuses the
      one entered), reproduces the files exactly, and no plaintext of the files appears when the `.zip` is inspected
      with a text/hex viewer. *Test archive* passes; without the password or with a wrong one it reports a password
      error. *Add files* to the encrypted ZIP: added files are encrypted with the same password and still extract
      with it. Tick *Split into volumes* while encrypting: the `.001`, `.002`, … parts still open with the password.
      Choose 7z/TAR/GZ: the *Encrypt with password* checkbox is disabled with a note that it applies to ZIP only;
      for an existing archive the dialog explains whether entries added to it will be encrypted.
- [ ] Links and Shortcuts export/import: open Links and Shortcuts, click *Export all* and save the JSON file. Open it:
      it starts with `"format": "sessionctrl-shortcuts"`, and cards carry `name`, `target`, `kind`, `category`,
      `isFavorite`, `description` and `iconPngBase64` / `thumbnailPngBase64` (no ids, no secrets). Delete a card or
      open a second PC / a fresh data folder, open Links and Shortcuts and click *Import…*, choose the file: the cards
      reappear in the same order with their categories, favorites, descriptions, favicons and screenshots. Import
      the same file again: a notification reports that every card already existed and nothing is duplicated. Also
      try *Import sessions…* with the same file (it is recognised) and with a full SessionCTRL export (a clear error
      explains that Links and Shortcuts are exported from the Links and Shortcuts page).
- [ ] File Explorer integration: after installing and launching SessionCTRL the verbs are registered automatically
      (the menu is on by default; the Archive manager header button reads *Explorer menu: on* and *Settings › Archives ›
      File Explorer right-click menu* is ticked). If you upgraded from an earlier 0.4 build whose toggle was off, click
      *Explorer menu* / tick the setting once. Right-click a file and a folder:
      **Add to archive with SessionCTRL…** appears; right-click the desktop/inside a folder:
      **Add folder to archive with SessionCTRL…**; right-click a `.zip`/`.7z`/`.rar`/`.tar.gz`: **Open in
      SessionCTRL Archive Manager**, **Extract here with SessionCTRL**, **Extract to folder with SessionCTRL**
      and **Extract with SessionCTRL…** appear. *Add to archive* opens the Create dialog prefilled (select
      several files: one dialog with all of them when SessionCTRL is already running); *Open* loads the
      archive in the Archive manager; *Extract here* extracts next to the archive silently without opening
      the SessionCTRL window; *Extract to folder* extracts into a new sub-folder named after the archive the
      same way; existing files are kept and the new copy is renamed. Turn the toggle off: every SessionCTRL verb
      disappears from the menu and the registry keys are removed; restarting SessionCTRL with the toggle on
      after moving the executable repairs the command lines.
- [ ] Removed Explorer verb: right-click a `.zip`/`.7z` archive - **Add to another archive with SessionCTRL.**
      is not in the menu (only **Add to archive with SessionCTRL.** for the file itself); an existing
      `SessionCTRL.AddToAnotherArchive` registry key from an older build is removed on startup.
- [ ] Archive manager settings: *Settings › Archives* shows default format, compression level, default
      split volume size (MB) and the Explorer right-click menu toggle; a new archive dialog starts with those
      defaults.
- [ ] Full screen on a second display from the bar or tab menu works, and the bar can move the session
      to another display.
- [ ] Redirection (clipboard, audio, microphone, drives, printers, smart cards) is off by default,
      and each toggle works when enabled.
- [ ] RD Gateway (*always* and *detect*) connects through the gateway.
- [ ] *Use all monitors* opens mstsc, and the temporary `.rdp` file contains no password.
- [ ] `.rdp` import keeps host, port, user, gateway and display settings; `.rdp` export contains no
      password.
- [ ] RDP credential profile (RDP only): in Settings › Connection defaults › RDP › RDP credential profile pick a credential profile (for example a domain admin profile), while Connection › Credential profile stays your SSH profile. Connect an RDP session with no credential of its own: the Windows sign-in uses the RDP profile's user name/domain and saved password, while an SSH/SFTP session opened from the same folder still uses the general credential. Edit a folder and set its RDP credential profile to another profile: RDP sessions in that folder (and its sub-folders) use the folder's profile, SSH sessions in the same folder are unchanged. Override it on one RDP session and confirm that session uses its own profile; set it to *None* on a session or folder and it falls back to the general credential profile. *Export .rdp file* contains the RDP profile's user name (never a password), Sign out ends the remote session for that account, and the Details panel shows the effective credential. Export all with credentials and import on a fresh data folder: the mapped RDP credential still resolves, and its password still works.
- [ ] Disconnect from inside the remote session: the tab shows *Disconnected* with Reconnect.
- [ ] Disconnect vs Sign out: connect a saved RDP session. The toolbar shows labelled **Disconnect**
      and **Sign out** buttons. Click **Disconnect**: the tab shows *Disconnected* and the remote
      user is still signed in with apps running (reconnect resumes them). Reconnect, click **Sign out**:
      a confirmation dialog explains that Sign out logs the user off and closes remote apps while
      Disconnect only closes the window; **Cancel** leaves the session connected, **Sign out** ends
      the remote session, shows *Signed out. The remote session ended and its apps were closed.*, and
      the remote computer no longer lists that RDP session. With a disconnected/failed tab, an external
      client session, or a connection without a password, clicking **Sign out** shows a clear
      explanation dialog instead of failing silently.
- [ ] SMB copy destination suggestions: open SMB copy and type `10.5.45.7/` in *To*: the remote
      server's shares (for example `C$`, `ADMIN$` and custom shares) appear; add the share slash
      (`10.5.45.7/c$/`): its folders appear with the typed prefix preserved; type more letters to
      filter and add a slash inside a folder to see its subfolders update. Pick one with the mouse,
      and with Up/Down then Enter or Tab (Esc closes). Type an unreachable or nonexistent path: the
      list quietly shows *No suggestions — the folder is not reachable or did not respond* (never an
      error dialog) and you can keep typing immediately; rapid typing updates the final folder list
      without freezing the window.

**Tools**

*TFTP server*
- [ ] Choose a folder, start the server on a non-69 port, and fetch a file from another PC or with
      `tftp -i <this-pc> GET <file>`; the transfer list shows progress, speed and block size.
- [ ] With uploads off, a client upload is refused. With uploads on and overwrite off, uploading an
      existing name is refused; with both on it replaces the file.
- [ ] *Start with SessionCTRL* starts the server at the next launch. Changing settings while running
      shows *Restart*; stopping frees the port again.
- [ ] A large transfer requests `blksize`/`windowsize` and completes faster than 512-byte blocks.
- [ ] TFTP client GET/PUT: on the TFTP tab, enter the server host and port, remote file and local file.
      *GET — download* prompts for a save path, downloads with the temporary `.sessionctrl-part` file
      renamed at the end, and the transfer appears in Transfers and the log; *PUT — upload* uploads a
      local file (remote name defaults to the local name). Cancel stops a transfer; a missing remote
      file or uploads disabled on the server shows the TFTP error reason.

*SMB copy*
- [ ] Click *This PC* beside a path: the menu lists this PC's drives and common folders; choosing one
      fills the path field. *Browse this PC…* opens the folder picker. Works for both From and To.
- [ ] Copy a folder from this PC to `\\other-pc\share\folder` and back, using an account and password
      for the other PC. Files match byte for byte, empty folders exist, timestamps are kept.
- [ ] Leave the sign-in fields empty to use the current Windows account on a share it can already
      reach; the copy works without typing credentials.
- [ ] Wrong password shows a readable message and no files are copied. A second copy does not ask
      for the password again (the fields are cleared when the first copy ends).
- [ ] Each conflict option works with an existing file: ask (with *apply to all*), replace, skip,
      keep both (`name (1).ext`), replace only if newer.
- [ ] Cancel mid-copy of a large file: the list marks files cancelled and no `.sessionctrl-part` file
      remains. A file locked by another program fails with a reason while the rest still copy.
- [ ] Copying a folder into itself, a file onto itself, or a folder onto a file path is refused
      before anything is written. Copying a single file to a new name and into a folder both work.
- [ ] Verify after copy: with *Verify after copy (SHA-256)* on, copy a folder — each completed row says
      *verified (SHA-256)* and the summary reports verified files; a mismatch would mark the file failed
      and leave the destination untouched.
- [ ] Retry failed files: make one file fail (for example a folder/lock at its destination temp name or
      a file locked by another program), finish the copy, remove the cause, click *Retry failed* — only
      the failed file is copied again and the completed rows stay completed.
- [ ] Recent paths: *Recent* beside From and To lists paths from earlier copies; click one to fill the
      field; restart SessionCTRL and confirm the list is still there; *Clear recent* empties it.
- [ ] Sync mode: tick *Sync: only new or changed files* — identical files are skipped as *Up to date*,
      changed and new files are copied without conflict prompts, extras stay. Tick *Delete extras at
      destination (mirror)* and run again: extra files/folders at the destination are deleted and
      reported in the summary; a destination that contains the source is refused.

**Built-in Chromium browser**
- [ ] Links and Shortcuts: clicking a URL card still opens the machine's default browser. Use the card's globe button (and the right-click menu entries) to open it in a new SessionCTRL browser tab instead; the tab appears in the tab strip, the address bar shows the URL, and the page renders.
- [ ] Browser toolbar: Back/Forward enable and work after navigating links; Reload refreshes; Home shows the *New tab* placeholder; New browser tab opens a blank tab with the address bar focused; typing an address and pressing Enter (or the Go button) navigates; typing words searches DuckDuckGo; `file:///…`, `mailto:…` and `javascript:` addresses are refused with a notice. *Open in default browser* opens the current page externally.
- [ ] Saved logins: on a login page whose origin exactly matches a Vault Password credential's URL, the key button shows *Fill login (1)* (accented); with no matching URL/site it is disabled (*Saved logins*). Pick the credential: user name and password fields fill, status explains nothing was submitted, the page does not navigate/POST by itself, and clicking Sign in submits it normally. Switch to another host/port (for example `localhost` vs `127.0.0.1`) and confirm only that origin's credential is offered; on a page with no form *Fill login* reports no login fields.
- [ ] Safety: a `window.open`/`target=_blank` link opened by a click appears as a new browser tab; an automatic pop-up on page load is blocked with a status notice; clicking a `mailto:` link is blocked with a notice; a download link is cancelled with a notice and no file is written; a geolocation/camera request is denied and the page receives denial; a page calling `window.close()` does not close its tab or SessionCTRL. No `window.chrome.webview` bridge is available to page scripts (WebMessage/host objects disabled).
- [ ] Workspace and lifecycle: with *Restore previous tabs* on, browser tabs reopen at their saved URL after restart (a blank new tab reopens blank); closing a browser tab disposes its surface and does not affect other tabs or app processes; the browser profile lives under `webview-browser` beside the WebView2 cache.
- [ ] Regression check for existing tools: Archive manager still creates/opens/extracts archives and pauses/resumes/cancels archive operations, Links and Shortcuts export/import still round-trips cards, and the SSH terminal still renders and accepts input alongside open browser tabs.

**Application logs and Services errors**
- [ ] Open **Application logs** from the Start page card, *New › Application logs*, the command palette
      (`open.logs`), *Settings › Advanced › View application logs*, or the Activity panel's *Open log
      viewer*: the tab lists today's `sessionctrl-YYYYMMDD.log` (and earlier day files in **Log file**),
      shows timestamped lines with level/category/message, and receives new lines live while today's log
      is selected. Type in the filter box and switch **Level** (Errors only, Warnings and errors, Info and
      above, Debug and above): only matching lines remain. **Copy visible** copies the filtered lines,
      **Save as…** writes them to a file, **Open log folder** opens Explorer, and **Follow new lines**
      scrolls to the newest entry.
- [ ] Start the TFTP server (*TFTP server & client* tab → **Start server**), switch to the Start page:
      the **Active sessions** card shows a **TFTP server** row with the green running dot, status
      *Running*, the bind address/UDP port and folder in the subtitle, **Go to** (opens the TFTP tab)
      and **Stop server** (no Detach button). Click **Stop server** on that row: the row disappears and
      the TFTP server stops; starting it again brings the row back.
- [ ] Application logs — sanitized export: in **Application logs** click **Export sanitized…**. The
      dialog lists the log files with the current file ticked; keep the defaults (or pick specific
      files, or tick *Only export the currently visible (filtered) lines*) and click **Export…**, then
      choose a path. Open the saved file: IP addresses, host names, user names/domains, session names,
      paths/URLs and MAC addresses are replaced by numbered placeholders like `[IP-1]`/`[HOST-1]` with
      the same value reusing the same number, product versions remain readable, no mapping/original
      value is present, and the notification/audit log reports how many values were hidden. Test extra
      words and turning one category off: those values are kept/removed accordingly, and cancelling or
      selecting no files changes nothing.
- [ ] On a saved remote PC with *Auto: WinRM, fall back to SMB agent*, make WinRM fail (for example
      WinRM not enabled or the target/credential cannot connect): the Services error banner shows a
      readable WinRM/connection explanation (never just `#< CLIXML`), includes the saved-password hint
      and, when a saved administrator password is available, the error from the SMB fallback if that also
      fails; with only WinRM failing, services load through the SMB agent. Click **View application logs**
      in the banner: the Application logs tab opens with the matching `services: Could not load services…`
      warning (or success entries), so the full detail can be copied or saved.

**AD-UserStatus (Active Directory account inspector)**
- [ ] Open AD-UserStatus from its title-bar icon, the Start page card, *New > AD-UserStatus* or the command palette; the header shows the directory connection, a green connection pill with the DC count and the language button.
- [ ] Account lookup: search part of a name / `DOMAIN\user` / UPN with live suggestions, then press Enter or *Look up*. The account card shows enabled/locked/password chips; Account, Lockout and Password cards populate; expand Signed-in sessions, Lockout sources and Domain controllers tabs. *Find sessions* fills the grid or explains why not; *Sign off* asks first. Unlock/Enable/Reset password appear only when relevant; Reset password opens the themed dialog with a generated complex password, Copy clears after 30 s, and applying asks before changing anything.
- [ ] Users with issues: choose issue types/options and click *Scan for issues*; progress/status and warnings show, tiles update counts and filter the grid, text search and sort work, row actions ask before acting, *Open*/double-click jumps to Account lookup, *Export CSV* writes a UTF-8 file.
- [ ] Audit log and settings: after an action the audit tab lists it with time, success pill, translated action, target and operator; *Open folder* shows `ad-userstatus\audit.log` under the app data folder. Change settings and *Save and reconnect*: a notification confirms and the connection pill re-checks.
- [ ] Language: click **עברית** in the header — the whole AD-UserStatus tab flips to right-to-left Hebrew (tabs, cards, dates, buttons, issues grid, settings) with no restart; click **English** to switch back. The choice survives closing/reopening the tab/app. The self-test page and demo mode are absent.

**Services SMB agent and password vault**
- [ ] Services transport: open Services and choose a saved remote PC with a saved administrator Password credential and no WinRM (only TCP 445 open). Pick *SMB agent only*: the service list loads and the badge shows *REMOTE PC · name (host) via SMB agent*. Start/stop/restart a safe test service: the action succeeds and is audited; the permanent `SessionCTRLRemoteAgent` service and `C:\ProgramData\SessionCTRL\Agent\SessionCTRL.Agent.exe` remain installed and running afterwards. Choose *WinRM only* or *Auto* on a host with WinRM enabled: the badge shows *via WinRM*. With Auto on a host where WinRM is closed but the saved password works, it falls back to the SMB agent automatically. Without a saved password, SMB agent only explains that a saved administrator password is required.
- [ ] Password vault basics: open Vault ▸ Credential vault, create a password credential with folder, tags, URL, favorite and generated password (length/symbols, Show/Hide, strength line) and Save. The row appears with its folder/tags/health; selecting it shows details in the preview pane; Reveal/Hide masks and unmasks; Copy password copies it and the status line/toast says the clipboard clears in 30 s; Copy user name and Copy URL work.
- [ ] Vault search/filter/sort/bulk: search for part of a name, user, URL, tag or note; filter by Folder, Tag and health pills; sort by Recently used / Weakest first / Folder. Select two credentials with Ctrl-click: the bulk bar appears and Move to folder…, Add tags…, Favorite/Unfavorite and Delete selected (with confirmation) work.
- [ ] Password health: create weak (`abc`), duplicated (same password on two entries) and no-password entries: the score and counts update, Weak/Reused/Missing pills filter the list to the matching entries; an entry with a changed date older than 180 days shows Old.
- [ ] Generator and import/export: click Generator — copy the generated password/passphrase (passphrase mode: words/separator/number) or use it in a new credential. Export to encrypted JSON with a passphrase, then delete the credentials and import the file back (wrong passphrase fails cleanly, right passphrase restores them); CSV export asks for a plaintext warning; import a CSV or KeePass file and confirm duplicates are skipped and metadata (folder, URL, tags, favorite) arrives.

**Security, notifications and appearance**
- [ ] Network tools: open from the title-bar globe icon, Start page **Network tools** card or *New ›
      Network tools*. Enter `127.0.0.1`: *Ping* shows 4 replies and a 0% loss summary, *Traceroute*
      reaches the destination on hop 1, *Check port* against a listening port reports OPEN and against a
      closed port reports CLOSED, *Look up* shows `localhost` and loopback addresses, and entering a MAC
      (or picking a saved PC) with *Send magic packet* reports the broadcast targets sent.
- [ ] KeePass import: open Vault › Credential profiles › *Import from KeePass…*, choose a `.kdbx` file
      (password and optional key file): entries appear as credential profiles with passwords that can
      be copied; existing name+user pairs are skipped; ticking *Also create sessions…* creates SSH/SFTP/
      RDP sessions for entries with `ssh://`, `sftp://` or `rdp://` links; a wrong password shows an
      error and imports nothing.
- [ ] KeePass sync: in Vault > Credential vault create or edit a password credential (folder, tags, URL, favorite, saved password) and click *Sync KeePass…*. Choose a new `.kdbx` path (tick *Create a new KeePass database if missing* or use **New database…**), enter a master password and press *Sync*: the file is created and the status/notification reports added credentials and folder groups. Open the `.kdbx` in KeePass/KeePassXC: title, user name, password, URL, notes, nested group, tags and the favorite custom field match. Change the credential's password/URL/folder and sync again: the linked entry updates in place and `<name>.kdbx.sessionctrl.bak` holds the previous database. A credential without a saved password updates metadata but keeps the KeePass password. With an existing KeePass entry (same title+user or `SessionCTRL.Id`) syncing matches it instead of adding a duplicate; with *Also import new KeePass entries* enabled a new KeePass entry is imported back, linked by UUID and skipped on the next sync. A wrong master password or missing key file shows an error and leaves the database unchanged.
- [ ] Password generator and clipboard: open New credential, set length 24, click *Generate* — the
      password box is filled with a mixed-character password and the strength line shows Very strong;
      *Copy* puts it on the clipboard, the toast says it clears in 30 seconds, and after 30 seconds the
      clipboard is empty (if still holding that password). *Copy password (clears after 30 s)* in the
      credential list does the same for a saved password.
- [ ] Background notifications: connect an SSH session, switch to another tab, break the connection
      (or stop the server): a toast reports the drop/reconnect with *Show*; with *Notification sounds*
      on a beep plays; turning the setting off keeps the toasts but silences the sound. A transfer that
      takes 15 s or more produces a *Long upload/download finished* toast with *Show transfers*.
- [ ] Per-task ping routing: open Ping monitor and click **Proxy PC** in the header. Choose *Proxy
      computer*, enter a proxy (for example a Windows PC running PowerShell Remoting), leave the user
      name and password empty for the current Windows user or enter a local administrator and password
      for the SMB agent, and press *Apply*. The header button shows *Proxy PC: <proxy>* and the summary
      shows proxy/direct counts. Add a target the proxy can reach — new tasks default to Proxy while a
      proxy PC is configured and their card shows **Proxy · via <proxy>** with live reply time, loss,
      history and drop/recovery alerts as usual. Add or switch another target to **Direct · this PC**:
      both tasks run concurrently, each card clearly shows its own route badge, and the direct task
      keeps replying while the proxied task uses the proxy. Click a card's route badge to switch that
      task only; restart SessionCTRL and confirm each task returns with its saved route. With an
      unreachable proxy or wrong credentials the card shows the error in red (and the header banner
      explains the failure) while direct tasks stay online. Remove the proxy PC and confirm Proxy tasks
      report the missing proxy while Direct tasks keep running.
- [ ] Device icons (Cisco, Windows and Linux): open a session's editor (right-click > Edit session), find **Device type
      (Sessions panel icon)** and pick *Cisco router* then save. The Sessions library shows the Cisco
      bridge icon on that session's row in the Workspace tree, its Favorite/Recent rows and the Start page
      Recent/Favorites cards; the row tooltip reads *Cisco router (set in the session editor)*. Change it
      to *Cisco switch*: the tooltip updates; pick *Windows machine*: the tooltip reads *Windows machine
      (set in the session editor)* and a blue four-pane Windows logo replaces the bridge; pick *Linux
      machine*: an amber Linux (Tux) icon appears with its own tooltip; pick *No device icon*: the icon
      disappears. With *Auto-detect (SSH banner / RDP)*, connecting (or testing the connection) to a
      Cisco device advertising `SSH-2.0-Cisco-1.25`, a Windows OpenSSH server advertising
      `OpenSSH_for_Windows` / `Win32-OpenSSH`, or a Linux server (Ubuntu/Debian comment or a generic
      OpenSSH banner) caches the detection, the editor shows the detected-device note and the matching
      icon appears; a plain SSH server with no recognised banner leaves the row icon-free, and a manual
      Windows/Linux choice keeps its icon even when the cached detection differs. An RDP session left on
      *Auto-detect* shows the Windows icon automatically; choosing *No device icon* hides it.
      Check that all hosts in the Workspace tree line up at the same left edge regardless of which row
      is selected.
- [ ] Accent presets: open Settings › Appearance — the Accent color row shows six swatches for the
      current color scheme plus *Use scheme accent*. Clicking one changes the accent immediately, shows
      the selection ring/check and saves it; switching to another color scheme refreshes the swatches to
      that scheme's curated set.
- [ ] Scheme-aware sidebar and workspace: on the Start page, switch Settings > Appearance > Color scheme
      between Standard, Sunrise, Rosewater, Glacier, Seafoam, Buttercream, Orchid, Cloud, Terracotta, a
      dark scheme and a mixed scheme. The session library sidebar, title bar brand tile, workspace
      background, quick-action/tool tiles and Start page hero banner tint immediately to the chosen
      scheme; the Accent color swatches refresh to that scheme's curated six. Text stays readable in
      every light scheme, and the separate light sidebar / dark workspace mix keeps the sidebar and
      workspace on their own colors. Also switch to **Monochrome (black & white, dark)** - the whole
      window is black/white/grey with grayscale status and protocol colors - and **Frost (white, grey &
      light blue)** - white/grey surfaces with light-blue tinted sidebar, title bar, buttons and accents. Finally switch to **Pure White** - a pure white
      workspace and cards with light grey borders/sidebar and an ink-black accent (with six neutral swatches).

**UI and accessibility**
- [ ] Light, dark, follow-Windows and Windows high-contrast themes all stay readable; a custom
      accent color applies.
- [ ] Every *Color scheme* (including the mixed sidebar/workspace ones) stays readable in both
      window themes. The light presets Arctic, Sandstone, Mint, Pearl, Blossom, Lavender, Ocean, Sage,
      Sunrise, Rosewater, Glacier, Seafoam, Buttercream, Orchid, Cloud and Terracotta each apply their
      own workspace/sidebar/hero tint and matching accent.
- [ ] Terminal *Color scheme* offers Paper and Breeze as extra light palettes besides SessionCTRL Day.
- [ ] The SessionCTRL swirl brand mark appears in the title bar, start-page hero banner, empty-state
      welcome card, lock screen, full-screen bar, window/taskbar icon and installer artwork; the app opens
      with the new Mist/Midnight palette (legacy colour schemes are migrated once to Standard) and the
      SessionCTRL blue accent.
- [ ] Loading screen: launching SessionCTRL shows the animated GIF brand splash (swirl logo, wordmark and
      moving ribbons) with the version badge and loading shimmer, then fades into the main window.
- [ ] Start page: the branded hero banner matches the light/dark theme, GET STARTED cards wrap four per
      row, TOOLS & WORKSPACE cards have icon tiles, and recent/favorites cards and shortcut pills are
      readable in both themes.
- [ ] 100%, 150% and 200% scaling, and moving between monitors with different DPI, stay sharp.
- [ ] Everything is reachable by keyboard (Tab order, focus rings, context-menu key); Narrator reads
      buttons, fields and list rows by name.
- [ ] *Reduce motion* turns off animations.

**Security**
- [ ] PowerShell console: open the section and confirm the console background is the soft light-blue
      "mist" colour (not black and not white). Type `Get-Ch` and press Tab: PSReadLine shows its completion
      menu (or completes directly when one match), with coloured input; run `$x = 41` then `$x + 1`
      (output `42`) across commands, try Up/Down history, Ctrl+C to cancel a line, a quick command (for
      example *Listening ports*), Folder, Restart, Copy and Save. Each new session has its own state.
- [ ] PowerShell ISE editor: type `Get-Chi` in the script editor and confirm the completion popup appears;
      Up/Down selects, Tab/Enter inserts `Get-ChildItem`; Ctrl+Space lists suggestions; Tab triggers
      completion for the current word. Write a two-line script (`$n = 7` / `$n * 6`), press F5 and confirm
      `42` appears in the console and `$n` is still `7`; select a line and press F8. Confirm the syntax is
      coloured (keywords, cmdlets, strings, variables, comments). Save it as a script, restart the app and
      run/edit/delete it from Saved scripts.
- [ ] Embedded elevated PowerShell: click the shield button in the Sessions header, approve the UAC prompt
      and confirm an "Admin PowerShell" session appears in the session list with the Elevated badge and its
      console runs inside the same tab — no external PowerShell window opens. Run `whoami /groups | findstr
      /i "S-1-16-12288"` (High Mandatory Level) or `([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)`
      and confirm `True`. Cancel UAC once and confirm the session shows "Elevation cancelled" with no
      external window. Close the elevated session and check Task Manager: its helper process exits.
- [ ] Links and Shortcuts: open the section and drag a link from Chrome/Edge's address bar (or a `.url` shortcut from the desktop) onto the page. Confirm the drop overlay appears, the card is added once as a **Link (URL)** (not a file or command), and the title/favicon/screenshot fill in; drag a second time and confirm *Already in Links and Shortcuts*. Edit a link and enter a **Category** (for example Work); confirm the badge appears on the card, the category appears in the Filter by category picker, selecting it shows only that category, and new links dropped while filtered are filed into it. Add a file, a folder and a PowerShell command via *New shortcut* (or Explorer drag); open each card; refresh a URL preview; pin/unpin; edit, search, filter and delete. Restart the app and confirm cards, categories and screenshots persist.
- [ ] Font size: open Settings > Appearance and change **Font size** from Normal (100%) to Largest (130%), then Smaller (90%): confirm titles, labels, sidebar, cards, lists, dialogs and editors scale immediately without clipping, overlapping or horizontal scrolling, and the quick Favorites/Recent lists still show their rows. Restart and confirm the chosen size is remembered; switch back to Normal.

- [ ] Search `sessionctrl.db`, the logs and a secret-free export for a test password: it isn't found.
- [ ] *Lock now* hides everything; unlocking needs Windows Hello.
- [ ] Settings backup and restore and the diagnostics export contain no secrets.
- [ ] Enable *Settings → General → Stay signed in while a session is connected*, connect a session,
      and wait past the idle limit: the PC stays signed in and the status bar shows *Staying signed
      in*. Disconnect the last session (or turn the setting off): the indicator disappears and normal
      lock/sign-out behaviour returns. With the setting off nothing is injected and no indicator shows.

## 10. Repository layout

```
src/SessionCTRL.Core            domain logic (no UI, no I/O)
src/SessionCTRL.Infrastructure  storage, vault, SSH/SFTP/SCP, transfers, TFTP server, SMB copy, services
src/SessionCTRL.App             WPF application, views, themes, terminal and RDP hosts, detached/full screen windows
tests/SessionCTRL.Tests         xUnit tests (unit + live OpenSSH and loopback TFTP tests)
installer/                    WiX v5 MSI project (banner, dialog and license artwork)
branding/                     SessionCTRL brand artwork source (swirl app icon)
build.ps1                     test + publish + package (+ optional signing)
tools/                        helper scripts (branding artwork, release and verification helpers)
tools/editor/                 editor page source + esbuild script; `npm install && npm run build` regenerates Assets/editor/editor.bundle.js
docs/screenshots/             screenshots used on this page
THIRD-PARTY-NOTICES.md        licenses of bundled components
```
