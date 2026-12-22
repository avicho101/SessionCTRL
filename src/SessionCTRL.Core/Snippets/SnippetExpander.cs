using System.Text;
using System.Text.RegularExpressions;

namespace SessionCTRL.Core.Snippets;

public sealed record SnippetPrompt(string Label, bool IsSecret, string Token);

/// <summary>
/// Expands snippet variables. Built-ins: {host} {port} {user} {session} {date} {time}.
/// Prompts: {prompt:Label} asks for a value; {secret:Label} asks with a masked input that is never logged or stored.
/// Use {{ and }} for literal braces.
/// </summary>
public static partial class SnippetExpander
{
    [GeneratedRegex(@"\{\{|\}\}|\{(?<name>[a-zA-Z]+)(:(?<arg>[^{}]{1,80}))?\}")]
    private static partial Regex TokenRegex();

    public static IReadOnlyList<SnippetPrompt> GetPrompts(string body)
    {
        var list = new List<SnippetPrompt>();
        foreach (Match m in TokenRegex().Matches(body))
        {
            var name = m.Groups["name"].Value.ToLowerInvariant();
            if (name is "prompt" or "secret")
            {
                var label = m.Groups["arg"].Success ? m.Groups["arg"].Value.Trim() : "Value";
                if (list.All(p => p.Token != m.Value)) list.Add(new SnippetPrompt(label, name == "secret", m.Value));
            }
        }
        return list;
    }

    public static string Expand(string body, IReadOnlyDictionary<string, string> variables, IReadOnlyDictionary<string, string>? promptValues = null)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match m in TokenRegex().Matches(body))
        {
            sb.Append(body, last, m.Index - last);
            last = m.Index + m.Length;
            if (m.Value == "{{") { sb.Append('{'); continue; }
            if (m.Value == "}}") { sb.Append('}'); continue; }
            var name = m.Groups["name"].Value.ToLowerInvariant();
            if (name is "prompt" or "secret")
            {
                sb.Append(promptValues != null && promptValues.TryGetValue(m.Value, out var pv) ? pv : "");
            }
            else if (variables.TryGetValue(name, out var v)) sb.Append(v);
            else if (name == "date") sb.Append(DateTime.Now.ToString("yyyy-MM-dd"));
            else if (name == "time") sb.Append(DateTime.Now.ToString("HH:mm:ss"));
            else sb.Append(m.Value); // unknown variables are left intact
        }
        sb.Append(body, last, body.Length - last);
        return sb.ToString();
    }

    public static Dictionary<string, string> BuildVariables(string host, int port, string? user, string sessionName) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["host"] = host,
        ["hostname"] = host,
        ["port"] = port.ToString(),
        ["user"] = user ?? "",
        ["username"] = user ?? "",
        ["session"] = sessionName,
    };
}
