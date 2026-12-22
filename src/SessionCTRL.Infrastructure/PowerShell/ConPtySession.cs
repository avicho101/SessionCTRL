using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>
/// Runs an interactive PowerShell process in a Windows pseudo console (ConPTY). The output is the real VT
/// stream, including PSReadLine colours, syntax highlighting and its completion menu, and can be displayed
/// by the xterm.js terminal already bundled with SessionCTRL.
/// </summary>
public sealed class ConPtySession : IPowerShellPty
{
    private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint INFINITE = 0xFFFFFFFF;

    private readonly object _writeGate = new();
    private IntPtr _hPC;
    private IntPtr _hProcess;
    private FileStream? _input;
    private FileStream? _output;
    private Task _readTask = Task.CompletedTask;
    private Task _waitTask = Task.CompletedTask;
    private volatile bool _disposed;
    private volatile bool _exited;

    public ConPtySession(string? workingDirectory = null, uint cols = 120, uint rows = 32)
    {
        WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        ShellPath = LocalPowerShellProcess.FindShell(out var isPwsh);
        ShellName = isPwsh ? "PowerShell 7" : "Windows PowerShell";
        var cwd = WorkingDirectory;

        if (!CreatePipe(out var ptyIn, out var inputWrite, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!CreatePipe(out var outputRead, out var ptyOut, IntPtr.Zero, 0))
        {
            ptyIn.Dispose(); inputWrite.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            var hr = CreatePseudoConsole(new COORD { X = (short)Math.Clamp(cols, 2, 1000), Y = (short)Math.Clamp(rows, 2, 500) },
                ptyIn.DangerousGetHandle(), ptyOut.DangerousGetHandle(), 0, out _hPC);
            if (hr != 0) throw new Win32Exception(hr);
        }
        finally
        {
            ptyIn.Dispose();
            ptyOut.Dispose();
        }
        // The pseudo console holds its own duplicated ends of the pipes; the originals are no longer needed.
        // (ptyIn / ptyOut were owned SafeFileHandles and are closed above.)

        var attrSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
        var attrList = Marshal.AllocHGlobal(attrSize);
        var cmd = new StringBuilder($"\"{ShellPath}\" -NoLogo -NoProfile");
        var si = new STARTUPINFOEX();
        si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
        try
        {
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, _hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            si.lpAttributeList = attrList;
            if (!CreateProcessW(ShellPath, cmd, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT, IntPtr.Zero, cwd, ref si, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(pi.hThread);
            _hProcess = pi.hProcess;
            ProcessId = pi.dwProcessId;
        }
        catch
        {
            Marshal.FreeHGlobal(attrList);
            inputWrite.Dispose(); outputRead.Dispose();
            if (_hPC != IntPtr.Zero) { ClosePseudoConsole(_hPC); _hPC = IntPtr.Zero; }
            throw;
        }
        DeleteProcThreadAttributeList(attrList);
        Marshal.FreeHGlobal(attrList);

        _input = new FileStream(inputWrite, FileAccess.Write, 8192, isAsync: false);
        _output = new FileStream(outputRead, FileAccess.Read, 8192, isAsync: false);
        _readTask = Task.Factory.StartNew(ReadLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _waitTask = Task.Factory.StartNew(WaitLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public string WorkingDirectory { get; }
    public string ShellPath { get; }
    public string ShellName { get; }
    public int ProcessId { get; }
    public bool IsRunning => !_disposed && !_exited;

    public event Action<byte[]>? OutputReceived;
    public event Action<int>? Exited;

    private void ReadLoop()
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var n = _output!.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                var chunk = new byte[n];
                Buffer.BlockCopy(buffer, 0, chunk, 0, n);
                try { OutputReceived?.Invoke(chunk); }
                catch (Exception) { /* a subscriber error must not stop the terminal reader */ }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException) { }
    }

    private void WaitLoop()
    {
        var code = 0;
        try
        {
            WaitForSingleObject(_hProcess, INFINITE);
            if (GetExitCodeProcess(_hProcess, out var raw)) code = unchecked((int)raw);
        }
        catch (Exception) { }
        finally
        {
            _exited = true;
            var h = _hProcess;
            _hProcess = IntPtr.Zero;
            if (h != IntPtr.Zero) CloseHandle(h);
            try { _output?.Dispose(); } catch (Exception) { }
            try { Exited?.Invoke(code); } catch (Exception) { }
        }
    }

    public void Write(byte[] data)
    {
        if (_disposed || data.Length == 0) return;
        lock (_writeGate)
        {
            try { _input?.Write(data, 0, data.Length); _input?.Flush(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }

    public void Resize(uint cols, uint rows)
    {
        var h = _hPC;
        if (h != IntPtr.Zero) ResizePseudoConsole(h, new COORD { X = (short)Math.Clamp(cols, 2, 1000), Y = (short)Math.Clamp(rows, 2, 500) });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_hProcess != IntPtr.Zero && !_exited) TerminateProcess(_hProcess, 1); } catch (Exception) { }
        try { _input?.Dispose(); } catch (Exception) { }
        var h = _hPC;
        _hPC = IntPtr.Zero;
        if (h != IntPtr.Zero) { try { ClosePseudoConsole(h); } catch (Exception) { } }
        try { _waitTask.Wait(500); } catch (Exception) { }
        try { _output?.Dispose(); } catch (Exception) { }
    }

    // ---------------------------------------------------------------- native

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
