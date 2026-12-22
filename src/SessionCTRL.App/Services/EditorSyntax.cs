using System.Reflection;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using SessionCTRL.Core.Sync;

namespace SessionCTRL.App.Services;

/// <summary>
/// Chooses the AvalonEdit syntax highlighting for the built-in remote text editor: embedded XSHD definitions
/// (PowerShell, Config/INI/YAML, Shell, JSON) plus AvalonEdit's built-in definitions (XML, C#, JavaScript,
/// HTML, CSS and others) by file extension.
/// </summary>
public static class EditorSyntax
{
    private static readonly Dictionary<string, IHighlightingDefinition?> Cache = new();

    public static (IHighlightingDefinition? Definition, string Label) ForFile(string fileName, string? contentStart)
    {
        var key = TextFileInspector.SyntaxKey(fileName, contentStart);
        return key switch
        {
            "powershell" => (Embedded("PowerShell.xshd", "PowerShell"), "PowerShell"),
            "config" => (Embedded("Config.xshd", "Config"), "Config / INI"),
            "shell" => (Embedded("Shell.xshd", "Shell"), "Shell"),
            "json" => (Embedded("Json.xshd", "JSON"), "JSON"),
            "xml" => (BuiltIn("XML"), "XML"),
            "csharp" => (BuiltIn("C#"), "C#"),
            "javascript" => (BuiltIn("JavaScript"), "JavaScript"),
            "html" => (BuiltIn("HTML"), "HTML"),
            "css" => (BuiltIn("CSS"), "CSS"),
            "python" => (BuiltIn("Python"), "Python"),
            "ruby" => (BuiltIn("Ruby"), "Ruby"),
            "php" => (BuiltIn("PHP"), "PHP"),
            "java" => (BuiltIn("Java"), "Java"),
            _ => (null, "Plain text"),
        };
    }

    private static IHighlightingDefinition? BuiltIn(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue("builtin:" + name, out var cached)) return cached;
            IHighlightingDefinition? def = null;
            try { def = HighlightingManager.Instance.GetDefinition(name); } catch (Exception) { }
            Cache["builtin:" + name] = def;
            return def;
        }
    }

    private static IHighlightingDefinition? Embedded(string resource, string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue("xshd:" + resource, out var cached)) return cached;
            IHighlightingDefinition? def = null;
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SessionCTRL.App.Resources." + resource);
                if (stream != null)
                {
                    using var reader = XmlReader.Create(stream);
                    def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
                }
            }
            catch (Exception) { def = null; }
            Cache["xshd:" + resource] = def;
            return def;
        }
    }
}
