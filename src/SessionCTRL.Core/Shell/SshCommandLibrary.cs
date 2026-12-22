namespace SessionCTRL.Core.Shell;

/// <summary>A one-click shell command shown in the SSH terminal's Quick commands pane.</summary>
public sealed record SshQuickCommand(string Name, string Command, string Description, string Category);

/// <summary>Built-in read-only/diagnostic shell commands for SSH sessions, grouped like the PowerShell quick commands.</summary>
public static class SshCommandLibrary
{
    public static IReadOnlyList<SshQuickCommand> QuickCommands { get; } = new[]
    {
        new SshQuickCommand("Kernel & OS", "uname -a; echo; cat /etc/os-release 2>/dev/null | head -n 6", "Kernel version and Linux distribution", "System"),
        new SshQuickCommand("Uptime & load", "uptime; echo; who -b 2>/dev/null", "Running time, load averages and last boot", "System"),
        new SshQuickCommand("Hostname & date", "hostname; date; timedatectl 2>/dev/null | head -n 8", "Host name, clock and time zone", "System"),
        new SshQuickCommand("Memory & CPU", "free -h; echo; nproc; lscpu 2>/dev/null | grep -E 'Model name|CPU\\(s\\)' | head -n 4", "Memory usage and processor summary", "System"),
        new SshQuickCommand("IP addresses", "ip -br addr 2>/dev/null || ifconfig", "Network interfaces and addresses", "Network"),
        new SshQuickCommand("Routes", "ip route 2>/dev/null || route -n", "Routing table", "Network"),
        new SshQuickCommand("Listening ports", "(ss -tulpn 2>/dev/null || netstat -tulpn 2>/dev/null) | head -n 40", "TCP/UDP sockets listening on this host", "Network"),
        new SshQuickCommand("DNS settings", "cat /etc/resolv.conf 2>/dev/null; echo; getent hosts github.com 2>/dev/null", "DNS resolvers and a test lookup", "Network"),
        new SshQuickCommand("Disk usage", "df -hT -x tmpfs -x devtmpfs 2>/dev/null || df -h", "Mounted file systems and free space", "Files & disks"),
        new SshQuickCommand("Block devices", "lsblk -f 2>/dev/null || lsblk", "Disks, partitions, file systems and mount points", "Files & disks"),
        new SshQuickCommand("Top processes (CPU)", "ps aux --sort=-%cpu 2>/dev/null | head -n 16 || ps aux | head -n 16", "Processes using the most CPU", "Processes"),
        new SshQuickCommand("Top processes (memory)", "ps aux --sort=-%mem 2>/dev/null | head -n 16", "Processes using the most memory", "Processes"),
        new SshQuickCommand("Failed services", "systemctl --failed --no-pager 2>/dev/null || service --status-all 2>&1 | head -n 30", "Systemd units in a failed state", "Processes"),
        new SshQuickCommand("Running services", "systemctl list-units --type=service --state=running --no-pager 2>/dev/null | head -n 30", "Active systemd services", "Processes"),
        new SshQuickCommand("Recent system logs", "journalctl -n 40 --no-pager 2>/dev/null || tail -n 40 /var/log/syslog 2>/dev/null || tail -n 40 /var/log/messages 2>/dev/null", "Last 40 lines of the system log", "Logs & users"),
        new SshQuickCommand("Recent errors", "journalctl -p err -n 30 --no-pager 2>/dev/null || dmesg 2>/dev/null | tail -n 30", "Recent error-level log entries", "Logs & users"),
        new SshQuickCommand("Who is logged in", "who; echo; w 2>/dev/null", "Logged-in users and their activity", "Logs & users"),
        new SshQuickCommand("Last logins", "last -n 12 2>/dev/null || lastlog 2>/dev/null | tail -n 12", "Recent login history", "Logs & users"),
    };

    public static IReadOnlyList<string> Categories { get; } = new[] { "System", "Network", "Files & disks", "Processes", "Logs & users" };
}
