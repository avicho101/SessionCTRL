using System.Text.Json;
using Microsoft.Data.Sqlite;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Sync;

namespace SessionCTRL.Infrastructure.Storage;

public enum DataKind { Folders, Sessions, Credentials, Keys, Snippets, KnownHosts, Shortcuts, PowerShellScripts, SyncJobs }

public sealed class DataChangedEventArgs : EventArgs
{
    public DataChangedEventArgs(DataKind kind, IReadOnlyCollection<Guid> ids) { Kind = kind; Ids = ids; }
    public DataKind Kind { get; }
    public IReadOnlyCollection<Guid> Ids { get; }
}

/// <summary>
/// In-memory cache of all user data with write-through persistence to SQLite. Reads are instant (hundreds
/// of sessions stay fast); writes are durable before the call returns. Returned objects are copies.
/// </summary>
public sealed class DataStore
{
    private readonly Database _db;
    private readonly object _gate = new();
    private Dictionary<Guid, Folder> _folders = new();
    private Dictionary<Guid, Session> _sessions = new();
    private Dictionary<Guid, CredentialProfile> _credentials = new();
    private Dictionary<Guid, SshKeyEntry> _keys = new();
    private Dictionary<Guid, Snippet> _snippets = new();
    private Dictionary<Guid, KnownHost> _knownHosts = new();
    private Dictionary<Guid, Shortcut> _shortcuts = new();
    private Dictionary<Guid, PowerShellScript> _scripts = new();
    private Dictionary<Guid, SyncJob> _syncJobs = new();

    public DataStore(Database db) { _db = db; }

    public event EventHandler<DataChangedEventArgs>? Changed;

    public Database Database => _db;

