using SessionCTRL.Core.Security;

namespace SessionCTRL.Tests;

public class RedactorTests
{
    private const string M = Redactor.Mask;

    [Theory]
    [InlineData("password=hunter2", "password=" + M)]
    [InlineData("login ok, PASSWORD: hunter2 and more", "login ok, PASSWORD: " + M + " and more")]
    [InlineData("passwd=\"quoted secret value\" rest", "passwd=" + M + " rest")]
    [InlineData("pwd='single quoted' rest", "pwd=" + M + " rest")]
    [InlineData("api_key=abc123def", "api_key=" + M)]
    [InlineData("api-key: abc123def", "api-key: " + M)]
    [InlineData("client_secret=zzz", "client_secret=" + M)]
    [InlineData("token abcdef", "token " + M)]
    [InlineData("passphrase = open sesame", "passphrase = " + M + " sesame")]
    public void KeyValueSecretsAreMasked(string input, string expected) => Assert.Equal(expected, Redactor.Redact(input));

    [Fact]
    public void BearerAndBasicTokensAreMasked()
    {
        var r = Redactor.Redact("curl -H 'X: y' Bearer abcdefghijKLMNOP0123456789.xyz");
        Assert.DoesNotContain("abcdefghijKLMNOP", r);
        Assert.Contains("Bearer " + M, r);
        var basic = Redactor.Redact("sent Basic dXNlcjpwYXNzd29yZA== to proxy");
        Assert.DoesNotContain("dXNlcjpwYXNzd29yZA", basic);
        Assert.Contains("Basic " + M, basic);
    }

    [Fact]
    public void AuthorizationHeaderTokenIsMasked()
    {
        var r = Redactor.Redact("Authorization: Bearer abcdefghijKLMNOP0123");
        Assert.DoesNotContain("abcdefghijKLMNOP0123", r);
        var b = Redactor.Redact("Authorization: Basic dXNlcjpwYXNzd29yZA==");
        Assert.DoesNotContain("dXNlcjpwYXNzd29yZA", b);
    }

    [Fact]
    public void PemPrivateKeyBlocksAreMasked()
    {
        var pem = "key follows\n-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAAAMwAAAAtzc2gtZW\nQyNTUxOQAAACDdXSECRETXSECRETXSECRET\n-----END OPENSSH PRIVATE KEY-----\ntrailer";
        var r = Redactor.Redact(pem);
        Assert.DoesNotContain("b3BlbnNzaC1rZXktdjEA", r);
        Assert.DoesNotContain("SECRET", r);
        Assert.StartsWith("key follows\n", r);
        Assert.EndsWith("\ntrailer", r);
        Assert.Contains(M, r);

        var rsa = Redactor.Redact("-----BEGIN RSA PRIVATE KEY-----\nMIIEpAIBAAKCAQEA1234\n-----END RSA PRIVATE KEY-----");
        Assert.DoesNotContain("MIIEpAIBAAKCAQEA1234", rsa);
        var pkcs8 = Redactor.Redact("-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIFHDBOBgkqhkiG9w0BBQ0w\n-----END ENCRYPTED PRIVATE KEY-----");
        Assert.DoesNotContain("MIIFHDBOBgkqhkiG9w0BBQ0w", pkcs8);
    }

    [Fact]
    public void TruncatedPemBlockIsMaskedToTheEnd()
    {
        var r = Redactor.Redact("oops -----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASC\nMoreKeyMaterial");
        Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFAASC", r);
        Assert.DoesNotContain("MoreKeyMaterial", r);
        Assert.StartsWith("oops ", r);
    }

    [Fact]
    public void PublicKeysAreNotMasked()
    {
        const string pub = "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE\n-----END PUBLIC KEY-----";
        Assert.Equal(pub, Redactor.Redact(pub));
    }

    [Fact]
    public void PuttyPrivateLinesAreMasked()
    {
        var ppk = "PuTTY-User-Key-File-3: ssh-ed25519\nPublic-Lines: 2\nAAAAC3NzaC1lZDI1NTE5\nPrivate-Lines: 1\nAAAAIPRIVATEPRIVATE\nPrivate-MAC: 0123abcd";
        var r = Redactor.Redact(ppk);
        Assert.DoesNotContain("AAAAIPRIVATEPRIVATE", r);
        Assert.Contains("AAAAC3NzaC1lZDI1NTE5", r);
    }

    [Theory]
    [InlineData("https://bob:s3cret@example.com/repo.git", "https://bob:" + M + "@example.com/repo.git")]
    [InlineData("proxy socks5://u:p4ss@10.0.0.1:1080 ok", "proxy socks5://u:" + M + "@10.0.0.1:1080 ok")]
    [InlineData("ftp://anonymous@host/", "ftp://anonymous@host/")]
    [InlineData("https://example.com:8443/path", "https://example.com:8443/path")]
    public void UrlCredentialsAreMasked(string input, string expected) => Assert.Equal(expected, Redactor.Redact(input));

