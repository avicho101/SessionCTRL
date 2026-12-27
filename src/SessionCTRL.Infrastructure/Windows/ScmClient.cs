using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>An error reported by the remote Service Control Manager or its RPC transport.</summary>
public sealed class ScmException : Exception
{
    public ScmException(string message, uint errorCode) : base(message) { ErrorCode = errorCode; }
    public uint ErrorCode { get; }
}

/// <summary>
/// Minimal MS-SCMR (Service Control Manager) client speaking DCE/RPC over the SMB named pipe
/// <c>\\host\pipe\svcctl</c>. It only needs TCP 445 and an administrator SMB session (established with
/// <c>WNetAddConnection2</c> through <see cref="Smb.WindowsSmbConnector"/>), so it works even when WinRM and
/// RPC dynamic ports are blocked. Used to install and start the permanent SessionCTRL remote agent service.
/// </summary>
public sealed class ScmClient : IDisposable
{
    public const uint ScManagerConnect = 0x0001;
    public const uint ScManagerAllAccess = 0x000F003F;
    public const uint ServiceAllAccess = 0x000F01FF;
    public const uint ServiceStart = 0x0010;
    public const uint ServiceStop = 0x0020;
    public const uint ServiceQueryStatus = 0x0004;
    public const uint Delete = 0x00010000;
    public const uint ServiceControlStop = 0x00000001;
    public const uint ServiceDemandStart = 0x00000003;
    public const uint ServiceAutoStart = 0x00000002;

    private const ushort ContextId = 0;
    private readonly NamedPipeClientStream _pipe;
    private readonly object _gate = new();
    private uint _callId;
    private bool _bound;
    private bool _disposed;

    public ScmClient(string host, int connectTimeoutMs = 8000)
    {
        _pipe = new NamedPipeClientStream(host, "svcctl", PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Impersonation);
        _pipe.Connect(connectTimeoutMs);
    }

    /// <summary>Binds the MS-SCMR interface (367ABB81-9844-35F1-AD32-98F038001003 version 2.0) over NDR32.</summary>
    public void Bind()
    {
        if (_bound) return;
        var pdu = new List<byte>();
        pdu.Add(5); pdu.Add(0); pdu.Add(11); pdu.Add(0x03);            // version 5.0, bind, first+last fragment
        pdu.AddRange(new byte[] { 0x10, 0, 0, 0 });                    // little-endian data representation
        pdu.AddRange(new byte[2]);                                     // fragment length placeholder
        pdu.AddRange(new byte[2]);                                     // auth length
        pdu.AddRange(BitConverter.GetBytes(++_callId));
        pdu.AddRange(BitConverter.GetBytes((ushort)4280));             // max xmit frag
        pdu.AddRange(BitConverter.GetBytes((ushort)4280));             // max recv frag
        pdu.AddRange(BitConverter.GetBytes(0u));                       // association group
        pdu.Add(1); pdu.AddRange(new byte[3]);                         // one presentation context
        pdu.AddRange(BitConverter.GetBytes(ContextId));
        pdu.Add(1); pdu.Add(0);                                        // one transfer syntax
        pdu.AddRange(ParseUuid("367ABB81-9844-35F1-AD32-98F038001003")); // MS-SCMR
        pdu.AddRange(new byte[] { 2, 0, 0, 0 });                       // interface version 2.0
        pdu.AddRange(ParseUuid("8a885d04-1ceb-11c9-9fe8-08002b104860")); // NDR 32-bit little-endian
        pdu.AddRange(new byte[] { 2, 0, 0, 0 });
        var length = (ushort)pdu.Count;
        pdu[8] = (byte)length; pdu[9] = (byte)(length >> 8);
        _pipe.Write(pdu.ToArray());
        _pipe.Flush();

        var resp = ReadPdu();
        if (resp.Length < 26 || resp[2] != 12)
            throw new ScmException("The remote Service Control Manager rejected the RPC bind.", 0);
        // The bind_ack result entry (one presentation context, no auth verifier) ends the PDU and is 24 bytes:
        // p_cont_id (u16), result (u8), reason (u8), transfer syntax (16 bytes), syntax version (u32).
        var entry = resp.Length - 24;
        if (entry < 26 || resp[entry + 2] != 0)
            throw new ScmException("The remote Service Control Manager did not accept the MS-SCMR/NDR32 presentation context.", 0);
        _bound = true;
    }

