using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace SessionCTRL.Infrastructure.Transfers;

/// <summary>SFTP implementation (primary protocol).</summary>
public sealed class SftpFileSystem : IRemoteFileSystem
{
    private const int ChunkSize = 64 * 1024;
    private readonly SshLink<SftpClient> _link;

    public SftpFileSystem(SshLink<SftpClient> link)
    {
        _link = link;
        _link.Client.OperationTimeout = TimeSpan.FromSeconds(60);
    }

    private SftpClient C => _link.Client;
    public string ProtocolName => "SFTP";
    public bool IsConnected => C.IsConnected;
    public bool SupportsResume => true;
    public bool SupportsPermissions => true;
    public string Route => _link.Route;

    public Task<string> GetHomeDirectoryAsync(CancellationToken ct) => Task.FromResult(C.WorkingDirectory ?? "/");

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        var list = new List<RemoteEntry>();
        await foreach (var f in C.ListDirectoryAsync(path, ct).ConfigureAwait(false))
        {
            if (f.Name is "." or "..") continue;
            list.Add(ToEntry(f.Name, f.FullName, f.Attributes, f.IsSymbolicLink));
        }
        // Resolve symlinked directories so they can be browsed.
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].IsSymlink) continue;
            try
            {
                var target = await C.GetAttributesAsync(list[i].FullPath, ct).ConfigureAwait(false);
                list[i] = list[i] with { IsDirectory = target.IsDirectory, Size = target.Size };
            }
            catch (SftpPathNotFoundException) { }
            catch (SftpPermissionDeniedException) { }
        }
        return list;
    }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        try
        {
            var a = await C.GetAttributesAsync(path, ct).ConfigureAwait(false);
            return ToEntry(SafeNames.RemoteFileName(path), path, a, a.IsSymbolicLink);
        }
        catch (SftpPathNotFoundException) { return null; }
    }

    private static RemoteEntry ToEntry(string name, string full, SftpFileAttributes a, bool symlink) => new(
        name, full, a.IsDirectory, symlink, a.Size,
        a.LastWriteTimeUtc == default ? null : new DateTimeOffset(DateTime.SpecifyKind(a.LastWriteTimeUtc, DateTimeKind.Utc)),
        ModeOf(a),
        a.UserId.ToString());

    private static int ModeOf(SftpFileAttributes a)
    {
        var m = 0;
        if (a.OwnerCanRead) m |= 0x100; if (a.OwnerCanWrite) m |= 0x80; if (a.OwnerCanExecute) m |= 0x40;
        if (a.GroupCanRead) m |= 0x20; if (a.GroupCanWrite) m |= 0x10; if (a.GroupCanExecute) m |= 0x8;
        if (a.OthersCanRead) m |= 0x4; if (a.OthersCanWrite) m |= 0x2; if (a.OthersCanExecute) m |= 0x1;
        return m;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => C.CreateDirectoryAsync(path, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct) => C.DeleteFileAsync(path, ct);

    public async Task DeleteDirectoryAsync(string path, CancellationToken ct)
    {
        foreach (var e in await ListAsync(path, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (e.IsDirectory && !e.IsSymlink) await DeleteDirectoryAsync(e.FullPath, ct).ConfigureAwait(false);
            else await C.DeleteFileAsync(e.FullPath, ct).ConfigureAwait(false);
        }
        await C.DeleteDirectoryAsync(path, ct).ConfigureAwait(false);
    }

    public async Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct)
    {
        if (overwrite)
        {
            // posix-rename@openssh.com replaces atomically when the server supports it.
            try
            {
                await Task.Run(() => C.RenameFile(from, to, isPosix: true), ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is NotSupportedException or SshException) { }
            // Server lacks posix-rename: replace non-atomically (the source is complete at this point).
            if (await StatAsync(to, ct).ConfigureAwait(false) != null)
                await C.DeleteFileAsync(to, ct).ConfigureAwait(false);
        }
        await C.RenameFileAsync(from, to, ct).ConfigureAwait(false);
    }

    public Task SetPermissionsAsync(string path, int mode, CancellationToken ct)
        => Task.Run(() => C.ChangePermissions(path, Convert.ToInt16(Convert.ToString(mode & 0xFFF, 8))), ct);

    public Task SetModifiedTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken ct)
        => Task.Run(() => C.SetLastWriteTimeUtc(path, modifiedUtc.UtcDateTime), ct);

    public async Task UploadAsync(Stream source, string remotePath, long offset, CancellationToken ct)
    {
        var mode = offset > 0 ? FileMode.OpenOrCreate : FileMode.Create;
        await using var remote = await C.OpenAsync(remotePath, mode, FileAccess.Write, ct).ConfigureAwait(false);
        if (offset > 0) remote.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[ChunkSize];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            await remote.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        await remote.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task DownloadAsync(string remotePath, Stream destination, long offset, CancellationToken ct)
    {
        await using var remote = await C.OpenAsync(remotePath, FileMode.Open, FileAccess.Read, ct).ConfigureAwait(false);
        if (offset > 0) remote.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[ChunkSize];
        int read;
        while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _link.Dispose();
}
