using System.Runtime.InteropServices;

namespace SessionCTRL.Infrastructure.Smb;

/// <summary>
/// A path the SMB copier works with: a local/rooted path (drive letter or mapped drive) or a UNC share
/// path (<c>\\server\share[\folder]</c>). Parsing is strict so mistakes are reported before any I/O starts.
/// </summary>
public sealed record SmbPath(SmbPathKind Kind, string FullPath, string? Server, string? Share)
{
    public bool IsUnc => Kind == SmbPathKind.Unc;

    /// <summary><c>\\server\share</c> for a UNC path; null for local paths.</summary>
    public string? ShareRoot => IsUnc ? $@"\\{Server}\{Share}" : null;

    /// <summary><c>\\server</c> for a UNC path; null for local paths.</summary>
    public string? ServerRoot => IsUnc ? $@"\\{Server}" : null;

    /// <summary>True when the user's text ended with a folder separator (so a destination is treated as a folder).</summary>
    public static bool EndsWithSeparator(string? input)
    {
        var text = Unquote(input);
        return text.Length > 0 && (text[^1] == '\\' || text[^1] == '/');
    }

    public static bool TryParse(string? input, out SmbPath path, out string? error)
    {
        path = null!;
        error = null;
        var text = Unquote(input);
        if (text.Length == 0) { error = "Enter a folder or file path."; return false; }

        var normalized = text.Replace('/', '\\');
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal) || normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            // Extended/device prefix on a drive path: treat as the plain local path.
            var rest = normalized[4..];
            if (rest.Length < 3 || rest[1] != ':' || rest[2] != '\\')
            {
                error = @"That is not a valid path. Use a local path such as D:\Folder or a network path such as \\PC\Share.";
                return false;
            }
            normalized = rest;
        }

        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return TryParseUncSegments(normalized, normalized[2..], out path, out error);
        }

        // Short network form accepted by the destination box: 10.5.45.7/c$/Backups or host.domain/share.
        // Only dotted/IP/localhost hosts are treated this way so a bare relative path such as "folder\sub" is still rejected.
        if (!Path.IsPathFullyQualified(normalized))
        {
            var slash = normalized.IndexOf('\\');
            if (slash > 0)
            {
                var host = normalized[..slash];
                if ((host.Contains('.') || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) && IsValidSegment(host))
                    return TryParseUncSegments(normalized, normalized, out path, out error);
            }
        }

        return TryParseLocal(normalized, out path, out error);
    }

    private static bool TryParseUncSegments(string normalized, string afterSlashes, out SmbPath path, out string? error)
    {
        path = null!;
        error = null;
        var segments = afterSlashes.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            error = @"Enter the full network share path, for example \\PC\Share or \\PC\C$\folder.";
            return false;
        }
        if (!IsValidSegment(segments[0]) || !IsValidSegment(segments[1]))
        {
            error = "The computer or share name in the network path is not valid.";
            return false;
        }
        for (var i = 2; i < segments.Length; i++)
        {
            if (!IsValidSegment(segments[i]))
            {
                error = $"“{segments[i]}” is not a valid folder or file name.";
                return false;
            }
        }
        var full = $@"\\{segments[0]}\{segments[1]}" + (segments.Length > 2 ? "\\" + string.Join('\\', segments[2..]) : "");
        path = new SmbPath(SmbPathKind.Unc, full, segments[0], segments[1]);
        return true;
    }

    private static bool TryParseLocal(string text, out SmbPath path, out string? error)
    {
        path = null!;
        error = null;
        var expanded = Environment.ExpandEnvironmentVariables(text);
        if (!Path.IsPathFullyQualified(expanded))
        {
            error = @"Enter a full path such as D:\Backups, or a network path such as \\PC\Share.";
            return false;
        }
        try
        {
            var full = Path.GetFullPath(expanded);
            // Keep roots ("C:\") intact; drop trailing separators elsewhere so joins are predictable.
            if (full.Length > 3) full = full.TrimEnd('\\');
            else if (full.Length == 2 && full[1] == ':') full += "\\";
            path = new SmbPath(SmbPathKind.Local, full, null, null);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"That path is not valid: {ex.Message}";
            return false;
        }
    }

    private static string Unquote(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
            text = text[1..^1].Trim();
        return text;
    }

    private static bool IsValidSegment(string s)
    {
        if (s.Length == 0 || s == "." || s == "..") return false;
        foreach (var ch in s)
            if (ch < 32 || ch is '<' or '>' or ':' or '"' or '|' or '?' or '*' or '/' or '\\')
                return false;
        return true;
    }

    /// <summary>Trims trailing separators for comparisons, keeping a drive root intact.</summary>
    internal static string NormalizeForCompare(string fullPath)
    {
        if (fullPath.Length > 3) return fullPath.TrimEnd('\\');
        if (fullPath.Length == 2 && fullPath[1] == ':') return fullPath + "\\";
        return fullPath;
    }
}

