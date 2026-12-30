using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using SessionCTRL.Core.Usb;

namespace SessionCTRL.Infrastructure.Usb;

/// <summary>Result of one elevated USB creation/format operation.</summary>
public sealed record UsbWriteResult(bool Success, bool Cancelled, string? Error);

/// <summary>
/// Non-elevated side of the USB bootable media tool: enumerates removable USB disks and starts the
/// elevated SessionCTRL helper (UAC) over a random local named pipe for format / ISO copy / DD write.
/// </summary>
public sealed class UsbBootableService
{
    private const string ListScript = """
$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$disks = Get-Disk | Where-Object { ($_.BusType -eq 'USB' -or $_.BusType -eq 'Removable') -and -not $_.IsSystem -and -not $_.IsBoot -and $_.Size -gt 0 } | Sort-Object Number
$out = foreach ($d in $disks) {
  $part = Get-Partition -DiskNumber $d.Number -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Select-Object -First 1
  $vol = if ($part) { Get-Volume -Partition $part -ErrorAction SilentlyContinue } else { $null }
  [pscustomobject]@{
    Number = [int]$d.Number
    Model = [string]$d.FriendlyName
    SizeBytes = [int64]$d.Size
    BusType = [string]$d.BusType
    IsSystem = [bool]$d.IsSystem
    IsBoot = [bool]$d.IsBoot
    IsReadOnly = [bool]$d.IsReadOnly
    PartitionStyle = [string]$d.PartitionStyle
    DriveLetter = if ($vol -and $vol.DriveLetter) { [string]$vol.DriveLetter } else { '' }
    VolumeLabel = if ($vol) { [string]$vol.FileSystemLabel } else { '' }
    FileSystem = if ($vol) { [string]$vol.FileSystem } else { '' }
    IsRemovable = [bool]($d.BusType -eq 'Removable')
  }
}
if ($null -eq $out) { '[]' } else { ConvertTo-Json -InputObject @($out) -Compress }
""";

    /// <summary>Lists safe USB/removable disks (system/boot disks are filtered in PowerShell and again in C#).</summary>
    public async Task<IReadOnlyList<UsbDriveInfo>> EnumerateDrivesAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-OutputFormat");
        psi.ArgumentList.Add("Text");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(ListScript)));
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start PowerShell to list USB drives.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
        var stdout = await stdoutTask.ConfigureAwait(false);
        if (process.ExitCode != 0) return Array.Empty<UsbDriveInfo>();
        // Windows PowerShell can prepend CLIXML progress records to redirected stdout; our script emits one compressed JSON line.
        var json = stdout.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.StartsWith("[", StringComparison.Ordinal) || l.StartsWith("{", StringComparison.Ordinal));
        return ParseDrives(json);
    }

    internal static IReadOnlyList<UsbDriveInfo> ParseDrives(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<UsbDriveInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var elements = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object
                    ? new List<JsonElement> { doc.RootElement }
                    : new List<JsonElement>();
            var list = new List<UsbDriveInfo>();
            foreach (var e in elements)
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var d = new UsbDriveInfo(
                    GetInt(e, "Number"),
                    GetString(e, "Model"),
                    GetLong(e, "SizeBytes"),
                    GetString(e, "BusType"),
                    GetBool(e, "IsSystem"),
                    GetBool(e, "IsBoot"),
                    GetBool(e, "IsReadOnly"),
                    GetString(e, "PartitionStyle"),
                    GetString(e, "DriveLetter"),
                    GetString(e, "VolumeLabel"),
                    GetString(e, "FileSystem"),
                    GetBool(e, "IsRemovable"));
                if (!d.IsSystem && !d.IsBoot) list.Add(d);
            }
            return list;
        }
        catch (JsonException)
        {
            return Array.Empty<UsbDriveInfo>();
        }
    }

    private static string GetString(JsonElement element, string name) => TryGet(element, name, out var v)
        ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        }
        : "";

    private static int GetInt(JsonElement element, string name)
        => TryGet(element, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : -1;

    private static long GetLong(JsonElement element, string name)
        => TryGet(element, name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : 0;

    private static bool GetBool(JsonElement element, string name)
        => TryGet(element, name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b));

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        foreach (var p in element.EnumerateObject())
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        }
        value = default;
        return false;
    }

    /// <summary>
    /// Starts the elevated helper (Windows UAC prompt) and performs the requested format / ISO copy / DD write.
    /// Progress and log callbacks run on background threads.
    /// </summary>
    public async Task<UsbWriteResult> WriteAsync(UsbWriteRequest request, IProgress<UsbProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        var validation = UsbBootableRules.ValidateRequest(request);
        if (validation != null) return new UsbWriteResult(false, false, validation);
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            throw new InvalidOperationException("SessionCTRL could not locate its own executable to request elevation.");
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var candidate = typeof(UsbBootableService).Assembly.Location;
            if (candidate.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) candidate = candidate[..^4] + ".exe";
            if (File.Exists(candidate)) exe = candidate;
        }
        var pipeName = "SessionCTRL-Usb-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process? helper = null;
        using var connected = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connected.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--usb-helper \"{pipeName}\"",
            };
            try { helper = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new UsbWriteResult(false, true, "Administrator permission (UAC) was cancelled.");
            }
            if (helper == null) throw new InvalidOperationException("The elevated USB helper could not be started.");
            await pipe.WaitForConnectionAsync(connected.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            var writeGate = new object();
            void SendLine(string line)
            {
                lock (writeGate)
                {
                    try { writer.WriteLine(line); writer.Flush(); } catch (Exception) { }
                }
            }
            SendLine(JsonSerializer.Serialize(request));
            using var cancelReg = ct.Register(() => SendLine("{\"type\":\"cancel\"}"));
            while (true)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                    return new UsbWriteResult(false, false, "The elevated USB helper closed unexpectedly.");
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "";
                    if (type == "progress")
                    {
                        var percent = root.TryGetProperty("percent", out var p) && p.TryGetInt32(out var pi) ? pi : 0;
                        var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
                        progress?.Report(new UsbProgress(percent, message));
                    }
                    else if (type == "log")
                    {
                        var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
                        if (message.Length > 0) log?.Invoke(message);
                    }
                    else if (type == "result")
                    {
                        var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
                        var cancelled = root.TryGetProperty("cancelled", out var c) && c.ValueKind == JsonValueKind.True;
                        var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                        return new UsbWriteResult(success, cancelled, string.IsNullOrWhiteSpace(error) ? null : error);
                    }
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { if (helper is { HasExited: false }) helper.Kill(entireProcessTree: true); } catch (Exception) { }
            return new UsbWriteResult(false, true, "Cancelled.");
        }
        catch (OperationCanceledException)
        {
            try { if (helper is { HasExited: false }) helper.Kill(entireProcessTree: true); } catch (Exception) { }
            throw new InvalidOperationException("The elevated USB helper did not connect in time.");
        }
        finally
        {
            try { if (helper is { HasExited: false }) helper.WaitForExit(1500); } catch (Exception) { }
            try { helper?.Dispose(); } catch (Exception) { }
        }
    }
}
