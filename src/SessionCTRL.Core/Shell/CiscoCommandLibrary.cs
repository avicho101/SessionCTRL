using SessionCTRL.Core.Models;

namespace SessionCTRL.Core.Shell;

/// <summary>Which quick-command library a session resolves to.</summary>
public enum QuickCommandProfileKind
{
    Linux,
    CiscoSwitch,
    CiscoRouter,
    CiscoDetected,
}

/// <summary>The resolved quick-command set for a session, including the pane header, badge and note.</summary>
public sealed record SshQuickCommandSet(
    QuickCommandProfileKind Kind,
    string Title,
    string? Badge,
    string Note,
    bool IsCisco,
    IReadOnlyList<string> Categories,
    IReadOnlyList<SshQuickCommand> Commands);

/// <summary>
/// Built-in Cisco IOS / IOS-XE quick commands for SSH sessions. Every command is a read-only
/// <c>show</c> diagnostic: nothing here reloads, erases, formats or changes device configuration.
/// </summary>
public static class CiscoCommandLibrary
{
    public const string DeviceHealth = "Device & health";
    public const string InterfacesAndSwitching = "Interfaces & switching";
    public const string Routing = "Routing";
    public const string NeighborsAndDiscovery = "Neighbors & discovery";
    public const string LogsAndDiagnostics = "Logs & diagnostics";

    public static IReadOnlyList<string> Categories { get; } = new[]
    {
        DeviceHealth, InterfacesAndSwitching, Routing, NeighborsAndDiscovery, LogsAndDiagnostics,
    };

    // ---- Device & health ----
    private static readonly SshQuickCommand Version = new("Show version", "show version", "IOS / IOS-XE version, uptime, model, serial number and memory.", DeviceHealth);
    private static readonly SshQuickCommand Inventory = new("Show inventory", "show inventory", "Hardware modules, serial numbers and descriptions.", DeviceHealth);
    private static readonly SshQuickCommand Environment = new("Show environment", "show environment", "Temperature, fan, voltage and power supply status.", DeviceHealth);
    private static readonly SshQuickCommand Clock = new("Show clock", "show clock", "Device clock, time zone and daylight-saving state.", DeviceHealth);
    private static readonly SshQuickCommand RunningConfig = new("Show running-config", "show running-config", "Active configuration running in RAM.", DeviceHealth);
    private static readonly SshQuickCommand StartupConfig = new("Show startup-config", "show startup-config", "Saved configuration that is loaded at boot.", DeviceHealth);
    private static readonly SshQuickCommand ProcessesCpu = new("Show processes CPU", "show processes cpu sorted | exclude 0.00", "Processes using CPU right now.", DeviceHealth);
    private static readonly SshQuickCommand MemoryStatistics = new("Show memory statistics", "show memory statistics", "Memory pools, used and free memory.", DeviceHealth);
    private static readonly SshQuickCommand Flash = new("Show flash", "show flash:", "Flash file system and stored IOS image files.", DeviceHealth);

    // ---- Interfaces & switching ----
    private static readonly SshQuickCommand IpInterfaceBrief = new("Show IP interface brief", "show ip interface brief", "Interfaces with IP address and line/protocol state.", InterfacesAndSwitching);
    private static readonly SshQuickCommand Interfaces = new("Show interfaces", "show interfaces", "Detailed interface status, counters, duplex and bandwidth.", InterfacesAndSwitching);
    private static readonly SshQuickCommand InterfacesStatus = new("Show interfaces status", "show interfaces status", "Switch port status, VLAN, duplex and speed.", InterfacesAndSwitching);
    private static readonly SshQuickCommand InterfacesTrunk = new("Show interfaces trunk", "show interfaces trunk", "Trunk ports, native VLAN and allowed/active VLANs.", InterfacesAndSwitching);
    private static readonly SshQuickCommand InterfacesDescription = new("Show interfaces description", "show interfaces description", "Interface descriptions and line protocol state.", InterfacesAndSwitching);
    private static readonly SshQuickCommand InterfacesCountersErrors = new("Show interfaces counters errors", "show interfaces counters errors", "Per-port input and output error counters.", InterfacesAndSwitching);
    private static readonly SshQuickCommand IpInterface = new("Show IP interface", "show ip interface", "Layer-3 interface details, ACLs and helper addresses.", InterfacesAndSwitching);
    private static readonly SshQuickCommand VlanBrief = new("Show VLAN brief", "show vlan brief", "VLANs and their access ports.", InterfacesAndSwitching);
    private static readonly SshQuickCommand MacAddressTable = new("Show MAC address-table", "show mac address-table", "Learned MAC addresses per VLAN and port.", InterfacesAndSwitching);
    private static readonly SshQuickCommand SpanningTree = new("Show spanning-tree", "show spanning-tree", "Spanning-tree state, roles and root bridge per VLAN.", InterfacesAndSwitching);
    private static readonly SshQuickCommand SpanningTreeSummary = new("Show spanning-tree summary", "show spanning-tree summary", "Spanning-tree mode, root bridge and port-state totals.", InterfacesAndSwitching);
    private static readonly SshQuickCommand EtherChannelSummary = new("Show EtherChannel summary", "show etherchannel summary", "Port-channel bundles and member link status.", InterfacesAndSwitching);
    private static readonly SshQuickCommand PowerInline = new("Show power inline", "show power inline", "PoE ports, powered devices and power budget.", InterfacesAndSwitching);

