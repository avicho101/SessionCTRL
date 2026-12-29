using System.Net.Sockets;
using System.Security.Cryptography;
using SessionCTRL.Core;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;
using Renci.SshNet;
using Renci.SshNet.Common;
using Session = SessionCTRL.Core.Models.Session;

namespace SessionCTRL.Infrastructure.Ssh;

public sealed class ConnectionFailedException : Exception
{
    public ConnectionFailedException(FailureKind kind, string message, Exception? inner = null) : base(message, inner) { Kind = kind; }
    public FailureKind Kind { get; }
}

/// <summary>A connected SSH.NET client plus everything it depends on (jump hosts, local forwards).</summary>
public sealed class SshLink<T> : IDisposable where T : BaseClient
{
    private readonly List<IDisposable> _chain;

    internal SshLink(T client, List<IDisposable> chain, string route)
    {
        Client = client;
        _chain = chain;
        Route = route;
    }

    public T Client { get; }
    public string Route { get; }
    public string? ServerVersion => Client.ConnectionInfo?.ServerVersion;
    public string? Cipher => Client.ConnectionInfo?.CurrentClientEncryption;
    public string? KeyExchange => Client.ConnectionInfo?.CurrentKeyExchangeAlgorithm;
    public string? HostKeyAlgorithm => Client.ConnectionInfo?.CurrentHostKeyAlgorithm;

    public void Dispose()
    {
        try { if (Client.IsConnected) Client.Disconnect(); } catch (Exception) { /* best effort */ }
        Client.Dispose();
        for (var i = _chain.Count - 1; i >= 0; i--)
        {
            try { _chain[i].Dispose(); } catch (Exception) { /* best effort */ }
        }
    }
}

/// <summary>
/// Builds authenticated SSH/SFTP/SCP connections: credentials, proxies, jump hosts and host-key verification.
/// Never auto-accepts unknown or changed host keys.
/// </summary>
public sealed class SshConnector
{
    private const int MaxJumpDepth = 5;
    private readonly DataStore _store;
    private readonly SettingsService _settings;
    private readonly CredentialService _credentials;
    private readonly HostKeyService _hostKeys;
    private readonly IUserPrompts _prompts;
    private readonly AppLog _log;
    private readonly AuditService _audit;
    private readonly SshAgentClient _agent = new();

    public SshConnector(DataStore store, SettingsService settings, CredentialService credentials, HostKeyService hostKeys, IUserPrompts prompts, AppLog log, AuditService audit)
    {
        _store = store;
        _settings = settings;
        _credentials = credentials;
        _hostKeys = hostKeys;
        _prompts = prompts;
        _log = log;
        _audit = audit;
    }

    public SshAgentClient Agent => _agent;

    public Task<SshLink<SshClient>> ConnectSshAsync(Session session, CancellationToken ct, CredentialProfile? previewCredential = null, string? previewPassword = null)
        => ConnectAsync(session, ci => new SshClient(ci), ct, previewCredential, previewPassword);

    public Task<SshLink<SftpClient>> ConnectSftpAsync(Session session, CancellationToken ct)
        => ConnectAsync(session, ci => new SftpClient(ci), ct);

    public Task<SshLink<ScpClient>> ConnectScpAsync(Session session, CancellationToken ct)
        => ConnectAsync(session, ci => new ScpClient(ci, RemotePathTransformation.ShellQuote), ct);

    public async Task<SshLink<T>> ConnectAsync<T>(Session session, Func<ConnectionInfo, T> factory, CancellationToken ct,
        CredentialProfile? previewCredential = null, string? previewPassword = null) where T : BaseClient
    {
        var chain = new List<IDisposable>();
        try
        {
            var visited = new HashSet<Guid> { session.Id };
            // Run off the caller thread: some prompts (key passphrase, keyboard-interactive) wait synchronously.
            return await Task.Run(() => ConnectCoreAsync(session, factory, chain, visited, 0, ct, previewCredential, previewPassword), ct).ConfigureAwait(false);
        }
        catch
        {
            foreach (var d in Enumerable.Reverse(chain)) { try { d.Dispose(); } catch (Exception) { } }
            throw;
        }
    }

