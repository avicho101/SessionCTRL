namespace SessionCTRL.Core.Sync;

/// <summary>
/// Pattern matching for the remote file search. A pattern without wildcards matches names containing it;
/// <c>*</c> matches any run of characters and <c>?</c> matches one character. Matching is case-insensitive.
/// </summary>
public static class RemoteFileSearch
{
    public const int MaxPatternLength = 200;
    public const int MaxResults = 500;

    /// <summary>Returns an error message when the pattern cannot be used for a name search, otherwise null.</summary>
    public static string? ValidatePattern(string? pattern)
    {
        var p = (pattern ?? "").Trim();
        if (p.Length == 0) return "Enter a name or pattern to search for (for example *.conf or nginx).";
        if (p.Length > MaxPatternLength) return $"The pattern is too long (maximum {MaxPatternLength} characters).";
        if (p.Any(c => c < 32)) return "The pattern contains control characters.";
        if (p.Contains('/') || p.Contains('\\')) return "Search matches file and folder names only; do not include / or \\ in the pattern.";
        return null;
    }

    public static bool HasWildcard(string pattern) => pattern.IndexOfAny(new[] { '*', '?' }) >= 0;

    public static bool IsMatch(string name, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        if (string.IsNullOrEmpty(name)) return false;
        if (!HasWildcard(pattern)) return name.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        return WildcardMatch(name, pattern);
    }

    /// <summary>Iterative wildcard match with backtracking for '*'; O(n·m) worst case, no regex.</summary>
    private static bool WildcardMatch(string text, string pattern)
    {
        int t = 0, p = 0, star = -1, match = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; match = t; }
            else if (star >= 0) { p = star + 1; t = ++match; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
