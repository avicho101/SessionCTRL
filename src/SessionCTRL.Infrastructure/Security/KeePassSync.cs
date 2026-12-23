using DgNet.Keepass;
using SessionCTRL.Core.Vault;

namespace SessionCTRL.Infrastructure.Security;

/// <summary>One SessionCTRL password credential to write into a KeePass database. Password is null when no secret is stored.</summary>
public sealed record KeePassSyncItem(
    Guid Id,
    string Name,
    string? Username,
    string? Password,
    string? Url,
    string? Notes,
    string? Folder,
    IReadOnlyList<string> Tags,
    bool IsFavorite,
    string? KeePassUuid);

public sealed class KeePassSyncResult
{
    public bool DatabaseCreated { get; set; }
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int GroupsCreated { get; set; }
    public Dictionary<Guid, string> Links { get; } = new();
    public List<KeePassEntry> NewEntries { get; } = new();
}

/// <summary>
/// Writes SessionCTRL password credentials into a KeePass (.kdbx, KDBX 3.x/4.x) database:
/// adds new entries, updates linked entries (by UUID, SessionCTRL.Id custom field or same title + user name),
/// maps folder paths to groups, tags to KeePass tags, favorite to a custom field, and optionally returns
/// unmatched KeePass entries so they can be imported back (two-way sync).
/// The original database is replaced atomically after saving a valid temporary copy; the previous file is
/// kept as &lt;database&gt;.sessionctrl.bak. Entries and groups are never deleted.
/// </summary>
public static class KeePassSync
{
    public const string IdField = "SessionCTRL.Id";
    public const string FavoriteField = "SessionCTRL.Favorite";
    public const string TagsField = "SessionCTRL.Tags";

