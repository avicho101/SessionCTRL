using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using SessionCTRL.Core.Usb;

namespace SessionCTRL.Infrastructure.Usb;

/// <summary>
/// Entry point of the elevated helper process (SessionCTRL.exe --usb-helper &lt;pipe&gt;). It connects back to
/// the main window over a random local named pipe, runs one USB format / ISO copy / DD write request and
/// reports progress, log lines and a final result. It creates no window and exits when finished.
/// </summary>
public static class UsbBootableHelperHost
{
    public static int Run(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(30000);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            var writeGate = new object();
            void Send(object payload)
            {
                lock (writeGate)
                {
                    try { writer.WriteLine(JsonSerializer.Serialize(payload)); writer.Flush(); }
                    catch (Exception) { }
                }
            }
            var requestLine = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(requestLine)) return 1;
            var request = JsonSerializer.Deserialize<UsbWriteRequest>(requestLine)
                ?? throw new InvalidOperationException("Invalid USB request.");
            using var cts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try
                {
                    string? line;
                    while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        if (line.Contains("\"cancel\"", StringComparison.Ordinal))
                        {
                            cts.Cancel();
                            break;
                        }
                    }
                }
                catch (Exception) { }
                // Parent closed the pipe: stop the work if it is still running.
                try { cts.Cancel(); } catch (Exception) { }
            });
            try
            {
                UsbBootableEngine.ExecuteAsync(request,
                    p => Send(new { type = "progress", percent = p.Percent, message = p.Message }),
                    message => Send(new { type = "log", message }),
                    cts.Token).GetAwaiter().GetResult();
                Send(new { type = "result", success = true, cancelled = false, error = (string?)null });
                return 0;
            }
            catch (OperationCanceledException)
            {
                Send(new { type = "result", success = false, cancelled = true, error = "Cancelled." });
                return 1;
            }
            catch (Exception ex)
            {
                Send(new { type = "result", success = false, cancelled = false, error = ex.Message });
                return 1;
            }
        }
        catch (Exception)
        {
            return 1;
        }
    }
}
