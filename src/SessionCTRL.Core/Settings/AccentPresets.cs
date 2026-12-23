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
            AppColorScheme.Sunrise => new[] { ("Apricot", "#D9652B"), ("Gold", "#C98A2E"), ("Coral", "#E0604E"), ("Terracotta", "#B5533C"), ("Olive", "#6E8B3D"), ("Plum", "#8A4F9E") },
            AppColorScheme.Rosewater => new[] { ("Berry", "#C23B63"), ("Coral", "#E0607E"), ("Orchid", "#B45CC7"), ("Periwinkle", "#6C6FE0"), ("Teal", "#2F9CB8"), ("Amber", "#C98A2E") },
            AppColorScheme.Glacier => new[] { ("Glacier", "#0B7FD1"), ("Deep blue", "#1F58C7"), ("Teal", "#0E8FA8"), ("Pine", "#0F8A77"), ("Violet", "#6A56D6"), ("Slate", "#4F6D8A") },
            AppColorScheme.Seafoam => new[] { ("Seafoam", "#0B8C86"), ("Lagoon", "#1D8FC7"), ("Jade", "#0F8A77"), ("Cobalt", "#2D6CDF"), ("Violet", "#6A56D6"), ("Coral", "#D96252") },
            AppColorScheme.Buttercream => new[] { ("Honey", "#B7791F"), ("Caramel", "#A9662A"), ("Olive", "#748B2E"), ("Terracotta", "#B5533C"), ("Lagoon", "#2F8F9D"), ("Plum", "#8A4F9E") },
            AppColorScheme.Orchid => new[] { ("Orchid", "#8E44D0"), ("Violet", "#6A56D6"), ("Fuchsia", "#C14BB8"), ("Rose", "#C24B78"), ("Ocean", "#2E86AB"), ("Amber", "#C08A2E") },
            AppColorScheme.Cloud => new[] { ("Steel", "#3F6B8A"), ("Blue", "#2B6CB0"), ("Teal", "#0E8A8A"), ("Violet", "#6A56D6"), ("Rose", "#B24B6C"), ("Amber", "#B07A28") },
            AppColorScheme.Terracotta => new[] { ("Terracotta", "#B5533C"), ("Brick", "#C04A32"), ("Amber", "#C98A2E"), ("Olive", "#6E8B3D"), ("Lagoon", "#2F8F9D"), ("Iris", "#7A5CC7") },
            AppColorScheme.Monochrome => new[] { ("White", "#FFFFFF"), ("Pearl", "#E6E6E6"), ("Silver", "#CFCFCF"), ("Ash", "#ADADAD"), ("Slate", "#8C8C8C"), ("Graphite", "#6E6E6E") },
            AppColorScheme.Frost => new[] { ("Light blue", "#3380C4"), ("Sky", "#5FA8E0"), ("Steel", "#4A7FA8"), ("Cool gray", "#6B7C8C"), ("Slate", "#4B5563"), ("Ice", "#7CB8EA") },
            AppColorScheme.PureWhite => new[] { ("Ink", "#111827"), ("Black", "#000000"), ("Graphite", "#374151"), ("Charcoal", "#4B5563"), ("Steel", "#64748B"), ("Slate", "#0F172A") },
            _ => dark
                ? new[] { ("Blue", "#4C8DFF"), ("Teal", "#22C1C3"), ("Mint", "#3FC98A"), ("Violet", "#B884FF"), ("Amber", "#FF9A3D"), ("Rose", "#FF6B9A") }
                : new[] { ("Blue", "#1F74DB"), ("Jade", "#0F8A77"), ("Violet", "#6A56D6"), ("Rose", "#C24B78"), ("Copper", "#B85A26"), ("Lagoon", "#2F8F9D") },
        };
        foreach (var (name, hex) in colors)
            list.Add(new AccentPreset(name, hex));
        return list;
    }
}
