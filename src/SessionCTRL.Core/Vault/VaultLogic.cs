using SessionCTRL.Core.Models;
using SessionCTRL.Core.Security;

namespace SessionCTRL.Core.Vault;

/// <summary>Password health flags for one credential.</summary>
[Flags]
public enum PasswordHealthFlags
{
    None = 0,
    Weak = 1,
    Reused = 2,
    Old = 4,
    Missing = 8,
}

public enum PasswordHealthLevel { Good, Fair, Weak, Old, Reused, Missing }

/// <summary>Result of evaluating one password entry. Deliberately does not keep the password.</summary>
public sealed record CredentialHealthResult(
    PasswordHealthLevel Level,
    string Label,
    PasswordHealthFlags Flags,
    double EntropyBits,
    int AgeDays,
    int ReuseCount,
    string Detail,
    string StrengthLabel)
{
    public bool IsWeak => Flags.HasFlag(PasswordHealthFlags.Weak);
    public bool IsReused => Flags.HasFlag(PasswordHealthFlags.Reused);
    public bool IsOld => Flags.HasFlag(PasswordHealthFlags.Old);
    public bool IsMissing => Flags.HasFlag(PasswordHealthFlags.Missing);
    public int Severity => Level switch
    {
        PasswordHealthLevel.Missing => 0,
        PasswordHealthLevel.Reused => 1,
        PasswordHealthLevel.Weak => 2,
        PasswordHealthLevel.Old => 3,
        PasswordHealthLevel.Fair => 4,
        _ => 5,
    };
}

public sealed record CredentialHealthInput(Guid Id, string Name, CredentialKind Kind, bool HasPassword, string? Password, DateTimeOffset? PasswordChangedUtc);

public sealed record VaultHealthReport(
    IReadOnlyDictionary<Guid, CredentialHealthResult> Items,
    int Total,
    int Good,
    int Weak,
    int Reused,
    int Old,
    int Missing,
    int Score,
    string ScoreLabel,
    string Summary);

/// <summary>Password health scoring, reuse detection, age checks and vault search rules.</summary>
public static class VaultInsights
{
    public const double WeakEntropyBits = 50;
    public const int OldPasswordDays = 180;

    public static VaultHealthReport Analyze(IReadOnlyList<CredentialHealthInput> entries, DateTimeOffset now)
    {
        var passwordEntries = entries.Where(e => e.Kind == CredentialKind.Password).ToList();
        var reuse = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in passwordEntries)
            if (e.HasPassword && !string.IsNullOrEmpty(e.Password))
                reuse[e.Password!] = reuse.TryGetValue(e.Password!, out var n) ? n + 1 : 1;

