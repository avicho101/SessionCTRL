using System.Buffers.Binary;
using System.IO.Pipes;

namespace SessionCTRL.Infrastructure.PowerShell;

/// <summary>
/// Runs inside the elevated SessionCTRL helper process (SessionCTRL.exe --elevated-pty &lt;pipe&gt; &lt;cwd&gt;).
/// It owns a ConPTY PowerShell (already running with administrator rights) and relays its input/output over a
/// named pipe to the main, non-elevated app, so the elevated console stays inside the SessionCTRL tab and no
/// separate PowerShell window is opened.
/// </summary>
public static class ElevatedPtyHost
{
    public static int Run(string pipeName, string? workingDirectory)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(30000);
            using var pty = new ConPtySession(workingDirectory);
            var writeGate = new object();
            var closed = 0;
            var done = new ManualResetEventSlim(false);

            void Send(byte type, ReadOnlySpan<byte> payload)
            {
                if (Volatile.Read(ref closed) != 0) return;
                lock (writeGate)
                {
                    try { PtyFrames.Write(pipe, type, payload); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException) { Interlocked.Exchange(ref closed, 1); }
                }
            }

            pty.OutputReceived += chunk => Send(PtyFrames.Output, chunk);
            pty.Exited += code =>
            {
                Span<byte> b = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(b, code);
                Send(PtyFrames.Exit, b);
                done.Set();
            };

            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var frame = await PtyFrames.ReadAsync(pipe, CancellationToken.None).ConfigureAwait(false);
                        if (frame == null) break;
                        if (frame.Value.Type == PtyFrames.Input) pty.Write(frame.Value.Payload);
                        else if (frame.Value.Type == PtyFrames.Resize && frame.Value.Payload.Length >= 8)
                        {
                            var cols = (uint)BinaryPrimitives.ReadInt32LittleEndian(frame.Value.Payload.AsSpan(0, 4));
                            var rows = (uint)BinaryPrimitives.ReadInt32LittleEndian(frame.Value.Payload.AsSpan(4, 4));
                            pty.Resize(cols, rows);
                        }
                    }
                }
                catch (Exception) { }
                // The parent closed the pipe: end the elevated shell and exit this helper.
                Interlocked.Exchange(ref closed, 1);
                try { pty.Dispose(); } catch (Exception) { }
                done.Set();
            });

            done.Wait(Timeout.Infinite);
            Interlocked.Exchange(ref closed, 1);
            return 0;
        }
        catch (Exception)
        {
            return 1;
        }
    }
}
