using System.Text.Json;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Shortcuts;

namespace SessionCTRL.Core.ImportExport;

/// <summary>A portable export of the Links and Shortcuts deck, importable on another SessionCTRL installation.</summary>
public sealed class ShortcutExportDocument
{
    public const string FormatName = "sessionctrl-shortcuts";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? Application { get; set; }
    public List<ShortcutExportItem> Shortcuts { get; set; } = new();
}

/// <summary>One exported shortcut card. Icons and preview thumbnails travel inline as base64 PNG data so cards look the same on the other PC.</summary>
public sealed class ShortcutExportItem
{
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public ShortcutKind Kind { get; set; } = ShortcutKind.Url;
    public string? Description { get; set; }
    public string? Category { get; set; }
    public bool NameIsAuto { get; set; }
    public bool IsFavorite { get; set; }
    public int SortOrder { get; set; }
    public string? IconPngBase64 { get; set; }
    public string? ThumbnailPngBase64 { get; set; }
}

/// <summary>
/// Reads and writes the <c>sessionctrl-shortcuts</c> JSON format used by "Export all" in Links and Shortcuts and by
/// "Import…" on another machine. Imported data is treated as untrusted: names, categories and targets are normalised,
/// image data must be a PNG under the size limit, and the whole file is bounded.
/// </summary>
public static class ShortcutExportFormat
{
    public const int MaxImportBytes = 25 * 1024 * 1024;
    public const int MaxShortcuts = 5000;
    public const int MaxNameLength = 120;
    public const int MaxCategoryLength = 60;
    public const int MaxDescriptionLength = 1000;
    public const int MaxImageBytes = 2 * 1024 * 1024;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Builds an export document from saved shortcuts (in the order given).</summary>
    public static ShortcutExportDocument FromShortcuts(IEnumerable<Shortcut> shortcuts, string? application = null)
    {
        var doc = new ShortcutExportDocument { Application = application };
        foreach (var s in shortcuts)
        {
            doc.Shortcuts.Add(new ShortcutExportItem
            {
                Name = s.Name,
                Target = s.Target,
                Kind = s.Kind,
                Description = s.Description,
                Category = s.Category,
                NameIsAuto = s.NameIsAuto,
                IsFavorite = s.IsFavorite,
                SortOrder = s.SortOrder,
                IconPngBase64 = EncodeImage(s.IconPng),
                ThumbnailPngBase64 = EncodeImage(s.ThumbnailPng),
            });
        }
        return doc;
    }

    public static string Serialize(ShortcutExportDocument doc) => JsonSerializer.Serialize(doc, Json.Indented);

