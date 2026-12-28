using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

/// <summary>A unique temporary directory that is removed (with retries) on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir(string prefix = "rhtest")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 13)]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    /// <summary>Path with forward slashes (C:/Users/...), as OpenSSH config files expect.</summary>
    public string ForwardSlashPath => Path.Replace('\\', '/');

    public void Dispose() => DeleteDirectory(Path);

    public static void DeleteDirectory(string path)
    {
        SqliteConnection.ClearAllPools();
        for (var attempt = 0; attempt < 40 && Directory.Exists(path); attempt++)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(path, recursive: true);
            }
            catch (IOException) { Thread.Sleep(100); SqliteConnection.ClearAllPools(); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}

/// <summary>The real storage stack (SQLite + DataStore + services) on a temporary database, with an in-memory vault key store.</summary>
public sealed class TestEnv : IDisposable
{
    private readonly bool _ownsDir;

    public TestEnv(TempDir? dir = null, InMemoryKeyStore? keyStore = null)
    {
        _ownsDir = dir == null;
        Dir = dir ?? new TempDir();
        DbPath = Dir.Combine("sessionctrl.db");
        Db = new Database(DbPath);
        Db.Migrate();
        Store = new DataStore(Db);
        Store.Load();
        Settings = new SettingsService(Store);
        Settings.Load();
        KeyStore = keyStore ?? new InMemoryKeyStore();
        Vault = new SecretVault(Db, KeyStore);
        Credentials = new CredentialService(Store, Vault);
        Audit = new AuditService(Db);
    }

    public TempDir Dir { get; }
    public string DbPath { get; }
    public Database Db { get; }
    public DataStore Store { get; }
    public SettingsService Settings { get; }
    public InMemoryKeyStore KeyStore { get; }
    public SecretVault Vault { get; }
    public CredentialService Credentials { get; }
    public AuditService Audit { get; }

    public ImportExportService CreateImportExport() => new(Store, Vault, Credentials, Settings, Audit);

    /// <summary>Waits for fire-and-forget writes (audit, touch) queued on the database write lock.</summary>
    public void FlushPendingWrites()
    {
        for (var i = 0; i < 3; i++)
        {
            Db.Write((_, _) => { });
            Thread.Sleep(20);
        }
    }

    public void Dispose()
    {
        try { FlushPendingWrites(); } catch (Exception) { /* best effort */ }
        SqliteConnection.ClearAllPools();
        if (_ownsDir) Dir.Dispose();
    }
}

public static class Wait
{
    /// <summary>Polls until <paramref name="condition"/> holds; fails the test after the deadline so nothing can hang.</summary>
    public static async Task UntilAsync(Func<bool> condition, string description, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out after {timeoutMs} ms waiting for: {description}");
            await Task.Delay(10);
        }
    }
}

/// <summary>Synchronous <see cref="IProgress{T}"/> for tests: Report runs immediately on the caller's thread (unlike <see cref="Progress{T}"/>, which posts asynchronously).</summary>
public sealed class SyncProgress<T> : IProgress<T>
{
    private readonly Action<T> _onReport;
    public SyncProgress(Action<T> onReport) => _onReport = onReport;
    public void Report(T value) => _onReport(value);
}

/// <summary>Scriptable <see cref="IUserPrompts"/> that records every call.</summary>
public sealed class FakePrompts : IUserPrompts
{
    private int _hostKeyCalls;
    private int _conflictCalls;
    private int _secretCalls;

    public Func<HostKeyCheck, HostKeyDecision> HostKeyDecision { get; set; } = _ => Core.Connections.HostKeyDecision.AcceptAndSave;
    public Func<TransferConflictRequest, TransferConflictResponse> Conflict { get; set; } = _ => new TransferConflictResponse(ConflictDecision.Skip, false);
    public Func<SecretPromptRequest, SecretPromptResult?> Secret { get; set; } = _ => null;

    public ConcurrentQueue<HostKeyCheck> HostKeyChecks { get; } = new();
    public ConcurrentQueue<TransferConflictRequest> ConflictRequests { get; } = new();

    public int HostKeyCalls => Volatile.Read(ref _hostKeyCalls);
    public int ConflictCalls => Volatile.Read(ref _conflictCalls);
    public int SecretCalls => Volatile.Read(ref _secretCalls);

    public Task<HostKeyDecision> ConfirmHostKeyAsync(HostKeyCheck check, string sessionName, CancellationToken ct)
    {
        Interlocked.Increment(ref _hostKeyCalls);
        HostKeyChecks.Enqueue(check);
        return Task.FromResult(HostKeyDecision(check));
    }

    public Task<SecretPromptResult?> PromptSecretAsync(SecretPromptRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _secretCalls);
        return Task.FromResult(Secret(request));
    }

    public Task<TransferConflictResponse> ResolveConflictAsync(TransferConflictRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _conflictCalls);
        ConflictRequests.Enqueue(request);
        return Task.FromResult(Conflict(request));
    }

    public Task<string?> PromptKeyboardInteractiveAsync(string sessionName, string instruction, string prompt, bool echo, CancellationToken ct)
        => Task.FromResult<string?>(null);
}