public enum SmbPathKind { Local, Unc }

/// <summary>Credentials for one side of an SMB copy. Kept in memory for the duration of the copy only.</summary>
public sealed record SmbCredentials(string UserName, string Password)
{
    public bool IsEmpty => string.IsNullOrEmpty(UserName) && string.IsNullOrEmpty(Password);
}

/// <summary>A user-facing failure while setting up or running an SMB copy.</summary>
public sealed class SmbCopyException : Exception
{
    public SmbCopyException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Raised when Windows refuses a connection to a network share.</summary>
public sealed class SmbConnectionException : Exception
{
    public SmbConnectionException(string message, int errorCode) : base(message) { ErrorCode = errorCode; }
    public int ErrorCode { get; }
}

/// <summary>Opens an authenticated SMB session for a UNC share. Disposing the result closes a session we opened.</summary>
public interface ISmbConnector
{
    IDisposable Connect(string shareRoot, string? userName, string? password);
}

/// <summary>
/// Connects to a Windows share with <c>WNetAddConnection2</c> using <c>CONNECT_TEMPORARY</c> credentials that
/// are never written to the credential manager or the user's profile. Connections that already exist in the
/// Windows session are left alone and reused.
/// </summary>
public sealed class WindowsSmbConnector : ISmbConnector
{
    public static WindowsSmbConnector Instance { get; } = new();

    private const uint RESOURCE_CONNECTED = 0x00000001;
    private const uint RESOURCETYPE_DISK = 0x00000001;
    private const uint CONNECT_TEMPORARY = 0x00000004;
    private const int NO_ERROR = 0;
    private const int ERROR_MORE_DATA = 234;

    private WindowsSmbConnector() { }

    public IDisposable Connect(string shareRoot, string? userName, string? password)
    {
        if (string.IsNullOrEmpty(userName) && string.IsNullOrEmpty(password)) return NoopDisposable.Instance;
        // An existing connection to the same share (or server) is reused: Windows would reject different
        // credentials with ERROR_SESSION_CREDENTIAL_CONFLICT anyway, and we must not tear down the user's session.
        if (IsAlreadyConnected(shareRoot)) return NoopDisposable.Instance;

        var remote = Marshal.StringToHGlobalUni(shareRoot);
        try
        {
            var nr = new NETRESOURCE { dwType = RESOURCETYPE_DISK, lpRemoteName = remote };
            var rc = WNetAddConnection2W(ref nr, string.IsNullOrEmpty(password) ? null : password,
                string.IsNullOrEmpty(userName) ? null : userName, CONNECT_TEMPORARY);
            if (rc != NO_ERROR) throw new SmbConnectionException(Describe(rc, shareRoot), rc);
        }
        finally { Marshal.FreeHGlobal(remote); }

        return new ConnectionScope(shareRoot);
    }

