using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Notifications;

/// <summary>
/// Managed mirror of Win32 QUERY_USER_NOTIFICATION_STATE returned by SHQueryUserNotificationState.
/// </summary>
public enum UserNotificationState
{
    NotPresent = 1,
    Busy = 2,
    RunningD3dFullScreen = 3,
    PresentationMode = 4,
    AcceptsNotifications = 5,
    QuietTime = 6,
    App = 7
}

/// <summary>Queries the Windows shell for whether the user is in a full-screen or busy state.</summary>
public interface IUserNotificationStateProvider
{
    UserNotificationState GetState();
}

/// <summary>Per-user UI notification preferences, kept in ui-state.json.</summary>
public sealed record NotificationPreferences
{
    [JsonPropertyName("hold_during_fullscreen")]
    public bool HoldDuringFullscreen { get; init; } = true;
}