    public static KeePassSyncResult Sync(
        string path,
        string password,
        string? keyFile,
        IReadOnlyList<KeePassSyncItem> items,
        bool createIfMissing,
        bool importNewEntries)
    {
        var targetPath = (path ?? "").Trim().Trim('"');
        if (targetPath.Length == 0) throw new InvalidDataException("Choose a KeePass database file (.kdbx).");
        var fullPath = Path.GetFullPath(targetPath);
        var keyPath = string.IsNullOrWhiteSpace(keyFile) ? null : keyFile.Trim().Trim('"');
        if (keyPath != null && !File.Exists(keyPath)) throw new FileNotFoundException("The KeePass key file was not found.", keyPath);
        var existed = File.Exists(fullPath);
        if (!existed && !createIfMissing)
            throw new FileNotFoundException("The KeePass database was not found. Enable \"Create a new database\" to create it.", fullPath);
        if (!existed && string.IsNullOrWhiteSpace(password))
            throw new InvalidDataException("Enter a master password to create the new KeePass database.");
        if (!existed)
        {
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        }

        var result = new KeePassSyncResult { DatabaseCreated = !existed };
        Database? db = null;
        string? temp = null;
        try
        {
            string? openError = null;
            try
            {
                db = !existed
                    ? (keyPath != null ? Database.Create(password, keyPath) : Database.Create(password))
                    : (keyPath != null ? Database.Open(fullPath, password ?? "", keyPath) : Database.Open(fullPath, password ?? ""));
            }
            catch (Exception ex)
            {
                openError = ex.Message;
            }
            if (db == null)
                throw new InvalidDataException(!existed
                    ? "Could not create the KeePass database. Check the destination folder and key file. " + openError
                    : "Could not open the KeePass database. Check the master password and optional key file. " + openError);

            var recycle = db.IsRecycleBinEnabled() ? db.GetRecycleBin() : null;
            var existing = new List<EntryInfo>();
            Collect(db.RootGroup, "", isRoot: true, recycle, existing);

            var byUuid = new Dictionary<string, EntryInfo>(StringComparer.OrdinalIgnoreCase);
            var bySessionId = new Dictionary<string, EntryInfo>(StringComparer.OrdinalIgnoreCase);
            var byTitleUser = new Dictionary<string, Queue<EntryInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var info in existing)
            {
                var uuid = info.Entry.Uuid.ToString("D");
                if (!byUuid.ContainsKey(uuid)) byUuid[uuid] = info;
                var sid = GetCustom(info.Entry, IdField);
                if (!string.IsNullOrWhiteSpace(sid)) bySessionId[sid.Trim()] = info;
                var key = TitleUserKey(info.Entry.Title, info.Entry.UserName);
                if (key.Length > 0)
                {
                    if (!byTitleUser.TryGetValue(key, out var queue)) byTitleUser[key] = queue = new Queue<EntryInfo>();
                    queue.Enqueue(info);
                }
            }

            var used = new HashSet<Guid>();
            foreach (var item in items)
            {
                var wantedUuid = NormalizeUuid(item.KeePassUuid);
                EntryInfo? match = null;
                if (wantedUuid != null && byUuid.TryGetValue(wantedUuid, out var byLink) && !used.Contains(byLink.Entry.Uuid)) match = byLink;
                if (match == null && bySessionId.TryGetValue(item.Id.ToString("D"), out var byId) && !used.Contains(byId.Entry.Uuid)) match = byId;
                if (match == null)
                {
                    var key = TitleUserKey(item.Name, item.Username);
                    if (key.Length > 0 && byTitleUser.TryGetValue(key, out var queue))
                    {
                        while (queue.Count > 0 && used.Contains(queue.Peek().Entry.Uuid)) queue.Dequeue();
                        if (queue.Count > 0) match = queue.Peek();
                    }
                }

                var title = Truncate((item.Name ?? "").Trim(), 200);
                var userName = Truncate((item.Username ?? "").Trim(), 256);
                var url = Truncate((item.Url ?? "").Trim(), 2000);
                var notes = item.Notes ?? "";
                var tags = string.Join(";", TagList.Parse(string.Join(",", item.Tags ?? Array.Empty<string>())));
                var favorite = item.IsFavorite ? "true" : "false";
                var sessionId = item.Id.ToString("D");

                if (match == null)
                {
                    if (title.Length == 0) title = "Unnamed credential";
                    var target = EnsureGroup(db, item.Folder, recycle, result);
                    var entry = new Entry
                    {
                        Title = title,
                        UserName = userName,
                        Password = item.Password ?? "",
                        Url = url,
                        Notes = notes,
                        Tags = tags,
                    };
                    SetCustom(entry, IdField, sessionId);
                    SetCustom(entry, FavoriteField, favorite);
                    SetCustom(entry, TagsField, tags);
                    target.AddEntry(entry);
                    used.Add(entry.Uuid);
                    result.Links[item.Id] = entry.Uuid.ToString("D");
                    result.Added++;
                    continue;
                }

                used.Add(match.Entry.Uuid);
                result.Links[item.Id] = match.Entry.Uuid.ToString("D");
                var existingEntry = match.Entry;
                var changed = !string.Equals((existingEntry.Title ?? "").Trim(), title, StringComparison.Ordinal)
                              || !string.Equals((existingEntry.UserName ?? "").Trim(), userName, StringComparison.Ordinal)
                              || (item.Password != null && !string.Equals(existingEntry.Password ?? "", item.Password, StringComparison.Ordinal))
                              || !string.Equals((existingEntry.Url ?? "").Trim(), url, StringComparison.Ordinal)
                              || !string.Equals(existingEntry.Notes ?? "", notes, StringComparison.Ordinal)
                              || !string.Equals(existingEntry.Tags ?? "", tags, StringComparison.Ordinal)
                              || !string.Equals(GetCustom(existingEntry, IdField), sessionId, StringComparison.Ordinal)
                              || !string.Equals(GetCustom(existingEntry, FavoriteField), favorite, StringComparison.Ordinal)
                              || !string.Equals(GetCustom(existingEntry, TagsField), tags, StringComparison.Ordinal);
                Group? targetGroup = null;
                if (!string.IsNullOrWhiteSpace(item.Folder))
                {
                    targetGroup = EnsureGroup(db, item.Folder, recycle, result);
                    if (!ReferenceEquals(existingEntry.ParentGroup, targetGroup)) changed = true;
                }
                if (!changed)
                {
                    result.Unchanged++;
                    continue;
                }
                existingEntry.Update(e =>
                {
                    if (title.Length > 0) e.Title = title;
                    e.UserName = userName;
                    if (item.Password != null) e.Password = item.Password;
                    e.Url = url;
                    e.Notes = notes;
                    e.Tags = tags;
                    SetCustom(e, IdField, sessionId);
                    SetCustom(e, FavoriteField, favorite);
                    SetCustom(e, TagsField, tags);
                });
                if (targetGroup != null && !ReferenceEquals(existingEntry.ParentGroup, targetGroup)) existingEntry.MoveTo(targetGroup);
                result.Updated++;
            }

            if (importNewEntries)
            {
                foreach (var info in existing)
                {
                    if (used.Contains(info.Entry.Uuid)) continue;
                    result.NewEntries.Add(KeePassReader.Snapshot(info.Entry, info.GroupPath));
                }
            }

            var dir = Path.GetDirectoryName(fullPath) ?? ".";
            temp = Path.Combine(dir, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            db.SaveAs(temp);
            db.Dispose();
            db = null;
            if (existed)
            {
                var backup = fullPath + ".sessionctrl.bak";
                try { if (File.Exists(backup)) File.Delete(backup); } catch (IOException) { /* Replace overwrites it below or reports a clear error */ }
                try
                {
                    File.Replace(temp, fullPath, backup, ignoreMetadataErrors: true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Copy(fullPath, backup, overwrite: true);
                    File.Move(temp, fullPath, overwrite: true);
                }
                catch (IOException ex)
                {
                    throw new IOException("Could not replace the KeePass database. Close KeePass / KeePassXC (or any program using the file) and try again. " + ex.Message, ex);
                }
            }
            else
            {
                File.Move(temp, fullPath, overwrite: true);
            }
            temp = null;
            return result;
        }
        finally
        {
            db?.Dispose();
            if (temp != null)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            }
        }
    }