    [Fact]
    public void WellKnownTokenFormatsAreMasked()
    {
        var aws = Redactor.Redact("key AKIAIOSFODNN7EXAMPLE used");
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", aws);
        var gh = Redactor.Redact("ghp_" + new string('a', 36));
        Assert.Equal(M, gh);
        var jwt = Redactor.Redact("got eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U done");
        Assert.Equal("got " + M + " done", jwt);
        var slack = Redactor.Redact("xoxb-1234567890-abcdefghij");
        Assert.DoesNotContain("1234567890-abcdefghij", slack);
    }

    [Fact]
    public void CommandLinePasswordFlagIsMasked()
    {
        Assert.Equal("mysql -u root -p" + M + " db", Redactor.Redact("mysql -u root -pS3cretPw db"));
        Assert.Equal("sshpass -p" + M, Redactor.Redact("sshpass -pTopSecret"));
        Assert.Equal("ls -pa", Redactor.Redact("ls -pa")); // too short to be a password
    }

    [Fact]
    public void KnownSecretsAreReplacedEverywhere()
    {
        var r = Redactor.Redact("connecting with Xy7!qPw9 to host; Xy7!qPw9 again", new[] { "Xy7!qPw9", "ab", "", null! });
        Assert.Equal($"connecting with {M} to host; {M} again", r);
        // Secrets shorter than 3 characters are ignored so ordinary text is not shredded.
        Assert.Equal("ab cd", Redactor.Redact("ab cd", new[] { "ab" }));
    }

    [Theory]
    [InlineData("Connected to web01.example.com:22 as deploy")]
    [InlineData("Transfer of report.pdf completed (1.2 MB)")]
    [InlineData("Host key SHA256:abcdef accepted")]
    [InlineData("")]
    public void OrdinaryTextIsUnchanged(string text) => Assert.Equal(text, Redactor.Redact(text));

    [Fact]
    public void NullBecomesEmpty() => Assert.Equal("", Redactor.Redact(null));
}

public class TerminalLogRedactorTests
{
    private const string M = Redactor.Mask;

    [Fact]
    public void LineAfterPasswordPromptIsMasked()
    {
        var t = new TerminalLogRedactor();
        t.Process("[sudo] password for alice: ");
        Assert.Equal(M + "\r\n", t.Process("hunter2\r\n"));
        Assert.Equal("total 0\r\n", t.Process("total 0\r\n")); // only one line is masked
    }

    [Fact]
    public void PromptAndAnswerInOneChunk()
    {
        var t = new TerminalLogRedactor();
        var r = t.Process("Enter PIN:\r\n1234 5678\r\n$ ls\r\n");
        Assert.Equal($"Enter PIN:\r\n{M}\r\n$ ls\r\n", r);
        var p = new TerminalLogRedactor().Process("Enter passphrase for key '/home/a/.ssh/id':\r\nmy secret phrase\r\n");
        Assert.DoesNotContain("secret phrase", p);
    }

    [Fact]
    public void AnswerSplitAcrossChunksIsMaskedUntilNewline()
    {
        var t = new TerminalLogRedactor();
        t.Process("Password:");
        Assert.Equal(M, t.Process("hun"));
        Assert.Equal(M + "\r\n", t.Process("ter2\r\n"));
        Assert.Equal("echo hi\r\n", t.Process("echo hi\r\n"));
    }

    [Fact]
    public void ColouredPromptIsRecognised()
    {
        var t = new TerminalLogRedactor();
        t.Process("\x1b[1;31mVerification code:\x1b[0m ");
        Assert.Equal(M + "\n", t.Process("123456\n"));
    }

    [Fact]
    public void EmptyAnswerLineStaysEmpty()
    {
        var t = new TerminalLogRedactor();
        t.Process("Password: ");
        Assert.Equal("\r\n", t.Process("\r\n")); // echo off: only the newline comes back
        Assert.Equal("next\n", t.Process("next\n"));
    }

    [Fact]
    public void NonPromptLinesAreOnlyPatternRedacted()
    {
        var t = new TerminalLogRedactor();
        Assert.Equal("Last login: Mon Jan 1\r\n", t.Process("Last login: Mon Jan 1\r\n"));
        Assert.Equal("export TOKEN=" + M + "\n", t.Process("export TOKEN=abc123\n"));
        Assert.Equal("plain output\n", t.Process("plain output\n"));
        Assert.Equal("", t.Process(""));
    }

    [Fact]
    public void StripAnsiRemovesEscapeSequences()
    {
        Assert.Equal("red text", TerminalLogRedactor.StripAnsi("\x1b[31mred\x1b[0m text"));
        Assert.Equal("title", TerminalLogRedactor.StripAnsi("\x1b]0;my title\x07title"));
    }
}
