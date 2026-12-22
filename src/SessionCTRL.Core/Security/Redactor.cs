using System.Text.RegularExpressions;

namespace SessionCTRL.Core.Security;

/// <summary>Masks secrets in log lines and error messages. Deliberately conservative: it prefers false positives.</summary>
public static class Redactor
{
    public const string Mask = "[REDACTED]";

    private static readonly Regex[] Patterns =
    {
        // key=value / key: value pairs for well-known secret names
        new(@"(?i)\b(password|passwd|pwd|pass|passphrase|secret|token|api[_-]?key|access[_-]?key|client[_-]?secret|authorization|auth)\b(\s*[:=]\s*|\s+)((?:bearer\s+|basic\s+|digest\s+)?(?:""[^""]*""|'[^']*'|\S+))", RegexOptions.Compiled),
        // Bearer / Basic authorization headers
        new(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9\-._~+/]{8,}=*", RegexOptions.Compiled),
        // PEM / OpenSSH private key blocks
        new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(-----END [A-Z0-9 ]*PRIVATE KEY-----|$)", RegexOptions.Compiled),
        // PuTTY private key lines
        new(@"(?im)^Private-Lines:.*$[\s\S]*?(^Private-MAC:.*$|\z)", RegexOptions.Compiled),
        // AWS access keys, GitHub / Slack style tokens, JWTs
        new(@"\b(AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled),
        new(@"\b(gh[pousr]_[A-Za-z0-9]{30,}|xox[abprs]-[A-Za-z0-9-]{10,}|glpat-[A-Za-z0-9_-]{20,})\b", RegexOptions.Compiled),
        new(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled),
        // URLs with embedded credentials: scheme://user:pass@host
        new(@"(?i)\b([a-z][a-z0-9+.-]*://[^\s:/@]+):([^\s@/]+)@", RegexOptions.Compiled),
        // mysql -pSECRET / sshpass -p SECRET
        new(@"(?<=\s)(-p)(\S{3,})(?=\s|$)", RegexOptions.Compiled),
    };

    public static string Redact(string? text, IEnumerable<string>? knownSecrets = null)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var result = text;
        if (knownSecrets != null)
        {
            foreach (var secret in knownSecrets)
            {
                if (!string.IsNullOrEmpty(secret) && secret.Length >= 3)
                    result = result.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }

        // Authorization schemes first so the token after "Bearer"/"Basic" is masked, not the scheme word.
        result = Patterns[1].Replace(result, m => m.Groups[1].Value + " " + Mask);
        result = Patterns[0].Replace(result, m => m.Value.EndsWith(Mask, StringComparison.Ordinal) ? m.Value : m.Groups[1].Value + m.Groups[2].Value + Mask);
        result = Patterns[2].Replace(result, "-----BEGIN PRIVATE KEY-----" + Mask + "-----END PRIVATE KEY-----");
        result = Patterns[3].Replace(result, "Private-Lines: " + Mask);
        for (var i = 4; i <= 6; i++) result = Patterns[i].Replace(result, Mask);
        result = Patterns[7].Replace(result, m => m.Groups[1].Value + ":" + Mask + "@");
        result = Patterns[8].Replace(result, m => m.Groups[1].Value + Mask);
        return result;
    }
}

/// <summary>
/// Tracks terminal state to redact input typed at password prompts in session logs. When the remote
/// side prints a prompt that looks like a password request, the next line of echoed output is masked.
/// </summary>
public sealed class TerminalLogRedactor
{
    private static readonly Regex PromptRegex = new(@"(?i)(password|passphrase|passcode|pin|verification code|token|secret)[^\r\n]{0,40}[:?]\s*$", RegexOptions.Compiled);
    private bool _maskNextLine;

    /// <summary>Processes a chunk of terminal output (already decoded). Returns the redacted text to log.</summary>
    public string Process(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return chunk;
        var output = new System.Text.StringBuilder(chunk.Length);
        var lines = chunk.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (_maskNextLine && line.Length > 0)
            {
                var trimmed = line.TrimEnd('\r');
                output.Append(trimmed.Length > 0 ? Redactor.Mask : "");
                if (line.EndsWith('\r')) output.Append('\r');
                if (i < lines.Length - 1) _maskNextLine = false;
            }
            else
            {
                output.Append(Redactor.Redact(line));
            }
            if (i < lines.Length - 1) output.Append('\n');
            if (PromptRegex.IsMatch(StripAnsi(line))) _maskNextLine = true;
        }
        return output.ToString();
    }

    private static readonly Regex Ansi = new(@"\x1B(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);

    public static string StripAnsi(string text) => Ansi.Replace(text, "");
}
