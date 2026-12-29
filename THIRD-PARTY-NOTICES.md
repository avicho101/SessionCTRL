# Third-party notices

SessionCTRL ships the components below. Each remains under its own license. Test-only packages
(xUnit, the .NET test SDK) are not redistributed and are not listed.

| Component | Version | License | Used for |
|---|---|---|---|
| .NET runtime and Windows Desktop runtime | 8.0 | MIT | Application runtime (bundled in self-contained builds) |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM source generators |
| Microsoft.Extensions.DependencyInjection (+ Abstractions, Logging.Abstractions) | 8.0.x | MIT | Service composition |
| Microsoft.Data.Sqlite / Microsoft.Data.Sqlite.Core | 8.0.34 | MIT | SQLite data access |
| SQLitePCLRaw (core, bundle_e_sqlite3, lib.e_sqlite3, provider.e_sqlite3) | 2.1.13 | Apache-2.0 | Native SQLite binding |
| SQLite (inside e_sqlite3) | 3.x | Public domain | Embedded database engine |
| System.Security.Cryptography.ProtectedData | 8.0.0 | MIT | Windows DPAPI |
| System.Diagnostics.EventLog | 8.0.1 | MIT | Reading Security event log for AD-UserStatus lockout/disable sources |
| System.DirectoryServices | 8.0.0 | MIT | LDAP / Active Directory queries for AD-UserStatus |
| System.DirectoryServices.AccountManagement | 8.0.1 | MIT | Active Directory support package for AD-UserStatus |
| System.Memory | 4.5.3 | MIT | Dependency of SSH.NET |
| SSH.NET (Renci.SshNet) | 2026.0.1 | MIT | SSH, SFTP and SCP protocols |
| BouncyCastle.Cryptography | 2.7.0 | MIT | Cryptography used by SSH.NET and DgNet.Keepass |
| DgNet.Keepass | 0.2.0 | MIT | Reading and updating KeePass (.kdbx) databases for the Vault import and sync |
| Microsoft.Web.WebView2 SDK | 1.0.4402.50 | BSD-3-Clause style (below) | Hosting the terminal page, the in-app text editor page and the built-in Chromium browser tabs |
| xterm.js, @xterm/addon-fit, addon-search, addon-unicode11, addon-web-links | 6.0.0 / 0.x | MIT | Terminal emulator |
| CodeMirror 6 (`codemirror`, `@codemirror/state`, `view`, `language`, `commands`, `search`, `autocomplete`, `lint`, `legacy-modes`, `streamparser`, and the bundled `lang-*` packages) | 6.x (resolved versions in `tools/editor/package-lock.json`) | MIT | In-app text/code editor: editing surface, history, multi-cursor, folding, find & replace, per-line bidi/RTL layout and syntax highlighting; bundled offline in `Assets/editor/editor.bundle.js` |
| Lezer parsers and highlight tags (`@lezer/highlight`, `common`, `lr`, `cpp`, `css`, `go`, `html`, `java`, `javascript`, `json`, `markdown`, `php`, `python`, `rust`, `xml`, `yaml`, `@marijn/find-cluster-break`) | 1.x | MIT | Language grammars and highlight tags used by the in-app editor (bundled offline) |
| style-mod, crelt, w3c-keyname | 4.1.5 / 1.0.7 / 2.2.8 | MIT | Small runtime helpers bundled into the in-app editor page |
| esbuild (build-time only) | 0.25.12 | MIT | Bundles the editor page script and its CodeMirror dependencies during development; not redistributed |
| SharpZipLib (ICSharpCode.SharpZipLib) | 1.4.2 | MIT | Archive Manager: creating WinZip AES-256 encrypted ZIP archives and reading encrypted ZIPs |
| SharpCompress | 0.50.12 | MIT | Archive Manager: reading and writing ZIP, 7z, RAR, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, BZ2, XZ, ZST and LZIP archives |

Components that SessionCTRL uses but does **not** redistribute: the Microsoft Remote Desktop ActiveX
control (`mstscax.dll`, part of Windows), the Microsoft Edge WebView2 Runtime (installed with Windows
or by the Evergreen bootstrapper), Windows Credential Manager and DPAPI, and Windows Hello.

## MIT License (applies to every component marked MIT above)

Copyright (c) .NET Foundation and Contributors (.NET runtime, Microsoft.Extensions.*, Microsoft.Data.Sqlite, System.*)  
Copyright (c) .NET Foundation and Contributors (CommunityToolkit.Mvvm)  
Copyright (c) Renci, Oleg Kapeljushnik, Gert Driesen and contributors (SSH.NET)  
Copyright (c) 2000-2024 The Legion of the Bouncy Castle Inc. (BouncyCastle.Cryptography)  
Copyright (c) 2026 pidamg (DgNet.Keepass)  
Copyright (c) Adam Hathcock and SharpCompress contributors (SharpCompress)  
Copyright (c) 2000-2026 SharpZipLib contributors (SharpZipLib)
Copyright (C) 2018-2025 by Marijn Haverbeke &lt;marijn@haverbeke.berlin&gt; and others (CodeMirror, Lezer, style-mod, crelt, w3c-keyname)
Copyright (c) 2020 Evan Wallace (esbuild, build-time only)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES
OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## xterm.js

```
Copyright (c) 2017-2019, The xterm.js authors (https://github.com/xtermjs/xterm.js)
Copyright (c) 2014-2016, SourceLair Private Company (https://www.sourcelair.com)
Copyright (c) 2012-2013, Christopher Jeffrey (https://github.com/chjj/)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## Microsoft.Web.WebView2 SDK

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## SQLitePCLRaw — Apache License 2.0

Copyright 2014-2024 SourceGear, LLC. Licensed under the Apache License, Version 2.0 (the "License");
you may not use these files except in compliance with the License. You may obtain a copy of the
License at https://www.apache.org/licenses/LICENSE-2.0. Unless required by applicable law or agreed
to in writing, software distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the License for the specific
language governing permissions and limitations under the License.

## SQLite

The SQLite source code is in the public domain (https://www.sqlite.org/copyright.html).
