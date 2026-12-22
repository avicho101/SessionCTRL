using System.Runtime.InteropServices;

namespace SessionCTRL.App.Services;

/// <summary>Short system sounds for background notifications (controlled by Settings › General › Notification sounds).</summary>
public static class SoundAlerts
{
    private const uint MbIconAsterisk = 0x00000040;
    private const uint MbIconExclamation = 0x00000030;
    private const uint MbIconHand = 0x00000010;

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    public static void Play(ToastKind kind)
    {
        try
        {
            MessageBeep(kind switch
            {
                ToastKind.Error => MbIconHand,
                ToastKind.Warning => MbIconExclamation,
                _ => MbIconAsterisk,
            });
        }
        catch (Exception) { /* no sound device: never fail the notification */ }
    }
}
