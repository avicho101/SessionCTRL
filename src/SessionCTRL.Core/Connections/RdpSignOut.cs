namespace SessionCTRL.Core.Connections;

/// <summary>Snapshot of what the RDP tab knows when the user asks to sign out of the remote computer.</summary>
public sealed record RdpSignOutContext(
    bool IsExternalClient,
    bool HasEmbeddedControl,
    ConnectionState? State,
    string? Host,
    string? UserName,
    string? Domain,
    bool HasPassword);

public sealed record RdpSignOutAvailability(bool CanSignOut, string? Reason);

/// <summary>Pure availability rules for RDP Sign out (unit-testable, shared by the view model and controller).</summary>
public static class RdpSignOutPolicy
{
    public static RdpSignOutAvailability Evaluate(RdpSignOutContext c)
    {
        if (c.IsExternalClient)
            return No("This Remote Desktop session opens in the external Windows Remote Desktop client, so SessionCTRL cannot sign it out. Use Start → Sign out inside the remote desktop, or turn off “Use all monitors” to connect in a tab.");
        if (c.State is ConnectionState.Connecting or ConnectionState.Reconnecting)
            return No("Wait until the Remote Desktop session is connected, then choose Sign out again.");
        if (!c.HasEmbeddedControl)
            return No("The embedded Remote Desktop control is not available on this PC, so SessionCTRL cannot sign out the remote session. Use Start → Sign out inside the remote desktop.");
        if (c.State != ConnectionState.Connected)
            return No("Sign out is available while a Remote Desktop session is connected. Connect first — Disconnect only closes the window and leaves you signed in on the remote computer.");
        if (string.IsNullOrWhiteSpace(c.Host))
            return No("This session has no host name, so SessionCTRL does not know which computer to sign out of.");
        if (string.IsNullOrWhiteSpace(c.UserName))
            return No("Sign out needs the Windows user name used for this Remote Desktop connection. Edit the session and choose a saved Password credential (or enter the user name at the sign-in prompt), then connect again.");
        if (!c.HasPassword)
            return No("Sign out needs the password for this Remote Desktop connection so SessionCTRL can ask Windows to log that session off. Edit the session and choose a saved Password credential, or type the password at the sign-in prompt, then connect again.");
        return new RdpSignOutAvailability(true, null);
    }

    private static RdpSignOutAvailability No(string reason) => new(false, reason);
}

/// <summary>Account-name helpers shared by the RDP sign-out UI and the local WTS logoff path.</summary>
public static class RdpSessionAccount
{
    /// <summary>Splits "DOMAIN\user", "user@domain" or "user" into the plain user name and optional domain.</summary>
    public static (string User, string? Domain) Split(string? account)
    {
        var text = (account ?? "").Trim();
        if (text.Length == 0) return ("", null);
        var slash = text.IndexOf('\\');
        if (slash >= 0)
        {
            var domain = text[..slash].Trim();
            var user = text[(slash + 1)..].Trim();
            return (user, domain.Length == 0 ? null : domain);
        }
        var at = text.IndexOf('@');
        if (at > 0 && at < text.Length - 1)
            return (text[..at].Trim(), text[(at + 1)..].Trim());
        return (text, null);
    }

    /// <summary>Formats an account for WinRM / SMB credentials ("DOMAIN\user" unless already qualified or non-domain).</summary>
    public static string Format(string? userName, string? domain)
    {
        var user = (userName ?? "").Trim();
        if (user.Length == 0) return "";
        if (user.Contains('\\') || user.Contains('@')) return user;
        var d = (domain ?? "").Trim();
        if (d.Length == 0 || d == ".") return user;
        return d + "\\" + user;
    }

    /// <summary>True when one of the remote computer's RDP session accounts matches the requested account.</summary>
    public static bool Matches(string? target, string? sessionUser, string? sessionDomain)
    {
        var (user, domain) = Split(target);
        var actualUser = (sessionUser ?? "").Trim();
        if (user.Length == 0 || actualUser.Length == 0) return false;
        if (!string.Equals(user, actualUser, StringComparison.OrdinalIgnoreCase)) return false;
        return DomainsMatch(domain, sessionDomain);
    }

    /// <summary>
    /// True when the target domain and the session domain refer to the same domain. WTS reports the NetBIOS
    /// domain (for example "CORP") while an RDP sign-in account often carries the DNS domain ("corp.example")
    /// or a UPN ("user@corp.example"); compare the short name on both sides so both forms match.
    /// </summary>
    public static bool DomainsMatch(string? targetDomain, string? sessionDomain)
    {
        var target = (targetDomain ?? "").Trim();
        var actual = (sessionDomain ?? "").Trim();
        if (target.Length == 0 || target == "." || actual.Length == 0) return true;
        if (string.Equals(target, actual, StringComparison.OrdinalIgnoreCase)) return true;
        var targetShort = target.Split('.')[0];
        var actualShort = actual.Split('.')[0];
        return string.Equals(target, actualShort, StringComparison.OrdinalIgnoreCase)
            || string.Equals(targetShort, actual, StringComparison.OrdinalIgnoreCase)
            || string.Equals(targetShort, actualShort, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Windows names a Remote Desktop session's window station "RDP-Tcp#N"; console sessions are not RDP.</summary>
    public static bool IsRemoteDesktopStation(string? stationName)
        => !string.IsNullOrWhiteSpace(stationName) && stationName.TrimStart().StartsWith("RDP", StringComparison.OrdinalIgnoreCase);
}
