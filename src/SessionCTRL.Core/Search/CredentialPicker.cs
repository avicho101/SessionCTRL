namespace SessionCTRL.Core.Search;

/// <summary>One selectable saved credential profile in the sign-in prompt's quick picker.</summary>
public sealed record CredentialPickerItem(Guid Id, string Name, string Username, string Detail, string SearchText,
    bool IsFavorite, DateTimeOffset? LastUsedUtc, int HostRank)
{
    public string Title => string.IsNullOrWhiteSpace(Username) ? Name : $"{Name} - {Username}";
    public string Subtitle => Detail;
    public override string ToString() => Title;
}

/// <summary>
/// Builds and filters the saved-credential quick picker used while signing in. Kept in Core so the
/// fuzzy search, host/username ranking and tie-breaking can be tested without the UI.
/// </summary>
public static class CredentialPicker
{
    public static CredentialPickerItem Create(Guid id, string? name, string? username, string? url, string? folder,
        string? notes, IReadOnlyList<string>? tags, bool isFavorite, DateTimeOffset? lastUsedUtc, string? host, string? preferredUsername)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Saved credential" : name.Trim();
        var cleanUser = username?.Trim() ?? "";
        var cleanHost = host?.Trim().TrimEnd('.').ToLowerInvariant() ?? "";
        var cleanPreferred = preferredUsername?.Trim() ?? "";

        var rank = 0;
        if (cleanHost.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(url) && url.Contains(cleanHost, StringComparison.OrdinalIgnoreCase)) rank += 2;
            if (cleanUser.Length > 0 && cleanPreferred.Length > 0 && cleanUser.Equals(cleanPreferred, StringComparison.OrdinalIgnoreCase)) rank += 1;
        }

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(url)) details.Add(url.Trim());
        if (!string.IsNullOrWhiteSpace(folder)) details.Add(folder.Trim());
        if (tags is { Count: > 0 }) details.Add(string.Join(", ", tags.Where(t => !string.IsNullOrWhiteSpace(t))));
        if (details.Count == 0) details.Add("Saved password");

        var searchText = string.Join(" ", new[] { cleanName, cleanUser, url, folder, notes, tags == null ? null : string.Join(" ", tags) }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        return new CredentialPickerItem(id, cleanName, cleanUser, string.Join(" | ", details), searchText,
            isFavorite, lastUsedUtc, rank);
    }

    /// <summary>
    /// Filters and orders profiles. An empty query lists host/username matches, favorites and recently
    /// used profiles first. A query uses fuzzy subsequence matching across name, user, URL, folder and tags.
    /// </summary>
    public static IReadOnlyList<CredentialPickerItem> FilterAndSort(IEnumerable<CredentialPickerItem> items, string? query)
    {
        var all = items as IReadOnlyCollection<CredentialPickerItem> ?? items.ToList();
        var trimmed = query?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return all
                .OrderByDescending(c => c.HostRank)
                .ThenByDescending(c => c.IsFavorite)
                .ThenByDescending(c => c.LastUsedUtc ?? DateTimeOffset.MinValue)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(c => c.Username, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        var scored = new List<(CredentialPickerItem Item, int Score)>();
        foreach (var c in all)
        {
            var score = FuzzyMatcher.BestScore(trimmed, (c.Name, 4), (c.Username, 3), (c.Detail, 2), (c.SearchText, 1));
            if (score > 0) scored.Add((c, score));
        }
        return scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Item.HostRank)
            .ThenByDescending(x => x.Item.IsFavorite)
            .ThenByDescending(x => x.Item.LastUsedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Item.Username, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Item)
            .ToList();
    }
}
