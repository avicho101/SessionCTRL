namespace SessionCTRL.Infrastructure.Transfers;

public sealed record RemoteEntry(string Name, string FullPath, bool IsDirectory, bool IsSymlink, long Size, DateTimeOffset? ModifiedUtc, int? Permissions, string? Owner)
{
    public string PermissionsText => Permissions is { } p ? FormatPermissions(p, IsDirectory) : "";

    public static string FormatPermissions(int mode, bool isDir)
    {
        Span<char> c = stackalloc char[10];
        c[0] = isDir ? 'd' : '-';
        var flags = "rwxrwxrwx";
        for (var i = 0; i < 9; i++) c[i + 1] = (mode & (1 << (8 - i))) != 0 ? flags[i] : '-';
        return new string(c);
    }
}

/// <summary>Remote file operations used by the file browser and transfer queue.</summary>
public interface IRemoteFileSystem : IDisposable
{
    string ProtocolName { get; }
    bool IsConnected { get; }
    /// <summary>Whether partial files can be continued from an offset.</summary>
    bool SupportsResume { get; }
    bool SupportsPermissions { get; }

    Task<string> GetHomeDirectoryAsync(CancellationToken ct);
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct);
    /// <summary>Returns null when the path does not exist.</summary>
    Task<RemoteEntry?> StatAsync(string path, CancellationToken ct);
    Task CreateDirectoryAsync(string path, CancellationToken ct);
    Task DeleteFileAsync(string path, CancellationToken ct);
    Task DeleteDirectoryAsync(string path, CancellationToken ct);
    Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct);
    Task SetPermissionsAsync(string path, int mode, CancellationToken ct);
    Task SetModifiedTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken ct);

    /// <summary>Writes <paramref name="source"/> to <paramref name="remotePath"/> starting at <paramref name="offset"/> (0 = truncate).</summary>
    Task UploadAsync(Stream source, string remotePath, long offset, CancellationToken ct);

    /// <summary>Reads <paramref name="remotePath"/> from <paramref name="offset"/> into <paramref name="destination"/>.</summary>
    Task DownloadAsync(string remotePath, Stream destination, long offset, CancellationToken ct);
}

/// <summary>Opens remote file systems for a saved session (used by the queue to get its own connection).</summary>
public interface IRemoteFileSystemFactory
{
    Task<IRemoteFileSystem> OpenAsync(Guid sessionId, CancellationToken ct);
}
