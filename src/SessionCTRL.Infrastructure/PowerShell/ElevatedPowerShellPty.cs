using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>
/// Parent side of an elevated embedded PowerShell session. Starts SessionCTRL.exe with "runas" in a special
/// --elevated-pty helper mode (UAC prompt only, no visible PowerShell window) and relays Input/Resize/Output
/// frames over a random local named pipe so the elevated console renders inside the SessionCTRL tab.
/// </summary>
public sealed class ElevatedPowerShellPty : IPowerShellPty
{
    private readonly NamedPipeServerStream _pipe;
    private readonly Process _helper;
    private readonly object _writeGate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task _readTask = Task.CompletedTask;
    private volatile bool _running = true;
    private volatile bool _disposed;
    private int _signaled;

    private ElevatedPowerShellPty(NamedPipeServerStream pipe, Process helper)
    {
        _pipe = pipe;
        _helper = helper;
        ProcessId = helper.Id;
        _readTask = Task.Run(ReadLoop);
    }

    public int ProcessId { get; }
    public bool IsRunning => _running && !_disposed;
    public event Action<byte[]>? OutputReceived;
    public event Action<int>? Exited;

    /// <summary>Starts the elevated helper (shows the Windows UAC prompt). Throws <see cref="OperationCanceledException"/> when UAC is cancelled.</summary>
    public static async Task<ElevatedPowerShellPty> StartAsync(string? workingDirectory = null, uint cols = 120, uint rows = 32, CancellationToken ct = default)
    {
        var cwd = Directory.Exists(workingDirectory) ? workingDirectory! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            throw new InvalidOperationException("SessionCTRL could not locate its own executable to request elevation.");
        var pipeName = "SessionCTRL-Pty-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? helper = null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = cwd,
                Arguments = $"--elevated-pty \"{pipeName}\" \"{cwd.Replace("\"", "\\\"")}\"",
            };
            try { helper = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("Elevation was cancelled.");
            }
            if (helper == null) throw new InvalidOperationException("The elevated helper could not be started.");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromMinutes(2));
            await pipe.WaitForConnectionAsync(linked.Token).ConfigureAwait(false);
            return new ElevatedPowerShellPty(pipe, helper);
        }
        catch
        {
            pipe.Dispose();
            try { if (helper is { HasExited: false }) helper.Kill(); } catch (Exception) { }
            helper?.Dispose();
            throw;
        }
    }

    private async Task ReadLoop()
    {
        var code = -1;
        try
        {
            while (true)
            {
                var frame = await PtyFrames.ReadAsync(_pipe, _cts.Token).ConfigureAwait(false);
                if (frame == null) break;
                switch (frame.Value.Type)
                {
                    case PtyFrames.Output:
                        try { OutputReceived?.Invoke(frame.Value.Payload); } catch (Exception) { }
                        break;
                    case PtyFrames.Exit:
                        if (frame.Value.Payload.Length >= 4) code = BinaryPrimitives.ReadInt32LittleEndian(frame.Value.Payload.AsSpan(0, 4));
                        goto done;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or EndOfStreamException) { }
        done:
        _running = false;
        if (Interlocked.Exchange(ref _signaled, 1) == 0)
        {
            try { Exited?.Invoke(code); } catch (Exception) { }
        }
    }

    private void Send(byte type, byte[] payload, int offset, int length)
    {
        if (!_running || _disposed) return;
        lock (_writeGate)
        {
            try
            {
                Span<byte> header = stackalloc byte[5];
                header[0] = type;
                BinaryPrimitives.WriteInt32LittleEndian(header[1..], length);
                _pipe.Write(header);
                if (length > 0) _pipe.Write(payload, offset, length);
                _pipe.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException)
            {
                _running = false;
            }
        }
    }

    public void Write(byte[] data)
    {
        if (data.Length == 0) return;
        Send(PtyFrames.Input, data, 0, data.Length);
    }

    public void Resize(uint cols, uint rows)
    {
        var payload = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), (int)Math.Clamp(cols, 2, 1000));
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4, 4), (int)Math.Clamp(rows, 2, 500));
        Send(PtyFrames.Resize, payload, 0, payload.Length);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _cts.Cancel(); } catch (Exception) { }
        try { _pipe.Dispose(); } catch (Exception) { }
        try { _helper.WaitForExit(1500); } catch (Exception) { }
        try { _helper.Dispose(); } catch (Exception) { }
        try { _readTask.Wait(500); } catch (Exception) { }
    }
}