    public byte[] OpenScManager()
    {
        var b = new List<byte>();
        uint next = 0x00020000;
        Ndr.WStrPtr(b, ref next, null);       // lpMachineName (NULL: this named pipe is already remote)
        Ndr.WStrPtr(b, ref next, null);       // lpDatabaseName (NULL: default ServicesActive)
        Ndr.DWord(b, ScManagerAllAccess);
        var resp = Request(15, b.ToArray());
        var err = LastError(resp);
        if (err != 0) throw new ScmException("Could not open the remote Service Control Manager: " + Describe(err), err);
        return resp.AsSpan(0, 20).ToArray();
    }

    public byte[] CreateService(byte[] scmHandle, string serviceName, string displayName, string binaryPath, uint startType = ServiceDemandStart)
    {
        var b = new List<byte>();
        b.AddRange(scmHandle);
        uint next = 0x00020000;
        Ndr.WStrInline(b, serviceName);              // lpServiceName
        Ndr.WStrPtr(b, ref next, displayName);       // lpDisplayName
        Ndr.DWord(b, ServiceAllAccess);              // dwDesiredAccess
        Ndr.DWord(b, 0x00000010);                    // SERVICE_WIN32_OWN_PROCESS
        Ndr.DWord(b, startType);                     // dwStartType
        Ndr.DWord(b, 0x00000001);                    // SERVICE_ERROR_NORMAL
        Ndr.WStrInline(b, binaryPath);               // lpBinaryPathName
        Ndr.PtrNull(b);                              // lpLoadOrderGroup
        Ndr.PtrNull(b);                              // lpdwTagId
        Ndr.PtrNull(b);                              // lpDependencies
        Ndr.DWord(b, 0);                             // dwDependSize
        Ndr.PtrNull(b);                              // lpServiceStartName (NULL = LocalSystem)
        Ndr.PtrNull(b);                              // lpPassword
        Ndr.DWord(b, 0);                             // dwPwSize
        var resp = Request(12, b.ToArray());
        var err = LastError(resp);
        if (err != 0) throw new ScmException("Could not create the remote agent service: " + Describe(err), err);
        return resp.AsSpan(4, 20).ToArray();
    }

    public void StartService(byte[] serviceHandle)
    {
        var b = new List<byte>();
        b.AddRange(serviceHandle);
        Ndr.DWord(b, 0);                             // argc
        Ndr.PtrNull(b);                              // argv
        var resp = Request(19, b.ToArray());
        var err = LastError(resp);
        if (err != 0) throw new ScmException("Could not start the remote agent service: " + Describe(err), err);
    }

    /// <summary>Opens a service, returning null when it does not exist (error 1060).</summary>
    public byte[]? OpenService(byte[] scmHandle, string serviceName, uint access)
    {
        var b = new List<byte>();
        b.AddRange(scmHandle);
        Ndr.WStrInline(b, serviceName);
        Ndr.DWord(b, access);
        var resp = Request(16, b.ToArray());
        var err = LastError(resp);
        if (err == 1060) return null;
        if (err != 0) throw new ScmException("Could not open the remote service: " + Describe(err), err);
        return resp.AsSpan(0, 20).ToArray();
    }

    public void ControlService(byte[] serviceHandle, uint control)
    {
        var b = new List<byte>();
        b.AddRange(serviceHandle);
        Ndr.DWord(b, control);
        var resp = Request(1, b.ToArray());
        var err = LastError(resp);
        if (err != 0) throw new ScmException("Service control failed: " + Describe(err), err);
    }

    public void DeleteService(byte[] serviceHandle)
    {
        var b = new List<byte>();
        b.AddRange(serviceHandle);
        var resp = Request(2, b.ToArray());
        var err = LastError(resp);
        // 1072 = marked for deletion, 1060 = already gone: both are fine for cleanup.
        if (err != 0 && err != 1072 && err != 1060)
            throw new ScmException("Could not delete the remote agent service: " + Describe(err), err);
    }

    public void CloseHandle(byte[]? handle)
    {
        if (handle == null || handle.Length < 20) return;
        try
        {
            var b = new List<byte>();
            b.AddRange(handle);
            Request(0, b.ToArray());
        }
        catch (Exception) { /* best effort */ }
    }

