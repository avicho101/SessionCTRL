namespace SessionCTRL.Core.Search;

/// <summary>
/// Small, allocation-light fuzzy matcher: every query character must appear in order. Scores reward
/// consecutive runs, word starts and prefix matches, so "pdb" ranks "prod-db-01" above "upload-backup".
/// </summary>
public static class FuzzyMatcher
{
    public static int Score(string query, string candidate) => Match(query, candidate, null);

    /// <summary>Returns the score (≥ 0) or -1 when not matched. Optionally collects matched indices.</summary>
    public static int Match(string query, string candidate, List<int>? positions)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        if (string.IsNullOrEmpty(candidate)) return -1;

        var score = 0;
        var qi = 0;
        var lastMatch = -2;
        var consecutive = 0;
        for (var ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            var qc = char.ToLowerInvariant(query[qi]);
            if (qc == ' ') { qi++; ci--; continue; }
            var cc = char.ToLowerInvariant(candidate[ci]);
            if (qc != cc) continue;

            var points = 1;
            var isWordStart = ci == 0 || !char.IsLetterOrDigit(candidate[ci - 1]) || (char.IsUpper(candidate[ci]) && char.IsLower(candidate[ci - 1]));
            if (isWordStart) points += 8;
            if (ci == 0) points += 6;
            if (lastMatch == ci - 1) { consecutive++; points += 4 * consecutive; }
            else consecutive = 0;
            if (candidate[ci] == query[qi]) points += 1; // exact case
            score += points;
            positions?.Add(ci);
            lastMatch = ci;
            qi++;
        }
        while (qi < query.Length && query[qi] == ' ') qi++;
        if (qi < query.Length) return -1;
        // Prefer shorter candidates for equal matches.
        score += Math.Max(0, 20 - (candidate.Length - query.Length) / 2);
        return score;
    }

    /// <summary>Best score across several fields (e.g. name, host, tags). Name matches can be weighted.</summary>
    public static int BestScore(string query, params (string? Text, int Weight)[] fields)
    {
        var best = -1;
        foreach (var (text, weight) in fields)
        {
            if (string.IsNullOrEmpty(text)) continue;
            var s = Score(query, text);
            if (s >= 0) best = Math.Max(best, s * weight);
        }
        return best;
    }
}
