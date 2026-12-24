using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SessionCTRL.Core.Windows;

/// <summary>
/// Turns Windows PowerShell stderr/stdout into a readable one-line error. PowerShell writes serialized CLIXML
/// (<c>#&lt; CLIXML</c> followed by an <c>&lt;Objs&gt;</c> progress/error record) to redirected stderr, especially
/// for progress records such as "Preparing modules for first use."; taking the first raw line would only show
/// "#&lt; CLIXML" and also hide connectivity errors from the WinRM → SMB-agent fallback detector.
/// </summary>
public static class PowerShellErrorText
{
    private static readonly Regex EncodedChar = new(@"_x([0-9A-Fa-f]{4})_", RegexOptions.Compiled);

    public static string Clean(string? stderr, string? stdout, int exitCode)
    {
        var messages = new List<string>();
        foreach (var raw in new[] { stderr, stdout })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var message in Extract(raw!))
            {
                if (!messages.Contains(message, StringComparer.OrdinalIgnoreCase)) messages.Add(message);
            }
        }
        if (messages.Count == 0) return $"PowerShell exited with code {exitCode}.";
        return string.Join(" ", messages);
    }

    public static string Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        // Literal "_xNNNN_" sequences are escaped by PowerShell as "_x005F_xNNNN_"; decode the escape last.
        var sentinel = "\u0001";
        var value = text.Replace("_x005F_", sentinel).Replace("_x005f_", sentinel);
        value = EncodedChar.Replace(value, m => char.ConvertFromUtf32(Convert.ToInt32(m.Groups[1].Value, 16)));
        return value.Replace(sentinel, "_");
    }

    private static IEnumerable<string> Extract(string raw)
    {
        var text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var position = 0;
        while (position < text.Length)
        {
            var start = text.IndexOf("<Objs", position, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            var end = text.IndexOf("</Objs>", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) break;
            foreach (var line in PlainLines(text[position..start])) yield return line;
            foreach (var error in XmlMessages(text[start..(end + 7)])) yield return error;
            position = end + 7;
        }
        foreach (var line in PlainLines(text[position..])) yield return line;
    }

    private static IEnumerable<string> PlainLines(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#< CLIXML", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("<Objs", StringComparison.OrdinalIgnoreCase) || line.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)) continue;
            line = Normalize(Decode(line));
            if (line.Length > 0) yield return line;
        }
    }

    private static IEnumerable<string> XmlMessages(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml, LoadOptions.None); }
        catch (Exception) { yield break; }
        foreach (var element in doc.Descendants())
        {
            if (!string.Equals(element.Name.LocalName, "S", StringComparison.Ordinal)) continue;
            var stream = (string?)element.Attribute("S");
            if (stream is not ("Error" or "Warning")) continue;
            var message = Normalize(Decode(element.Value));
            if (message.Length > 0) yield return message;
        }
    }

    private static string Normalize(string text)
        => Regex.Replace(text, @"\s+", " ").Trim();
}
