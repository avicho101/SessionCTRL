using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace SessionCTRL.App.Services;

/// <summary>
/// Forwards command-line arguments (File Explorer "Add to archive" / "Extract" verbs) from a second SessionCTRL
/// process to the already-running instance over a per-user named pipe, so Explorer selections reach the open window.
/// </summary>
public static class SingleInstanceChannel
{
    /// <summary>Named pipe used to hand archive command lines to the primary instance (per user + data-folder instance).</summary>
    public static string PipeName(string instanceKey)
    {
        var raw = Environment.UserName + instanceKey;
        var safe = new string(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return "SessionCTRL.ArchiveCommand." + safe;
    }

    /// <summary>Starts listening for forwarded command lines. Each message is delivered as its own string[] on a worker thread.</summary>
    public static void StartServer(string instanceKey, Action<string[]> onArgs)
    {
        var name = PipeName(instanceKey);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var args = JsonSerializer.Deserialize<string[]>(line);
                        if (args is { Length: > 0 }) onArgs(args);
                    }
                    catch (JsonException) { }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception) { await Task.Delay(150).ConfigureAwait(false); }
            }
        });
    }

    /// <summary>Sends the arguments to the running instance, retrying while it is still starting. Returns false when nobody is listening.</summary>
    public static bool TrySend(string instanceKey, string[] args, int timeoutMs = 6000)
    {
        var name = PipeName(instanceKey);
        var payload = JsonSerializer.Serialize(args);
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(250);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(payload);
                writer.Flush();
                return true;
            }
            catch (Exception)
            {
                if (Environment.TickCount64 >= deadline) return false;
                Thread.Sleep(120);
            }
        }
    }
}