    private async Task<SshLink<T>> ConnectCoreAsync<T>(Session session, Func<ConnectionInfo, T> factory, List<IDisposable> chain, HashSet<Guid> visited, int depth, CancellationToken ct,
        CredentialProfile? previewCredential = null, string? previewPassword = null) where T : BaseClient
    {
        var resolved = _settings.Resolve(session);
        if (HostValidator.Validate(session.Host) is { } hostError) throw new ConnectionFailedException(FailureKind.Configuration, hostError);

        var logicalHost = session.Host;
        var logicalPort = session.EffectivePort;
        var connectHost = logicalHost;
        var connectPort = logicalPort;
        var route = $"{logicalHost}:{logicalPort}";

        // ---- Jump host (ProxyJump) ----
        if (resolved.JumpHostSessionId is { } jumpId)
        {
            if (depth >= MaxJumpDepth) throw new ConnectionFailedException(FailureKind.Configuration, "Too many chained jump hosts (limit 5).");
            if (!visited.Add(jumpId)) throw new ConnectionFailedException(FailureKind.Configuration, "The jump host chain loops back on itself.");
            var jumpSession = _store.GetSession(jumpId) ?? throw new ConnectionFailedException(FailureKind.Configuration, "The jump host session no longer exists. Edit the session to pick another.");
            if (jumpSession.Protocol == ConnectionProtocol.Rdp) throw new ConnectionFailedException(FailureKind.Configuration, "The jump host must be an SSH session.");
            var jump = await ConnectCoreAsync(jumpSession, ci => new SshClient(ci), chain, visited, depth + 1, ct).ConfigureAwait(false);
            chain.Add(jump);
            var forward = new ForwardedPortLocal("127.0.0.1", 0, logicalHost, (uint)logicalPort);
            jump.Client.AddForwardedPort(forward);
            forward.Start();
            chain.Add(forward);
            connectHost = "127.0.0.1";
            connectPort = (int)forward.BoundPort;
            route = $"{jump.Route} → {route}";
            _log.Info("ssh", $"Using jump host {jumpSession.Name} for {session.Name}");
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(resolved.ConnectTimeoutSeconds ?? 15, 2, 300));
        var credential = previewCredential ?? _store.GetCredential(resolved.CredentialId);
        var username = FirstNonEmpty(resolved.Username, credential?.Username);
        if (string.IsNullOrEmpty(username))
        {
            var r = await _prompts.PromptSecretAsync(new SecretPromptRequest(
                $"Sign in to {session.Name}",
                $"Enter the user name and password for {logicalHost}. You can pick a saved credential profile, create a new one, or type the details.",
                Username: "",
                OfferSave: previewCredential == null && _settings.Current.OfferSavePromptedPasswords,
                OfferCredentials: previewCredential == null,
                Host: session.Host), ct).ConfigureAwait(false)
                ?? throw new ConnectionFailedException(FailureKind.Cancelled, "Sign-in was cancelled.");
            username = r.Username;
            if (string.IsNullOrWhiteSpace(username)) throw new ConnectionFailedException(FailureKind.Configuration, "A user name is required.");
            Guid? selectedCredentialId = null;
            if (r.CredentialId is { } chosenId && _store.GetCredential(chosenId) is { Kind: CredentialKind.Password } chosen)
            {
                credential = chosen;
                selectedCredentialId = chosenId;
            }
            return await ConnectWithAuthAsync(session, resolved, credential, username!, r.Secret, factory, chain, connectHost, connectPort, logicalHost, logicalPort, timeout, route, ct,
                previewCredential != null ? previewPassword : null, previewCredential != null, initialSave: r.Save, selectedCredentialId: selectedCredentialId).ConfigureAwait(false);
        }
        return await ConnectWithAuthAsync(session, resolved, credential, username!, null, factory, chain, connectHost, connectPort, logicalHost, logicalPort, timeout, route, ct, previewPassword, previewCredential != null).ConfigureAwait(false);
    }

