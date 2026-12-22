using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SessionCTRL.Tests;

/// <summary>Locations of the Windows OpenSSH binaries used by integration tests.</summary>
public static class OpenSshTools
{
    public const string Sshd = @"C:\Program Files\OpenSSH\sshd.exe";
    public const string KeyGen = @"C:\Windows\System32\OpenSSH\ssh-keygen.exe";

    public static bool HasKeyGen => File.Exists(KeyGen);
    public static bool HasSshd => File.Exists(Sshd) && HasKeyGen;

    /// <summary>Runs ssh-keygen with the given arguments; returns stdout. Throws on a non-zero exit code or after 30 s.</summary>
    public static string RunKeyGen(params string[] args)
    {
        var psi = new ProcessStartInfo(KeyGen)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30_000))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException("ssh-keygen did not finish: " + string.Join(' ', args));
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"ssh-keygen {string.Join(' ', args)} failed ({p.ExitCode}): {stderr.Result}");
        return stdout.Result;
    }

    public static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}

/// <summary>Fact that is skipped when ssh-keygen.exe is not installed.</summary>
public sealed class KeyGenFactAttribute : FactAttribute
{
    public KeyGenFactAttribute()
    {
        if (!OpenSshTools.HasKeyGen) Skip = $"OpenSSH ssh-keygen not found at {OpenSshTools.KeyGen}";
    }
}

/// <summary>Fact that is skipped when the Windows OpenSSH server (sshd.exe) or ssh-keygen.exe is not installed.</summary>
public sealed class SshdFactAttribute : FactAttribute
{
    public SshdFactAttribute()
    {
        if (!OpenSshTools.HasSshd) Skip = $"OpenSSH server not found at {OpenSshTools.Sshd}";
    }
}
