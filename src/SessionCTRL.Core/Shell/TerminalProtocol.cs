using System.Text;
using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Shell;

/// <summary>Parses OSC 7 ("file://host/path") working-directory reports sent by remote shells.</summary>
public static class Osc7
{
    public static string? ParseDirectory(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        var text = data.Trim();
        if (!text.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = text[7..];
        var slash = rest.IndexOf('/');
        if (slash < 0) return null;
        var path = rest[slash..];
        if (path.Length == 0) return null;
        try { path = Uri.UnescapeDataString(path); } catch (UriFormatException) { }
        // Windows drive paths arrive as /C:/folder from some shells; show C:/folder.
        if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':') path = path[1..];
        return path.Length > 1024 ? path[..1024] : path;
    }
}

public enum ClipboardRequestKind
{
    Invalid,
    Query,
    Set,
    TooLarge,
}

/// <summary>A parsed OSC 52 clipboard escape sequence: selection ("c", "p", ...), optional text and validity.</summary>
public sealed record Osc52ClipboardRequest(ClipboardRequestKind Kind, string Selection, string Text);

/// <summary>Parses OSC 52 clipboard writes. Reads ("?") are recognised so the host can always deny them.</summary>
public static class Osc52Protocol
{
    public const int MaxTextBytes = 64 * 1024;
    public const string DefaultSelection = "c";

    public static Osc52ClipboardRequest Parse(string? data)
    {
        var raw = data ?? "";
        var semi = raw.IndexOf(';');
        if (semi < 0) return new(ClipboardRequestKind.Invalid, DefaultSelection, "");
        var selection = raw[..semi].Trim();
        if (selection.Length == 0) selection = DefaultSelection;
        var payload = raw[(semi + 1)..].Trim();
        if (payload == "?") return new(ClipboardRequestKind.Query, selection, "");
        if (payload.Length == 0) return new(ClipboardRequestKind.Set, selection, "");
        // Base64 grows data by 4/3; reject obviously oversized payloads before allocating.
        if (payload.Length > MaxTextBytes * 2 + 8) return new(ClipboardRequestKind.TooLarge, selection, "");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(payload); }
        catch (FormatException) { return new(ClipboardRequestKind.Invalid, selection, ""); }
        if (bytes.Length > MaxTextBytes) return new(ClipboardRequestKind.TooLarge, selection, "");
        return new(ClipboardRequestKind.Set, selection, Encoding.UTF8.GetString(bytes));
    }
}

public enum Osc52Decision
{
    Ignore,
    Confirm,
    Allow,
}

/// <summary>Applies the configured OSC 52 policy. Clipboard reads and malformed or oversized writes are always ignored.</summary>
public static class Osc52PolicyRules
{
    public static Osc52Decision Decide(Osc52Policy policy, Osc52ClipboardRequest request)
    {
        if (request.Kind != ClipboardRequestKind.Set) return Osc52Decision.Ignore;
        return policy switch
        {
            Osc52Policy.Allow => Osc52Decision.Allow,
            Osc52Policy.Ask => Osc52Decision.Confirm,
            _ => Osc52Decision.Ignore,
        };
    }
}