    private void RecordDetectedDevice(Session session, string? serverVersion)
    {
        try
        {
            var detected = DeviceIdentification.FromSshBanner(serverVersion);
            if (detected != DetectedDeviceKind.None) _store.RecordDetectedDevice(session.Id, detected);
        }
        catch (Exception ex) { _log.Warn("ssh", $"Could not record device type for {session.Name}: {ex.Message}"); }
    }

    private async Task<SshLink<T>> ConnectWithAuthAsync<T>(Session session, SettingsBag resolved, CredentialProfile? credential, string username, string? promptedPassword,
        Func<ConnectionInfo, T> factory, List<IDisposable> chain, string connectHost, int connectPort, string logicalHost, int logicalPort, TimeSpan timeout, string route,
        CancellationToken ct, string? previewPassword = null, bool preview = false, bool initialSave = false, Guid? selectedCredentialId = null) where T : BaseClient
    {
        string? password = promptedPassword;
        var savePrompted = initialSave;
        var linkCredentialId = selectedCredentialId;
        var kind = credential?.Kind;

        if (password == null && credential is { Kind: CredentialKind.Password })
            password = preview ? previewPassword : _credentials.GetPassword(credential);

        void ApplyPromptResult(SecretPromptResult r)
        {
            password = r.Secret;
            if (!string.IsNullOrWhiteSpace(r.Username)) username = r.Username!.Trim();
            if (r.CredentialId is { } chosenId && _store.GetCredential(chosenId) is { Kind: CredentialKind.Password } chosen)
            {
                credential = chosen;
                kind = chosen.Kind;
                linkCredentialId = chosenId;
                savePrompted = false;
            }
            else
            {
                savePrompted = r.Save;
                // A manual password replaces any earlier pick: link the session only when that same
                // saved profile is being updated, otherwise forget the earlier selection.
                if (r.Save && credential is { Kind: CredentialKind.Password } kept)
                    linkCredentialId ??= kept.Id;
                else
                    linkCredentialId = null;
            }
        }

        if (password == null && kind == CredentialKind.PromptOnConnect)
        {
            var r = await PromptPasswordAsync(session, username, logicalHost, null, offerSave: false, ct).ConfigureAwait(false);
            ApplyPromptResult(r);
        }

        var hostKeyRetried = false;
        var passwordAttempts = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var methods = BuildAuthMethods(session, resolved, credential, username, password, out var disposables);
            var connInfo = CreateConnectionInfo(resolved, connectHost, connectPort, username, methods, timeout, chain.Count == 0);
            var client = factory(connInfo);
            client.KeepAliveInterval = resolved.KeepAliveSeconds is > 0 ? TimeSpan.FromSeconds(resolved.KeepAliveSeconds.Value) : Timeout.InfiniteTimeSpan;
            HostKeyCheck? pendingCheck = null;
            client.HostKeyReceived += (_, e) =>
            {
                var algorithm = SshKeyTools.ReadFirstString(e.HostKey);
                var info = new HostKeyInfo(logicalHost, logicalPort, algorithm, SshKeyTools.Fingerprint(e.HostKey), Convert.ToBase64String(e.HostKey), e.KeyLength);
                var check = _hostKeys.Check(info);
                if (check.Verdict == HostKeyVerdict.Trusted) e.CanTrust = true;
                else
                {
                    e.CanTrust = false;
                    pendingCheck = check;
                }
            };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout + TimeSpan.FromSeconds(5));
            try
            {
                await client.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                foreach (var d in disposables) chain.Add(d);
                if (savePrompted && password != null && !preview) SavePromptedPassword(session, credential, username, password);
                if (linkCredentialId is { } linkedId && !preview) LinkPromptedCredential(session, linkedId);
                RecordDetectedDevice(session, client.ConnectionInfo?.ServerVersion);
                _log.Info("ssh", $"Connected to {session.Name} ({route}) as {username}");
                return new SshLink<T>(client, chain, route);
            }
            catch (Exception ex) when (pendingCheck != null && !ct.IsCancellationRequested)
            {
                client.Dispose();
                foreach (var d in disposables) d.Dispose();
                if (hostKeyRetried) throw new ConnectionFailedException(FailureKind.HostKeyRejected, "The server presented a different host key on retry.", ex);
                await HandleHostKeyAsync(session, pendingCheck, ct).ConfigureAwait(false);
                hostKeyRetried = true;
                continue;
            }
            catch (SshAuthenticationException ex)
            {
                client.Dispose();
                foreach (var d in disposables) d.Dispose();
                var canPromptPassword = kind is null or CredentialKind.Password or CredentialKind.PromptOnConnect
                                        && resolved.SshAuth != SshAuthPreference.PublicKey && resolved.SshAuth != SshAuthPreference.Agent;
                if (canPromptPassword && passwordAttempts < 3)
                {
                    passwordAttempts++;
                    var message = password == null ? null : "Authentication failed. Check the password and try again.";
                    var r = await PromptPasswordAsync(session, username, logicalHost, message, offerSave: !preview && kind != CredentialKind.PromptOnConnect && _settings.Current.OfferSavePromptedPasswords, ct).ConfigureAwait(false);
                    ApplyPromptResult(r);
                    continue;
                }
                throw new ConnectionFailedException(FailureKind.Authentication, $"Authentication failed for {username}@{logicalHost}: {ex.Message}", ex);
            }
            catch (Exception ex)
            {
                client.Dispose();
                foreach (var d in disposables) d.Dispose();
                throw Classify(ex, logicalHost, logicalPort, timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested, ct);
            }
        }
    }

    private async Task<SecretPromptResult> PromptPasswordAsync(Session session, string username, string host, string? message, bool offerSave, CancellationToken ct)
    {
        var r = await _prompts.PromptSecretAsync(new SecretPromptRequest(
            $"Password for {username}@{host}",
            message ?? $"Enter the password to connect to {session.Name}. You can pick a saved credential profile, create a new one, or type the password.",
            OfferSave: offerSave,
            OfferCredentials: true,
            CurrentUsername: username,
            Host: session.Host), ct).ConfigureAwait(false);
        return r ?? throw new ConnectionFailedException(FailureKind.Cancelled, "Sign-in was cancelled.");
    }

    internal void LinkPromptedCredential(Session session, Guid credentialId)
    {
        try
        {
            var stored = _store.GetSession(session.Id);
            if (stored == null || stored.Settings.CredentialId == credentialId) return;
            stored.Settings.CredentialId = credentialId;
            _store.SaveSession(stored);
            var name = _store.GetCredential(credentialId)?.Name ?? "saved credential";
            _audit.Record(AuditKind.Security, $"Linked credential {name} to session", session);
        }
        catch (Exception ex)
        {
            _log.Warn("ssh", $"Could not link saved credential to session: {ex.Message}");
        }
    }

    private void SavePromptedPassword(Session session, CredentialProfile? credential, string username, string password)
    {
        try
        {
            if (credential is { Kind: CredentialKind.Password })
            {
                _credentials.Save(credential, password);
                return;
            }
            var profile = _credentials.Save(new CredentialProfile
            {
                Name = $"{username}@{session.Host}",
                Kind = CredentialKind.Password,
                Username = username,
            }, password);
            var stored = _store.GetSession(session.Id);
            if (stored != null)
            {
                stored.Settings.CredentialId = profile.Id;
                _store.SaveSession(stored);
            }
        }
        catch (Exception ex)
        {
            _log.Error("vault", "Could not save the password", ex);
        }
    }

    private async Task HandleHostKeyAsync(Session session, HostKeyCheck check, CancellationToken ct)
    {
        var policy = _settings.Current.HostKeyPolicy;
        if (!HostKeyService.MayPrompt(check, policy))
        {
            _audit.Record(AuditKind.HostKeyRejected, $"Unknown host key {check.Presented.FingerprintSha256} blocked by policy", session);
            throw new ConnectionFailedException(FailureKind.HostKeyRejected,
                $"{check.Presented.Host} is not in Known hosts and the host key policy only allows known hosts. Add it in Vault → Known hosts.");
        }
        var decision = await _prompts.ConfirmHostKeyAsync(check, session.Name, ct).ConfigureAwait(false);
        if (decision == HostKeyDecision.Reject)
        {
            _audit.Record(AuditKind.HostKeyRejected, $"{check.Verdict} host key {check.Presented.Algorithm} {check.Presented.FingerprintSha256} rejected", session);
            throw new ConnectionFailedException(check.Verdict == HostKeyVerdict.Changed ? FailureKind.HostKeyChanged : FailureKind.HostKeyRejected,
                check.Verdict == HostKeyVerdict.Changed
                    ? $"The host key for {check.Presented.Host} has changed. The connection was blocked."
                    : $"The host key for {check.Presented.Host} was not trusted.");
        }
        _hostKeys.Apply(check, decision, $"Trusted while connecting to {session.Name}");
        _audit.Record(AuditKind.HostKeyAccepted, $"{check.Verdict} host key {check.Presented.Algorithm} {check.Presented.FingerprintSha256} accepted ({decision})", session);
    }

    private List<AuthenticationMethod> BuildAuthMethods(Session session, SettingsBag resolved, CredentialProfile? credential, string username, string? password, out List<IDisposable> disposables)
    {
        disposables = new List<IDisposable>();
        var keyMethods = new List<AuthenticationMethod>();
        var agentMethods = new List<AuthenticationMethod>();
        var passwordMethods = new List<AuthenticationMethod>();

        if (credential is { Kind: CredentialKind.PrivateKey })
        {
            var key = _store.GetKey(credential.KeyId) ?? throw new ConnectionFailedException(FailureKind.Configuration, $"The credential “{credential.Name}” has no key. Choose a key in the credential profile.");
            var (bytes, passphrase) = _credentials.GetPrivateKey(key);
            try
            {
                if (string.IsNullOrEmpty(passphrase) && SshKeyTools.NeedsPassphrase(bytes))
                {
                    var r = _prompts.PromptSecretAsync(new SecretPromptRequest($"Passphrase for key “{key.Name}”", "The private key is encrypted. Enter its passphrase."), CancellationToken.None).GetAwaiter().GetResult()
                        ?? throw new ConnectionFailedException(FailureKind.Cancelled, "Sign-in was cancelled.");
                    passphrase = r.Secret;
                }
                using var keyStream = new MemoryStream(bytes, writable: false);
                PrivateKeyFile pkf;
                try
                {
                    if (!string.IsNullOrWhiteSpace(key.Certificate))
                    {
                        using var certStream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(key.Certificate));
                        pkf = new PrivateKeyFile(keyStream, passphrase, certStream);
                    }
                    else pkf = string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(keyStream) : new PrivateKeyFile(keyStream, passphrase);
                }
                catch (SshException ex)
                {
                    throw new ConnectionFailedException(FailureKind.Authentication, $"The key “{key.Name}” could not be opened: {ex.Message}", ex);
                }
                disposables.Add(pkf);
                keyMethods.Add(new PrivateKeyAuthenticationMethod(username, pkf));
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        var wantAgent = credential?.Kind == CredentialKind.Agent
                        || (credential == null && resolved.SshAuth is SshAuthPreference.Auto or SshAuthPreference.Agent);
        if (wantAgent && _agent.IsAvailable)
        {
            try
            {
                var sources = _agent.CreateKeySources();
                if (sources.Length > 0) agentMethods.Add(new PrivateKeyAuthenticationMethod(username, sources));
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException)
            {
                _log.Warn("ssh", "SSH agent unavailable: " + ex.Message);
            }
        }
        else if (credential?.Kind == CredentialKind.Agent)
        {
            throw new ConnectionFailedException(FailureKind.Configuration, "The OpenSSH Authentication Agent service is not running. Start it in Windows Services, or choose another credential.");
        }

        if (password != null)
        {
            passwordMethods.Add(new PasswordAuthenticationMethod(username, password));
            var ki = new KeyboardInteractiveAuthenticationMethod(username);
            ki.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                {
                    if (!prompt.IsEchoed && prompt.Request.Contains("assword", StringComparison.OrdinalIgnoreCase))
                        prompt.Response = password;
                    else
                        prompt.Response = _prompts.PromptKeyboardInteractiveAsync(session.Name, e.Instruction ?? "", prompt.Request, prompt.IsEchoed, CancellationToken.None).GetAwaiter().GetResult() ?? "";
                }
            };
            passwordMethods.Add(ki);
            disposables.Add(ki);
        }
        else if (credential is { Kind: CredentialKind.PrivateKey or CredentialKind.Agent })
        {
            // Second factors (OTP) after key auth.
            var ki = new KeyboardInteractiveAuthenticationMethod(username);
            ki.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                    prompt.Response = _prompts.PromptKeyboardInteractiveAsync(session.Name, e.Instruction ?? "", prompt.Request, prompt.IsEchoed, CancellationToken.None).GetAwaiter().GetResult() ?? "";
            };
            passwordMethods.Add(ki);
            disposables.Add(ki);
        }

        var ordered = resolved.SshAuth switch
        {
            SshAuthPreference.Password => passwordMethods.Concat(keyMethods).Concat(agentMethods),
            SshAuthPreference.Agent => agentMethods.Concat(keyMethods).Concat(passwordMethods),
            _ => keyMethods.Concat(agentMethods).Concat(passwordMethods),
        };
        var list = ordered.ToList();
        if (list.Count == 0) list.Add(new NoneAuthenticationMethod(username));
        return list;
    }

    private ConnectionInfo CreateConnectionInfo(SettingsBag resolved, string host, int port, string username, List<AuthenticationMethod> methods, TimeSpan timeout, bool allowProxy)
    {
        ConnectionInfo info;
        var proxy = allowProxy ? resolved.ProxyType ?? ProxyKind.None : ProxyKind.None;
        if (proxy != ProxyKind.None && !string.IsNullOrWhiteSpace(resolved.ProxyHost))
        {
            var proxyCred = _store.GetCredential(resolved.ProxyCredentialId);
            var proxyUser = proxyCred?.Username;
            var proxyPassword = proxyCred != null ? _credentials.GetPassword(proxyCred) : null;
            var type = proxy switch { ProxyKind.Http => ProxyTypes.Http, ProxyKind.Socks4 => ProxyTypes.Socks4, _ => ProxyTypes.Socks5 };
            info = new ConnectionInfo(host, port, username, type, resolved.ProxyHost, resolved.ProxyPort ?? 1080, proxyUser, proxyPassword, methods.ToArray());
        }
        else info = new ConnectionInfo(host, port, username, methods.ToArray());
        info.Timeout = timeout;
        info.Encoding = System.Text.Encoding.UTF8;
        return info;
    }

    private static Exception Classify(Exception ex, string host, int port, bool timedOut, CancellationToken ct)
    {
        if (ex is ConnectionFailedException) return ex;
        if (ct.IsCancellationRequested) return new ConnectionFailedException(FailureKind.Cancelled, "Cancelled.", ex);
        if (timedOut || ex is SshOperationTimeoutException || ex is TimeoutException)
            return new ConnectionFailedException(FailureKind.Timeout, $"{host}:{port} did not respond in time.", ex);
        if (ex is ProxyException) return new ConnectionFailedException(FailureKind.Network, "Proxy error: " + ex.Message, ex);
        if (ex is SocketException se)
        {
            var msg = se.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData => $"The host “{host}” could not be found.",
                SocketError.ConnectionRefused => $"{host} refused the connection on port {port}. Is the SSH server running?",
                SocketError.TimedOut => $"{host}:{port} did not respond in time.",
                SocketError.NetworkUnreachable or SocketError.HostUnreachable => $"{host} is unreachable from this network.",
                _ => $"Network error connecting to {host}:{port}: {se.Message}",
            };
            return new ConnectionFailedException(se.SocketErrorCode == SocketError.TimedOut ? FailureKind.Timeout : FailureKind.Network, msg, ex);
        }
        if (ex is SshConnectionException sce) return new ConnectionFailedException(FailureKind.Protocol, "The server closed the connection: " + sce.Message, ex);
        if (ex is SshException ssh) return new ConnectionFailedException(FailureKind.Protocol, ssh.Message, ex);
        if (ex is OperationCanceledException) return new ConnectionFailedException(FailureKind.Timeout, $"{host}:{port} did not respond in time.", ex);
        return new ConnectionFailedException(FailureKind.Unknown, ex.Message, ex);
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
