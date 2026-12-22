namespace SessionCTRL.Core.PowerShell;

/// <summary>A one-click PowerShell command shown in the PowerShell section.</summary>
public sealed record QuickCommand(string Name, string Command, string Description, string Category);

/// <summary>Built-in read-only PowerShell commands that are useful during day-to-day remote support.</summary>
public static class PowerShellLibrary
{
    public static IReadOnlyList<QuickCommand> QuickCommands { get; } = new[]
    {
        new QuickCommand("Whoami & version", "whoami; hostname; $PSVersionTable.PSVersion.ToString()", "Current user, computer name and PowerShell version", "System"),
        new QuickCommand("Computer summary", "Get-CimInstance Win32_OperatingSystem | Select-Object CSName, Caption, Version, BuildNumber, LastBootUpTime | Format-List", "Windows edition, version and last boot time", "System"),
        new QuickCommand("Uptime", "$b = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime; $u = (Get-Date) - $b; '{0} days {1} hours {2} minutes' -f $u.Days, $u.Hours, $u.Minutes", "How long Windows has been running", "System"),
        new QuickCommand("IP configuration", "Get-NetIPConfiguration | Select-Object InterfaceAlias, InterfaceDescription, IPv4Address, IPv4DefaultGateway, DNSServer | Format-List", "Adapters, IPv4 addresses, gateway and DNS servers", "Network"),
        new QuickCommand("Listening ports", "Get-NetTCPConnection -State Listen | Sort-Object LocalPort | Select-Object LocalAddress, LocalPort, OwningProcess, @{n='Process';e={(Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName}} | Format-Table -AutoSize", "TCP ports this computer is listening on", "Network"),
        new QuickCommand("Active connections", "Get-NetTCPConnection -State Established | Sort-Object RemoteAddress | Select-Object -First 25 LocalPort, RemoteAddress, RemotePort, OwningProcess, @{n='Process';e={(Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName}} | Format-Table -AutoSize", "Open outbound and inbound TCP connections", "Network"),
        new QuickCommand("DNS cache", "Get-DnsClientCache | Sort-Object Entry | Select-Object -First 30 Entry, RecordName, RecordType, Data | Format-Table -AutoSize", "Recent DNS lookups cached by Windows", "Network"),
        new QuickCommand("Wi-Fi profiles", "netsh wlan show profiles; netsh wlan show interfaces", "Saved wireless networks and current signal", "Network"),
        new QuickCommand("Top processes (CPU)", "Get-Process | Sort-Object CPU -Descending | Select-Object -First 15 Name, Id, @{n='CPU(s)';e={[math]::Round($_.CPU,1)}}, @{n='Memory(MB)';e={[math]::Round($_.WorkingSet64/1MB,1)}} | Format-Table -AutoSize", "Processes using the most processor time", "Processes"),
        new QuickCommand("Top processes (RAM)", "Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 15 Name, Id, @{n='Memory(MB)';e={[math]::Round($_.WorkingSet64/1MB,1)}} | Format-Table -AutoSize", "Processes using the most memory", "Processes"),
        new QuickCommand("Running services", "Get-Service | Where-Object Status -eq Running | Sort-Object DisplayName | Select-Object -First 40 Status, Name, DisplayName | Format-Table -AutoSize", "Services that are currently running", "Processes"),
        new QuickCommand("Failed services", "Get-Service | Where-Object Status -eq Stopped | Where-Object StartType -eq Automatic | Select-Object Status, StartType, Name, DisplayName | Format-Table -AutoSize", "Automatic services that are stopped", "Processes"),
        new QuickCommand("Disk drives", "Get-PSDrive -PSProvider FileSystem | Select-Object Name, Root, @{n='Used(GB)';e={[math]::Round($_.Used/1GB,1)}}, @{n='Free(GB)';e={[math]::Round($_.Free/1GB,1)}} | Format-Table -AutoSize", "Local and mapped drives with free space", "Storage"),
        new QuickCommand("Large folders (top level)", "Get-ChildItem -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object { $s = (Get-ChildItem $_.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum; [pscustomobject]@{ Folder = $_.Name; 'Size(MB)' = [math]::Round($s/1MB,1) } } | Sort-Object 'Size(MB)' -Descending | Select-Object -First 12 | Format-Table -AutoSize", "Largest folders in the current directory", "Storage"),
        new QuickCommand("Recent system errors", "Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2 } -MaxEvents 10 -ErrorAction SilentlyContinue | Select-Object TimeCreated, Id, ProviderName, @{n='Message';e={($_.Message -split \"`n\")[0]}} | Format-Table -Wrap", "Last ten errors and critical events from the System log", "Security"),
        new QuickCommand("Firewall profiles", "Get-NetFirewallProfile | Select-Object Name, Enabled, DefaultInboundAction, DefaultOutboundAction | Format-Table -AutoSize", "Whether Windows Firewall is on for each profile", "Security"),
        new QuickCommand("Local administrators", "Get-LocalGroupMember -Group Administrators | Select-Object Name, ObjectClass, PrincipalSource | Format-Table -AutoSize", "Users and groups in the local Administrators group", "Security"),
    };

    /// <summary>Categories in the order they should appear in the quick-command list.</summary>
    public static IReadOnlyList<string> Categories { get; } = new[] { "System", "Network", "Processes", "Storage", "Security" };
}
