using SessionCTRL.Core;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Vault;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Services;

public sealed class ImportReport
{
    public int Folders { get; set; }
    public int Sessions { get; set; }
    public int Credentials { get; set; }
    public int Keys { get; set; }
    public int Snippets { get; set; }
    public int KnownHosts { get; set; }
    /// <summary>Links and shortcuts added from a Links and Shortcuts export.</summary>
    public int Shortcuts { get; set; }
    /// <summary>Links and shortcuts in the file that already existed on this PC (same kind and target).</summary>
    public int ShortcutsSkipped { get; set; }
    public List<string> Warnings { get; } = new();

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Sessions > 0) parts.Add($"{Sessions} session{(Sessions == 1 ? "" : "s")}");
            if (Folders > 0) parts.Add($"{Folders} folder{(Folders == 1 ? "" : "s")}");
            if (Credentials > 0) parts.Add($"{Credentials} credential{(Credentials == 1 ? "" : "s")}");
            if (Keys > 0) parts.Add($"{Keys} key{(Keys == 1 ? "" : "s")}");
            if (Snippets > 0) parts.Add($"{Snippets} snippet{(Snippets == 1 ? "" : "s")}");
            if (KnownHosts > 0) parts.Add($"{KnownHosts} known host{(KnownHosts == 1 ? "" : "s")}");
            if (Shortcuts > 0) parts.Add($"{Shortcuts} link{(Shortcuts == 1 ? "" : "s")} / shortcut{(Shortcuts == 1 ? "" : "s")}");
            return parts.Count == 0 ? "Nothing was imported." : "Imported " + string.Join(", ", parts) + ".";
        }
    }

    /// <summary>Human summary for a Links and Shortcuts import, including skipped duplicates and invalid entries.</summary>
    public string ShortcutSummary
    {
        get
        {
            var parts = new List<string>();
            if (Shortcuts > 0) parts.Add($"{Shortcuts} link{(Shortcuts == 1 ? "" : "s")} and shortcut{(Shortcuts == 1 ? "" : "s")} imported");
            if (ShortcutsSkipped > 0) parts.Add($"{ShortcutsSkipped} already existed");
            if (Warnings.Count > 0) parts.Add($"{Warnings.Count} skipped as invalid");
            return parts.Count == 0 ? "Nothing was imported — the file contains no links or shortcuts." : string.Join(", ", parts) + ".";
        }
    }
}

public sealed record ExportOptions(IReadOnlyCollection<Guid>? FolderIds, IReadOnlyCollection<Guid>? SessionIds, bool IncludeSecrets, string? Passphrase, bool IncludeSnippetsAndKnownHosts = true);

/// <summary>Import/export of the native JSON format, .rdp files and OpenSSH config. Imported data is treated as untrusted.</summary>
public sealed class ImportExportService
{
    private readonly DataStore _store;
    private readonly SecretVault _vault;
    private readonly CredentialService _credentials;
    private readonly SettingsService _settings;
    private readonly AuditService _audit;

    public ImportExportService(DataStore store, SecretVault vault, CredentialService credentials, SettingsService settings, AuditService audit)
    {
        _store = store;
        _vault = vault;
        _credentials = credentials;
        _settings = settings;
        _audit = audit;
    }

    // ================================================================= native export

