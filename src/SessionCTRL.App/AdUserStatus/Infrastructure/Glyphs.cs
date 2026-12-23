namespace ADUserStatus.Infrastructure;

/// <summary>Segoe Fluent Icons / MDL2 code points used from code (kept as numbers so they survive any editor).</summary>
public static class Glyphs
{
    private static string G(int code) => ((char)code).ToString();

    public static readonly string Check = G(0xE73E);
    public static readonly string Cancel = G(0xE711);
    public static readonly string Lock = G(0xE72E);
    public static readonly string Unlock = G(0xE785);
    public static readonly string Key = G(0xE8D7);
    public static readonly string Warning = G(0xE7BA);
    public static readonly string Info = G(0xE946);
    public static readonly string Calendar = G(0xE787);
    public static readonly string Moon = G(0xE708);
    public static readonly string Sun = G(0xE706);
}
