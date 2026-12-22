namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>A raw interactive PowerShell terminal backed by ConPTY (local or bridged through an elevated helper).</summary>
public interface IPowerShellPty : IDisposable
{
    event Action<byte[]>? OutputReceived;
    event Action<int>? Exited;
    bool IsRunning { get; }
    int ProcessId { get; }
    void Write(byte[] data);
    void Resize(uint cols, uint rows);
}
