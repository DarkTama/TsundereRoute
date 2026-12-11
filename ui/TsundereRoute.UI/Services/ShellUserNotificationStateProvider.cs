using System.Runtime.InteropServices;
using TsundereRoute.UI.Core.Notifications;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Reads the Windows shell user notification state via SHQueryUserNotificationState
/// to detect full-screen games and presentations.
/// </summary>
internal sealed class ShellUserNotificationStateProvider : IUserNotificationStateProvider
{
    public UserNotificationState GetState()
    {
        int hr = SHQueryUserNotificationState(out int state);
        if (hr != 0 || !Enum.IsDefined(typeof(UserNotificationState), state))
        {
            return UserNotificationState.AcceptsNotifications;
        }

        return (UserNotificationState)state;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);
}
