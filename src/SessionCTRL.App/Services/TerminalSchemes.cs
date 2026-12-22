namespace SessionCTRL.App.Services;

public sealed record TerminalScheme(string Name, string Background, string Foreground, string Cursor, string Selection, string[] Ansi)
{
    public object ToXtermTheme() => new Dictionary<string, string>
    {
        ["background"] = Background, ["foreground"] = Foreground, ["cursor"] = Cursor, ["cursorAccent"] = Background,
        ["selectionBackground"] = Selection,
        ["black"] = Ansi[0], ["red"] = Ansi[1], ["green"] = Ansi[2], ["yellow"] = Ansi[3],
        ["blue"] = Ansi[4], ["magenta"] = Ansi[5], ["cyan"] = Ansi[6], ["white"] = Ansi[7],
        ["brightBlack"] = Ansi[8], ["brightRed"] = Ansi[9], ["brightGreen"] = Ansi[10], ["brightYellow"] = Ansi[11],
        ["brightBlue"] = Ansi[12], ["brightMagenta"] = Ansi[13], ["brightCyan"] = Ansi[14], ["brightWhite"] = Ansi[15],
    };
}

/// <summary>Original terminal color schemes shipped with SessionCTRL.</summary>
public static class TerminalSchemes
{
    public static IReadOnlyList<TerminalScheme> All { get; } = new[]
    {
        new TerminalScheme("SessionCTRL Night", "#0F1117", "#DDE3EC", "#6FB3FF", "#3A4A6B",
            new[] { "#1B1F27", "#F0645A", "#53C68C", "#E3B341", "#5E9BFF", "#C384F5", "#3FC1B0", "#C9D1DC",
                    "#5B6474", "#FF8178", "#7BDCA8", "#F3CD6B", "#8DB8FF", "#D9A8FF", "#6FDCCD", "#F5F7FA" }),
        new TerminalScheme("SessionCTRL Day", "#FBFBFC", "#20242C", "#2F6FE4", "#C6D7F5",
            new[] { "#20242C", "#C8352B", "#1E8A52", "#9A6400", "#2F5FD0", "#8E3FC4", "#13897C", "#C5CAD3",
                    "#5D6573", "#E0483D", "#27A564", "#B57A00", "#4A7BEA", "#A659D8", "#1BA393", "#F2F4F7" }),
        new TerminalScheme("Paper", "#FAF8F2", "#2B2A26", "#1E6B52", "#CFE3DA",
            new[] { "#2B2A26", "#B23A3A", "#2E7D4F", "#9A6B00", "#2F5BB7", "#8A3FA0", "#1B7F86", "#C9C6BC",
                    "#6B685E", "#D9534F", "#3B9A63", "#B8860B", "#4676D8", "#A45CB8", "#2C9AA2", "#F2F0E8" }),
        new TerminalScheme("Breeze", "#F7F9FC", "#1F2933", "#0E7FA8", "#C9E0EE",
            new[] { "#1F2933", "#C0392B", "#1E8A52", "#9A6B00", "#1F6FD1", "#8E44AD", "#0E7C9E", "#D5DCE4",
                    "#64707D", "#E04B3B", "#2BA866", "#B8860B", "#3C8AE8", "#A969C9", "#2A9FBE", "#F5F8FB" }),
        new TerminalScheme("Ember", "#17120F", "#EADBCB", "#FF9B4A", "#5A3A25",
            new[] { "#231A15", "#E8594B", "#9CC46A", "#E9B04C", "#6C9BD2", "#C98BC4", "#6BC3B3", "#D9C7B4",
                    "#6A574A", "#FF7C6B", "#B7DE86", "#FFCB6E", "#8FB8EA", "#E3A8DE", "#8EE0D1", "#FFF4E8" }),
        new TerminalScheme("Glacier", "#0E1A22", "#D3E6F0", "#7FD6FF", "#24506A",
            new[] { "#14242E", "#EF6F7A", "#5FD3A3", "#E6D27A", "#5CB0F0", "#B89CF2", "#57D7E0", "#BFD3DE",
                    "#4D6878", "#FF8F98", "#86E8BF", "#F4E49C", "#86C9FA", "#D0BAFA", "#83E9F0", "#F1F8FC" }),
        new TerminalScheme("Midnight", "#08112A", "#D6E4FA", "#38B6FF", "#1E3F78",
            new[] { "#101C3B", "#F2667A", "#4FD39A", "#E8C15A", "#4C9DFF", "#B98CFF", "#3CCFE0", "#C3D2EA",
                    "#4E6290", "#FF8B9B", "#7BE6B6", "#F6D884", "#7FBBFF", "#D2B2FF", "#74E2EE", "#F3F7FF" }),
        new TerminalScheme("Contrast", "#000000", "#FFFFFF", "#FFFF00", "#1A56C8",
            new[] { "#000000", "#FF5555", "#55FF55", "#FFFF55", "#7FA8FF", "#FF77FF", "#55FFFF", "#E5E5E5",
                    "#9A9A9A", "#FF8888", "#88FF88", "#FFFF99", "#A8C4FF", "#FF9FFF", "#99FFFF", "#FFFFFF" }),
    };

    /// <summary>Soft blue background used by the embedded PowerShell console and script editor (neither dark nor white).</summary>
    public static TerminalScheme Mist { get; } = new("SessionCTRL Mist", "#DDE9F4", "#16202B", "#1F5FBF", "#9FC2E6",
        new[] { "#16202B", "#B42318", "#166534", "#855700", "#1D4ED8", "#7E22CE", "#0E7490", "#64748B",
                "#475569", "#DC2626", "#15803D", "#A16207", "#2563EB", "#9333EA", "#0891B2", "#0F172A" });

    public static TerminalScheme Get(string? name, bool darkUi)
    {
        if (string.Equals(name, Mist.Name, StringComparison.OrdinalIgnoreCase)) return Mist;
        return All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) ?? (darkUi ? All[0] : All[1]);
    }
}
