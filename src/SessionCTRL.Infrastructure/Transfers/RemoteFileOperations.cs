using System.Security.Cryptography;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Infrastructure.Transfers;

/// <summary>
/// Shared helpers for reading, writing and verifying files over an <see cref="IRemoteFileSystem"/>: SHA-256
/// hashing of local and remote files, atomic writes through a hidden temporary filename plus rename, and
/// small-file reads for the built-in remote text editor.
/// </summary>
public static class RemoteFileOperations
{
    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static async Task<string> Sha256LocalFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Hashes a remote file without storing it locally (downloads it into a SHA-256 sink).</summary>
    public static async Task<string> Sha256RemoteFileAsync(IRemoteFileSystem fs, string remotePath, CancellationToken ct)
    {
        using var sink = new HashSinkStream();
        await fs.DownloadAsync(remotePath, sink, 0, ct).ConfigureAwait(false);
        return sink.GetHex();
    }

    /// <summary>Reads a remote file into memory, refusing folders and files larger than <paramref name="maxBytes"/>.</summary>
    public static async Task<byte[]> ReadAllBytesAsync(IRemoteFileSystem fs, string remotePath, int maxBytes, CancellationToken ct)
    {
        var info = await fs.StatAsync(remotePath, ct).ConfigureAwait(false) ?? throw new FileNotFoundException("The remote file no longer exists.", remotePath);
        if (info.IsDirectory) throw new IOException("The remote item is a folder.");
        if (info.Size > maxBytes)
            throw new IOException($"The file is too large ({TransferJob.FormatBytes(info.Size)}); the limit is {TransferJob.FormatBytes(maxBytes)}.");
        using var ms = new MemoryStream((int)Math.Max(0, info.Size));
        await fs.DownloadAsync(remotePath, ms, 0, ct).ConfigureAwait(false);
        if (ms.Length > maxBytes) throw new IOException("The file is larger than the allowed limit.");
        return ms.ToArray();
    }

    /// <summary>Writes bytes to a remote file atomically: upload to a temporary sibling, verify its size, then rename over the target.</summary>
    public static async Task WriteAllBytesAtomicAsync(IRemoteFileSystem fs, string remotePath, byte[] data, DateTimeOffset? modifiedUtc, CancellationToken ct)
    {
        var temp = TempRemotePath(remotePath);
        try
        {
            using (var ms = new MemoryStream(data, writable: false))
                await fs.UploadAsync(ms, temp, 0, ct).ConfigureAwait(false);
            var info = await fs.StatAsync(temp, ct).ConfigureAwait(false);
            if (info == null || info.Size != data.Length)
                throw new IOException($"Upload incomplete: the server has {info?.Size ?? 0} of {data.Length} bytes.");
            await fs.RenameAsync(temp, remotePath, overwrite: true, ct).ConfigureAwait(false);
            if (modifiedUtc is { } m)
            {
                try { await fs.SetModifiedTimeAsync(remotePath, m, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
        }
        catch
        {
            try { await fs.DeleteFileAsync(temp, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>Uploads a local file atomically (temp file + size check + optional SHA-256 verification + rename).</summary>
    public static async Task UploadFileAtomicAsync(IRemoteFileSystem fs, string localPath, string remotePath, bool verify, CancellationToken ct)
    {
        var local = new FileInfo(localPath);
        if (!local.Exists) throw new FileNotFoundException("The local file no longer exists.", localPath);
        var temp = TempRemotePath(remotePath);
        try
        {
            await using (var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await fs.UploadAsync(stream, temp, 0, ct).ConfigureAwait(false);
            var uploaded = await fs.StatAsync(temp, ct).ConfigureAwait(false);
            if (uploaded == null || uploaded.Size != local.Length)
                throw new IOException($"Upload incomplete: the server has {uploaded?.Size ?? 0} of {local.Length} bytes.");
            if (verify)
            {
                var src = await Sha256LocalFileAsync(localPath, ct).ConfigureAwait(false);
                var dst = await Sha256RemoteFileAsync(fs, temp, ct).ConfigureAwait(false);
                if (!string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Checksum mismatch after upload: remote SHA-256 {dst} does not match local {src}.");
            }
            await fs.RenameAsync(temp, remotePath, overwrite: true, ct).ConfigureAwait(false);
            try { await fs.SetModifiedTimeAsync(remotePath, local.LastWriteTimeUtc, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        catch
        {
            try { await fs.DeleteFileAsync(temp, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>Downloads a remote file atomically (local temp + size check + optional SHA-256 verification + move).</summary>
    public static async Task DownloadFileAtomicAsync(IRemoteFileSystem fs, string remotePath, string localPath, bool verify, CancellationToken ct)
    {
        var remote = await fs.StatAsync(remotePath, ct).ConfigureAwait(false) ?? throw new FileNotFoundException("The remote file no longer exists.", remotePath);
        if (remote.IsDirectory) throw new IOException("The remote item is a folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
        var temp = localPath + "." + Guid.NewGuid().ToString("N")[..8] + TransferQueue.TempSuffix;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                await fs.DownloadAsync(remotePath, stream, 0, ct).ConfigureAwait(false);
            var got = new FileInfo(temp).Length;
            if (got != remote.Size) throw new IOException($"Download incomplete: received {got} of {remote.Size} bytes.");
            if (verify)
            {
                var src = await Sha256RemoteFileAsync(fs, remotePath, ct).ConfigureAwait(false);
                var dst = await Sha256LocalFileAsync(temp, ct).ConfigureAwait(false);
                if (!string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Checksum mismatch after download: local SHA-256 {dst} does not match remote {src}.");
            }
            if (remote.ModifiedUtc is { } m)
            {
                try { File.SetLastWriteTimeUtc(temp, m.UtcDateTime); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            File.Move(temp, localPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
            throw;
        }
    }

    private static string TempRemotePath(string remotePath)
    {
        var dir = SafeNames.RemoteParent(remotePath);
        var name = SafeNames.RemoteFileName(remotePath);
        return SafeNames.CombineRemote(dir, "." + name + "." + Guid.NewGuid().ToString("N")[..8] + TransferQueue.TempSuffix);
    }

    /// <summary>Write-only stream that feeds everything written to it into a SHA-256 hash.</summary>
    private sealed class HashSinkStream : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public string GetHex() => Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _hash.AppendData(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) { _hash.AppendData(buffer, offset, count); return Task.CompletedTask; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { _hash.AppendData(buffer.Span); return ValueTask.CompletedTask; }
        protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
    }
}
