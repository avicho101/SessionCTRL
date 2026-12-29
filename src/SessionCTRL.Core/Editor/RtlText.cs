namespace SessionCTRL.Core.Editor;

public enum TextDirection
{
    Ltr,
    Rtl,
}

/// <summary>
/// Unicode bidi helpers used by the built-in text editor's "Auto (per line)" direction mode: each line gets its
/// own base direction from the first strong character (the same rule CSS <c>dir="auto"</c> uses), so Hebrew and
/// mixed Hebrew/English text, code comments and configuration values display correctly without changing the file.
/// </summary>
public static class RtlText
{
    public static bool IsRtlStrong(char c)
    {
        // Hebrew and Arabic letters and marks, presentation forms, and the explicit RTL formatting controls.
        return c is (>= '\u0590' and <= '\u05FF')     // Hebrew
            or (>= '\u0600' and <= '\u06FF')          // Arabic
            or (>= '\u0700' and <= '\u074F')          // Syriac
            or (>= '\u0750' and <= '\u077F')          // Arabic supplement
            or (>= '\u0780' and <= '\u07BF')          // Thaana / NKo
            or (>= '\u07C0' and <= '\u08FF')          // NKo, Samaritan, Arabic extended
            or (>= '\uFB1D' and <= '\uFDFF')          // Hebrew/Arabic presentation forms
            or (>= '\uFE70' and <= '\uFEFF')          // Arabic presentation forms-B
            or '\u200F'                              // Right-to-left mark
            or '\u202B' or '\u202E' or '\u2067' or '\u2069';
    }

    public static bool IsLtrStrong(char c)
    {
        if (IsRtlStrong(c)) return false;
        if (c is '\u200E' or '\u202A' or '\u202C' or '\u202D' or '\u2066' or '\u2068') return true;
        return char.IsLetter(c);
    }

    /// <summary>Base direction of one line: first strong character wins; lines with no strong characters default to LTR.</summary>
    public static TextDirection DetectBaseDirection(string? line)
        => string.IsNullOrEmpty(line) ? TextDirection.Ltr : DetectBaseDirection(line.AsSpan());

    public static TextDirection DetectBaseDirection(ReadOnlySpan<char> line)
    {
        foreach (var c in line)
        {
            if (IsRtlStrong(c)) return TextDirection.Rtl;
            if (IsLtrStrong(c)) return TextDirection.Ltr;
        }
        return TextDirection.Ltr;
    }

    /// <summary>Per-line base direction for a document (accepts CRLF, LF or CR line endings).</summary>
    public static IReadOnlyList<TextDirection> DetectLineDirections(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new[] { TextDirection.Ltr };
        var lines = new List<TextDirection>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n' && text[i] != '\r') continue;
            lines.Add(DetectBaseDirection(text.AsSpan(start, i - start)));
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        lines.Add(DetectBaseDirection(text.AsSpan(start)));
        return lines;
    }

    /// <summary>True when the text contains any Hebrew/Arabic letter or RTL control character.</summary>
    public static bool ContainsRtl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text)
            if (IsRtlStrong(c)) return true;
        return false;
    }

    public static string Label(TextDirection direction) => direction == TextDirection.Rtl ? "RTL" : "LTR";
}
