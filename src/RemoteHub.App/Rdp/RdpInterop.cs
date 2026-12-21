using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;

namespace RemoteHub.App.Rdp;

/// <summary>
/// Hosts the Microsoft Remote Desktop ActiveX control (mstscax.dll) shipped with Windows.
/// The control is driven late-bound so no interop assembly has to be generated or redistributed.
/// </summary>
internal sealed class RdpAxHost : AxHost
{
    /// <summary>Known control versions, newest first.</summary>
    public static readonly (string Clsid, string Name)[] Candidates =
    {
        ("a0c63c30-f08d-4ab4-907c-34905d770c7d", "Microsoft RDP Client Control (version 11)"),
        ("8b918b82-7985-4c24-89df-c33ad2bbfbcd", "Microsoft RDP Client Control (version 10)"),
        ("a9d7038d-b5ed-472e-9c47-94bea90a5910", "Microsoft RDP Client Control (redistributable, version 8)"),
    };

    public RdpAxHost(string clsid, string name) : base(clsid)
    {
        ControlName = name;
    }

    public string ControlName { get; }

    public object? Ocx => GetOcx();

    /// <summary>Returns the first control CLSID registered on this machine, or null when RDP is unavailable.</summary>
    public static (string Clsid, string Name)? FindAvailable()
    {
        foreach (var c in Candidates)
        {
            var t = Type.GetTypeFromCLSID(new Guid(c.Clsid), throwOnError: false);
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey($@"CLSID\{{{c.Clsid}}}\InprocServer32");
            if (t != null && key != null) return c;
        }
        return null;
    }
}