    public string Export(ExportOptions options)
    {
        if (options.IncludeSecrets && (options.Passphrase == null || options.Passphrase.Length < NativeFormat.MinPassphraseLength))
            throw new ArgumentException($"Exports that include secrets must be encrypted with a passphrase of at least {NativeFormat.MinPassphraseLength} characters.");

        var allFolders = _store.Folders;
        var everything = options.FolderIds == null && options.SessionIds == null;
        HashSet<Guid> folderIds;
        List<Session> sessions;
        if (everything)
        {
            folderIds = allFolders.Select(f => f.Id).ToHashSet();
            sessions = _store.Sessions.Concat(_store.Templates).ToList();
        }
        else
        {
            folderIds = new HashSet<Guid>();
            foreach (var f in options.FolderIds ?? Array.Empty<Guid>()) foreach (var d in _store.GetDescendantFolderIds(f)) folderIds.Add(d);
            sessions = _store.Sessions.Where(s => (s.FolderId is { } fid && folderIds.Contains(fid)) || (options.SessionIds?.Contains(s.Id) ?? false)).ToList();
            // Include ancestor folders so the structure (and inherited defaults) survives.
            foreach (var s in sessions.ToList())
                foreach (var f in _settings.Resolver.GetFolderChain(s.FolderId)) folderIds.Add(f.Id);
            foreach (var f in folderIds.ToList())
                foreach (var a in _settings.Resolver.GetFolderChain(f)) folderIds.Add(a.Id);
            // Jump hosts travel with the sessions that use them.
            foreach (var jump in sessions.Select(s => s.Settings.JumpHostSessionId).Where(j => j != null).Distinct().ToList())
                if (sessions.All(s => s.Id != jump) && _store.GetSession(jump!.Value) is { } js) sessions.Add(js);
        }
        var folders = allFolders.Where(f => folderIds.Contains(f.Id)).Select(f => f.Clone()).ToList();
        foreach (var f in folders.Where(f => f.ParentId is { } p && !folderIds.Contains(p))) f.ParentId = null;

        var credIds = new HashSet<Guid>();
        void AddCred(Guid? id) { if (id is { } g && g != Guid.Empty) credIds.Add(g); }
        foreach (var s in sessions) { AddCred(s.Settings.CredentialId); AddCred(s.Settings.RdpCredentialId); AddCred(s.Settings.GatewayCredentialId); AddCred(s.Settings.ProxyCredentialId); }
        foreach (var f in folders) { AddCred(f.Defaults.CredentialId); AddCred(f.Defaults.RdpCredentialId); AddCred(f.Defaults.GatewayCredentialId); AddCred(f.Defaults.ProxyCredentialId); }
        var credentials = (everything ? _store.Credentials : _store.Credentials.Where(c => credIds.Contains(c.Id))).Select(c => c.Clone()).ToList();
        var keyIds = credentials.Select(c => c.KeyId).Where(k => k != null).Select(k => k!.Value).ToHashSet();
        var keys = (everything ? _store.Keys : _store.Keys.Where(k => keyIds.Contains(k.Id))).Select(k => k.Clone()).ToList();

        var doc = new ExportDocument
        {
            Application = "SessionCTRL " + typeof(ImportExportService).Assembly.GetName().Version,
            Folders = folders,
            Sessions = sessions,
            Credentials = credentials,
            Keys = keys,
            Snippets = everything && options.IncludeSnippetsAndKnownHosts ? _store.Snippets.ToList() : new(),
            KnownHosts = everything && options.IncludeSnippetsAndKnownHosts ? _store.KnownHosts.ToList() : new(),
        };

        if (options.IncludeSecrets)
        {
            doc.Secrets = new Dictionary<Guid, string>();
            void AddSecret(Guid? id)
            {
                if (id is not { } g) return;
                var bytes = _vault.Retrieve(g);
                if (bytes == null) return;
                doc.Secrets[g] = Convert.ToBase64String(bytes);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
            }
            foreach (var c in credentials) AddSecret(c.PasswordSecretId);
            foreach (var k in keys) { AddSecret(k.PrivateKeySecretId); AddSecret(k.PassphraseSecretId); }
        }
        else
        {
            // Secret-free export: no secret material and no secret references.
            foreach (var c in credentials) c.PasswordSecretId = null;
            foreach (var k in keys) { k.PrivateKeySecretId = Guid.Empty; k.PassphraseSecretId = null; }
        }

        var text = NativeFormat.Serialize(doc, options.Passphrase);
        _audit.Record(AuditKind.Export, $"Exported {sessions.Count} sessions, {folders.Count} folders{(options.IncludeSecrets ? " including encrypted secrets" : " without secrets")}{(string.IsNullOrEmpty(options.Passphrase) ? "" : " (encrypted)")}");
        return text;
    }

    // ================================================================= links and shortcuts export / import

    /// <summary>
    /// Serializes the whole Links and Shortcuts deck (links, files, folders, commands - with categories, favorites,
    /// descriptions and card images) into the portable <c>sessionctrl-shortcuts</c> JSON format. No secrets are involved.
    /// </summary>
    public string ExportShortcuts()
    {
        var shortcuts = _store.Shortcuts;
        var doc = ShortcutExportFormat.FromShortcuts(shortcuts, "SessionCTRL " + typeof(ImportExportService).Assembly.GetName().Version);
        _audit.Record(AuditKind.Export, $"Exported {shortcuts.Count} links and shortcuts");
        return ShortcutExportFormat.Serialize(doc);
    }

