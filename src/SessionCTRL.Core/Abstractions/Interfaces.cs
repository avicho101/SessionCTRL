using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Core.Abstractions;

public sealed record SecretPromptRequest(string Title, string Message, string? Username = null, bool OfferSave = false,
    bool OfferCredentials = false, string? CurrentUsername = null, string? Host = null);

public sealed record SecretPromptResult(string Secret, bool Save, string? Username = null, Guid? CredentialId = null);

public sealed record TransferConflictRequest(string FileName, string TargetPath, FileFacts Source, FileFacts Existing, bool CanResume);

public sealed record TransferConflictResponse(ConflictDecision Decision, bool ApplyToAll);

/// <summary>
/// Interaction the connection layer needs from the user. Implemented by the UI; every call is
/// asynchronous and must not block the UI thread.
/// </summary>
public interface IUserPrompts
{
    Task<HostKeyDecision> ConfirmHostKeyAsync(HostKeyCheck check, string sessionName, CancellationToken ct);

    Task<SecretPromptResult?> PromptSecretAsync(SecretPromptRequest request, CancellationToken ct);

    Task<TransferConflictResponse> ResolveConflictAsync(TransferConflictRequest request, CancellationToken ct);

    /// <summary>Keyboard-interactive prompt (e.g. OTP). Returns null when cancelled.</summary>
    Task<string?> PromptKeyboardInteractiveAsync(string sessionName, string instruction, string prompt, bool echo, CancellationToken ct);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