    private static bool IsAlreadyConnected(string shareRoot)
    {
        var serverRoot = ServerOf(shareRoot);
        var rc = WNetOpenEnumW(RESOURCE_CONNECTED, RESOURCETYPE_DISK, 0, IntPtr.Zero, out var hEnum);
        if (rc != NO_ERROR) return false;
        try
        {
            var size = 16 * 1024;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var stride = Marshal.SizeOf<NETRESOURCE>();
                while (true)
                {
                    var count = uint.MaxValue;
                    var bufSize = (uint)size;
                    rc = WNetEnumResourceW(hEnum, ref count, buffer, ref bufSize);
                    if (rc != NO_ERROR && rc != ERROR_MORE_DATA) break;
                    for (var i = 0; i < count; i++)
                    {
                        var nr = Marshal.PtrToStructure<NETRESOURCE>(buffer + i * stride);
                        var remote = nr.lpRemoteName == IntPtr.Zero ? null : Marshal.PtrToStringUni(nr.lpRemoteName);
                        if (remote == null) continue;
                        if (remote.Equals(shareRoot, StringComparison.OrdinalIgnoreCase)
                            || remote.Equals(serverRoot, StringComparison.OrdinalIgnoreCase)
                            || remote.StartsWith(shareRoot + "\\", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    if (rc == NO_ERROR) break;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { WNetCloseEnum(hEnum); }
        return false;
    }

    private static string ServerOf(string shareRoot)
    {
        var rest = shareRoot.StartsWith(@"\\", StringComparison.Ordinal) ? shareRoot[2..] : shareRoot;
        var slash = rest.IndexOf('\\');
        return @"\\" + (slash < 0 ? rest : rest[..slash]);
    }

    private static string Describe(int code, string shareRoot)
    {
        var server = ServerOf(shareRoot);
        var detail = code switch
        {
            5 => $"Access to {shareRoot} was denied. Check that the account is allowed to use this share and its files.",
            86 or 1326 => $"Windows rejected the user name or password for {server}. Use the full account name (for a Microsoft account, the email address) and check the password.",
            1219 => $"{server} is already connected with different credentials. Disconnect it first (net use {shareRoot} /delete), or leave the user name and password empty to use the existing connection.",
            53 or 67 or 1203 => $"{shareRoot} was not found on the network. Check the computer name, the share name and that the other PC is on.",
            1231 or 1232 or 1222 => $"The network path to {server} is unreachable. Check the network connection and that the other PC is on.",
            1327 or 1331 or 1909 => "The account cannot sign in right now (it may be disabled, restricted or locked out).",
            _ => $"Windows could not connect to {shareRoot}: {new System.ComponentModel.Win32Exception(code).Message} (error {code}).",
        };
        return detail;
    }

    private sealed class ConnectionScope : IDisposable
    {
        private readonly string _shareRoot;
        private int _disposed;
        public ConnectionScope(string shareRoot) { _shareRoot = shareRoot; }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            // dwFlags = 0: do not update the user's persistent connections; fForce: close even if open handles remain.
            WNetCancelConnection2W(_shareRoot, 0, true);
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static NoopDisposable Instance { get; } = new();
        public void Dispose() { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NETRESOURCE
    {
        public uint dwScope;
        public uint dwType;
        public uint dwDisplayType;
        public uint dwUsage;
        public IntPtr lpLocalName;
        public IntPtr lpRemoteName;
        public IntPtr lpComment;
        public IntPtr lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2W(ref NETRESOURCE lpNetResource,
        [MarshalAs(UnmanagedType.LPWStr)] string? lpPassword, [MarshalAs(UnmanagedType.LPWStr)] string? lpUsername, uint dwFlags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2W(string lpName, uint dwFlags, [MarshalAs(UnmanagedType.Bool)] bool fForce);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetOpenEnumW(uint dwScope, uint dwType, uint dwUsage, IntPtr lpNetResource, out IntPtr lphEnum);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetEnumResourceW(IntPtr hEnum, ref uint lpcCount, IntPtr lpBuffer, ref uint lpBufferSize);

    [DllImport("mpr.dll")]
    private static extern int WNetCloseEnum(IntPtr hEnum);
}
