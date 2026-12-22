using System.Globalization;
using SessionCTRL.Core;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Ssh;
using Renci.SshNet;

namespace SessionCTRL.Infrastructure.Transfers;

/// <summary>
/// Legacy fallback for servers without the SFTP subsystem. File data moves over SCP; browsing and file
/// management use POSIX shell commands (ls, mkdir, mv, rm, chmod) with strict quoting. Resume is not available.
/// </summary>
public sealed class ScpFileSystem : IRemoteFileSystem
{
    private readonly SshLink<SshClient> _shell;
    private readonly SshLink<ScpClient> _scp;
    private bool? _gnuLs;

    public ScpFileSystem(SshLink<SshClient> shell, SshLink<ScpClient> scp)
    {
        _shell = shell;
        _scp = scp;
        _scp.Client.RemotePathTransformation = RemotePathTransformation.ShellQuote;
        _scp.Client.OperationTimeout = TimeSpan.FromSeconds(60);
    }

    public string ProtocolName => "SCP";
    public bool IsConnected => _shell.Client.IsConnected && _scp.Client.IsConnected;
    public bool SupportsResume => false;
    public bool SupportsPermissions => true;

    private static string Q(string s) => EnvironmentVariableParser.ShellQuote(s);

    private async Task<string> RunAsync(string command, CancellationToken ct, bool throwOnError = true)
    {
        using var cmd = _shell.Client.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(60);
        await cmd.ExecuteAsync(ct).ConfigureAwait(false);
        if (throwOnError && cmd.ExitStatus is { } code && code != 0)
            throw new IOException(string.IsNullOrWhiteSpace(cmd.Error) ? $"Remote command failed with exit code {code}." : cmd.Error.Trim());
        return cmd.Result;
    }

    public async Task<string> GetHomeDirectoryAsync(CancellationToken ct)
    {
        var home = (await RunAsync("pwd", ct).ConfigureAwait(false)).Trim();
        return home.StartsWith('/') ? home : "/";
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct)
    {
        _gnuLs ??= (await RunAsync("LC_ALL=C ls --time-style=+%s -d / >/dev/null 2>&1 && echo yes || echo no", ct, false).ConfigureAwait(false)).Trim() == "yes";
        var cmd = _gnuLs == true ? $"LC_ALL=C ls -la --time-style=+%s -- {Q(path)}" : $"LC_ALL=C ls -la -- {Q(path)}";
        var output = await RunAsync(cmd, ct).ConfigureAwait(false);
        return ParseLs(output, path, _gnuLs == true);
    }

    internal static List<RemoteEntry> ParseLs(string output, string dir, bool epochTimes)
    {
        var list = new List<RemoteEntry>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 10 || line.StartsWith("total ", StringComparison.Ordinal)) continue;
            var fieldsBeforeName = epochTimes ? 6 : 8;
            var parts = SplitFields(line, fieldsBeforeName, out var name);
            if (parts == null || name == null) continue;
            var perms = parts[0];
            var isLink = perms[0] == 'l';
            if (isLink)
            {
                var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow > 0) name = name[..arrow];
            }
            if (name is "." or ".." || name.Contains('/')) continue;
            long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            DateTimeOffset? mtime = null;
            if (epochTimes && long.TryParse(parts[5], out var epoch)) mtime = DateTimeOffset.FromUnixTimeSeconds(epoch);
            list.Add(new RemoteEntry(name, SafeNames.CombineRemote(dir, name), perms[0] == 'd', isLink, size, mtime, ParseMode(perms), parts[2]));
        }
        return list;
    }

    private static string[]? SplitFields(string line, int count, out string? rest)
    {
        var fields = new string[count];
        var i = 0;
        for (var f = 0; f < count; f++)
        {
            while (i < line.Length && line[i] == ' ') i++;
            var start = i;
            while (i < line.Length && line[i] != ' ') i++;
            if (start == i) { rest = null; return null; }
            fields[f] = line[start..i];
        }
        if (i < line.Length && line[i] == ' ') i++;
        rest = i < line.Length ? line[i..] : null;
        return fields;
    }

    private static int? ParseMode(string perms)
    {
        if (perms.Length < 10) return null;
        var m = 0;
        for (var i = 0; i < 9; i++)
            if (perms[i + 1] is 'r' or 'w' or 'x' or 's' or 't') m |= 1 << (8 - i);
        return m;
    }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct)
    {
        var output = await RunAsync($"LC_ALL=C ls -lad {(_gnuLs == true ? "--time-style=+%s " : "")}-- {Q(path)} 2>/dev/null", ct, throwOnError: false).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(output)) return null;
        var parent = SafeNames.RemoteParent(path);
        var entries = ParseLs(output.Replace(path, SafeNames.RemoteFileName(path)), parent, _gnuLs == true);
        return entries.FirstOrDefault() is { } e ? e with { FullPath = path } : null;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct) => RunAsync($"mkdir -- {Q(path)}", ct);
    public Task DeleteFileAsync(string path, CancellationToken ct) => RunAsync($"rm -f -- {Q(path)}", ct);
    public Task DeleteDirectoryAsync(string path, CancellationToken ct) => RunAsync($"rm -rf -- {Q(path)}", ct);
    public Task RenameAsync(string from, string to, bool overwrite, CancellationToken ct) => RunAsync($"mv {(overwrite ? "-f" : "-n")} -- {Q(from)} {Q(to)}", ct);
    public Task SetPermissionsAsync(string path, int mode, CancellationToken ct) => RunAsync($"chmod {Convert.ToString(mode & 0xFFF, 8)} -- {Q(path)}", ct);
    public Task SetModifiedTimeAsync(string path, DateTimeOffset modifiedUtc, CancellationToken ct)
        => RunAsync($"touch -d @{modifiedUtc.ToUnixTimeSeconds()} -- {Q(path)} 2>/dev/null || true", ct, throwOnError: false);

    public Task UploadAsync(Stream source, string remotePath, long offset, CancellationToken ct)
    {
        if (offset > 0) throw new NotSupportedException("SCP cannot resume uploads.");
        return Task.Run(() =>
        {
            using var reg = ct.Register(() => { try { _scp.Client.Disconnect(); } catch (Exception) { } });
            _scp.Client.Upload(source, remotePath);
            ct.ThrowIfCancellationRequested();
        }, ct);
    }

    public Task DownloadAsync(string remotePath, Stream destination, long offset, CancellationToken ct)
    {
        if (offset > 0) throw new NotSupportedException("SCP cannot resume downloads.");
        return Task.Run(() =>
        {
            using var reg = ct.Register(() => { try { _scp.Client.Disconnect(); } catch (Exception) { } });
            _scp.Client.Download(remotePath, destination);
            ct.ThrowIfCancellationRequested();
        }, ct);
    }

    public void Dispose()
    {
        _scp.Dispose();
        _shell.Dispose();
    }
}