    public void Load()
    {
        _db.Read(c =>
        {
            var folders = Database.Query(c, "SELECT * FROM folders;", r => new Folder
            {
                Id = r.G("id"), ParentId = r.GN("parent_id"), Name = r.S("name"), SortOrder = r.I("sort_order"),
                IsExpanded = r.B("is_expanded"), Defaults = FromJson<SettingsBag>(r.S("defaults_json")) ?? new(), Notes = r.Str("notes"),
            });
            var sessions = Database.Query(c, "SELECT * FROM sessions;", r => new Session
            {
                Id = r.G("id"), FolderId = r.GN("folder_id"), Name = r.S("name"), Protocol = (ConnectionProtocol)r.I("protocol"),
                Host = r.S("host"), Port = r.IN("port"), MacAddress = r.Str("mac_address"), Tags = FromJson<List<string>>(r.S("tags_json")) ?? new(),
                DeviceKind = (SessionDeviceKind)r.I("device_kind"), DetectedDevice = (DetectedDeviceKind)r.I("detected_device"),
                IsFavorite = r.B("is_favorite"), IsTemplate = r.B("is_template"), Notes = r.Str("notes"), ColorTag = r.Str("color_tag"),
                SortOrder = r.I("sort_order"), CreatedUtc = r.D("created_utc"), LastConnectedUtc = r.DN("last_connected_utc"),
                ConnectCount = r.I("connect_count"), Settings = FromJson<SettingsBag>(r.S("settings_json")) ?? new(),
                PortForwards = FromJson<List<PortForwardRule>>(r.S("forwards_json")) ?? new(),
            });
            var creds = Database.Query(c, "SELECT * FROM credentials;", r => new CredentialProfile
            {
                Id = r.G("id"), Name = r.S("name"), Kind = (CredentialKind)r.I("kind"), Username = r.Str("username"), Domain = r.Str("domain"),
                PasswordSecretId = r.GN("password_secret_id"), KeyId = r.GN("key_id"), Notes = r.Str("notes"), UpdatedUtc = r.D("updated_utc"),
                Folder = r.Str("folder"), Tags = FromJson<List<string>>(r.S("tags_json")) ?? new(), Url = r.Str("url"), IsFavorite = r.B("is_favorite"),
                CreatedUtc = r.DN("created_utc") ?? r.D("updated_utc"), PasswordChangedUtc = r.DN("password_changed_utc"), LastUsedUtc = r.DN("last_used_utc"),
                KeePassUuid = r.Str("keepass_uuid"),
            });
            var keys = Database.Query(c, "SELECT * FROM ssh_keys;", r => new SshKeyEntry
            {
                Id = r.G("id"), Name = r.S("name"), Algorithm = r.S("algorithm"), Bits = r.I("bits"), FingerprintSha256 = r.S("fingerprint"),
                PublicKey = r.S("public_key"), Certificate = r.Str("certificate"), PrivateKeySecretId = r.G("private_secret_id"),
                PassphraseSecretId = r.GN("passphrase_secret_id"), CreatedUtc = r.D("created_utc"),
            });
            var snippets = Database.Query(c, "SELECT * FROM snippets;", r => new Snippet
            {
                Id = r.G("id"), Name = r.S("name"), Body = r.S("body"), Description = r.Str("description"),
                AppendNewline = r.B("append_newline"), IsPinned = r.B("is_pinned"), UpdatedUtc = r.D("updated_utc"),
            });
            var known = Database.Query(c, "SELECT * FROM known_hosts;", r => new KnownHost
            {
                Id = r.G("id"), Host = r.S("host"), Port = r.I("port"), Algorithm = r.S("algorithm"), FingerprintSha256 = r.S("fingerprint"),
                KeyBase64 = r.S("key_base64"), Comment = r.Str("comment"), AddedUtc = r.D("added_utc"), LastSeenUtc = r.DN("last_seen_utc"),
            });
            var shortcuts = Database.Query(c, "SELECT * FROM shortcuts;", r => new Shortcut
            {
                Id = r.G("id"), Name = r.S("name"), Target = r.S("target"), Kind = (ShortcutKind)r.I("kind"), Description = r.Str("description"),
                Category = r.Str("category"), NameIsAuto = r.B("name_is_auto"), IconPng = r.BlobN("icon_png"), ThumbnailPng = r.BlobN("thumbnail_png"), IsFavorite = r.B("is_favorite"),
                SortOrder = r.I("sort_order"), CreatedUtc = r.D("created_utc"), LastOpenedUtc = r.DN("last_opened_utc"), OpenCount = r.I("open_count"),
            });
            var scripts = Database.Query(c, "SELECT * FROM powershell_scripts;", r => new PowerShellScript
            {
                Id = r.G("id"), Name = r.S("name"), Description = r.Str("description"), Body = r.S("body"), UpdatedUtc = r.D("updated_utc"),
            });
            var syncJobs = Database.Query(c, "SELECT * FROM sync_jobs;", r => new SyncJob
            {
                Id = r.G("id"), Name = r.S("name"), SessionId = r.G("session_id"), SessionName = r.S("session_name"),
                Direction = (SyncDirection)r.I("direction"), LocalFolder = r.S("local_folder"), RemoteFolder = r.S("remote_folder"),
                DeleteExtras = r.B("delete_extras"), CreatedUtc = r.D("created_utc"), LastRunUtc = r.DN("last_run_utc"), LastResult = r.Str("last_result"),
            });
            lock (_gate)
            {
                _folders = folders.ToDictionary(f => f.Id);
                _sessions = sessions.ToDictionary(s => s.Id);
                _credentials = creds.ToDictionary(x => x.Id);
                _keys = keys.ToDictionary(x => x.Id);
                _snippets = snippets.ToDictionary(x => x.Id);
                _knownHosts = known.ToDictionary(x => x.Id);
                _shortcuts = shortcuts.ToDictionary(x => x.Id);
                _scripts = scripts.ToDictionary(x => x.Id);
                _syncJobs = syncJobs.ToDictionary(x => x.Id);
                // Repair orphans: sessions/folders pointing at missing folders go to the root.
                foreach (var f in _folders.Values.Where(f => f.ParentId is { } p && !_folders.ContainsKey(p))) f.ParentId = null;
                foreach (var s in _sessions.Values.Where(s => s.FolderId is { } p && !_folders.ContainsKey(p))) s.FolderId = null;
            }
            return 0;
        });
    }