/// <summary>The control's event dispinterface (IMsTscAxEvents). Only the events RemoteHub reacts to are declared.</summary>
[ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
internal interface IMsTscAxEvents
{
    [DispId(1)] void OnConnecting();
    [DispId(2)] void OnConnected();
    [DispId(3)] void OnLoginComplete();
    [DispId(4)] void OnDisconnected(int discReason);
    [DispId(5)] void OnEnterFullScreenMode();
    [DispId(6)] void OnLeaveFullScreenMode();
    [DispId(8)] void OnRequestGoFullScreen();
    [DispId(9)] void OnRequestLeaveFullScreen();
    [DispId(10)] void OnFatalError(int errorCode);
    [DispId(11)] void OnWarning(int warningCode);
    [DispId(12)] void OnRemoteDesktopSizeChange(int width, int height);
    [DispId(14)] void OnRequestContainerMinimize();
    [DispId(17)] void OnAutoReconnecting(int disconnectReason, int attemptCount, out int pArcContinueStatus);
    [DispId(18)] void OnAuthenticationWarningDisplayed();
    [DispId(19)] void OnAuthenticationWarningDismissed();
    [DispId(22)] void OnLogonError(int lError);
    [DispId(33)] void OnAutoReconnected();
}

/// <summary>Receives control events and forwards them as .NET callbacks.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class RdpEventSink : IMsTscAxEvents
{
#pragma warning disable CS0649 // optional hooks: every control event is sinked, not every one is consumed
    public Action? Connecting, Connected, LoginComplete, EnterFullScreen, LeaveFullScreen, AuthWarningShown, AuthWarningDismissed, AutoReconnected, MinimizeRequested;
    public Action<int>? Disconnected, FatalError, Warning, LogonError;
    public Action<int, int>? DesktopSizeChanged;
    public Action<bool>? FullScreenRequested;
    public Action<int, int>? AutoReconnecting;
#pragma warning restore CS0649

    public void OnConnecting() => Connecting?.Invoke();
    public void OnConnected() => Connected?.Invoke();
    public void OnLoginComplete() => LoginComplete?.Invoke();
    public void OnDisconnected(int discReason) => Disconnected?.Invoke(discReason);
    public void OnEnterFullScreenMode() => EnterFullScreen?.Invoke();
    public void OnLeaveFullScreenMode() => LeaveFullScreen?.Invoke();
    public void OnRequestGoFullScreen() => FullScreenRequested?.Invoke(true);
    public void OnRequestLeaveFullScreen() => FullScreenRequested?.Invoke(false);
    public void OnFatalError(int errorCode) => FatalError?.Invoke(errorCode);
    public void OnWarning(int warningCode) => Warning?.Invoke(warningCode);
    public void OnRemoteDesktopSizeChange(int width, int height) => DesktopSizeChanged?.Invoke(width, height);
    public void OnRequestContainerMinimize() => MinimizeRequested?.Invoke();
    public void OnAutoReconnecting(int disconnectReason, int attemptCount, out int pArcContinueStatus)
    {
        pArcContinueStatus = 0; // autoReconnectContinueAutomatic
        AutoReconnecting?.Invoke(disconnectReason, attemptCount);
    }
    public void OnAuthenticationWarningDisplayed() => AuthWarningShown?.Invoke();
    public void OnAuthenticationWarningDismissed() => AuthWarningDismissed?.Invoke();
    public void OnLogonError(int lError) => LogonError?.Invoke(lError);
    public void OnAutoReconnected() => AutoReconnected?.Invoke();
}

internal static class RdpEvents
{
    private static readonly Guid EventsIid = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");

    /// <summary>Connects the sink to the control's connection point. Returns a disposer.</summary>
    public static IDisposable Advise(object ocx, RdpEventSink sink)
    {
        var container = (IConnectionPointContainer)ocx;
        var iid = EventsIid;
        container.FindConnectionPoint(ref iid, out var cp);
        if (cp == null) throw new COMException("The Remote Desktop control does not expose its event interface.");
        cp.Advise(sink, out var cookie);
        return new Advice(cp, cookie);
    }

    private sealed class Advice : IDisposable
    {
        private IConnectionPoint? _cp;
        private readonly int _cookie;
        public Advice(IConnectionPoint cp, int cookie) { _cp = cp; _cookie = cookie; }
        public void Dispose()
        {
            var cp = Interlocked.Exchange(ref _cp, null);
            if (cp == null) return;
            try { cp.Unadvise(_cookie); } catch (COMException) { } catch (InvalidComObjectException) { }
        }
    }
}

/// <summary>
/// Access to <c>IMsRdpClientNonScriptable5</c>, which is not reachable through IDispatch. Setting
/// <c>UseMultimon</c> before connecting makes the control present each local display its window covers as a
/// separate remote monitor (true extended multi-monitor RDP) instead of one wide remote desktop.
/// </summary>
internal static class RdpMultimon
{
    private static readonly Guid IidNonScriptable5 = new("4f6996d5-d7b1-412c-b0ff-063718566907");

    // IMsRdpClientNonScriptable5 derives from NonScriptable4 → ... → IMsTscNonScriptable → IUnknown, so its own
    // methods start after 3 + 10 + 2 + 2 + 20 + 16 = 53 base vtable slots.
    private const int SlotUseMultimonPut = 53;
    private const int SlotRemoteMonitorCount = 55;
    private const int SlotRemoteMonitorsBoundingBox = 56;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutBool(IntPtr self, short value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetUInt(IntPtr self, out uint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBox(IntPtr self, out int left, out int top, out int right, out int bottom);

    private static IntPtr Query(object ocx, out IntPtr unknown)
    {
        unknown = Marshal.GetIUnknownForObject(ocx);
        var iid = IidNonScriptable5;
        var hr = Marshal.QueryInterface(unknown, ref iid, out var p);
        if (hr != 0 || p == IntPtr.Zero)
        {
            Marshal.Release(unknown);
            unknown = IntPtr.Zero;
            return IntPtr.Zero;
        }
        return p;
    }

    /// <summary>Enables or disables multi-monitor mode. Must be called before the control connects.</summary>
    public static bool TrySetUseMultimon(object ocx, bool enabled)
    {
        var p = Query(ocx, out var unknown);
        if (p == IntPtr.Zero) return false;
        try
        {
            var vtable = Marshal.ReadIntPtr(p);
            var put = Marshal.GetDelegateForFunctionPointer<PutBool>(Marshal.ReadIntPtr(vtable, SlotUseMultimonPut * IntPtr.Size));
            return put(p, (short)(enabled ? -1 : 0)) == 0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or InvalidCastException or COMException) { return false; }
        finally { Marshal.Release(p); Marshal.Release(unknown); }
    }

    /// <summary>How many monitors the remote session currently uses (0 when unavailable).</summary>
    public static int RemoteMonitorCount(object ocx)
    {
        var p = Query(ocx, out var unknown);
        if (p == IntPtr.Zero) return 0;
        try
        {
            var vtable = Marshal.ReadIntPtr(p);
            var get = Marshal.GetDelegateForFunctionPointer<GetUInt>(Marshal.ReadIntPtr(vtable, SlotRemoteMonitorCount * IntPtr.Size));
            return get(p, out var count) == 0 ? (int)count : 0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or InvalidCastException or COMException) { return 0; }
        finally { Marshal.Release(p); Marshal.Release(unknown); }
    }

    /// <summary>The combined bounding box of the remote monitors, in remote desktop pixels.</summary>
    public static (int Left, int Top, int Right, int Bottom)? RemoteBoundingBox(object ocx)
    {
        var p = Query(ocx, out var unknown);
        if (p == IntPtr.Zero) return null;
        try
        {
            var vtable = Marshal.ReadIntPtr(p);
            var get = Marshal.GetDelegateForFunctionPointer<GetBox>(Marshal.ReadIntPtr(vtable, SlotRemoteMonitorsBoundingBox * IntPtr.Size));
            return get(p, out var l, out var t, out var r, out var b) == 0 ? (l, t, r, b) : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or InvalidCastException or COMException) { return null; }
        finally { Marshal.Release(p); Marshal.Release(unknown); }
    }
}

/// <summary>Human-readable texts for RDP disconnect reasons and logon errors.</summary>
internal static class RdpReasons
{
    // Disconnect reasons that are normal (user logged off / closed the session).
    public static bool IsUserInitiated(int reason) => reason is 1 or 2 or 3 or 0xB08 or 0x0C;

    public static string Describe(int reason) => reason switch
    {
        1 => "The session ended normally.",
        2 => "The remote session was closed by the server administrator or another user.",
        3 => "The remote session was ended by the server.",
        0x104 or 0x204 => "The server could not be reached. Check the host name, that Remote Desktop is enabled, and the firewall.",
        0x108 or 0x508 => "The connection timed out.",
        0x208 => "The host name could not be resolved.",
        0x408 => "The server refused the connection.",
        0x904 => "The network connection was lost.",
        0x0B08 => "The session was disconnected.",
        0x3 or 0x0C => "The connection was closed.",
        0x7 => "The server could not be authenticated.",
        0xB09 => "Network Level Authentication is required by the server but could not be completed.",
        0x1308 or 0x2108 => "Sign-in failed. Check the user name and password.",
        0x1708 or 0x2308 => "The server's certificate could not be verified and the connection was stopped.",
        0x1A08 => "The account is locked or disabled.",
        0x1B08 or 0x1F08 => "The password has expired or must be changed before signing in.",
        0x2E08 => "Network Level Authentication failed.",
        0x2F08 or 0x3008 => "The RD Gateway rejected the connection or could not be reached.",
        0x50331661 => "The remote session was disconnected because another user connected.",
        _ => $"The connection closed (code 0x{reason:X}).",
    };

    public static string DescribeLogonError(int code) => code switch
    {
        -2 => "The user's password must be changed.",
        -3 => "Sign-in failed.",
        -5 => "Signing in was cancelled.",
        _ => $"Sign-in failed (code {code}).",
    };

    public static string DescribeFatal(int code) => code switch
    {
        0 => "An unknown error occurred in the Remote Desktop control.",
        1 => "The Remote Desktop control ran out of memory.",
        2 => "The Remote Desktop control could not create a window.",
        _ => $"The Remote Desktop control stopped (fatal error {code}).",
    };
}