    public static string Describe(uint code) => code switch
    {
        5 => "access is denied (the account is not an administrator on the remote computer, or the saved credential is wrong)",
        1060 => "the service does not exist",
        1058 => "the service is disabled",
        1072 => "the service is marked for deletion",
        1722 => "the RPC server is unavailable",
        _ => new Win32Exception((int)code).Message,
    };

    private byte[] Request(ushort opnum, byte[] stub)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ScmClient));
        lock (_gate)
        {
            if (!_bound) Bind();
            var pdu = new List<byte>();
            pdu.Add(5); pdu.Add(0); pdu.Add(0); pdu.Add(0x03);          // request, first+last fragment
            pdu.AddRange(new byte[] { 0x10, 0, 0, 0 });
            pdu.AddRange(new byte[2]);
            pdu.AddRange(new byte[2]);
            pdu.AddRange(BitConverter.GetBytes(++_callId));
            pdu.AddRange(BitConverter.GetBytes((uint)stub.Length));     // alloc_hint
            pdu.AddRange(BitConverter.GetBytes(ContextId));
            pdu.AddRange(BitConverter.GetBytes(opnum));
            pdu.AddRange(stub);
            var length = (ushort)pdu.Count;
            pdu[8] = (byte)length; pdu[9] = (byte)(length >> 8);
            _pipe.Write(pdu.ToArray());
            _pipe.Flush();

            var resp = ReadPdu();
            if (resp.Length >= 28 && resp[2] == 3)
            {
                var status = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(24, 4));
                throw new ScmException($"The remote service call failed (RPC fault 0x{status:X8}).", status);
            }
            if (resp.Length < 24 || resp[2] != 2)
                throw new ScmException("The remote Service Control Manager returned an unexpected RPC response.", 0);
            return resp.AsSpan(24).ToArray();
        }
    }

    private byte[] ReadPdu()
    {
        var head = new byte[16];
        ReadExact(head, 16);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(8, 2));
        if (length < 16) throw new ScmException("The remote Service Control Manager returned a malformed RPC packet.", 0);
        var all = new byte[length];
        Buffer.BlockCopy(head, 0, all, 0, 16);
        if (length > 16) ReadExact(all, length - 16, 16);
        return all;
    }

    private void ReadExact(byte[] buffer, int count, int offset = 0)
    {
        var read = 0;
        while (read < count)
        {
            var n = _pipe.Read(buffer, offset + read, count - read);
            if (n <= 0) throw new EndOfStreamException("The connection to the remote Service Control Manager was closed.");
            read += n;
        }
    }

    private static uint LastError(byte[] response) =>
        response.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(response.Length - 4, 4)) : 0xFFFFFFFF;

    private static byte[] ParseUuid(string text) => Guid.Parse(text).ToByteArray();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pipe.Dispose(); } catch (Exception) { }
    }

    /// <summary>NDR (32-bit little-endian) encoding helpers. Top-level pointer referents are serialized inline,
    /// which is what the Windows SCMR server expects for these calls.</summary>
    private static class Ndr
    {
        public static void Pad4(List<byte> b) { while (b.Count % 4 != 0) b.Add(0); }
        public static void DWord(List<byte> b, uint value) { Pad4(b); b.AddRange(BitConverter.GetBytes(value)); }
        public static void PtrNull(List<byte> b) { Pad4(b); b.AddRange(new byte[4]); }

        public static void WStrInline(List<byte> b, string value)
        {
            Pad4(b);
            var data = Encoding.Unicode.GetBytes(value + "\0");
            var count = (uint)(data.Length / 2);
            b.AddRange(BitConverter.GetBytes(count));
            b.AddRange(BitConverter.GetBytes(0u));
            b.AddRange(BitConverter.GetBytes(count));
            b.AddRange(data);
        }

        public static void WStrPtr(List<byte> b, ref uint nextReferent, string? value)
        {
            Pad4(b);
            if (value == null) { b.AddRange(new byte[4]); return; }
            b.AddRange(BitConverter.GetBytes(nextReferent));
            nextReferent += 4;
            WStrInline(b, value);
        }
    }
}
