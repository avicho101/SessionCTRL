using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>
/// Produces the small .NET Framework x64 executable that is installed permanently on a remote Windows computer
/// and run as the LocalSystem service "SessionCTRLRemoteAgent" for remote PowerShell, Services, RDP sign-out
/// and the Ping proxy. The C# 5 source is embedded in this assembly
/// and compiled on the local computer with the in-box .NET Framework compiler (<c>csc.exe</c>), so no external
/// tooling or runtime is needed on either side. The compiled agent is cached in the SessionCTRL data folder by
/// source hash.
/// </summary>
public static class RemoteAgentCompiler
{
    private const string ResourceName = "SessionCTRL.Infrastructure.Windows.RemoteAgentSource.cs.txt";
    // Bump when the compiler invocation changes so previously cached outputs are rebuilt.
    private const string CompilerRevision = "r2";
    private static readonly string[] FrameworkReferences = { "System.dll", "System.Core.dll", "System.ServiceProcess.dll" };
    private static readonly object Gate = new();
    private static string? _cachedExe;

    public static string EnsureCompiled()
    {
        lock (Gate)
        {
            if (_cachedExe is { } cached && IsValidAgent(cached)) return cached;
            var source = ReadSource();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "|" + CompilerRevision)))[..12].ToLowerInvariant();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SessionCTRL", "cache");
            Directory.CreateDirectory(dir);
            var exePath = Path.Combine(dir, $"remote-agent-{hash}.exe");
            if (IsValidAgent(exePath))
            {
                _cachedExe = exePath;
                return exePath;
            }
            try { if (File.Exists(exePath)) File.Delete(exePath); } catch (Exception) { }
            CompileAgent(source, exePath, dir);
            _cachedExe = exePath;
            return exePath;
        }
    }

    /// <summary>
    /// Compiles the embedded agent source to <paramref name="exePath"/> using the in-box .NET Framework compiler.
    /// References are passed as absolute paths from the compiler's own framework directory (never resolved against
    /// the current directory, which for an installed/published SessionCTRL contains .NET 8 facade assemblies) and
    /// the compiler runs in <paramref name="workingDirectory"/> with /noconfig. The source file is temporary.
    /// </summary>
    internal static string CompileAgent(string source, string exePath, string workingDirectory)
    {
        var csc = FindCompiler() ?? throw new InvalidOperationException(
            "The .NET Framework C# compiler (csc.exe) was not found, so the remote PowerShell agent cannot be built on this computer.");
        var frameworkDir = Path.GetDirectoryName(csc)
            ?? throw new InvalidOperationException("The .NET Framework compiler directory could not be determined.");
        var references = new List<string>();
        foreach (var name in FrameworkReferences)
        {
            var reference = Path.Combine(frameworkDir, name);
            if (!File.Exists(reference))
                throw new InvalidOperationException($"The .NET Framework assembly '{reference}' is missing, so the SessionCTRL remote agent cannot be built on this computer.");
            references.Add(reference);
        }

        Directory.CreateDirectory(workingDirectory);
        var outDir = Path.GetDirectoryName(exePath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        var sourcePath = Path.Combine(workingDirectory, $"remote-agent-{Guid.NewGuid():N}.cs");
        File.WriteAllText(sourcePath, source, new UTF8Encoding(false));
        try
        {
            var psi = new ProcessStartInfo(csc)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/noconfig");
            psi.ArgumentList.Add("/nologo");
            psi.ArgumentList.Add("/target:exe");
            psi.ArgumentList.Add("/platform:x64");
            psi.ArgumentList.Add("/optimize+");
            psi.ArgumentList.Add("/out:" + exePath);
            foreach (var reference in references) psi.ArgumentList.Add("/r:" + reference);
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
            if (process.ExitCode != 0 || !IsValidAgent(exePath))
            {
                try { if (File.Exists(exePath)) File.Delete(exePath); } catch (Exception) { }
                throw new InvalidOperationException("Could not compile the SessionCTRL remote agent: " + output.Trim());
            }
            return exePath;
        }
        finally
        {
            try { File.Delete(sourcePath); } catch (Exception) { }
        }
    }

    private static bool IsValidAgent(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (info.Length <= 4096) return false;
            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static string ReadSource()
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