    /// <summary>
    /// Merges a Links and Shortcuts export into this installation: every valid card is added with a new id, cards whose
    /// kind and target already exist (or repeat inside the file) are skipped, and invalid entries are reported as warnings.
    /// </summary>
    public ImportReport ImportShortcuts(ShortcutExportDocument doc)
    {
        var report = new ImportReport();
        var target = doc ?? throw new ArgumentNullException(nameof(doc));
        var existingKeys = new HashSet<string>(_store.Shortcuts.Select(s => ShortcutExportFormat.DuplicateKey(s.Kind, s.Target)), StringComparer.Ordinal);
        var nextOrder = _store.Shortcuts.Count == 0 ? 0 : _store.Shortcuts.Max(s => s.SortOrder) + 1;
        var added = new List<Shortcut>();
        foreach (var item in target.Shortcuts ?? new List<ShortcutExportItem>())
        {
            var shortcut = ShortcutExportFormat.ToShortcut(item, out var error);
            if (shortcut == null)
            {
                if (!string.IsNullOrEmpty(error)) report.Warnings.Add(error);
                continue;
            }
            if (!existingKeys.Add(ShortcutExportFormat.DuplicateKey(shortcut.Kind, shortcut.Target)))
            {
                report.ShortcutsSkipped++;
                continue;
            }
            shortcut.SortOrder = nextOrder++;
            added.Add(shortcut);
        }
        foreach (var s in added) _store.SaveShortcut(s);
        report.Shortcuts = added.Count;
        if (added.Count > 0 || report.Warnings.Count > 0)
            _audit.Record(AuditKind.Import, $"Imported {added.Count} links and shortcuts ({report.ShortcutsSkipped} already existed, {report.Warnings.Count} skipped)");
        return report;
    }

    // ================================================================= native import

