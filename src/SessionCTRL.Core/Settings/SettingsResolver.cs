using System.Reflection;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Settings;

public enum SettingSourceKind { Global, Folder, Session }

public sealed record SettingSource(SettingSourceKind Kind, string Name, Guid? Id)
{
    public override string ToString() => Kind switch
    {
        SettingSourceKind.Global => "Global default",
        SettingSourceKind.Folder => $"Folder “{Name}”",
        _ => "This session",
    };
}

public sealed record ResolvedValue(PropertyInfo Property, object? Value, SettingSource Source);

/// <summary>
/// Resolves effective settings by layering global defaults → folder chain (root first) → session.
/// The most specific non-null value wins. <see cref="Guid.Empty"/> is an explicit "none".
/// </summary>
public sealed class SettingsResolver
{
    private readonly Func<SettingsBag> _globalDefaults;
    private readonly Func<Guid, Folder?> _folderLookup;

    public SettingsResolver(Func<SettingsBag> globalDefaults, Func<Guid, Folder?> folderLookup)
    {
        _globalDefaults = globalDefaults;
        _folderLookup = folderLookup;
    }

    /// <summary>Returns the folder chain from root to the given folder. Cycles are broken defensively.</summary>
    public IReadOnlyList<Folder> GetFolderChain(Guid? folderId)
    {
        var chain = new List<Folder>();
        var seen = new HashSet<Guid>();
        var current = folderId;
        while (current is { } id && seen.Add(id))
        {
            var folder = _folderLookup(id);
            if (folder == null) break;
            chain.Add(folder);
            current = folder.ParentId;
        }
        chain.Reverse();
        return chain;
    }

    public SettingsBag Resolve(Session session) => Resolve(session.FolderId, session.Settings);

    public SettingsBag Resolve(Guid? folderId, SettingsBag? own)
    {
        var layers = BuildLayers(folderId, own);
        var result = new SettingsBag();
        foreach (var prop in SettingsBag.Properties)
        {
            prop.SetValue(result, Normalize(ResolveProperty(prop, layers).Value));
        }
        return result;
    }

    /// <summary>Resolves the parent (inherited) value of each property, ignoring the bag's own values.</summary>
    public IReadOnlyDictionary<string, ResolvedValue> ResolveInherited(Guid? folderId)
        => SettingsBag.Properties.ToDictionary(p => p.Name, p => ResolveProperty(p, BuildLayers(folderId, null)));

    public IReadOnlyDictionary<string, ResolvedValue> ResolveDetailed(Guid? folderId, SettingsBag? own)
    {
        var layers = BuildLayers(folderId, own);
        return SettingsBag.Properties.ToDictionary(p => p.Name, p => ResolveProperty(p, layers));
    }

    private List<(SettingsBag Bag, SettingSource Source)> BuildLayers(Guid? folderId, SettingsBag? own)
    {
        var layers = new List<(SettingsBag, SettingSource)>
        {
            (_globalDefaults(), new SettingSource(SettingSourceKind.Global, "Global", null)),
        };
        foreach (var folder in GetFolderChain(folderId))
            layers.Add((folder.Defaults, new SettingSource(SettingSourceKind.Folder, folder.Name, folder.Id)));
        if (own != null)
            layers.Add((own, new SettingSource(SettingSourceKind.Session, "Session", null)));
        return layers;
    }

    private static ResolvedValue ResolveProperty(PropertyInfo prop, List<(SettingsBag Bag, SettingSource Source)> layers)
    {
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            var value = prop.GetValue(layers[i].Bag);
            if (value != null) return new ResolvedValue(prop, value, layers[i].Source);
        }
        return new ResolvedValue(prop, null, layers[0].Source);
    }

    private static object? Normalize(object? value) => value is Guid g && g == Guid.Empty ? null : value;
}
