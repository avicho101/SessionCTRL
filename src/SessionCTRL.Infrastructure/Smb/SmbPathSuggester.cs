using System.ComponentModel;
using System.Runtime.InteropServices;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Infrastructure.Smb;

public sealed record SmbSuggestionResult(IReadOnlyList<SmbSuggestion> Suggestions, bool Unavailable, string? Note = null)
{
    public static readonly SmbSuggestionResult Empty = new(Array.Empty<SmbSuggestion>(), false);
}

/// <summary>
/// Lists share or folder names for the SMB copy destination box. All filesystem and network calls run on a
/// worker thread (<see cref="Task.Run(Action)"/>) and observe <see cref="CancellationToken"/> between entries, so
/// the UI thread never waits on SMB. Credentials are used only for the temporary connection opened for one lookup
/// and are disposed when it ends; failures are returned quietly instead of dialog errors.
/// </summary>
public sealed class SmbPathSuggester
{
    private readonly ISmbConnector _connector;

    public SmbPathSuggester(ISmbConnector? connector = null)
    {
        _connector = connector ?? WindowsSmbConnector.Instance;
    }

    public async Task<SmbSuggestionResult> GetSuggestionsAsync(string? input, SmbCredentials? credentials, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!SmbDestinationCompletion.TryParseQuery(input, out var query)) return SmbSuggestionResult.Empty;
        var user = string.IsNullOrWhiteSpace(credentials?.UserName) ? null : credentials!.UserName.Trim();
        var password = credentials?.Password ?? "";
        return await Task.Run(() => Resolve(query, user, password, ct), ct).ConfigureAwait(false);
    }

    private SmbSuggestionResult Resolve(SmbDestinationQuery query, string? user, string password, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (query.IsLocal)
            {
                if (!Directory.Exists(query.DirectoryPath)) return Unavailable();
                var names = EnumerateFolders(query.DirectoryPath, ct);
                return new SmbSuggestionResult(SmbDestinationCompletion.Filter(query, names, SmbSuggestionKind.Folder), false);
            }

            if (string.IsNullOrWhiteSpace(query.Server)) return Unavailable();
            if (query.Level == SmbCompletionLevel.ServerShares)
            {
                using var ipc = _connector.Connect($@"\\{query.Server}\IPC$", user, password);
                ct.ThrowIfCancellationRequested();
                var shares = EnumerateShares(query.Server!, ct);
                return new SmbSuggestionResult(SmbDestinationCompletion.Filter(query, shares, SmbSuggestionKind.Share), false);
            }

            if (string.IsNullOrWhiteSpace(query.Share)) return Unavailable();
            using var share = _connector.Connect($@"\\{query.Server}\{query.Share}", user, password);
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(query.DirectoryPath)) return Unavailable();
            var folders = EnumerateFolders(query.DirectoryPath, ct);
            return new SmbSuggestionResult(SmbDestinationCompletion.Filter(query, folders, SmbSuggestionKind.Folder), false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is SmbConnectionException or IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return Unavailable();
        }
    }

    private static SmbSuggestionResult Unavailable() => new(Array.Empty<SmbSuggestion>(), true, "No suggestions");

    private static List<string> EnumerateFolders(string directory, CancellationToken ct)
    {
        var names = new List<string>();
        foreach (var path in Directory.EnumerateDirectories(directory))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(name)) names.Add(name);
        }
        return names;
    }

    private static List<string> EnumerateShares(string server, CancellationToken ct)
    {
        const int ErrorMoreData = 234;
        var names = new List<string>();
        var resume = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rc = NetShareEnum(server, 1, out var buffer, -1, out var entriesRead, out _, ref resume);
            if (rc != 0 && rc != ErrorMoreData)
                throw new IOException($"Windows could not list shares on {server} (error {rc}).");
            try
            {
                var stride = Marshal.SizeOf<SHARE_INFO_1>();
                for (var i = 0; i < entriesRead; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var info = Marshal.PtrToStructure<SHARE_INFO_1>(new IntPtr(buffer.ToInt64() + (long)i * stride));
                    if (info.shi1_netname == IntPtr.Zero) continue;
                    // Disk tree shares include hidden administrative shares such as C$ (special flag in the high word).
                    if ((info.shi1_type & 0xFFFF) != 0) continue;
                    var name = Marshal.PtrToStringUni(info.shi1_netname);
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
            }
            finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
            if (rc != ErrorMoreData) break;
            ct.ThrowIfCancellationRequested();
        }
        return names;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHARE_INFO_1
    {
        public IntPtr shi1_netname;
        public uint shi1_type;
        public IntPtr shi1_remark;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string servername, int level, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref int resume_handle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
