using System.Buffers.Binary;
using System.IO.Pipes;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace SessionCTRL.Infrastructure.Ssh;

public sealed record AgentIdentity(byte[] Blob, string Comment)
{
    public string Type => SshKeyTools.ReadFirstString(Blob);
    public string Fingerprint => SshKeyTools.Fingerprint(Blob);
}

/// <summary>
/// Minimal client for the Windows OpenSSH agent (named pipe <c>openssh-ssh-agent</c>). The agent holds
/// the private keys and performs signing; SessionCTRL only frames requests (RFC draft-miller-ssh-agent).
/// </summary>
public sealed class SshAgentClient
{
    public const string DefaultPipe = "openssh-ssh-agent";
    private const byte SSH_AGENT_FAILURE = 5;
    private const byte SSH2_AGENTC_REQUEST_IDENTITIES = 11;
    private const byte SSH2_AGENT_IDENTITIES_ANSWER = 12;
    private const byte SSH2_AGENTC_SIGN_REQUEST = 13;
    private const byte SSH2_AGENT_SIGN_RESPONSE = 14;
    private const uint SSH_AGENT_RSA_SHA2_256 = 2;
    private const uint SSH_AGENT_RSA_SHA2_512 = 4;

    private readonly string _pipeName;

    public SshAgentClient(string? pipeName = null)
    {
        var env = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        _pipeName = pipeName ?? (env != null && env.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ? env[9..] : DefaultPipe);
    }

    public bool IsAvailable
    {
        get
        {
            try { return File.Exists(@"\\.\pipe\" + _pipeName); }
            catch (IOException) { return false; }
        }
    }

    public IReadOnlyList<AgentIdentity> ListIdentities()
    {
        var reply = Request(new[] { SSH2_AGENTC_REQUEST_IDENTITIES });
        if (reply.Length == 0 || reply[0] != SSH2_AGENT_IDENTITIES_ANSWER) return Array.Empty<AgentIdentity>();
        var r = new SshReader(reply.AsSpan(1));
        var count = r.UInt();
        var list = new List<AgentIdentity>();
        for (var i = 0; i < count && i < 1000; i++) list.Add(new AgentIdentity(r.Bytes(), r.Str()));
        return list;
    }

    public byte[] Sign(byte[] keyBlob, byte[] data, string algorithm)
    {
        var flags = algorithm switch { "rsa-sha2-256" => SSH_AGENT_RSA_SHA2_256, "rsa-sha2-512" => SSH_AGENT_RSA_SHA2_512, _ => 0u };
        var msg = new SshWriter().RawByte(SSH2_AGENTC_SIGN_REQUEST).Bytes(keyBlob).Bytes(data).UInt(flags).ToArray();
        var reply = Request(msg);
        if (reply.Length == 0 || reply[0] == SSH_AGENT_FAILURE || reply[0] != SSH2_AGENT_SIGN_RESPONSE)
            throw new InvalidOperationException("The SSH agent refused to sign. The key may require confirmation or be locked.");
        var r = new SshReader(reply.AsSpan(1));
        return r.Bytes();
    }

    private byte[] Request(byte[] payload)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
        pipe.Connect(3000);
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)payload.Length);
        pipe.Write(len);
        pipe.Write(payload);
        pipe.Flush();
        ReadExactly(pipe, len);
        var n = BinaryPrimitives.ReadUInt32BigEndian(len);
        if (n > 256 * 1024) throw new InvalidDataException("SSH agent reply is too large.");
        var buf = new byte[n];
        ReadExactly(pipe, buf);
        return buf;
    }

    private static void ReadExactly(Stream s, Span<byte> buf)
    {
        var read = 0;
        while (read < buf.Length)
        {
            var n = s.Read(buf[read..]);
            if (n == 0) throw new EndOfStreamException("The SSH agent closed the connection.");
            read += n;
        }
    }

    /// <summary>Exposes agent identities to SSH.NET public-key authentication.</summary>
    public IPrivateKeySource[] CreateKeySources() => ListIdentities().Select(id => (IPrivateKeySource)new AgentKeySource(this, id)).ToArray();

    private sealed class AgentKeySource : IPrivateKeySource
    {
        public AgentKeySource(SshAgentClient agent, AgentIdentity identity)
        {
            var algs = new List<HostAlgorithm>();
            if (identity.Type == "ssh-rsa")
            {
                algs.Add(new AgentHostAlgorithm("rsa-sha2-512", identity.Blob, agent));
                algs.Add(new AgentHostAlgorithm("rsa-sha2-256", identity.Blob, agent));
            }
            algs.Add(new AgentHostAlgorithm(identity.Type, identity.Blob, agent));
            HostKeyAlgorithms = algs;
        }

        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }
    }

    private sealed class AgentHostAlgorithm : HostAlgorithm
    {
        private readonly byte[] _blob;
        private readonly SshAgentClient _agent;

        public AgentHostAlgorithm(string name, byte[] blob, SshAgentClient agent) : base(name)
        {
            _blob = blob;
            _agent = agent;
        }

        public override byte[] Data => _blob;

        public override byte[] Sign(byte[] data) => _agent.Sign(_blob, data, Name);

        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
    }
}
