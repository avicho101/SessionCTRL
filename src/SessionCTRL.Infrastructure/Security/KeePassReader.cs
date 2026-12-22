using DgNet.Keepass;

namespace SessionCTRL.Infrastructure.Security;

/// <summary>One entry read from a KeePass (.kdbx) database. The password is only kept in memory for the import.</summary>
public sealed record KeePassEntry(string Title, string UserName, string Password, string Url, string Notes, string GroupPath, string? Host = null);

/// <summary>
/// Reads entries from KeePass / KeePassXC KDBX databases (KDBX 3.x and 4.x, master password and optional key file)
/// through the MIT-licensed DgNet.Keepass library. The database file is only read, never modified.
/// </summary>
public static class KeePassReader
{
    public static IReadOnlyList<KeePassEntry> Read(string path, string password, string? keyFile = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Choose a KeePass database file (.kdbx).");
        if (!File.Exists(path)) throw new FileNotFoundException("The KeePass database was not found.", path);
        var hasKeyFile = !string.IsNullOrWhiteSpace(keyFile);
        if (hasKeyFile && !File.Exists(keyFile)) throw new FileNotFoundException("The KeePass key file was not found.", keyFile);

        using var db = hasKeyFile
            ? Database.Open(path, password ?? "", keyFile!.Trim())
            : Database.Open(path, password ?? "");
        var entries = new List<KeePassEntry>();
        var recycle = db.IsRecycleBinEnabled() ? db.GetRecycleBin() : null;
        Walk(db.RootGroup, "", isRoot: true, recycle, entries);
        return entries;
    }

    private static void Walk(Group group, string groupPath, bool isRoot, Group? recycle, List<KeePassEntry> entries)
    {
        if (!isRoot && recycle != null && (ReferenceEquals(group, recycle) || string.Equals(group.Name, recycle.Name, StringComparison.Ordinal) && group.Entries.Count == recycle.Entries.Count && group.Groups.Count == recycle.Groups.Count))
            return;
        foreach (var e in group.Entries)
        {
            var host = FindCustom(e, "HostName", "Hostname", "Host", "Server", "IP");
            entries.Add(new KeePassEntry(
                (e.Title ?? "").Trim(),
                (e.UserName ?? "").Trim(),
                e.Password ?? "",
                (e.Url ?? "").Trim(),
                e.Notes ?? "",
                groupPath,
                host));
        }
        foreach (var sub in group.Groups)
        {
            var name = (sub.Name ?? "").Trim();
            var path = isRoot ? name : (groupPath.Length == 0 ? name : groupPath + "/" + name);
            Walk(sub, path, isRoot: false, recycle, entries);
        }
    }

    private static string? FindCustom(Entry entry, params string[] keys)
    {
        foreach (var key in keys)
        {
            foreach (var pair in entry.Strings)
            {
                if (!pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                var value = (pair.Value?.Value ?? "").Trim();
                if (value.Length > 0) return value;
            }
        }
        return null;
    }
}
