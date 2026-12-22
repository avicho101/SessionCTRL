using System.Collections.Concurrent;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Infrastructure.Ssh;

/// <summary>Known-hosts verification. Changed keys are never accepted automatically.</summary>
public sealed class HostKeyService
{
    private readonly DataStore _store;
    private readonly ConcurrentDictionary<string, string> _acceptedOnce = new(StringComparer.OrdinalIgnoreCase);

    public HostKeyService(DataStore store) { _store = store; }

    public static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    public HostKeyCheck Check(HostKeyInfo presented)
    {
        var host = NormalizeHost(presented.Host);
        if (_acceptedOnce.TryGetValue(Key(host, presented.Port, presented.Algorithm), out var fp) && fp == presented.FingerprintSha256)
            return new HostKeyCheck(presented, HostKeyVerdict.Trusted, null, null);

        var known = _store.FindKnownHosts(host, presented.Port);
        var sameAlg = known.FirstOrDefault(k => k.Algorithm == presented.Algorithm);
        if (sameAlg != null)
        {
            if (string.Equals(sameAlg.FingerprintSha256, presented.FingerprintSha256, StringComparison.Ordinal))
            {
                _store.TouchKnownHost(sameAlg.Id);
                return new HostKeyCheck(presented, HostKeyVerdict.Trusted, null, null);
            }
            return new HostKeyCheck(presented, HostKeyVerdict.Changed, sameAlg.FingerprintSha256, sameAlg.Algorithm);
        }
        // A different algorithm for a host we know is treated as a change (could be a downgrade or a new server).
        if (known.Count > 0)
            return new HostKeyCheck(presented, HostKeyVerdict.Changed, known[0].FingerprintSha256, known[0].Algorithm);
        return new HostKeyCheck(presented, HostKeyVerdict.Unknown, null, null);
    }

    /// <summary>Whether the presented key may be offered to the user for trust under the policy.</summary>
    public static bool MayPrompt(HostKeyCheck check, HostKeyPolicy policy)
        => check.Verdict == HostKeyVerdict.Changed || policy == HostKeyPolicy.AskOnFirstConnect;

    public void Apply(HostKeyCheck check, HostKeyDecision decision, string? comment = null)
    {
        var p = check.Presented;
        var host = NormalizeHost(p.Host);
        switch (decision)
        {
            case HostKeyDecision.AcceptOnce:
                _acceptedOnce[Key(host, p.Port, p.Algorithm)] = p.FingerprintSha256;
                break;
            case HostKeyDecision.AcceptAndSave:
                if (check.Verdict == HostKeyVerdict.Changed)
                {
                    // Replace every stored key for this endpoint: the user reviewed the change explicitly.
                    var old = _store.FindKnownHosts(host, p.Port).Select(k => k.Id).ToList();
                    _store.DeleteKnownHosts(old);
                }
                _store.SaveKnownHost(new KnownHost
                {
                    Host = host, Port = p.Port, Algorithm = p.Algorithm, FingerprintSha256 = p.FingerprintSha256,
                    KeyBase64 = p.KeyBase64, Comment = comment, LastSeenUtc = DateTimeOffset.UtcNow,
                });
                break;
        }
    }

    private static string Key(string host, int port, string alg) => $"{host}|{port}|{alg}";

    /// <summary>Imports entries from an OpenSSH known_hosts file. Hashed entries (|1|…) cannot be imported.</summary>
    public (int Imported, int Skipped) ImportOpenSshKnownHosts(string text)
    {
        int imported = 0, skipped = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('@') || line.StartsWith("|1|", StringComparison.Ordinal)) { skipped++; continue; }
            var parts = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) { skipped++; continue; }
            var parsed = SshKeyTools.ParsePublicLine(parts[1] + " " + parts[2]);
            if (parsed == null) { skipped++; continue; }
            foreach (var hostPattern in parts[0].Split(','))
            {
                if (hostPattern.IndexOfAny(new[] { '*', '?', '!' }) >= 0) { skipped++; continue; }
                string host = hostPattern;
                var port = 22;
                if (hostPattern.StartsWith('[') && hostPattern.Contains("]:"))
                {
                    var close = hostPattern.IndexOf("]:", StringComparison.Ordinal);
                    host = hostPattern[1..close];
                    if (!int.TryParse(hostPattern[(close + 2)..], out port)) { skipped++; continue; }
                }
                host = NormalizeHost(host);
                var fp = SshKeyTools.Fingerprint(parsed.Value.Blob);
                var existing = _store.FindKnownHosts(host, port).FirstOrDefault(k => k.Algorithm == parsed.Value.Type);
                if (existing != null && existing.FingerprintSha256 != fp) { skipped++; continue; } // never silently replace
                if (existing != null) { skipped++; continue; }
                _store.SaveKnownHost(new KnownHost
                {
                    Host = host, Port = port, Algorithm = parsed.Value.Type, FingerprintSha256 = fp,
                    KeyBase64 = Convert.ToBase64String(parsed.Value.Blob), Comment = "Imported from known_hosts",
                });
                imported++;
            }
        }
        return (imported, skipped);
    }

    public string ExportOpenSshKnownHosts() => string.Join('\n', _store.KnownHosts.Select(k => $"{k.Endpoint} {k.Algorithm} {k.KeyBase64}")) + "\n";
}
