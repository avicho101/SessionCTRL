using System.Text;
using SessionCTRL.Core.Windows;
using SessionCTRL.Infrastructure.PowerShell;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Client for the SessionCTRL remote agent's services mode. Each call makes sure the agent is permanently
/// installed and running on the remote PC, opens an isolated services session (list services or
/// start/stop/restart a service), sends one JSON request and closes only this client session afterwards; the
/// permanent service and its executable stay installed and running.
/// </summary>
public static class RemoteSmbServiceClient
{
    public static async Task<IReadOnlyList<WindowsServiceInfo>> ListAsync(RemoteSmbTarget target, CancellationToken ct = default)
    {
        var response = await SendAsync(target, "list", null, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        return response.Services ?? Array.Empty<WindowsServiceInfo>();
    }

    public static async Task<string> ChangeStateAsync(RemoteSmbTarget target, string serviceName, string action, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) throw new RemoteSmbServiceException("No service name was specified.");
        if (action is not ("start" or "stop" or "restart")) throw new ArgumentException("Unknown service action.", nameof(action));
        var response = await SendAsync(target, action, serviceName.Trim(), TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(response.Status) ? "OK" : response.Status!;
    }

    /// <summary>Logs the matching Remote Desktop session off the remote computer through the LocalSystem SMB agent.</summary>
    public static async Task<string> SignOutAsync(RemoteSmbTarget target, string targetUser, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetUser)) throw new RemoteSmbServiceException("No user name was specified for sign out.");
        var response = await SendAsync(target, "logoff", null, TimeSpan.FromSeconds(90), ct, targetUser.Trim()).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(response.Status) ? "Signed out." : response.Status!;
    }

    private static async Task<RemoteServiceResponse> SendAsync(RemoteSmbTarget target, string operation, string? serviceName, TimeSpan timeout, CancellationToken ct, string? userName = null)
    {
        var connection = await Task.Run(() => RemoteAgentConnection.Connect(target, "services", 0, 0, ct), ct).ConfigureAwait(false);
        try
        {
            var payload = Encoding.UTF8.GetBytes(RemoteSmbServiceProtocol.BuildRequest(1, operation, serviceName, userName));
            await RemoteSmbServiceProtocol.WriteFrameAsync(connection.Input, RemoteSmbServiceProtocol.FrameJson, payload, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            while (true)
            {
                var frame = await RemoteSmbServiceProtocol.ReadFrameAsync(connection.Output, timeoutCts.Token).ConfigureAwait(false);
                if (frame is not { } received)
                    throw new RemoteSmbServiceException("The remote services agent closed the connection before replying.");
                if (received.Type == RemoteSmbServiceProtocol.FrameJson)
                {
                    var response = RemoteSmbServiceProtocol.ParseResponse(Encoding.UTF8.GetString(received.Payload));
                    if (!response.Ok) throw new RemoteSmbServiceException(RemoteSmbServiceProtocol.DescribeError(response.ErrorCode, response.Error), response.ErrorCode);
                    return response;
                }
                if (received.Type == RemoteSmbServiceProtocol.FrameClose)
                    throw new RemoteSmbServiceException("The remote services agent closed the connection before replying.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RemoteSmbServiceException($"Timed out after {timeout.TotalSeconds:0} seconds waiting for the remote services agent to reply.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            throw new RemoteSmbServiceException("The connection to the remote services agent was lost: " + ex.Message, null, ex);
        }
        finally
        {
            // End this client session: closing the pipes disconnects the worker; the permanent service stays installed.
            await Task.Run(() => connection.Dispose()).ConfigureAwait(false);
        }
    }
}