        var items = new Dictionary<Guid, CredentialHealthResult>();
        int good = 0, weak = 0, reused = 0, old = 0, missing = 0;
        foreach (var e in passwordEntries)
        {
            var result = Evaluate(e.HasPassword, e.Password, e.PasswordChangedUtc, now,
                e.HasPassword && !string.IsNullOrEmpty(e.Password) && reuse.TryGetValue(e.Password!, out var c) ? c : 0);
            items[e.Id] = result;
            if (result.Flags.HasFlag(PasswordHealthFlags.Missing)) missing++;
            else
            {
                if (result.Flags.HasFlag(PasswordHealthFlags.Weak)) weak++;
                if (result.Flags.HasFlag(PasswordHealthFlags.Reused)) reused++;
                if (result.Flags.HasFlag(PasswordHealthFlags.Old)) old++;
            }
            if (result.Level is PasswordHealthLevel.Good or PasswordHealthLevel.Fair && result.Flags == PasswordHealthFlags.None) good++;
        }
        var total = passwordEntries.Count;
        var penalty = weak * 18 + reused * 14 + old * 7 + missing * 8;
        var score = total == 0 ? 100 : Math.Clamp(100 - (int)Math.Round(penalty / (double)Math.Max(1, total)), 0, 100);
        var scoreLabel = total == 0 ? "No passwords" : score switch { >= 85 => "Excellent", >= 70 => "Good", >= 50 => "Needs attention", _ => "At risk" };
        var summary = total == 0
            ? "Add a password credential to see password health."
            : $"{total} password{(total == 1 ? "" : "s")} · {good} healthy · {weak} weak · {reused} reused · {old} old · {missing} missing";
        return new VaultHealthReport(items, total, good, weak, reused, old, missing, score, scoreLabel, summary);
    }

    public static CredentialHealthResult Evaluate(bool hasPassword, string? password, DateTimeOffset? changedUtc, DateTimeOffset now, int reuseCount)
    {
        var ageDays = changedUtc is { } changed ? Math.Max(0, (int)(now - changed).TotalDays) : 0;
        if (!hasPassword)
        {
            const string missingDetail = "No password is saved for this credential.";
            return new CredentialHealthResult(PasswordHealthLevel.Missing, "No password", PasswordHealthFlags.Missing, 0, ageDays, 0, missingDetail, "No password");
        }
        var bits = PasswordGenerator.EstimateEntropyBits(password ?? "");
        var strength = PasswordGenerator.StrengthLabel(password ?? "");
        var weak = bits < WeakEntropyBits;
        var reused = reuseCount > 1;
        var old = changedUtc is { } c && (now - c).TotalDays >= OldPasswordDays;
        var flags = PasswordHealthFlags.None;
        if (weak) flags |= PasswordHealthFlags.Weak;
        if (reused) flags |= PasswordHealthFlags.Reused;
        if (old) flags |= PasswordHealthFlags.Old;

        var details = new List<string>();
        if (weak) details.Add($"weak (about {bits:0} bits of entropy)");
        if (reused) details.Add($"reused on {reuseCount} credentials");
        if (old) details.Add($"not changed for {ageDays} days");
        if (details.Count > 0)
        {
            var level = reused ? PasswordHealthLevel.Reused : weak ? PasswordHealthLevel.Weak : PasswordHealthLevel.Old;
            var label = level switch { PasswordHealthLevel.Reused => "Reused", PasswordHealthLevel.Weak => "Weak", _ => "Old" };
            return new CredentialHealthResult(level, label, flags, bits, ageDays, reuseCount, "This password is " + string.Join(", ", details) + ".", strength);
        }
        // Fair when close to weak or more than half the age limit; otherwise Good.
        var fair = bits < 70 || (changedUtc is { } ch && (now - ch).TotalDays >= OldPasswordDays / 2) || changedUtc == null;
        var fairLevel = fair ? PasswordHealthLevel.Fair : PasswordHealthLevel.Good;
        return new CredentialHealthResult(fairLevel, fair ? "Fair" : "Strong", PasswordHealthFlags.None, bits, ageDays, Math.Max(1, reuseCount),
            fair ? "Reasonably strong password; consider making it longer or rotating it eventually." : "Strong password with no reuse or age warnings.", strength);
    }

    /// <summary>Case-insensitive multi-term search across name, user, domain, URL, folder, tags, notes and type.</summary>
    public static bool MatchesQuery(CredentialProfile profile, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var haystack = string.Join(" ", new[]
        {
            profile.Name, profile.Username, profile.Domain, profile.Url, profile.Folder, string.Join(" ", profile.Tags ?? new List<string>()),
            profile.Notes, CredentialKindText(profile.Kind),
        }).ToLowerInvariant();
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!haystack.Contains(term.ToLowerInvariant(), StringComparison.Ordinal)) return false;
        return true;
    }

    public static string CredentialKindText(CredentialKind kind) => kind switch
    {
        CredentialKind.Password => "Password",
        CredentialKind.PrivateKey => "SSH key",
        CredentialKind.Agent => "SSH agent",
        _ => "Ask on connect",
    };
}

/// <summary>Tag parsing/normalising helpers shared by the credential editor, bulk actions and imports.</summary>
public static class TagList
{
    public const int MaxTags = 20;
    public const int MaxTagLength = 40;

    public static List<string> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        return text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0).Select(t => t.Length > MaxTagLength ? t[..MaxTagLength] : t)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Take(MaxTags).ToList();
    }

    public static string Format(IEnumerable<string>? tags) => string.Join(", ", tags ?? Array.Empty<string>());

    public static bool ContainsTag(IEnumerable<string>? tags, string tag)
        => tags != null && tags.Any(t => t.Equals(tag, StringComparison.CurrentCultureIgnoreCase));
}