    private sealed record EntryInfo(Entry Entry, string GroupPath);

    private static void Collect(Group group, string groupPath, bool isRoot, Group? recycle, List<EntryInfo> target)
    {
        if (!isRoot && KeePassReader.IsRecycleBin(group, recycle)) return;
        foreach (var entry in group.Entries) target.Add(new EntryInfo(entry, groupPath));
        foreach (var sub in group.Groups)
        {
            var name = (sub.Name ?? "").Trim();
            var path = isRoot ? name : (groupPath.Length == 0 ? name : groupPath + "/" + name);
            Collect(sub, path, isRoot: false, recycle, target);
        }
    }

    private static Group EnsureGroup(Database db, string? folder, Group? recycle, KeePassSyncResult result)
    {
        var parts = (folder ?? "").Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var current = db.RootGroup;
        foreach (var raw in parts)
        {
            var name = Truncate(raw, 200);
            if (name.Length == 0) continue;
            var next = current.Groups.FirstOrDefault(g => !KeePassReader.IsRecycleBin(g, recycle) && string.Equals((g.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (next == null)
            {
                next = new Group { Name = name };
                current.AddGroup(next);
                result.GroupsCreated++;
            }
            current = next;
        }
        return current;
    }

    private static string TitleUserKey(string? title, string? user)
        => ((title ?? "").Trim() + "\u001f" + (user ?? "").Trim()).ToLowerInvariant();

    private static string? NormalizeUuid(string? value)
        => Guid.TryParse((value ?? "").Trim(), out var g) ? g.ToString("D") : null;

    private static string? GetCustom(Entry entry, string key)
    {
        foreach (var pair in entry.Strings)
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                return pair.Value?.Value ?? "";
        return null;
    }

    private static void SetCustom(Entry entry, string key, string value)
    {
        if (entry.Strings.TryGetValue(key, out var existing) && existing != null)
        {
            existing.Value = value;
            return;
        }
        entry.Strings[key] = new EntryString { Value = value, Protected = false };
    }

    private static string Truncate(string? value, int max)
    {
        value ??= "";
        return value.Length <= max ? value : value[..max];
    }
}
