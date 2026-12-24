using Windows.UI.Notifications;
using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace AirpodController.Platform.Interop;

public static class Interruptions
{
    /// <summary>False during full-screen apps, presentations and Do Not Disturb.</summary>
    public static bool AreWelcome()
    {
        if (PInvoke.SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state).Failed
            || state != QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS)
        {
            return false;
        }

        try
        {
            return ToastNotificationManager.GetDefault().NotificationMode == ToastNotificationMode.Unrestricted;
        }
        catch (Exception)
        {
            // Windows would not say. The first check already covers the worst cases.
            return true;
        }
    }
}
