using TsundereRoute.Tray.Native;
using TsundereRoute.UI.Core.Notifications;

namespace TsundereRoute.Tray;

/// <summary>Reads the shell's user notification state to detect full-screen games and presentations.</summary>
internal sealed class ShellUserNotificationStateProvider : IUserNotificationStateProvider
{
    public UserNotificationState GetState()
    {
        int hr = NativeMethods.SHQueryUserNotificationState(out int state);
        if (hr != 0 || state is < (int)UserNotificationState.NotPresent or > (int)UserNotificationState.App)
        {
            return UserNotificationState.AcceptsNotifications;
        }

        return (UserNotificationState)state;
    }
}