    public ImportReport Import(ExportDocument doc, Guid? targetFolderId)
    {
        var report = new ImportReport();
        var folderMap = new Dictionary<Guid, Guid>();
        var sessionMap = new Dictionary<Guid, Guid>();
        var credMap = new Dictionary<Guid, Guid>();
        var keyMap = new Dictionary<Guid, Guid>();
        if (targetFolderId is { } t && _store.GetFolder(t) == null) targetFolderId = null;

        foreach (var f in doc.Folders) folderMap[f.Id] = Guid.NewGuid();
        foreach (var s in doc.Sessions) sessionMap[s.Id] = Guid.NewGuid();

        // Keys
        foreach (var k in doc.Keys)
        {
            if (doc.Secrets == null || !doc.Secrets.TryGetValue(k.PrivateKeySecretId, out var privB64))
            {
                report.Warnings.Add($"Key “{k.Name}” was exported without its private key and was skipped. Import the key file in the key manager.");
                continue;
            }
            try
            {
                var priv = Convert.FromBase64String(privB64);
                string? pass = k.PassphraseSecretId is { } pp && doc.Secrets.TryGetValue(pp, out var ppB64) ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ppB64)) : null;
                var imported = _credentials.ImportKey(Truncate(string.IsNullOrWhiteSpace(k.Name) ? "Imported key" : k.Name, 200)!, priv, pass, k.Certificate);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(priv);
                keyMap[k.Id] = imported.Id;
                report.Keys++;
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or KeyPassphraseRequiredException)
            {
                report.Warnings.Add($"Key “{k.Name}” could not be imported: {ex.Message}");
            }
        }

        // Credentials
        foreach (var c in doc.Credentials)
        {
            if (!Enum.IsDefined(c.Kind)) { report.Warnings.Add($"Credential “{c.Name}” has an unknown type and was skipped."); continue; }
            var copy = new CredentialProfile
            {
                Name = Truncate(string.IsNullOrWhiteSpace(c.Name) ? "Imported credential" : c.Name, 200)!, Kind = c.Kind,
                Username = Truncate(c.Username, 256), Domain = Truncate(c.Domain, 256), Notes = Truncate(c.Notes, 4000),
                KeyId = c.KeyId is { } kid && keyMap.TryGetValue(kid, out var nk) ? nk : null,
            };
            string? password = null;
            if (c.PasswordSecretId is { } ps && doc.Secrets != null && doc.Secrets.TryGetValue(ps, out var pwB64))
                password = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(pwB64));
            if (c.Kind == CredentialKind.Password && password == null)
                report.Warnings.Add($"Credential “{copy.Name}” has no password in this file. You will be asked for it on connect.");
            if (c.Kind == CredentialKind.PrivateKey && copy.KeyId == null)
                report.Warnings.Add($"Credential “{copy.Name}” has no key. Choose one in the credential profile.");
            var saved = _credentials.Save(copy, password);
            credMap[c.Id] = saved.Id;
            report.Credentials++;
        }

        Guid? MapCred(Guid? id) => id is { } g && credMap.TryGetValue(g, out var n) ? n : null;
        SettingsBag MapBag(SettingsBag? bag)
        {
            var b = (bag ?? new SettingsBag()).Clone();
            b.CredentialId = MapCred(b.CredentialId);
            b.RdpCredentialId = MapCred(b.RdpCredentialId);
            b.GatewayCredentialId = MapCred(b.GatewayCredentialId);
            b.ProxyCredentialId = MapCred(b.ProxyCredentialId);
            b.JumpHostSessionId = b.JumpHostSessionId is { } j && sessionMap.TryGetValue(j, out var nj) ? nj : null;
            return b;
        }

        // Folders (parents before children)
        var pending = doc.Folders.ToList();
        var guard = 0;
        while (pending.Count > 0 && guard++ < 10_000)
        {
            var ready = pending.Where(f => f.ParentId == null || !folderMap.ContainsKey(f.ParentId.Value) || _store.GetFolder(folderMap[f.ParentId.Value]) != null).ToList();
            if (ready.Count == 0) ready = pending.ToList(); // cycles: attach to target
            foreach (var f in ready)
            {
                pending.Remove(f);
                var parent = f.ParentId is { } p && folderMap.TryGetValue(p, out var np) && _store.GetFolder(np) != null ? np : targetFolderId;
                _store.SaveFolder(new Folder
                {
                    Id = folderMap[f.Id], ParentId = parent, Name = Truncate(string.IsNullOrWhiteSpace(f.Name) ? "Imported" : f.Name, 200)!,
                    SortOrder = f.SortOrder, IsExpanded = f.IsExpanded, Defaults = MapBag(f.Defaults), Notes = Truncate(f.Notes, 4000),
                });
                report.Folders++;
            }
        }

        // Sessions
        var toSave = new List<Session>();
        foreach (var s in doc.Sessions)
        {
            if (!Enum.IsDefined(s.Protocol)) { report.Warnings.Add($"Session “{s.Name}” has an unknown protocol and was skipped."); continue; }
            var copy = new Session
            {
                Id = sessionMap[s.Id],
                FolderId = s.FolderId is { } fid && folderMap.TryGetValue(fid, out var nf) ? nf : targetFolderId,
                Name = Truncate(string.IsNullOrWhiteSpace(s.Name) ? (string.IsNullOrWhiteSpace(s.Host) ? "Imported session" : s.Host.Trim()) : s.Name, 200)!, Protocol = s.Protocol, Host = (s.Host ?? "").Trim(), Port = s.Port,
                Tags = (s.Tags ?? new()).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Truncate(t.Trim(), 40)!).Distinct().Take(50).ToList(),
                IsFavorite = s.IsFavorite, IsTemplate = s.IsTemplate, Notes = Truncate(s.Notes, 20000), ColorTag = Truncate(s.ColorTag, 20),
                SortOrder = s.SortOrder, Settings = MapBag(s.Settings),
                PortForwards = (s.PortForwards ?? new()).Take(100).Select(p => { var c = p.Clone(); c.Id = Guid.NewGuid(); return c; }).ToList(),
            };
            var issues = SessionValidator.Validate(copy).Where(i => i.Field is "Host" or "Name" or "Port").ToList();
            if (issues.Count > 0)
            {
                report.Warnings.Add($"Session “{s.Name}” skipped: {issues[0].Message}");
                continue;
            }
            toSave.Add(copy);
        }
        _store.SaveSessions(toSave);
        report.Sessions = toSave.Count;

        foreach (var sn in doc.Snippets)
        {
            if (string.IsNullOrWhiteSpace(sn.Name)) continue;
            _store.SaveSnippet(new Snippet { Name = Truncate(sn.Name, 200)!, Body = Truncate(sn.Body, 100_000) ?? "", Description = Truncate(sn.Description, 2000), AppendNewline = sn.AppendNewline, IsPinned = sn.IsPinned });
            report.Snippets++;
        }

        foreach (var kh in doc.KnownHosts)
        {
            if (HostValidator.Validate(kh.Host) != null || kh.Port is < 1 or > 65535 || string.IsNullOrEmpty(kh.KeyBase64)) continue;
            var fp = SshKeyTools.FingerprintFromBase64(kh.KeyBase64);
            if (fp.Length == 0) continue;
            var existing = _store.FindKnownHosts(kh.Host, kh.Port).FirstOrDefault(k => k.Algorithm == kh.Algorithm);
            if (existing != null)
            {
                if (existing.FingerprintSha256 != fp) report.Warnings.Add($"Known host {kh.Endpoint} has a different key in the file; the existing key was kept.");
                continue;
            }
            _store.SaveKnownHost(new KnownHost { Host = HostKeyService.NormalizeHost(kh.Host), Port = kh.Port, Algorithm = kh.Algorithm, FingerprintSha256 = fp, KeyBase64 = kh.KeyBase64, Comment = "Imported" });
            report.KnownHosts++;
        }

        _audit.Record(AuditKind.Import, report.Summary);
        return report;
    }

    // ================================================================= .rdp

    public ImportReport ImportRdpFiles(IEnumerable<string> paths, Guid? folderId)
    {
        var report = new ImportReport();
        var sessions = new List<Session>();
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (!info.Exists) continue;
            if (info.Length > RdpFile.MaxFileBytes) { report.Warnings.Add($"{info.Name}: file is too large."); continue; }
            var text = RdpFile.DecodeBytes(File.ReadAllBytes(path));
            var result = RdpFile.Parse(text, Path.GetFileNameWithoutExtension(path));
            foreach (var w in result.Warnings) report.Warnings.Add($"{info.Name}: {w}");
            if (HostValidator.Validate(result.Session.Host) != null) continue;
            result.Session.FolderId = folderId;
            sessions.Add(result.Session);
        }
        _store.SaveSessions(sessions);
        report.Sessions = sessions.Count;
        _audit.Record(AuditKind.Import, $"Imported {sessions.Count} .rdp file(s)");
        return report;
    }

    public string ExportRdp(Session session)
    {
        var resolved = _settings.Resolve(session);
        // .rdp files describe Remote Desktop sign-in, so the RDP credential profile (when selected) takes precedence.
        var cred = _store.GetCredential(resolved.EffectiveCredentialId(ConnectionProtocol.Rdp)) ?? _store.GetCredential(resolved.CredentialId);
        var user = string.IsNullOrEmpty(resolved.Username) ? cred?.Username : resolved.Username;
        if (string.IsNullOrEmpty(resolved.Domain) && cred?.Domain is { Length: > 0 } d) resolved.Domain = d;
        _audit.Record(AuditKind.Export, "Exported .rdp file (no password)", session);
        return RdpFile.Write(session, resolved, user);
    }

    // ================================================================= OpenSSH config

    public ImportReport ImportOpenSshConfig(string text, Guid? folderId, string? configDirectory)
    {
        var report = new ImportReport();
        var parsed = OpenSshConfig.Parse(text);
        report.Warnings.AddRange(parsed.Warnings);
        var byAlias = new Dictionary<string, Session>(StringComparer.OrdinalIgnoreCase);
        var keyCredentials = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var sessions = new List<Session>();

        foreach (var h in parsed.Hosts)
        {
            var s = new Session
            {
                Name = h.Alias, Protocol = ConnectionProtocol.Ssh, Host = h.HostName, Port = h.Port is 22 ? null : h.Port, FolderId = folderId,
                PortForwards = h.Forwards.ToList(),
            };
            if (!string.IsNullOrEmpty(h.User)) s.Settings.Username = h.User;
            if (h.ServerAliveInterval is { } sa) s.Settings.KeepAliveSeconds = Math.Clamp(sa, 0, 3600);
            if (h.ConnectTimeout is { } ct) s.Settings.ConnectTimeoutSeconds = Math.Clamp(ct, 2, 300);
            if (!string.IsNullOrEmpty(h.IdentityFile))
            {
                var credId = ImportIdentityFile(h.IdentityFile, h.User, configDirectory, keyCredentials, report);
                if (credId != null) s.Settings.CredentialId = credId;
            }
            byAlias[h.Alias] = s;
            sessions.Add(s);
        }

        foreach (var h in parsed.Hosts.Where(h => !string.IsNullOrEmpty(h.ProxyJump)))
        {
            var first = h.ProxyJump!.Split(',')[0].Trim();
            var at = first.LastIndexOf('@');
            var alias = at >= 0 ? first[(at + 1)..] : first;
            if (alias.Equals("none", StringComparison.OrdinalIgnoreCase)) continue;
            if (byAlias.TryGetValue(alias, out var jump)) byAlias[h.Alias].Settings.JumpHostSessionId = jump.Id;
            else if (_store.Sessions.FirstOrDefault(x => x.Name.Equals(alias, StringComparison.OrdinalIgnoreCase)) is { } existing) byAlias[h.Alias].Settings.JumpHostSessionId = existing.Id;
            else report.Warnings.Add($"Host “{h.Alias}”: jump host “{alias}” was not found; set it in the session.");
            if (h.ProxyJump.Contains(',')) report.Warnings.Add($"Host “{h.Alias}”: only the first jump host of a chain is imported. Set further hops on the jump session itself.");
        }

        _store.SaveSessions(sessions);
        report.Sessions = sessions.Count;
        _audit.Record(AuditKind.Import, $"Imported {sessions.Count} hosts from OpenSSH config");
        return report;
    }

    private Guid? ImportIdentityFile(string identityFile, string? user, string? configDirectory, Dictionary<string, Guid> cache, ImportReport report)
    {
        var path = identityFile.Trim('"');
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        else if (!Path.IsPathRooted(path) && configDirectory != null) path = Path.Combine(configDirectory, path);
        path = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
        var cacheKey = path + "|" + user;
        if (cache.TryGetValue(cacheKey, out var known)) return known;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { report.Warnings.Add($"Identity file {identityFile} was not found; assign a key to the session manually."); return null; }
            if (info.Length > SshKeyTools.MaxKeyFileBytes) { report.Warnings.Add($"Identity file {identityFile} is too large."); return null; }
            var bytes = File.ReadAllBytes(path);
            try
            {
                if (SshKeyTools.NeedsPassphrase(bytes))
                {
                    report.Warnings.Add($"Identity file {identityFile} is passphrase-protected. Import it in the key manager to enter the passphrase.");
                    return null;
                }
                var existing = _store.Keys.FirstOrDefault(k => k.FingerprintSha256 == SshKeyTools.Inspect(bytes, null).FingerprintSha256);
                var key = existing ?? _credentials.ImportKey(Path.GetFileName(path), bytes, null, TryReadCertificate(path));
                if (existing == null) report.Keys++;
                var cred = _credentials.Save(new CredentialProfile { Name = $"{key.Name}{(string.IsNullOrEmpty(user) ? "" : " (" + user + ")")}", Kind = CredentialKind.PrivateKey, Username = user, KeyId = key.Id }, null);
                report.Credentials++;
                cache[cacheKey] = cred.Id;
                return cred.Id;
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            report.Warnings.Add($"Identity file {identityFile} could not be imported: {ex.Message}");
            return null;
        }
    }

    private static string? TryReadCertificate(string keyPath)
    {
        var cert = keyPath + "-cert.pub";
        try { return File.Exists(cert) && new FileInfo(cert).Length < 16 * 1024 ? File.ReadAllText(cert).Trim() : null; }
        catch (IOException) { return null; }
    }

    public string ExportOpenSshConfig(IEnumerable<Session> sessions)
    {
        var list = sessions.Where(s => s.Protocol != ConnectionProtocol.Rdp).ToList();
        var aliases = list.ToDictionary(s => s.Id, s => OpenSshConfig.MakeAlias(s.Name));
        var rows = list.Select(s =>
        {
            var r = _settings.Resolve(s);
            var cred = _store.GetCredential(r.CredentialId);
            var user = string.IsNullOrEmpty(r.Username) ? cred?.Username : r.Username;
            string? jump = null;
            if (r.JumpHostSessionId is { } j)
                jump = aliases.TryGetValue(j, out var a) ? a : _store.GetSession(j) is { } js ? (js.Port is { } jp && jp != 22 ? $"{js.Host}:{jp}" : js.Host) : null;
            return (s, r, jump, user);
        });
        _audit.Record(AuditKind.Export, $"Exported {list.Count} sessions as OpenSSH config");
        return OpenSshConfig.Write(rows);
    }

    // ================================================================= KeePass

    /// <summary>
    /// Imports KeePass entries as credential profiles (name, user name, password, notes with URL/group) and
    /// optionally as SSH/SFTP/RDP sessions when an entry carries an ssh://, sftp:// or rdp:// link or a Host field.
    /// Entries whose name and user name already exist are skipped instead of overwritten.
    /// </summary>
    public ImportReport ImportKeePassEntries(IReadOnlyList<KeePassEntry> entries, Guid? folderId, bool createSessions)
    {
        var report = new ImportReport();
        if (folderId is { } target && _store.GetFolder(target) == null) folderId = null;
        var sessions = new List<Session>();
        var skippedDuplicates = 0;
        foreach (var entry in entries)
        {
            var protocol = ConnectionProtocol.Ssh;
            var host = "";
            int? port = null;
            string? uriUser = null;
            var hasTarget = createSessions && TryGetKeePassTarget(entry, out protocol, out host, out port, out uriUser);
            var userName = string.IsNullOrWhiteSpace(entry.UserName) ? uriUser : entry.UserName.Trim();
            userName = Truncate(userName, 256) ?? "";
            var title = Truncate(entry.Title, 200) ?? "";
            if (title.Length == 0) title = hasTarget ? host : (userName.Length > 0 ? userName : "KeePass entry");
            if (_store.Credentials.Any(c => (!string.IsNullOrWhiteSpace(entry.Uuid) && string.Equals(c.KeePassUuid, entry.Uuid, StringComparison.OrdinalIgnoreCase))
                                            || (c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(c.Username ?? "", userName, StringComparison.OrdinalIgnoreCase))))
            {
                skippedDuplicates++;
                continue;
            }
            var name = title;
            if (_store.Credentials.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                name = Truncate($"{title} ({userName})", 200) ?? title;
                var n = 2;
                while (_store.Credentials.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    name = Truncate($"{title} ({userName} {n++})", 200) ?? title;
            }
            var noteLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.Notes)) noteLines.Add(entry.Notes.Trim());
            if (!string.IsNullOrWhiteSpace(entry.Url)) noteLines.Add("URL: " + entry.Url.Trim());
            if (!string.IsNullOrWhiteSpace(entry.GroupPath)) noteLines.Add("KeePass group: " + entry.GroupPath.Trim());
            var profile = new CredentialProfile
            {
                Name = name, Kind = CredentialKind.Password,
                Username = userName.Length > 0 ? userName : null,
                Notes = noteLines.Count > 0 ? Truncate(string.Join("\n", noteLines), 4000) : null,
                Url = Truncate(string.IsNullOrWhiteSpace(entry.Url) ? null : entry.Url.Trim(), 2000),
                Folder = Truncate(string.IsNullOrWhiteSpace(entry.GroupPath) ? null : entry.GroupPath.Trim(), 200),
                Tags = TagList.Parse(string.Join(",", entry.Tags ?? Array.Empty<string>())),
                IsFavorite = entry.IsFavorite,
                KeePassUuid = string.IsNullOrWhiteSpace(entry.Uuid) ? null : entry.Uuid.Trim(),
            };
            var saved = _credentials.Save(profile, string.IsNullOrEmpty(entry.Password) ? null : entry.Password);
            report.Credentials++;
            if (!hasTarget) continue;
            var issues = HostValidator.Validate(host);
            if (issues != null) continue;
            sessions.Add(new Session
            {
                Name = title, Protocol = protocol, Host = host, Port = port, FolderId = folderId,
                Notes = Truncate(entry.Notes, 20000),
                Settings = new SettingsBag { Username = userName.Length > 0 ? userName : null, CredentialId = saved.Id },
            });
        }
        if (sessions.Count > 0)
        {
            _store.SaveSessions(sessions);
            report.Sessions = sessions.Count;
        }
        if (skippedDuplicates > 0)
            report.Warnings.Add($"{skippedDuplicates} KeePass entr{(skippedDuplicates == 1 ? "y was" : "ies were")} skipped because a credential with the same name and user name already exists.");
        _audit.Record(AuditKind.Import, $"Imported {report.Credentials} credential(s) and {report.Sessions} session(s) from KeePass");
        return report;
    }

    private static bool TryGetKeePassTarget(KeePassEntry entry, out ConnectionProtocol protocol, out string host, out int? port, out string? uriUser)
    {
        protocol = ConnectionProtocol.Ssh;
        host = "";
        port = null;
        uriUser = null;
        string text;
        var explicitHost = (entry.Host ?? "").Trim();
        var url = (entry.Url ?? "").Trim();
        var fromUrl = TryScheme(url, out var p, out text);
        if (fromUrl) protocol = p;
        else if (explicitHost.Length > 0)
        {
            if (TryScheme(explicitHost, out var p2, out var t2)) { protocol = p2; text = t2; }
            else text = explicitHost;
        }
        else return false;

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            host = uri.Host;
            if (!uri.IsDefaultPort && uri.Port is > 0 and < 65536) port = uri.Port;
            if (!string.IsNullOrEmpty(uri.UserInfo)) uriUser = Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        }
        else if (text.Contains(':'))
        {
            var at = text.LastIndexOf(':');
            if (at > 0 && int.TryParse(text[(at + 1)..], out var parsed) && parsed is > 0 and < 65536)
            {
                host = text[..at];
                port = parsed;
            }
            else host = text;
        }
        else host = text;
        host = host.Trim('[', ']');
        if (HostValidator.Validate(host) != null) { host = ""; return false; }
        port = port is > 0 and < 65536 && port != Session.DefaultPort(protocol) ? port : null;
        return true;
    }

    private static bool TryScheme(string value, out ConnectionProtocol protocol, out string text)
    {
        protocol = ConnectionProtocol.Ssh;
        text = value;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var i = value.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return false;
        var scheme = value[..i].ToLowerInvariant();
        switch (scheme)
        {
            case "ssh": protocol = ConnectionProtocol.Ssh; break;
            case "sftp": protocol = ConnectionProtocol.Sftp; break;
            case "rdp": protocol = ConnectionProtocol.Rdp; break;
            default: return false;
        }
        text = "tcp://" + value[(i + 3)..]; // Uri needs a known scheme; the host/port/user are all we read
        return true;
    }

    // ================================================================= PuTTY / mRemoteNG / MobaXterm

    /// <summary>Imports the SSH sessions saved in PuTTY's registry keys.</summary>
    public ImportReport ImportPuttyRegistry(Guid? folderId)
    {
        var entries = PuttyRegistryReader.Read(out var readWarnings);
        var report = ImportPuttySessions(entries, folderId);
        foreach (var w in readWarnings) report.Warnings.Add(w);
        return report;
    }

    public ImportReport ImportPuttySessions(IEnumerable<PuttyRegistryEntry> entries, Guid? folderId)
        => ApplyLegacyImport(PuttyImport.Parse(entries), folderId, "PuTTY registry");

    /// <summary>Imports MobaXterm sessions from a .mxtsessions / .moba export or the [Bookmarks] of MobaXterm.ini.</summary>
    public ImportReport ImportMobaXtermText(string text, Guid? folderId)
        => ApplyLegacyImport(MobaXtermImport.Parse(text), folderId, "MobaXterm sessions");

    /// <summary>Imports connections and folders from an mRemoteNG export / confCons.xml.</summary>
    public ImportReport ImportMRemoteNgXml(string xml, Guid? folderId)
        => ApplyLegacyImport(MRemoteNgImport.Parse(xml), folderId, "mRemoteNG export");

    private ImportReport ApplyLegacyImport(LegacyImportResult parsed, Guid? folderId, string source)
    {
        var report = new ImportReport();
        report.Warnings.AddRange(parsed.Warnings);
        if (folderId is { } target && _store.GetFolder(target) == null) folderId = null;
        var folderCache = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var credentialCache = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

        Guid? EnsureFolder(Guid? parent, string rawName)
        {
            var name = Truncate(rawName.Trim(), 200) ?? "";
            if (name.Length == 0) return parent;
            var key = (parent?.ToString() ?? "") + "|" + name;
            if (folderCache.TryGetValue(key, out var cached) && _store.GetFolder(cached) != null) return cached;
            var existing = _store.Folders.FirstOrDefault(f => f.ParentId == parent && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { folderCache[key] = existing.Id; return existing.Id; }
            var folder = new Folder
            {
                Id = Guid.NewGuid(), ParentId = parent, Name = name,
                SortOrder = _store.Folders.Count(f => f.ParentId == parent),
            };
            _store.SaveFolder(folder);
            folderCache[key] = folder.Id;
            report.Folders++;
            return folder.Id;
        }

        var toSave = new List<Session>();
        foreach (var c in parsed.Connections)
        {
            if (HostValidator.Validate(c.Host) is { } hostError)
            {
                report.Warnings.Add($"Connection “{c.Name}” skipped: {hostError}");
                continue;
            }
            var folder = folderId;
            foreach (var part in c.FolderPath) folder = EnsureFolder(folder, part);
            var session = new Session
            {
                Name = Truncate(string.IsNullOrWhiteSpace(c.Name) ? c.Host.Trim() : c.Name.Trim(), 200) ?? c.Host.Trim(),
                Protocol = c.Protocol, Host = c.Host.Trim(), Port = c.Port, FolderId = folder,
                Notes = Truncate(c.Description, 20000),
            };
            if (!string.IsNullOrWhiteSpace(c.Username)) session.Settings.Username = Truncate(c.Username.Trim(), 256);
            if (!string.IsNullOrWhiteSpace(c.Domain)) session.Settings.Domain = Truncate(c.Domain.Trim(), 256);
            if (!string.IsNullOrWhiteSpace(c.IdentityFile))
            {
                var credId = ImportIdentityFile(c.IdentityFile!, c.Username, null, credentialCache, report);
                if (credId != null) session.Settings.CredentialId = credId;
            }
            var issues = SessionValidator.Validate(session).Where(i => i.Field is "Host" or "Name" or "Port").ToList();
            if (issues.Count > 0)
            {
                report.Warnings.Add($"Session “{session.Name}” skipped: {issues[0].Message}");
                continue;
            }
            toSave.Add(session);
        }
        _store.SaveSessions(toSave);
        report.Sessions = toSave.Count;
        _audit.Record(AuditKind.Import, $"Imported {toSave.Count} session(s) and {report.Folders} folder(s) from {source}");
        return report;
    }

    private static string? Truncate(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}
