using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SessionCTRL.Core.Windows;

namespace SessionCTRL.Infrastructure.Windows;

/// <summary>Writes a DPAPI-encrypted (current user) credential blob for the short-lived WinRM scripts.</summary>
public static class RemoteCredentialFile
{
    private sealed class Payload
    {
        [JsonPropertyName("u")] public string User { get; set; } = "";
        [JsonPropertyName("p")] public string Password { get; set; } = "";
    }

    /// <summary>Formats a user name for WinRM (DOMAIN\user unless the name already carries a domain or UPN).</summary>
    public static string FormatUserName(string? user, string? domain)
    {
        var u = (user ?? "").Trim();
        var d = (domain ?? "").Trim();
        if (u.Length == 0) return "";
        if (d.Length == 0 || u.Contains('\\') || u.Contains('@')) return u;
        return d + "\\" + u;
    }

    public static string Write(string tempDir, string userName, string password)
    {
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, $"cred-{Guid.NewGuid():N}.bin");
        var json = JsonSerializer.Serialize(new Payload { User = userName, Password = password });
        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, RemoteWindowsScripts.CredentialEntropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, encrypted);
            Array.Clear(encrypted);
        }
        finally { Array.Clear(bytes); }
        return path;
    }
}
