using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;

namespace TsundereRoute.UI.Core.Tray;

/// <summary>
/// Decides when the tray shows a backend notification: nothing for another user's
/// session, held while a full-screen game runs (via <see cref="NotificationGate"/>),
/// released when the user is free.
/// </summary>
public sealed class TrayNotificationCoordinator
{
    private readonly NotificationGate _gate;
    private readonly Func<bool> _isSessionInUse;
    private readonly Func<SummarySnapshot?> _summary;
    private readonly Func<bool> _quotesEnabled;
    private readonly Action<BackendNotification> _show;

    public TrayNotificationCoordinator(
        NotificationGate gate,
        Func<bool> isSessionInUse,
        Func<SummarySnapshot?> summary,
        Func<bool> quotesEnabled,
        Action<BackendNotification> show)
    {
        _gate = gate;
        _isSessionInUse = isSessionInUse;
        _summary = summary;
        _quotesEnabled = quotesEnabled;
        _show = show;
    }

    /// <summary>True while held notifications wait for the user to leave full screen.</summary>
    public bool NeedsPolling => _gate.HasHeldNotifications;

    public bool HoldDuringFullscreen
    {
        get => _gate.HoldDuringFullscreen;
        set => _gate.HoldDuringFullscreen = value;
    }

    public void OnNotification(BackendNotification notification)
    {
        if (!_isSessionInUse())
        {
            return;
        }

        Display(_gate.Submit(notification, _summary(), _quotesEnabled()));
    }

    /// <summary>Call on a timer while <see cref="NeedsPolling"/>, and after the hold setting changed.</summary>
    public void Poll()
    {
        if (!_gate.HasHeldNotifications || !_isSessionInUse())
        {
            return;
        }

        Display(_gate.Poll(_summary(), _quotesEnabled()));
    }

    private void Display(IReadOnlyList<BackendNotification> toShow)
    {
        foreach (BackendNotification item in toShow)
        {
            _show(item);
        }
    }
}

/// <summary>Text of a notification shown as a tray balloon (no buttons).</summary>
public static class BalloonText
{
    // NOTIFYICONDATA: szInfoTitle 64 and szInfo 256 characters including the terminator.
    public const int MaxTitleLength = 63;
    public const int MaxBodyLength = 255;

    public static (string Title, string Body) For(BackendNotification notification)
    {
        string body = string.IsNullOrWhiteSpace(notification.Quote)
            ? notification.Body
            : $"{notification.Body}\n{notification.Quote}";
        return (Truncate(notification.Title, MaxTitleLength), Truncate(body, MaxBodyLength));
    }

    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 1), "…");
}
