using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Connections;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.App.Services;

/// <summary>Connects protocol-layer questions (host keys, passwords, conflicts) to in-app dialogs.</summary>
public sealed class UserPrompts : IUserPrompts
{
    private readonly DialogService _dialogs;
    private readonly SemaphoreSlim _hostKeyGate = new(1, 1);

    public UserPrompts(DialogService dialogs) { _dialogs = dialogs; }

    public async Task<HostKeyDecision> ConfirmHostKeyAsync(HostKeyCheck check, string sessionName, CancellationToken ct)
    {
        // One host-key review at a time; several tabs may connect at once after a restore.
        await _hostKeyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dlg = new HostKeyDialog(check, sessionName);
            using var reg = ct.Register(() => dlg.Cancel());
            return await _dialogs.ShowAsync(dlg).ConfigureAwait(false);
        }
        finally { _hostKeyGate.Release(); }
    }

    public async Task<SecretPromptResult?> PromptSecretAsync(SecretPromptRequest request, CancellationToken ct)
    {
        Hub? hub = null;
        if (request.OfferCredentials) hub = App.Services.GetService(typeof(Hub)) as Hub;
        var dlg = new SecretDialog
        {
            Title = request.Title,
            Width = request.OfferCredentials && hub != null ? 560 : 460,
            Hub = hub,
            OfferCredentialProfiles = request.OfferCredentials && hub != null,
            Host = request.Host,
            Message = request.Message,
            AskUsername = request.Username != null,
            Username = request.Username ?? request.CurrentUsername ?? "",
            OfferSave = request.OfferSave,
            SecretLabel = request.Title.StartsWith("Passphrase", StringComparison.OrdinalIgnoreCase) ? "Passphrase" : "Password",
        };
        using var reg = ct.Register(() => dlg.Cancel());
        return await _dialogs.ShowAsync(dlg).ConfigureAwait(false);
    }

    public async Task<TransferConflictResponse> ResolveConflictAsync(TransferConflictRequest request, CancellationToken ct)
    {
        var dlg = new ConflictDialog(request);
        using var reg = ct.Register(() => dlg.Cancel());
        return await _dialogs.ShowAsync(dlg).ConfigureAwait(false) ?? new TransferConflictResponse(ConflictDecision.Skip, false);
    }

    public async Task<string?> PromptKeyboardInteractiveAsync(string sessionName, string instruction, string prompt, bool echo, CancellationToken ct)
    {
        var dlg = new KeyboardInteractiveDialog
        {
            Title = $"{sessionName}: additional verification",
            Instruction = instruction,
            Prompt = string.IsNullOrWhiteSpace(prompt) ? "Response:" : prompt.Trim(),
            Echo = echo,
        };
        using var reg = ct.Register(() => dlg.Cancel());
        return await _dialogs.ShowAsync(dlg).ConfigureAwait(false);
    }
}
