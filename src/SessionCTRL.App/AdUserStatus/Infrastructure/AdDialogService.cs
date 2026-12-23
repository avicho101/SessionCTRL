using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace ADUserStatus.Infrastructure;

/// <summary>Bridges the AD-UserStatus view models to SessionCTRL's themed in-app dialogs.</summary>
public sealed class AdDialogService : IDialogService
{
    private readonly Hub _hub;

    public AdDialogService(Hub hub) => _hub = hub;

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool danger)
        => _hub.Dialogs.ConfirmAsync(title, message, confirmText, danger);

    public async Task ErrorAsync(string title, string message)
    {
        await _hub.Dialogs.ShowAsync(new ConfirmDialog
        {
            Title = title, Message = message, PrimaryText = Loc.T("Common.OK"), CancelText = "",
        });
    }

    public async Task InfoAsync(string title, string message)
    {
        await _hub.Dialogs.ShowAsync(new ConfirmDialog
        {
            Title = title, Message = message, PrimaryText = Loc.T("Common.OK"), CancelText = "",
        });
    }

    public Task<ResetPasswordRequest?> ResetPasswordAsync(string displayName, string sam, bool isLocked)
        => _hub.Dialogs.ShowAsync(new AdResetPasswordDialog(displayName, sam, isLocked));
}
