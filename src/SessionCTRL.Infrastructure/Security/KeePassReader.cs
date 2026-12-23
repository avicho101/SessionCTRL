using DgNet.Keepass;
using SessionCTRL.Core.Vault;

namespace SessionCTRL.Infrastructure.Security;

/// <summary>One entry read from a KeePass (.kdbx) database. The password is only kept in memory for the import.</summary>
public sealed record KeePassEntry(
    string Title,
    string UserName,
    string Password,
    string Url,
    string Notes,
    string GroupPath,
    string? Host = null,
    string Uuid = "",
    IReadOnlyList<string>? Tags = null,
    bool IsFavorite = false);

/// <summary>
/// Reads entries from KeePass / KeePassXC KDBX databases (KDBX 3.x and 4.x, master password and optional key file)
/// through the MIT-licensed DgNet.Keepass library. Linking data written by SessionCTRL
/// (Uuid, tags, favorite custom field) is preserved so later syncs update the same entry.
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
        if (!isRoot && IsRecycleBin(group, recycle)) return;
        foreach (var e in group.Entries)
            entries.Add(Snapshot(e, groupPath));
        foreach (var sub in group.Groups)
        {
            var name = (sub.Name ?? "").Trim();
            var path = isRoot ? name : (groupPath.Length == 0 ? name : groupPath + "/" + name);
            Walk(sub, path, isRoot: false, recycle, entries);
        }
    }

    internal static bool IsRecycleBin(Group group, Group? recycle)
        => recycle != null && (ReferenceEquals(group, recycle) || group.Uuid == recycle.Uuid);

    /// <summary>Converts an open KeePass entry into a detached snapshot (used by import and two-way sync).</summary>
    internal static KeePassEntry Snapshot(Entry e, string groupPath)
    {
        var tagsText = (e.Tags ?? "").Trim();
        if (tagsText.Length == 0) tagsText = FindCustom(e, "SessionCTRL.Tags") ?? "";
        var tags = TagList.Parse(tagsText);
        var favorite = FindCustom(e, "SessionCTRL.Favorite");
        var isFavorite = favorite != null
                         && (favorite.Equals("true", StringComparison.OrdinalIgnoreCase) || favorite == "1" || favorite.Equals("yes", StringComparison.OrdinalIgnoreCase));
        return new KeePassEntry(
            (e.Title ?? "").Trim(),
            (e.UserName ?? "").Trim(),
            e.Password ?? "",
            (e.Url ?? "").Trim(),
            e.Notes ?? "",
            groupPath,
            FindCustom(e, "HostName", "Hostname", "Host", "Server", "IP"),
            e.Uuid.ToString("D"),
            tags,
            isFavorite);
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
