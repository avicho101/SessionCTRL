using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ADUserStatus.Core.Models;

namespace ADUserStatus.Core.Services;

/// <summary>
/// Finds sessions of a user on remote computers using the Remote Desktop Services API (console + RDP sessions)
/// and NetSessionEnum (SMB file share connections). Requires local admin rights on the targets.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RemoteSessionService : ISessionService
{
    public int MaxParallelism { get; set; } = 32;
    public TimeSpan ReachabilityTimeout { get; set; } = TimeSpan.FromMilliseconds(1200);
    public bool IncludeFileShareSessions { get; set; } = true;

    public Task<ScanResult> FindSessionsAsync(string samAccountName, IEnumerable<string> computers,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var sam = AdUtil.NormalizeLogonName(samAccountName);
        return ScanAsync(computers, (c, errors) => ScanComputer(c, sam, errors), progress, ct);
    }

    public Task<ScanResult> FindIdleSessionsAsync(IEnumerable<string> computers, TimeSpan minIdle,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
        ScanAsync(computers, (c, errors) =>
        {
            try { return EnumerateWtsSessions(c, null).Where(s => s.IdleTime >= minIdle).ToList(); }
            catch (Win32Exception ex)
            {
                errors.Add(new ScanError(c, $"Remote Desktop Services query failed: {ex.Message}"));
                return new List<UserSession>();
            }
        }, progress, ct);

    private async Task<ScanResult> ScanAsync(IEnumerable<string> computers, Func<string, ConcurrentBag<ScanError>, List<UserSession>> scanOne,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var targets = computers.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sessions = new ConcurrentBag<UserSession>();
        var errors = new ConcurrentBag<ScanError>();
        var sw = Stopwatch.StartNew();
        var done = 0;

        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism, CancellationToken = ct },
            async (computer, token) =>
            {
                try
                {
                    if (!await IsReachableAsync(computer, token).ConfigureAwait(false))
                    {
                        errors.Add(new ScanError(computer, "Not reachable (TCP 445)"));
                        return;
                    }
                    var found = await Task.Run(() => scanOne(computer, errors), token).ConfigureAwait(false);
                    foreach (var s in found) sessions.Add(s);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errors.Add(new ScanError(computer, ex.Message)); }
                finally
                {
                    var n = Interlocked.Increment(ref done);
                    progress?.Report(new ScanProgress { Completed = n, Total = targets.Count, CurrentComputer = computer, SessionsFound = sessions.Count });
                }
            }).ConfigureAwait(false);

        return new ScanResult
        {
            Sessions = UserSession.DisplayOrder(sessions).ToList(),
            Errors = errors.OrderBy(e => e.Computer, StringComparer.OrdinalIgnoreCase).ToList(),
            ComputersScanned = targets.Count,
            Duration = sw.Elapsed,
        };
    }

    private async Task<bool> IsReachableAsync(string computer, CancellationToken ct)
    {
        if (IsLocal(computer)) return true;
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ReachabilityTimeout);
            await client.ConnectAsync(computer, 445, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    private static bool IsLocal(string computer) =>
        computer.Equals("localhost", StringComparison.OrdinalIgnoreCase) || computer == "." ||
        computer.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
        computer.StartsWith(Environment.MachineName + ".", StringComparison.OrdinalIgnoreCase);

    private List<UserSession> ScanComputer(string computer, string sam, ConcurrentBag<ScanError> errors)
    {
        var list = new List<UserSession>();
        try { list.AddRange(EnumerateWtsSessions(computer, sam)); }
        catch (Win32Exception ex) { errors.Add(new ScanError(computer, $"Remote Desktop Services query failed: {ex.Message}")); }

        if (IncludeFileShareSessions)
        {
            try { list.AddRange(EnumerateSmbSessions(computer, sam)); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5) { /* not admin: SMB sessions not visible, not worth an error per host */ }
            catch (Win32Exception ex) { errors.Add(new ScanError(computer, $"SMB session query failed: {ex.Message}")); }
        }
        return list;
    }

    // ------------------------------------------------------------------ WTS

    /// <param name="sam">Only sessions of this user; null = every user session (sessions without a user are skipped).</param>
    internal static IEnumerable<UserSession> EnumerateWtsSessions(string computer, string? sam)
    {
        var server = IsLocal(computer) ? Native.WTS_CURRENT_SERVER_HANDLE : Native.WTSOpenServer(computer);
        if (server == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var result = new List<UserSession>();
        try
        {
            if (!Native.WTSEnumerateSessions(server, 0, 1, out var pSessions, out var count))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var size = Marshal.SizeOf<Native.WTS_SESSION_INFO>();
                for (var i = 0; i < count; i++)
                {
                    var si = Marshal.PtrToStructure<Native.WTS_SESSION_INFO>(pSessions + i * size);
                    if (!TryGetSessionInfo(server, si.SessionId, out var info)) continue;
                    if (string.IsNullOrEmpty(info.UserName)) continue;
                    if (sam != null && !string.Equals(info.UserName, sam, StringComparison.OrdinalIgnoreCase)) continue;
                    var client = QueryString(server, si.SessionId, Native.WTS_INFO_CLASS.WTSClientName);
                    var now = info.CurrentTime > 0 ? DateTime.FromFileTimeUtc(info.CurrentTime) : DateTime.UtcNow;
                    result.Add(new UserSession
                    {
                        Computer = computer,
                        Kind = SessionKind.Interactive,
                        SessionId = si.SessionId,
                        UserName = info.UserName,
                        Domain = info.Domain,
                        State = StateName(si.State),
                        StationName = string.IsNullOrEmpty(si.WinStationName) ? null : si.WinStationName,
                        ClientName = string.IsNullOrEmpty(client) ? null : client,
                        LogonTime = info.LogonTime > 0 ? DateTime.FromFileTimeUtc(info.LogonTime).ToLocalTime() : null,
                        // last keyboard/mouse input; for disconnected sessions without input data use the disconnect time
                        IdleTime = info.LastInputTime > 0 ? now - DateTime.FromFileTimeUtc(info.LastInputTime)
                                 : si.State == Native.WTS_CONNECTSTATE_CLASS.WTSDisconnected && info.DisconnectTime > 0 ? now - DateTime.FromFileTimeUtc(info.DisconnectTime)
                                 : null,
                    });
                }
            }
            finally { Native.WTSFreeMemory(pSessions); }
        }
        finally
        {
            if (server != Native.WTS_CURRENT_SERVER_HANDLE) Native.WTSCloseServer(server);
        }
        return result;
    }

    private static bool TryGetSessionInfo(IntPtr server, int sessionId, out Native.WTSINFOW info)
    {
        info = default;
        if (!Native.WTSQuerySessionInformation(server, sessionId, Native.WTS_INFO_CLASS.WTSSessionInfo, out var buf, out _)) return false;
        try { info = Marshal.PtrToStructure<Native.WTSINFOW>(buf); return true; }
        finally { Native.WTSFreeMemory(buf); }
    }

    private static string? QueryString(IntPtr server, int sessionId, Native.WTS_INFO_CLASS cls)
    {
        if (!Native.WTSQuerySessionInformation(server, sessionId, cls, out var buf, out _)) return null;
        try { return Marshal.PtrToStringUni(buf); }
        finally { Native.WTSFreeMemory(buf); }
    }

    private static string StateName(Native.WTS_CONNECTSTATE_CLASS s) => s switch
    {
        Native.WTS_CONNECTSTATE_CLASS.WTSActive => "Active",
        Native.WTS_CONNECTSTATE_CLASS.WTSDisconnected => "Disconnected",
        Native.WTS_CONNECTSTATE_CLASS.WTSIdle => "Idle",
        Native.WTS_CONNECTSTATE_CLASS.WTSConnected => "Connected",
        Native.WTS_CONNECTSTATE_CLASS.WTSListen => "Listening",
        _ => s.ToString().Replace("WTS", ""),
    };

    // ------------------------------------------------------------------ SMB

    private static IEnumerable<UserSession> EnumerateSmbSessions(string computer, string sam)
    {
        var server = IsLocal(computer) ? null : @"\\" + computer;
        var rc = Native.NetSessionEnum(server, null, sam, 10, out var buf, -1, out var read, out _, IntPtr.Zero);
        if (rc == Native.NERR_UserNotFound || rc == Native.NERR_ClientNameNotFound) return Array.Empty<UserSession>();
        if (rc != 0) throw new Win32Exception(rc);
        var list = new List<UserSession>();
        try
        {
            var size = Marshal.SizeOf<Native.SESSION_INFO_10>();
            for (var i = 0; i < read; i++)
            {
                var s = Marshal.PtrToStructure<Native.SESSION_INFO_10>(buf + i * size);
                list.Add(new UserSession
                {
                    Computer = computer,
                    Kind = SessionKind.FileShare,
                    UserName = s.sesi10_username ?? sam,
                    State = "Connected",
                    StationName = s.sesi10_cname?.TrimStart('\\'),
                    ClientName = s.sesi10_cname?.TrimStart('\\'),
                    LogonTime = DateTime.Now - TimeSpan.FromSeconds(s.sesi10_time),
                    IdleTime = TimeSpan.FromSeconds(s.sesi10_idle_time),
                });
            }
        }
        finally { Native.NetApiBufferFree(buf); }
        return list;
    }

    // ------------------------------------------------------------------ logoff

    public Task LogoffAsync(UserSession session, CancellationToken ct = default) => Task.Run(() =>
    {
        if (session.Kind == SessionKind.Interactive)
        {
            var server = IsLocal(session.Computer) ? Native.WTS_CURRENT_SERVER_HANDLE : Native.WTSOpenServer(session.Computer);
            if (server == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!Native.WTSLogoffSession(server, session.SessionId, true))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                if (server != Native.WTS_CURRENT_SERVER_HANDLE) Native.WTSCloseServer(server);
            }
        }
        else
        {
            var server = IsLocal(session.Computer) ? null : @"\\" + session.Computer;
            var client = string.IsNullOrEmpty(session.ClientName) ? null : @"\\" + session.ClientName;
            var rc = Native.NetSessionDel(server, client, session.UserName);
            if (rc != 0) throw new Win32Exception(rc);
        }
    }, ct);

    // ------------------------------------------------------------------ P/Invoke

    internal static class Native
    {
        public static readonly IntPtr WTS_CURRENT_SERVER_HANDLE = IntPtr.Zero;
        public const int NERR_UserNotFound = 2221;
        public const int NERR_ClientNameNotFound = 2312;

        public enum WTS_CONNECTSTATE_CLASS
        {
            WTSActive, WTSConnected, WTSConnectQuery, WTSShadow, WTSDisconnected, WTSIdle, WTSListen, WTSReset, WTSDown, WTSInit,
        }

        public enum WTS_INFO_CLASS
        {
            WTSUserName = 5, WTSWinStationName = 6, WTSDomainName = 7, WTSClientName = 10, WTSSessionInfo = 24,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WTS_SESSION_INFO
        {
            public int SessionId;
            [MarshalAs(UnmanagedType.LPWStr)] public string WinStationName;
            public WTS_CONNECTSTATE_CLASS State;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WTSINFOW
        {
            public WTS_CONNECTSTATE_CLASS State;
            public int SessionId;
            public int IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressedBytes, OutgoingCompressedBytes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string WinStationName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string UserName;
            public long ConnectTime, DisconnectTime, LastInputTime, LogonTime, CurrentTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SESSION_INFO_10
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string? sesi10_cname;
            [MarshalAs(UnmanagedType.LPWStr)] public string? sesi10_username;
            public uint sesi10_time;
            public uint sesi10_idle_time;
        }

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr WTSOpenServer(string pServerName);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSCloseServer(IntPtr hServer);

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "WTSEnumerateSessionsW")]
        public static extern bool WTSEnumerateSessions(IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int count);

        [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW")]
        public static extern bool WTSQuerySessionInformation(IntPtr hServer, int sessionId, WTS_INFO_CLASS infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSFreeMemory(IntPtr memory);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        public static extern bool WTSLogoffSession(IntPtr hServer, int sessionId, bool bWait);

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int NetSessionEnum(string? serverName, string? uncClientName, string? userName, int level,
            out IntPtr bufPtr, int prefMaxLen, out int entriesRead, out int totalEntries, IntPtr resumeHandle);

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int NetSessionDel(string? serverName, string? uncClientName, string? userName);

        [DllImport("netapi32.dll")]
        public static extern int NetApiBufferFree(IntPtr buffer);
    }
}
