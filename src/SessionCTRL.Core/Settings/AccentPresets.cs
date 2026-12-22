namespace SessionCTRL.Core.Settings;

/// <summary>A curated accent color offered as a one-click swatch next to the accent color setting.</summary>
public sealed record AccentPreset(string Name, string Hex, bool IsSchemeDefault = false);

/// <summary>Curated accent swatches tuned for each color scheme (and for the Standard light/dark palettes).</summary>
public static class AccentPresets
{
    public static IReadOnlyList<AccentPreset> For(AppColorScheme scheme, bool dark, string? schemeDefaultAccent = null)
    {
        var list = new List<AccentPreset>
        {
            new("Scheme accent", "", IsSchemeDefault: true),
        };
        var colors = scheme switch
        {
            AppColorScheme.MidnightBlue => new[] { ("Sky", "#2EA8FF"), ("Indigo", "#5B8CFF"), ("Violet", "#8B7CFF"), ("Teal", "#22C1C3"), ("Rose", "#FF6B9A"), ("Amber", "#F5B942") },
            AppColorScheme.GraphiteEmber => new[] { ("Ember", "#FF8A3D"), ("Gold", "#FFB547"), ("Coral", "#FF5C5C"), ("Orchid", "#E066FF"), ("Mint", "#4FD1C5"), ("Ice", "#9AD0FF") },
            AppColorScheme.Forest => new[] { ("Leaf", "#3FC98A"), ("Lime", "#B5D56A"), ("Teal", "#2EC4B6"), ("Honey", "#F4C95D"), ("Sky", "#6FB1FC"), ("Moss", "#7BD389") },
            AppColorScheme.Plum => new[] { ("Lilac", "#B884FF"), ("Fuchsia", "#E879F9"), ("Pink", "#FF7EB6"), ("Periwinkle", "#7C9CFF"), ("Aqua", "#4DD0E1"), ("Peach", "#FFB86B") },
            AppColorScheme.Arctic => new[] { ("Blue", "#1F74DB"), ("Teal", "#0E7FA8"), ("Pine", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Copper", "#B85A26") },
            AppColorScheme.Sandstone => new[] { ("Terracotta", "#B85A26"), ("Amber", "#C98A2E"), ("Olive", "#6E8B3D"), ("Lagoon", "#2F8F9D"), ("Burgundy", "#A34F7B"), ("Iris", "#7A5CC7") },
            AppColorScheme.Mint => new[] { ("Teal", "#0F8A77"), ("Lagoon", "#1D8FC7"), ("Cobalt", "#4C8DFF"), ("Iris", "#7A5CC7"), ("Berry", "#C24B78"), ("Honey", "#C08A2E") },
            AppColorScheme.Pearl => new[] { ("Indigo", "#4D5BD6"), ("Violet", "#6A56D6"), ("Ocean", "#0E7FA8"), ("Jade", "#0F8A77"), ("Rose", "#C24B78"), ("Copper", "#B85A26") },
            AppColorScheme.Blossom => new[] { ("Rose", "#C24B78"), ("Coral", "#E0607E"), ("Orchid", "#B45CC7"), ("Periwinkle", "#6C6FE0"), ("Teal", "#2F9CB8"), ("Amber", "#C98A2E") },
            AppColorScheme.Lavender => new[] { ("Violet", "#6A56D6"), ("Orchid", "#9B5DE5"), ("Rose", "#C24B78"), ("Ocean", "#2F8FB8"), ("Jade", "#0F8A77"), ("Honey", "#C98A2E") },
            AppColorScheme.Ocean => new[] { ("Ocean", "#0E7FA8"), ("Blue", "#1F74DB"), ("Pine", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Honey", "#C08A2E") },
            AppColorScheme.Sage => new[] { ("Sage", "#568A3A"), ("Jade", "#2F8F6B"), ("Ocean", "#2E86AB"), ("Olive", "#7A8B2E"), ("Clay", "#A36A2E"), ("Plum", "#8A5A9E") },
            AppColorScheme.MidnightSidebarLightWorkspace => new[] { ("Blue", "#1F7AE0"), ("Teal", "#0E7FA8"), ("Jade", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Copper", "#B85A26") },
            AppColorScheme.EmberSidebarSandWorkspace => new[] { ("Ember", "#C8642D"), ("Amber", "#B8862B"), ("Olive", "#6E8B3D"), ("Lagoon", "#2F8F9D"), ("Burgundy", "#A34F7B"), ("Iris", "#7A5CC7") },
            AppColorScheme.DaySidebarDarkWorkspace => dark
                ? new[] { ("Blue", "#4C8DFF"), ("Teal", "#22C1C3"), ("Mint", "#3FC98A"), ("Violet", "#B884FF"), ("Amber", "#FFB547"), ("Rose", "#FF6B9A") }
                : new[] { ("Blue", "#1F74DB"), ("Teal", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Copper", "#B85A26"), ("Ocean", "#2F8F9D") },
            _ => dark
                ? new[] { ("Blue", "#4C8DFF"), ("Teal", "#22C1C3"), ("Mint", "#3FC98A"), ("Violet", "#B884FF"), ("Amber", "#FF9A3D"), ("Rose", "#FF6B9A") }
                : new[] { ("Blue", "#1F74DB"), ("Jade", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Copper", "#B85A26"), ("Lagoon", "#2F8F9D") },
        };
        foreach (var (name, hex) in colors)
            list.Add(new AccentPreset(name, hex));
        return list;
    }
}