    // ---- Routing ----
    private static readonly SshQuickCommand IpRoute = new("Show IP route", "show ip route", "IPv4 routing table with codes and next hops.", Routing);
    private static readonly SshQuickCommand IpProtocols = new("Show IP protocols", "show ip protocols", "Active routing protocols, timers and networks.", Routing);
    private static readonly SshQuickCommand IpOspfNeighbor = new("Show IP OSPF neighbor", "show ip ospf neighbor", "OSPF neighbors and adjacency states.", Routing);
    private static readonly SshQuickCommand IpEigrpNeighbors = new("Show IP EIGRP neighbors", "show ip eigrp neighbors", "EIGRP neighbors and hold times.", Routing);
    private static readonly SshQuickCommand IpBgpSummary = new("Show IP BGP summary", "show ip bgp summary", "BGP peers, session state and prefix counts.", Routing);
    private static readonly SshQuickCommand IpNatTranslations = new("Show IP NAT translations", "show ip nat translations", "Active NAT translation table.", Routing);
    private static readonly SshQuickCommand Standby = new("Show standby", "show standby", "HSRP groups, active/standby roles and virtual IPs.", Routing);
    private static readonly SshQuickCommand IpDhcpBinding = new("Show IP DHCP binding", "show ip dhcp binding", "DHCP server leases with IP, MAC and expiry.", Routing);
    private static readonly SshQuickCommand IpAccessLists = new("Show IP access-lists", "show ip access-lists", "Configured IPv4 access control lists.", Routing);

    // ---- Neighbors & discovery ----
    private static readonly SshQuickCommand CdpNeighbors = new("Show CDP neighbors", "show cdp neighbors", "Directly connected Cisco devices discovered by CDP.", NeighborsAndDiscovery);
    private static readonly SshQuickCommand CdpNeighborsDetail = new("Show CDP neighbors detail", "show cdp neighbors detail", "CDP neighbors with addresses, platforms and software.", NeighborsAndDiscovery);
    private static readonly SshQuickCommand LldpNeighbors = new("Show LLDP neighbors", "show lldp neighbors", "LLDP neighbors and ports (if LLDP is enabled).", NeighborsAndDiscovery);
    private static readonly SshQuickCommand LldpNeighborsDetail = new("Show LLDP neighbors detail", "show lldp neighbors detail", "LLDP neighbors with addresses, capabilities and TTL.", NeighborsAndDiscovery);
    private static readonly SshQuickCommand IpArp = new("Show IP ARP", "show ip arp", "ARP cache entries (IP address to MAC address).", NeighborsAndDiscovery);

    // ---- Logs & diagnostics ----
    private static readonly SshQuickCommand Logging = new("Show logging", "show logging", "Recent syslog messages and logging destinations.", LogsAndDiagnostics);
    private static readonly SshQuickCommand Users = new("Show users", "show users", "Users currently connected to the device.", LogsAndDiagnostics);

    /// <summary>Every built-in Cisco quick command, grouped by <see cref="Categories"/> order.</summary>
    public static IReadOnlyList<SshQuickCommand> QuickCommands { get; } = new[]
    {
        Version, Inventory, Environment, Clock, RunningConfig, StartupConfig, ProcessesCpu, MemoryStatistics, Flash,
        IpInterfaceBrief, Interfaces, InterfacesStatus, InterfacesTrunk, InterfacesDescription, InterfacesCountersErrors, IpInterface,
        VlanBrief, MacAddressTable, SpanningTree, SpanningTreeSummary, EtherChannelSummary, PowerInline,
        IpRoute, IpProtocols, IpOspfNeighbor, IpEigrpNeighbors, IpBgpSummary, IpNatTranslations, Standby, IpDhcpBinding, IpAccessLists,
        CdpNeighbors, CdpNeighborsDetail, LldpNeighbors, LldpNeighborsDetail, IpArp,
        Logging, Users,
    };

