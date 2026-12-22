using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;
using Session = SessionCTRL.Core.Models.Session;

namespace SessionCTRL.Infrastructure.Transfers;

/// <summary>Opens SFTP (or SCP fallback) file systems for saved sessions.</summary>
public sealed class SessionFileSystemFactory : IRemoteFileSystemFactory
{
    private readonly DataStore _store;
    private readonly SettingsService _settings;
    private readonly SshConnector _connector;

    public SessionFileSystemFactory(DataStore store, SettingsService settings, SshConnector connector)
    {
        _store = store;
        _settings = settings;
        _connector = connector;
    }

    public async Task<IRemoteFileSystem> OpenAsync(Guid sessionId, CancellationToken ct)
    {
        var session = _store.GetSession(sessionId) ?? throw new ConnectionFailedException(FailureKind.Configuration, "The session for this transfer no longer exists.");
        return await OpenAsync(session, ct).ConfigureAwait(false);
    }

    public async Task<IRemoteFileSystem> OpenAsync(Session session, CancellationToken ct)
    {
        if (session.Protocol == ConnectionProtocol.Rdp) throw new ConnectionFailedException(FailureKind.Configuration, "File transfer needs an SSH or SFTP session.");
        var protocol = _settings.Resolve(session).TransferProtocol ?? FileTransferProtocol.Sftp;
        if (protocol == FileTransferProtocol.Scp)
        {
            var shell = await _connector.ConnectSshAsync(session, ct).ConfigureAwait(false);
            try
            {
                var scp = await _connector.ConnectScpAsync(session, ct).ConfigureAwait(false);
                return new ScpFileSystem(shell, scp);
            }
            catch { shell.Dispose(); throw; }
        }
        try
        {
            var sftp = await _connector.ConnectSftpAsync(session, ct).ConfigureAwait(false);
            return new SftpFileSystem(sftp);
        }
        catch (ConnectionFailedException ex) when (ex.InnerException is Renci.SshNet.Common.SshException sx && sx.Message.Contains("subsystem", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConnectionFailedException(FailureKind.Protocol, "The server has no SFTP subsystem. Set the session's file transfer protocol to SCP.", ex);
        }
    }
}