    /// <summary>True when the text is a Links and Shortcuts export (by its <c>format</c> marker). Never throws.</summary>
    public static bool LooksLikeShortcutsExport(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var d = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return d.RootElement.ValueKind == JsonValueKind.Object
                && d.RootElement.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String
                && f.GetString() == ShortcutExportDocument.FormatName;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Parses a Links and Shortcuts export, rejecting other files and newer formats with a clear message.</summary>
    public static ShortcutExportDocument Deserialize(string text)
    {
        if (text != null && text.Length > MaxImportBytes) throw new ExportFormatException("The file is too large to import (Links and Shortcuts exports are limited to 25 MB).");
        if (string.IsNullOrWhiteSpace(text)) throw new ExportFormatException("The file is empty.");
        if (!LooksLikeShortcutsExport(text))
        {
            // A damaged file that still carries the shortcuts format marker gets a precise error instead of the generic one.
            if (text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('{') && text.Contains(ShortcutExportDocument.FormatName, StringComparison.Ordinal))
            {
                try { using var _ = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
                catch (JsonException ex) { throw new ExportFormatException("The file is not a valid Links and Shortcuts export: " + ex.Message, ex); }
                throw new ExportFormatException("The file is not a SessionCTRL Links and Shortcuts export.");
            }
            if (NativeFormat.LooksLikeNativeExport(text))
                throw new ExportFormatException("This is a full SessionCTRL export. Links and Shortcuts are exported separately: open Links and Shortcuts and use Export all there.");
            throw new ExportFormatException("The file is not a SessionCTRL Links and Shortcuts export.");
        }
        ShortcutExportDocument? doc;
        try { doc = JsonSerializer.Deserialize<ShortcutExportDocument>(text, Json.Options); }
        catch (JsonException ex) { throw new ExportFormatException("The file is not a valid Links and Shortcuts export: " + ex.Message, ex); }
        if (doc == null || doc.Format != ShortcutExportDocument.FormatName) throw new ExportFormatException("The file is not a SessionCTRL Links and Shortcuts export.");
        if (doc.Version > ShortcutExportDocument.CurrentVersion) throw new ExportFormatException($"The file was created by a newer SessionCTRL (shortcuts format {doc.Version}).");
        doc.Shortcuts ??= new();
        if (doc.Shortcuts.Count > MaxShortcuts) throw new ExportFormatException($"The file contains too many shortcuts ({doc.Shortcuts.Count}; the limit is {MaxShortcuts}).");
        return doc;
    }

    /// <summary>
    /// Converts one exported item into a fresh <see cref="Shortcut"/> (new id, normalised text, decoded PNG icon/thumbnail).
    /// Returns null with an explanation in <paramref name="error"/> when the item is not usable.
    /// </summary>
    public static Shortcut? ToShortcut(ShortcutExportItem? item, out string? error)
    {
        error = null;
        if (item == null) { error = "Skipped an empty shortcut entry."; return null; }
        if (!Enum.IsDefined(item.Kind)) { error = $"Skipped “{ShortName(item.Name, item.Target)}”: unknown shortcut kind."; return null; }
        var target = (item.Target ?? "").Trim();
        if (target.Length == 0) { error = $"Skipped “{ShortName(item.Name, item.Target)}”: the target is empty."; return null; }

        string fallback;
        switch (item.Kind)
        {
            case ShortcutKind.Url:
                if (!ShortcutRules.TryNormalizeUrl(target, out var uri)) { error = $"Skipped “{ShortName(item.Name, target)}”: not a valid http(s) link."; return null; }
                target = uri.ToString();
                fallback = ShortcutRules.DefaultNameForUrl(uri);
                break;
            case ShortcutKind.Command:
                fallback = "Command";
                break;
            default:
                fallback = ShortcutRules.DefaultNameForPath(target);
                break;
        }

        var name = (item.Name ?? "").Trim();
        if (name.Length == 0) name = fallback;
        if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
        var category = ShortcutRules.NormalizeCategory(item.Category);
        var description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim();
        if (description is { Length: > MaxDescriptionLength }) description = description[..MaxDescriptionLength];

        var validation = ShortcutRules.Validate(item.Kind, name, target, category);
        if (validation != null) { error = $"Skipped “{ShortName(name, target)}”: {validation}"; return null; }

        return new Shortcut
        {
            Id = Guid.NewGuid(),
            Name = name,
            Target = target,
            Kind = item.Kind,
            Description = description,
            Category = category,
            NameIsAuto = item.NameIsAuto,
            IsFavorite = item.IsFavorite,
            IconPng = DecodeImage(item.IconPngBase64),
            ThumbnailPng = DecodeImage(item.ThumbnailPngBase64),
            CreatedUtc = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// A comparison key used to skip shortcuts that already exist (on this PC or earlier in the same import file):
    /// URLs compare without scheme case, trailing slash or fragment; paths and commands trim whitespace.
    /// </summary>
    public static string DuplicateKey(ShortcutKind kind, string? target)
    {
        var t = (target ?? "").Trim();
        switch (kind)
        {
            case ShortcutKind.Url:
                if (ShortcutRules.TryNormalizeUrl(t, out var uri))
                    return "url:" + uri.GetLeftPart(UriPartial.Path).TrimEnd('/').ToLowerInvariant() + uri.Query;
                return "url:" + t.ToLowerInvariant();
            case ShortcutKind.Command:
                return "cmd:" + t;
            default:
                return (kind == ShortcutKind.File ? "file:" : "folder:") + t.TrimEnd('\\', '/').ToLowerInvariant();
        }
    }

    private static string ShortName(string? name, string? target)
    {
        var n = string.IsNullOrWhiteSpace(name) ? target : name;
        n = (n ?? "").Trim();
        if (n.Length == 0) return "shortcut";
        return n.Length > 40 ? n[..40] + "…" : n;
    }

    private static string? EncodeImage(byte[]? bytes)
        => bytes is { Length: > 0 } && bytes.Length <= MaxImageBytes && IsPng(bytes) ? Convert.ToBase64String(bytes) : null;

    private static byte[]? DecodeImage(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        var text = base64.Trim();
        // Reject obviously oversized payloads before decoding.
        if (text.Length > (MaxImageBytes * 4 / 3) + 16) return null;
        try
        {
            var bytes = Convert.FromBase64String(text);
            return bytes.Length is > 0 and <= MaxImageBytes && IsPng(bytes) ? bytes : null;
        }
        catch (FormatException) { return null; }
    }

    private static bool IsPng(byte[] bytes)
    {
        if (bytes.Length < PngSignature.Length) return false;
        for (var i = 0; i < PngSignature.Length; i++) if (bytes[i] != PngSignature[i]) return false;
        return true;
    }
}
