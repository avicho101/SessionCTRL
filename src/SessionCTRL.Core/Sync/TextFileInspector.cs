using System.Text;

namespace SessionCTRL.Core.Sync;

/// <summary>Detection, decoding and syntax key selection for the built-in remote text editor.</summary>
public static class TextFileInspector
{
    /// <summary>Largest remote file the built-in editor will open.</summary>
    public const int MaxEditableBytes = 1_500_000;

    /// <summary>True when the sample looks like binary data (contains NUL or many non-text control bytes).</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length == 0) return false;
        // UTF-16 BOMs are text even though they contain NUL bytes.
        if (sample.Length >= 2 && ((sample[0] == 0xFF && sample[1] == 0xFE) || (sample[0] == 0xFE && sample[1] == 0xFF))) return false;
        var control = 0;
        foreach (var b in sample)
        {
            if (b == 0) return true;
            if (b < 0x20 && b is not (byte)'\t' and not (byte)'\n' and not (byte)'\r' and not (byte)'\f' and not (byte)'\b') control++;
        }
        return control * 10 > sample.Length;
    }

    public static bool HasUtf8Bom(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;

    /// <summary>Decodes the file bytes into editor text, detecting UTF-8/UTF-16 BOMs and falling back to Latin-1.</summary>
    public static string Decode(byte[] bytes, out bool hadUtf8Bom)
    {
        hadUtf8Bom = HasUtf8Bom(bytes);
        if (hadUtf8Bom) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    public static byte[] Encode(string text, bool withUtf8Bom)
    {
        var body = Encoding.UTF8.GetBytes(text);
        if (!withUtf8Bom) return body;
        var result = new byte[body.Length + 3];
        result[0] = 0xEF; result[1] = 0xBB; result[2] = 0xBF;
        Buffer.BlockCopy(body, 0, result, 3, body.Length);
        return result;
    }

    /// <summary>
    /// Maps a file name (and optionally the beginning of its content, for files such as .config that can be XML
    /// or key/value text) to a syntax key used by the editor: powershell, xml, config, shell, json, csharp,
    /// javascript, html, css or null for plain text.
    /// </summary>
    /// <summary>True for file names that are almost certainly plain text (by extension or common config name).</summary>
    public static bool IsLikelyTextName(string fileName)
    {
        if (SyntaxKey(fileName) != null) return true;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is ".txt" or ".md" or ".markdown" or ".rst" or ".csv" or ".tsv" or ".log" or ".sql" or ".c" or ".h" or ".cpp" or ".hpp"
            or ".go" or ".rs" or ".lua" or ".pl" or ".kt" or ".swift" or ".dockerfile" or ".srt" or ".csv" or ".lock" or ".crt" or ".pem" or ".pub" or ".rules") return true;
        var name = Path.GetFileName(fileName).ToLowerInvariant();
        return name is "dockerfile" or "makefile" or "containerfile" or "hosts" or "crontab" or "fstab" or "passwd" or "sudoers" or "sshd_config" or "nginx.conf" or "authorized_keys" or "known_hosts" or "readme" or "license";
    }

    public static string? SyntaxKey(string fileName, string? contentStart = null)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var name = Path.GetFileName(fileName).ToLowerInvariant();
        var trimmed = (contentStart ?? "").TrimStart();
        var looksXml = trimmed.StartsWith('<');
        return ext switch
        {
            ".ps1" or ".psm1" or ".psd1" => "powershell",
            ".xml" or ".xaml" or ".xsd" or ".xsl" or ".xslt" or ".svg" or ".csproj" or ".vbproj" or ".props" or ".targets" or ".resx" or ".plist" => "xml",
            ".config" or ".conf" or ".cfg" => looksXml ? "xml" : "config",
            ".ini" or ".properties" or ".env" or ".toml" or ".yaml" or ".yml" or ".editorconfig" or ".gitconfig" or ".htaccess" => "config",
            ".sh" or ".bash" or ".zsh" or ".ksh" or ".profile" or ".bashrc" or ".zshrc" or ".service" or ".timer" or ".socket" or ".mount" => "shell",
            ".json" or ".jsonc" => "json",
            ".cs" => "csharp",
            ".js" or ".mjs" or ".cjs" or ".ts" => "javascript",
            ".html" or ".htm" or ".xhtml" => "html",
            ".css" or ".scss" or ".less" => "css",
            ".py" => "python",
            ".rb" => "ruby",
            ".php" => "php",
            ".java" => "java",
            _ when name is "dockerfile" or "makefile" or "containerfile" => "shell",
            _ when name is "ssh_config" or "sshd_config" or "authorized_keys" or "known_hosts" or "hosts" or "fstab" or "crontab" or "sudoers" or "profile" or "bashrc" or "zshrc" or "gitconfig" or "npmrc" or "pip.conf" => "config",
            _ when name.StartsWith(".env") || name.EndsWith("rc") && looksXml == false && name.Contains("bash") => "config",
            _ => null,
        };
    }
}