    /// <summary>Switch-emphasised profile: VLANs, ports, trunking, MAC table, STP, EtherChannel and PoE first, plus common IOS diagnostics.</summary>
    public static IReadOnlyList<SshQuickCommand> SwitchQuickCommands { get; } = new[]
    {
        Version, Inventory, Environment, Clock, RunningConfig, ProcessesCpu, MemoryStatistics, Flash,
        VlanBrief, InterfacesStatus, InterfacesTrunk, MacAddressTable, SpanningTree, SpanningTreeSummary, EtherChannelSummary,
        PowerInline, InterfacesCountersErrors, InterfacesDescription, Interfaces, IpInterfaceBrief,
        IpRoute, IpProtocols,
        CdpNeighbors, CdpNeighborsDetail, LldpNeighbors, IpArp,
        Logging, Users,
    };

    /// <summary>Router-emphasised profile: routing protocols, NAT, HSRP, DHCP, interfaces and neighbor detail first.</summary>
    public static IReadOnlyList<SshQuickCommand> RouterQuickCommands { get; } = new[]
    {
        Version, Inventory, Environment, Clock, RunningConfig, StartupConfig, ProcessesCpu, MemoryStatistics,
        IpInterfaceBrief, Interfaces, InterfacesDescription, InterfacesCountersErrors, IpInterface,
        IpRoute, IpProtocols, IpOspfNeighbor, IpEigrpNeighbors, IpBgpSummary, IpNatTranslations, Standby, IpDhcpBinding, IpAccessLists,
        CdpNeighbors, CdpNeighborsDetail, LldpNeighbors, LldpNeighborsDetail, IpArp,
        Logging, Users,
    };

    internal static IReadOnlyList<SshQuickCommand> FromCategory(IReadOnlyList<SshQuickCommand> commands, string category)
        => commands.Where(c => c.Category == category).ToList();
}

/// <summary>Chooses the Cisco or generic quick-command library for an SSH session.</summary>
public static class SshQuickCommandSelector
{
    private static readonly SshQuickCommandSet LinuxSet = new(
        QuickCommandProfileKind.Linux,
        "Quick commands",
        null,
        "Generic Linux / Unix diagnostic commands. Set Device type to Cisco switch or Cisco router, or connect to a Cisco IOS device, for Cisco show commands.",
        false,
        SshCommandLibrary.Categories,
        SshCommandLibrary.QuickCommands);

    private static readonly SshQuickCommandSet CiscoSwitchSet = new(
        QuickCommandProfileKind.CiscoSwitch,
        "Cisco IOS commands",
        "Cisco switch",
        "Set in the session editor · read-only show commands",
        true,
        CiscoCommandLibrary.Categories,
        CiscoCommandLibrary.SwitchQuickCommands);

    private static readonly SshQuickCommandSet CiscoRouterSet = new(
        QuickCommandProfileKind.CiscoRouter,
        "Cisco IOS commands",
        "Cisco router",
        "Set in the session editor · read-only show commands",
        true,
        CiscoCommandLibrary.Categories,
        CiscoCommandLibrary.RouterQuickCommands);

    private static readonly SshQuickCommandSet CiscoDetectedSet = new(
        QuickCommandProfileKind.CiscoDetected,
        "Cisco IOS commands",
        "Cisco device (detected)",
        "Detected from the SSH banner · read-only show commands",
        true,
        CiscoCommandLibrary.Categories,
        CiscoCommandLibrary.QuickCommands);

    /// <summary>
    /// Manual Cisco switch / router choices always win. Auto follows the Cisco banner detection.
    /// Linux, Windows, Auto with any other detection, and the manual "No device" override keep the generic Linux commands.
    /// </summary>
    public static SshQuickCommandSet Resolve(SessionDeviceKind setting, DetectedDeviceKind detected) => setting switch
    {
        SessionDeviceKind.CiscoSwitch => CiscoSwitchSet,
        SessionDeviceKind.CiscoRouter => CiscoRouterSet,
        SessionDeviceKind.Auto when detected == DetectedDeviceKind.Cisco => CiscoDetectedSet,
        _ => LinuxSet,
    };
}
