using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Produces the small .NET Framework x64 executable that is copied to a remote Windows computer and run as a
/// temporary service for remote PowerShell. The C# 5 source is embedded in this assembly and compiled on the
/// local computer with the in-box .NET Framework compiler (<c>csc.exe</c>), so no external tooling or runtime
/// is needed on either side. The compiled agent is cached in the SessionCTRL data folder by source hash.
/// </summary>
public static class RemoteAgentCompiler
{
    private const string ResourceName = "SessionCTRL.Infrastructure.Windows.RemoteAgentSource.cs.txt";
    private static readonly object Gate = new();
    private static string? _cachedExe;

    public static string EnsureCompiled()
    {
        lock (Gate)
        {
            if (_cachedExe is { } cached && File.Exists(cached)) return cached;
            var source = ReadSource();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..12].ToLowerInvariant();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionCTRL", "cache");
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, $"remote-agent-{hash}.exe");
            if (File.Exists(exePath) && new FileInfo(exePath).Length > 0)
            {
                _cachedExe = exePath;
                return exePath;
            }

            var csc = FindCompiler() ?? throw new InvalidOperationException(
                "The .NET Framework C# compiler (csc.exe) was not found, so the remote PowerShell agent cannot be built on this computer.");
            var sourcePath = Path.Combine(dir, $"remote-agent-{hash}.cs");
            File.WriteAllText(sourcePath, source, new UTF8Encoding(false));
            try
            {
                var psi = new ProcessStartInfo(csc)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("/nologo");
                psi.ArgumentList.Add("/target:exe");
                psi.ArgumentList.Add("/platform:x64");
                psi.ArgumentList.Add("/optimize+");
                psi.ArgumentList.Add("/out:" + exePath);
                psi.ArgumentList.Add("/r:System.dll");
                psi.ArgumentList.Add("/r:System.Core.dll");
                psi.ArgumentList.Add("/r:System.ServiceProcess.dll");
                psi.ArgumentList.Add(sourcePath);
                using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the C# compiler.");
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(true); } catch (Exception) { }
                    throw new TimeoutException("Compiling the SessionCTRL remote agent timed out.");
                }
                var output = outputTask.GetAwaiter().GetResult() + errorTask.GetAwaiter().GetResult();
                if (process.ExitCode != 0 || !File.Exists(exePath))
                    throw new InvalidOperationException("Could not compile the SessionCTRL remote agent: " + output.Trim());
                _cachedExe = exePath;
                return exePath;
            }
            finally
            {
                try { File.Delete(sourcePath); } catch (Exception) { }
            }
        }
    }

    private static string ReadSource()
    {
        using var stream = typeof(RemoteAgentCompiler).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The embedded remote agent source was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string? FindCompiler()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var relative in new[]
                 {
                     @"Microsoft.NET\Framework64\v4.0.30319\csc.exe",
                     @"Microsoft.NET\Framework\v4.0.30319\csc.exe",
                 })
        {
            var candidate = Path.Combine(windows, relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