    // ---------- Queries ----------
    public IReadOnlyList<Folder> Folders { get { lock (_gate) return _folders.Values.Select(f => f.Clone()).ToList(); } }
    public IReadOnlyList<Session> Sessions { get { lock (_gate) return _sessions.Values.Where(s => !s.IsTemplate).Select(s => s.Clone()).ToList(); } }
    public IReadOnlyList<Session> Templates { get { lock (_gate) return _sessions.Values.Where(s => s.IsTemplate).Select(s => s.Clone()).ToList(); } }
    public IReadOnlyList<CredentialProfile> Credentials { get { lock (_gate) return _credentials.Values.Select(c => c.Clone()).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<SshKeyEntry> Keys { get { lock (_gate) return _keys.Values.Select(k => k.Clone()).OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<Snippet> Snippets { get { lock (_gate) return _snippets.Values.Select(s => s.Clone()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<KnownHost> KnownHosts { get { lock (_gate) return _knownHosts.Values.Select(k => k.Clone()).OrderBy(k => k.Host).ThenBy(k => k.Port).ToList(); } }
    public IReadOnlyList<Shortcut> Shortcuts { get { lock (_gate) return _shortcuts.Values.Select(s => s.Clone()).OrderBy(s => s.SortOrder).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<PowerShellScript> PowerShellScripts { get { lock (_gate) return _scripts.Values.Select(s => s.Clone()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public IReadOnlyList<SyncJob> SyncJobs { get { lock (_gate) return _syncJobs.Values.Select(s => s.Clone()).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    public SyncJob? GetSyncJob(Guid id) { lock (_gate) return _syncJobs.TryGetValue(id, out var j) ? j.Clone() : null; }

    public Folder? GetFolder(Guid id) { lock (_gate) return _folders.TryGetValue(id, out var f) ? f.Clone() : null; }
    public Session? GetSession(Guid id) { lock (_gate) return _sessions.TryGetValue(id, out var s) ? s.Clone() : null; }
    public CredentialProfile? GetCredential(Guid? id) { lock (_gate) return id is { } g && _credentials.TryGetValue(g, out var c) ? c.Clone() : null; }
    public SshKeyEntry? GetKey(Guid? id) { lock (_gate) return id is { } g && _keys.TryGetValue(g, out var k) ? k.Clone() : null; }
    public Shortcut? GetShortcut(Guid id) { lock (_gate) return _shortcuts.TryGetValue(id, out var s) ? s.Clone() : null; }
    public PowerShellScript? GetPowerShellScript(Guid id) { lock (_gate) return _scripts.TryGetValue(id, out var s) ? s.Clone() : null; }

    /// <summary>Sessions that use a credential, directly or through folder defaults (shown before deleting a credential).</summary>
    public int CountCredentialUsage(Guid credentialId)
    {
        lock (_gate)
            return _sessions.Values.Count(s => s.Settings.CredentialId == credentialId || s.Settings.RdpCredentialId == credentialId || s.Settings.GatewayCredentialId == credentialId || s.Settings.ProxyCredentialId == credentialId)
                 + _folders.Values.Count(f => f.Defaults.CredentialId == credentialId || f.Defaults.RdpCredentialId == credentialId);
    }

    public IReadOnlyList<Guid> GetDescendantFolderIds(Guid folderId)
    {
        lock (_gate)
        {
            var result = new List<Guid>();
            var seen = new HashSet<Guid>();
            var stack = new Stack<Guid>();
            stack.Push(folderId);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!seen.Add(id)) continue; // tolerate cycles in damaged data
                result.Add(id);
                foreach (var child in _folders.Values.Where(f => f.ParentId == id)) stack.Push(child.Id);
            }
            return result;
        }
    }

    // ---------- Folders ----------
    public void SaveFolder(Folder folder)
    {
        if (string.IsNullOrWhiteSpace(folder.Name)) throw new ArgumentException("Folder name is required.");
        if (folder.ParentId is { } parent && GetDescendantFolderIds(folder.Id).Contains(parent))
            throw new InvalidOperationException("A folder cannot be moved into itself or one of its subfolders.");
        lock (_gate)
        {
            if (folder.ParentId is { } p)
            {
                if (!_folders.ContainsKey(p)) throw new InvalidOperationException("The parent folder no longer exists.");
                if (p == folder.Id || (_folders.ContainsKey(folder.Id) && GetDescendantFolderIds(folder.Id).Contains(p)))
                    throw new InvalidOperationException("A folder cannot be moved into itself.");
            }
        }
        var copy = folder.Clone();
        _db.Write((c, tx) => UpsertFolder(c, tx, copy));
        lock (_gate) _folders[copy.Id] = copy;
        Raise(DataKind.Folders, copy.Id);
    }

    private static void UpsertFolder(SqliteConnection c, SqliteTransaction tx, Folder f) => Database.Exec(c, """
        INSERT INTO folders (id, parent_id, name, sort_order, is_expanded, defaults_json, notes)
        VALUES ($id, $p, $n, $o, $e, $d, $notes)
        ON CONFLICT(id) DO UPDATE SET parent_id = $p, name = $n, sort_order = $o, is_expanded = $e, defaults_json = $d, notes = $notes;
        """, tx, ("$id", f.Id.ToString()), ("$p", f.ParentId.Db()), ("$n", f.Name), ("$o", f.SortOrder), ("$e", f.IsExpanded ? 1 : 0),
        ("$d", ToJson(f.Defaults)), ("$notes", f.Notes));

    /// <summary>Lightweight expand/collapse persistence that does not raise change events.</summary>
    public void SetFolderExpanded(Guid id, bool expanded)
    {
        lock (_gate) { if (_folders.TryGetValue(id, out var f)) f.IsExpanded = expanded; else return; }
        _ = _db.WriteAsync((c, tx) => Database.Exec(c, "UPDATE folders SET is_expanded = $e WHERE id = $id;", tx, ("$e", expanded ? 1 : 0), ("$id", id.ToString())));
    }

    /// <summary>Deletes a folder. Its contents are deleted too, or moved to the parent when <paramref name="keepContents"/> is true.</summary>
    public void DeleteFolder(Guid id, bool keepContents)
    {
        List<Guid> folderIds;
        List<Guid> sessionIds;
        Guid? parent;
        lock (_gate)
        {
            if (!_folders.TryGetValue(id, out var folder)) return;
            parent = folder.ParentId;
            folderIds = keepContents ? new List<Guid> { id } : GetDescendantFolderIds(id).ToList();
            sessionIds = _sessions.Values.Where(s => s.FolderId is { } f && folderIds.Contains(f)).Select(s => s.Id).ToList();
        }
        _db.Write((c, tx) =>
        {
            if (keepContents)
            {
                Database.Exec(c, "UPDATE folders SET parent_id = $p WHERE parent_id = $id;", tx, ("$p", parent.Db()), ("$id", id.ToString()));
                Database.Exec(c, "UPDATE sessions SET folder_id = $p WHERE folder_id = $id;", tx, ("$p", parent.Db()), ("$id", id.ToString()));
            }
            else
            {
                foreach (var sid in sessionIds) Database.Exec(c, "DELETE FROM sessions WHERE id = $id;", tx, ("$id", sid.ToString()));
            }
            foreach (var fid in folderIds) Database.Exec(c, "DELETE FROM folders WHERE id = $id;", tx, ("$id", fid.ToString()));
        });
        lock (_gate)
        {
            if (keepContents)
            {
                foreach (var f in _folders.Values.Where(f => f.ParentId == id)) f.ParentId = parent;
                foreach (var s in _sessions.Values.Where(s => s.FolderId == id)) s.FolderId = parent;
            }
            else foreach (var sid in sessionIds) _sessions.Remove(sid);
            foreach (var fid in folderIds) _folders.Remove(fid);
        }
        Raise(DataKind.Folders, folderIds.ToArray());
        Raise(DataKind.Sessions, sessionIds.ToArray());
    }

    // ---------- Sessions ----------
    public void SaveSession(Session session) => SaveSessions(new[] { session });

    public void SaveSessions(IReadOnlyCollection<Session> sessions)
    {
        if (sessions.Count == 0) return;
        var copies = sessions.Select(s => s.Clone()).ToList();
        lock (_gate)
            foreach (var s in copies)
                if (s.FolderId is { } f && !_folders.ContainsKey(f)) s.FolderId = null;
        _db.Write((c, tx) => { foreach (var s in copies) UpsertSession(c, tx, s); });
        lock (_gate) foreach (var s in copies) _sessions[s.Id] = s;
        Raise(DataKind.Sessions, copies.Select(s => s.Id).ToArray());
    }

    private static void UpsertSession(SqliteConnection c, SqliteTransaction tx, Session s) => Database.Exec(c, """
        INSERT INTO sessions (id, folder_id, name, protocol, host, port, mac_address, tags_json, is_favorite, is_template, notes, color_tag, sort_order,
                              created_utc, last_connected_utc, connect_count, settings_json, forwards_json, device_kind, detected_device)
        VALUES ($id, $f, $n, $pr, $h, $po, $mac, $t, $fav, $tpl, $notes, $color, $o, $cr, $lc, $cc, $s, $fw, $dk, $dd)
        ON CONFLICT(id) DO UPDATE SET folder_id = $f, name = $n, protocol = $pr, host = $h, port = $po, mac_address = $mac, tags_json = $t, is_favorite = $fav,
            is_template = $tpl, notes = $notes, color_tag = $color, sort_order = $o, last_connected_utc = $lc, connect_count = $cc,
            settings_json = $s, forwards_json = $fw, device_kind = $dk, detected_device = $dd;
        """, tx, ("$id", s.Id.ToString()), ("$f", s.FolderId.Db()), ("$n", s.Name), ("$pr", (int)s.Protocol), ("$h", s.Host), ("$po", s.Port), ("$mac", s.MacAddress),
        ("$t", ToJson(s.Tags)), ("$fav", s.IsFavorite ? 1 : 0), ("$tpl", s.IsTemplate ? 1 : 0), ("$notes", s.Notes), ("$color", s.ColorTag),
        ("$o", s.SortOrder), ("$cr", s.CreatedUtc.Iso()), ("$lc", s.LastConnectedUtc.Db()), ("$cc", s.ConnectCount), ("$s", ToJson(s.Settings)),
        ("$fw", ToJson(s.PortForwards)), ("$dk", (int)s.DeviceKind), ("$dd", (int)s.DetectedDevice));

    /// <summary>Caches the device / OS seen in the SSH banner without touching any user-entered fields.</summary>
    public void RecordDetectedDevice(Guid id, DetectedDeviceKind detected)
    {
        Session? copy;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var current) || current.DetectedDevice == detected) return;
            copy = current.Clone();
            copy.DetectedDevice = detected;
            _sessions[id] = copy;
        }
        _db.Write((c, tx) => Database.Exec(c, "UPDATE sessions SET detected_device = $dd WHERE id = $id;", tx,
            ("$dd", (int)detected), ("$id", id.ToString())));
        Raise(DataKind.Sessions, id);
    }

    public void DeleteSessions(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) return;
        _db.Write((c, tx) => { foreach (var id in ids) Database.Exec(c, "DELETE FROM sessions WHERE id = $id;", tx, ("$id", id.ToString())); });
        lock (_gate)
        {
            foreach (var id in ids) _sessions.Remove(id);
            // Sessions that used a deleted session as jump host fall back to a direct connection.
        }
        Raise(DataKind.Sessions, ids.ToArray());
    }

    public void MarkConnected(Guid id)
    {
        Session? s;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out s)) return;
            s.LastConnectedUtc = DateTimeOffset.UtcNow;
            s.ConnectCount++;
            s = s.Clone();
        }
        _db.Write((c, tx) => Database.Exec(c, "UPDATE sessions SET last_connected_utc = $lc, connect_count = $cc WHERE id = $id;", tx,
            ("$lc", s.LastConnectedUtc.Db()), ("$cc", s.ConnectCount), ("$id", id.ToString())));
        Raise(DataKind.Sessions, id);
    }

    // ---------- Credentials ----------
    public void SaveCredential(CredentialProfile cred)
    {
        if (string.IsNullOrWhiteSpace(cred.Name)) throw new ArgumentException("Credential name is required.");
        var copy = cred.Clone();
        copy.UpdatedUtc = DateTimeOffset.UtcNow;
        if (copy.CreatedUtc == default) copy.CreatedUtc = copy.UpdatedUtc;
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO credentials (id, name, kind, username, domain, password_secret_id, key_id, notes, updated_utc,
                folder, tags_json, url, is_favorite, created_utc, password_changed_utc, last_used_utc, keepass_uuid)
            VALUES ($id, $n, $k, $u, $d, $p, $key, $notes, $up, $folder, $tags, $url, $fav, $cr, $pc, $lu, $ku)
            ON CONFLICT(id) DO UPDATE SET name = $n, kind = $k, username = $u, domain = $d, password_secret_id = $p, key_id = $key, notes = $notes,
                updated_utc = $up, folder = $folder, tags_json = $tags, url = $url, is_favorite = $fav, created_utc = $cr, password_changed_utc = $pc, last_used_utc = $lu, keepass_uuid = $ku;
            """, tx, ("$id", copy.Id.ToString()), ("$n", copy.Name), ("$k", (int)copy.Kind), ("$u", copy.Username), ("$d", copy.Domain),
            ("$p", copy.PasswordSecretId.Db()), ("$key", copy.KeyId.Db()), ("$notes", copy.Notes), ("$up", copy.UpdatedUtc.Iso()),
            ("$folder", string.IsNullOrWhiteSpace(copy.Folder) ? null : copy.Folder.Trim()), ("$tags", ToJson(copy.Tags ?? new List<string>())),
            ("$url", string.IsNullOrWhiteSpace(copy.Url) ? null : copy.Url.Trim()), ("$fav", copy.IsFavorite ? 1 : 0),
            ("$cr", copy.CreatedUtc.Iso()), ("$pc", copy.PasswordChangedUtc?.Iso()), ("$lu", copy.LastUsedUtc?.Iso()),
            ("$ku", string.IsNullOrWhiteSpace(copy.KeePassUuid) ? null : copy.KeePassUuid.Trim())));
        lock (_gate) _credentials[copy.Id] = copy;
        Raise(DataKind.Credentials, copy.Id);
    }

    /// <summary>Stores the linked KeePass entry UUID without marking the credential as edited or touching its secret.</summary>
    public void SetCredentialKeePassUuid(Guid id, string? uuid)
    {
        var value = string.IsNullOrWhiteSpace(uuid) ? null : uuid.Trim();
        _db.Write((c, tx) => Database.Exec(c, "UPDATE credentials SET keepass_uuid = $ku WHERE id = $id;", tx, ("$ku", value), ("$id", id.ToString())));
        lock (_gate)
        {
            if (_credentials.TryGetValue(id, out var cred)) cred.KeePassUuid = value;
        }
        Raise(DataKind.Credentials, id);
    }

    /// <summary>Updates only the "last used" timestamp (copying a secret, opening the URL) without marking the entry as edited.</summary>
    public void TouchCredentialUsed(Guid id)
    {
        var now = DateTimeOffset.UtcNow;
        _db.Write((c, tx) => Database.Exec(c, "UPDATE credentials SET last_used_utc = $lu WHERE id = $id;", tx, ("$lu", now.Iso()), ("$id", id.ToString())));
        lock (_gate)
        {
            if (_credentials.TryGetValue(id, out var cred)) cred.LastUsedUtc = now;
        }
        Raise(DataKind.Credentials, id);
    }

    public void DeleteCredential(Guid id)
    {
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM credentials WHERE id = $id;", tx, ("$id", id.ToString())));
        lock (_gate) _credentials.Remove(id);
        Raise(DataKind.Credentials, id);
    }

    // ---------- Keys ----------
    public void SaveKey(SshKeyEntry key)
    {
        var copy = key.Clone();
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO ssh_keys (id, name, algorithm, bits, fingerprint, public_key, certificate, private_secret_id, passphrase_secret_id, created_utc)
            VALUES ($id, $n, $a, $b, $f, $pk, $cert, $ps, $pp, $cr)
            ON CONFLICT(id) DO UPDATE SET name = $n, certificate = $cert, passphrase_secret_id = $pp;
            """, tx, ("$id", copy.Id.ToString()), ("$n", copy.Name), ("$a", copy.Algorithm), ("$b", copy.Bits), ("$f", copy.FingerprintSha256),
            ("$pk", copy.PublicKey), ("$cert", copy.Certificate), ("$ps", copy.PrivateKeySecretId.ToString()), ("$pp", copy.PassphraseSecretId.Db()),
            ("$cr", copy.CreatedUtc.Iso())));
        lock (_gate) _keys[copy.Id] = copy;
        Raise(DataKind.Keys, copy.Id);
    }

    public void DeleteKey(Guid id)
    {
        _db.Write((c, tx) =>
        {
            Database.Exec(c, "DELETE FROM ssh_keys WHERE id = $id;", tx, ("$id", id.ToString()));
            Database.Exec(c, "UPDATE credentials SET key_id = NULL WHERE key_id = $id;", tx, ("$id", id.ToString()));
        });
        lock (_gate)
        {
            _keys.Remove(id);
            foreach (var cr in _credentials.Values.Where(c => c.KeyId == id)) cr.KeyId = null;
        }
        Raise(DataKind.Keys, id);
        Raise(DataKind.Credentials);
    }

    // ---------- Snippets ----------
    public void SaveSnippet(Snippet snippet)
    {
        if (string.IsNullOrWhiteSpace(snippet.Name)) throw new ArgumentException("Snippet name is required.");
        snippet.UpdatedUtc = DateTimeOffset.UtcNow;
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO snippets (id, name, body, description, append_newline, is_pinned, updated_utc) VALUES ($id, $n, $b, $d, $a, $pin, $u)
            ON CONFLICT(id) DO UPDATE SET name = $n, body = $b, description = $d, append_newline = $a, is_pinned = $pin, updated_utc = $u;
            """, tx, ("$id", snippet.Id.ToString()), ("$n", snippet.Name), ("$b", snippet.Body), ("$d", snippet.Description),
            ("$a", snippet.AppendNewline ? 1 : 0), ("$pin", snippet.IsPinned ? 1 : 0), ("$u", snippet.UpdatedUtc.Iso())));
        lock (_gate) _snippets[snippet.Id] = snippet;
        Raise(DataKind.Snippets, snippet.Id);
    }

    public void DeleteSnippet(Guid id)
    {
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM snippets WHERE id = $id;", tx, ("$id", id.ToString())));
        lock (_gate) _snippets.Remove(id);
        Raise(DataKind.Snippets, id);
    }

    // ---------- Folder sync jobs ----------
    public void SaveSyncJob(SyncJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Name)) throw new ArgumentException("Sync job name is required.");
        if (string.IsNullOrWhiteSpace(job.LocalFolder) || string.IsNullOrWhiteSpace(job.RemoteFolder)) throw new ArgumentException("Both folders are required.");
        var copy = job.Clone();
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO sync_jobs (id, name, session_id, session_name, direction, local_folder, remote_folder, delete_extras, created_utc, last_run_utc, last_result)
            VALUES ($id, $n, $sid, $sn, $dir, $lf, $rf, $del, $cr, $lr, $res)
            ON CONFLICT(id) DO UPDATE SET name = $n, session_id = $sid, session_name = $sn, direction = $dir, local_folder = $lf, remote_folder = $rf,
                delete_extras = $del, last_run_utc = $lr, last_result = $res;
            """, tx, ("$id", copy.Id.ToString()), ("$n", copy.Name), ("$sid", copy.SessionId.ToString()), ("$sn", copy.SessionName),
            ("$dir", (int)copy.Direction), ("$lf", copy.LocalFolder), ("$rf", copy.RemoteFolder), ("$del", copy.DeleteExtras ? 1 : 0),
            ("$cr", copy.CreatedUtc.Iso()), ("$lr", copy.LastRunUtc?.Iso()), ("$res", copy.LastResult)));
        lock (_gate) _syncJobs[copy.Id] = copy;
        Raise(DataKind.SyncJobs, copy.Id);
    }

    public void DeleteSyncJob(Guid id)
    {
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM sync_jobs WHERE id = $id;", tx, ("$id", id.ToString())));
        lock (_gate) _syncJobs.Remove(id);
        Raise(DataKind.SyncJobs, id);
    }

    // ---------- Shortcuts ----------
    public void SaveShortcut(Shortcut shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut.Name)) throw new ArgumentException("Shortcut name is required.");
        if (string.IsNullOrWhiteSpace(shortcut.Target)) throw new ArgumentException("Shortcut target is required.");
        var copy = shortcut.Clone();
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO shortcuts (id, name, target, kind, description, category, name_is_auto, icon_png, thumbnail_png, is_favorite, sort_order, created_utc, last_opened_utc, open_count)
            VALUES ($id, $n, $t, $k, $d, $c, $auto, $icon, $thumb, $fav, $o, $cr, $lo, $oc)
            ON CONFLICT(id) DO UPDATE SET name = $n, target = $t, kind = $k, description = $d, category = $c, name_is_auto = $auto, icon_png = $icon, thumbnail_png = $thumb,
                is_favorite = $fav, sort_order = $o, last_opened_utc = $lo, open_count = $oc;
            """, tx, ("$id", copy.Id.ToString()), ("$n", copy.Name), ("$t", copy.Target), ("$k", (int)copy.Kind), ("$d", copy.Description), ("$c", copy.Category),
            ("$auto", copy.NameIsAuto ? 1 : 0), ("$icon", copy.IconPng), ("$thumb", copy.ThumbnailPng), ("$fav", copy.IsFavorite ? 1 : 0),
            ("$o", copy.SortOrder), ("$cr", copy.CreatedUtc.Iso()), ("$lo", copy.LastOpenedUtc.Db()), ("$oc", copy.OpenCount)));
        lock (_gate) _shortcuts[copy.Id] = copy;
        Raise(DataKind.Shortcuts, copy.Id);
    }

    public void DeleteShortcut(Guid id)
    {
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM shortcuts WHERE id = $id;", tx, ("$id", id.ToString())));
        lock (_gate) _shortcuts.Remove(id);
        Raise(DataKind.Shortcuts, id);
    }

    public void MarkShortcutOpened(Guid id)
    {
        Shortcut? s;
        lock (_gate)
        {
            if (!_shortcuts.TryGetValue(id, out s)) return;
            s.LastOpenedUtc = DateTimeOffset.UtcNow;
            s.OpenCount++;
            s = s.Clone();
        }
        _db.Write((c, tx) => Database.Exec(c, "UPDATE shortcuts SET last_opened_utc = $lo, open_count = $oc WHERE id = $id;", tx,
            ("$lo", s.LastOpenedUtc.Db()), ("$oc", s.OpenCount), ("$id", id.ToString())));
        Raise(DataKind.Shortcuts, id);
    }

    // ---------- PowerShell scripts ----------
    public void SavePowerShellScript(PowerShellScript script)
    {
        if (string.IsNullOrWhiteSpace(script.Name)) throw new ArgumentException("Script name is required.");
        if (string.IsNullOrWhiteSpace(script.Body)) throw new ArgumentException("The script is empty.");
        var copy = script.Clone();
        copy.UpdatedUtc = DateTimeOffset.UtcNow;
        _db.Write((c, tx) => Database.Exec(c, """
            INSERT INTO powershell_scripts (id, name, description, body, updated_utc) VALUES ($id, $n, $d, $b, $u)
            ON CONFLICT(id) DO UPDATE SET name = $n, description = $d, body = $b, updated_utc = $u;
            """, tx, ("$id", copy.Id.ToString()), ("$n", copy.Name), ("$d", copy.Description), ("$b", copy.Body), ("$u", copy.UpdatedUtc.Iso())));
        lock (_gate) _scripts[copy.Id] = copy;
        Raise(DataKind.PowerShellScripts, copy.Id);
    }

    public void DeletePowerShellScript(Guid id)
    {
        _db.Write((c, tx) => Database.Exec(c, "DELETE FROM powershell_scripts WHERE id = $id;", tx, ("$id", id.ToString())));
        lock (_gate) _scripts.Remove(id);
        Raise(DataKind.PowerShellScripts, id);
    }

    // ---------- Known hosts ----------
    public IReadOnlyList<KnownHost> FindKnownHosts(string host, int port)
    {
        lock (_gate) return _knownHosts.Values.Where(k => string.Equals(k.Host, host, StringComparison.OrdinalIgnoreCase) && k.Port == port).ToList();
    }

    public void SaveKnownHost(KnownHost kh)
    {
        _db.Write((c, tx) =>
        {
            Database.Exec(c, "DELETE FROM known_hosts WHERE host = $h COLLATE NOCASE AND port = $p AND algorithm = $a AND id <> $id;", tx,
                ("$h", kh.Host), ("$p", kh.Port), ("$a", kh.Algorithm), ("$id", kh.Id.ToString()));
            Database.Exec(c, """
                INSERT INTO known_hosts (id, host, port, algorithm, fingerprint, key_base64, comment, added_utc, last_seen_utc)
                VALUES ($id, $h, $p, $a, $f, $k, $c, $ad, $ls)
                ON CONFLICT(id) DO UPDATE SET host = $h, port = $p, algorithm = $a, fingerprint = $f, key_base64 = $k, comment = $c, last_seen_utc = $ls;
                """, tx, ("$id", kh.Id.ToString()), ("$h", kh.Host), ("$p", kh.Port), ("$a", kh.Algorithm), ("$f", kh.FingerprintSha256),
                ("$k", kh.KeyBase64), ("$c", kh.Comment), ("$ad", kh.AddedUtc.Iso()), ("$ls", kh.LastSeenUtc.Db()));
        });
        lock (_gate)
        {
            foreach (var dup in _knownHosts.Values.Where(k => k.Id != kh.Id && string.Equals(k.Host, kh.Host, StringComparison.OrdinalIgnoreCase) && k.Port == kh.Port && k.Algorithm == kh.Algorithm).ToList())
                _knownHosts.Remove(dup.Id);
            _knownHosts[kh.Id] = kh;
        }
        Raise(DataKind.KnownHosts, kh.Id);
    }

    public void TouchKnownHost(Guid id)
    {
        lock (_gate) { if (_knownHosts.TryGetValue(id, out var k)) k.LastSeenUtc = DateTimeOffset.UtcNow; else return; }
        _ = _db.WriteAsync((c, tx) => Database.Exec(c, "UPDATE known_hosts SET last_seen_utc = $t WHERE id = $id;", tx, ("$t", DateTimeOffset.UtcNow.Iso()), ("$id", id.ToString())));
    }

    public void DeleteKnownHosts(IReadOnlyCollection<Guid> ids)
    {
        _db.Write((c, tx) => { foreach (var id in ids) Database.Exec(c, "DELETE FROM known_hosts WHERE id = $id;", tx, ("$id", id.ToString())); });
        lock (_gate) foreach (var id in ids) _knownHosts.Remove(id);
        Raise(DataKind.KnownHosts, ids.ToArray());
    }

    // ---------- App state (key/value) ----------
    public string? GetState(string key) => _db.Read(c => Database.Scalar(c, "SELECT value FROM app_state WHERE key = $k;", ("$k", key)) as string);

    public void SetState(string key, string value)
        => _db.Write((c, tx) => Database.Exec(c, "INSERT OR REPLACE INTO app_state (key, value) VALUES ($k, $v);", tx, ("$k", key), ("$v", value)));

    // ---------- helpers ----------
    private void Raise(DataKind kind, params Guid[] ids) => Changed?.Invoke(this, new DataChangedEventArgs(kind, ids));

    internal static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Json.Options);

    internal static T? FromJson<T>(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json, Json.Options); }
        catch (JsonException) { return default; }
    }
}
