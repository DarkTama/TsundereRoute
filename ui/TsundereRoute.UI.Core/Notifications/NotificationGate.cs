using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Notifications;

/// <summary>
/// Decides whether incoming backend notifications should be shown immediately or held
/// while a full-screen game or presentation is active, then builds a concise summary
/// (and releases the latest still-relevant actionable prompt) once the user is free.
/// </summary>
public sealed class NotificationGate
{
    public const int DefaultMaxQueueSize = 50;
    public static readonly TimeSpan DefaultMaxActionableAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);

    private readonly IUserNotificationStateProvider _stateProvider;
    private readonly ILocalizer _localizer;
    private readonly Func<DateTimeOffset> _now;
    private readonly int _maxQueueSize;
    private readonly TimeSpan _maxActionableAge;
    private readonly object _sync = new();
    private readonly List<HeldNotification> _held = [];
    private bool _holdDuringFullscreen = true;

    public NotificationGate(
        IUserNotificationStateProvider stateProvider,
        ILocalizer localizer,
        Func<DateTimeOffset>? now = null,
        int maxQueueSize = DefaultMaxQueueSize,
        TimeSpan? maxActionableAge = null)
    {
        _stateProvider = stateProvider ?? throw new ArgumentNullException(nameof(stateProvider));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        if (maxQueueSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxQueueSize), "Queue cap must be at least 1.");
        }

        _maxQueueSize = maxQueueSize;
        _maxActionableAge = maxActionableAge ?? DefaultMaxActionableAge;
    }

    public bool HoldDuringFullscreen
    {
        get
        {
            lock (_sync)
            {
                return _holdDuringFullscreen;
            }
        }
        set
        {
            lock (_sync)
            {
                _holdDuringFullscreen = value;
            }
        }
    }

    public int HeldCount
    {
        get
        {
            lock (_sync)
            {
                return _held.Count;
            }
        }
    }

    public bool HasHeldNotifications => HeldCount > 0;

    public static bool IsBusyState(UserNotificationState state) =>
        state is UserNotificationState.Busy
            or UserNotificationState.RunningD3dFullScreen
            or UserNotificationState.PresentationMode;

    public static bool IsActionable(BackendNotification notification) =>
        !string.IsNullOrWhiteSpace(notification.Action);

    /// <summary>
    /// Handles a newly arrived notification. Returns the notifications that should be displayed now
    /// (empty when held).
    /// </summary>
    public IReadOnlyList<BackendNotification> Submit(
        BackendNotification notification,
        SummarySnapshot? currentSummary = null,
        bool tsundereQuotes = false)
    {
        ArgumentNullException.ThrowIfNull(notification);

        lock (_sync)
        {
            bool shouldHold = _holdDuringFullscreen && IsBusyState(_stateProvider.GetState());
            if (shouldHold)
            {
                EnqueueLocked(notification, _now());
                return [];
            }

            if (_held.Count == 0)
            {
                return [notification];
            }

            // The user just left full screen before the next poll tick: fold the new arrival
            // into the queued batch and release everything in order.
            EnqueueLocked(notification, _now());
            return ReleaseLocked(_now(), currentSummary, tsundereQuotes);
        }
    }

    /// <summary>
    /// Polls the shell state while notifications are queued. Does not call the shell when empty.
    /// Returns notifications ready to display when the user is no longer busy (or holding is turned off).
    /// </summary>
    public IReadOnlyList<BackendNotification> Poll(
        SummarySnapshot? currentSummary = null,
        bool tsundereQuotes = false)
    {
        lock (_sync)
        {
            if (_held.Count == 0)
            {
                return [];
            }

            if (_holdDuringFullscreen && IsBusyState(_stateProvider.GetState()))
            {
                return [];
            }

            return ReleaseLocked(_now(), currentSummary, tsundereQuotes);
        }
    }

    public BackendNotification BuildSummary(
        IReadOnlyList<BackendNotification> held,
        SummarySnapshot? currentSummary,
        bool tsundereQuotes)
    {
        ArgumentNullException.ThrowIfNull(held);

        int failovers = 0;
        int recoveries = 0;
        int others = 0;

        foreach (BackendNotification item in held)
        {
            if (string.Equals(item.Kind, NotificationKinds.Failover, StringComparison.OrdinalIgnoreCase))
            {
                failovers++;
            }
            else if (string.Equals(item.Kind, NotificationKinds.Recovered, StringComparison.OrdinalIgnoreCase))
            {
                recoveries++;
            }
            else
            {
                others++;
            }
        }

        List<string> parts = [];
        if (failovers > 0)
        {
            parts.Add(failovers == 1
                ? _localizer["Notify.Summary.FailoverOne"]
                : _localizer.Format("Notify.Summary.FailoverMany", failovers));
        }

        if (recoveries > 0)
        {
            parts.Add(recoveries == 1
                ? _localizer["Notify.Summary.RecoveredOne"]
                : _localizer.Format("Notify.Summary.RecoveredMany", recoveries));
        }

        if (others > 0)
        {
            parts.Add(others == 1
                ? _localizer["Notify.Summary.OtherOne"]
                : _localizer.Format("Notify.Summary.OtherMany", others));
        }

        string? latestState = FormatLatestState(held, currentSummary);
        if (!string.IsNullOrWhiteSpace(latestState))
        {
            parts.Add(latestState);
        }

        string title = tsundereQuotes
            ? _localizer["Notify.Summary.TsundereTitle"]
            : _localizer["Notify.Summary.Title"];
        string body = string.Join(", ", parts);
        string? quote = tsundereQuotes
            ? _localizer["Notify.Summary.TsundereQuote"]
            : null;

        return new BackendNotification
        {
            Kind = NotificationKinds.Summary,
            Title = title,
            Body = body,
            Quote = quote
        };
    }

    private void EnqueueLocked(BackendNotification notification, DateTimeOffset receivedAt)
    {
        _held.Add(new HeldNotification(notification, receivedAt));
        while (_held.Count > _maxQueueSize)
        {
            _held.RemoveAt(0);
        }
    }

    private IReadOnlyList<BackendNotification> ReleaseLocked(
        DateTimeOffset now,
        SummarySnapshot? currentSummary,
        bool tsundereQuotes)
    {
        List<BackendNotification> informational = [];
        HeldNotification? latestActionable = null;

        foreach (HeldNotification entry in _held)
        {
            if (IsActionable(entry.Notification))
            {
                latestActionable = entry;
            }
            else
            {
                informational.Add(entry.Notification);
            }
        }

        _held.Clear();

        List<BackendNotification> output = [];
        if (informational.Count == 1)
        {
            output.Add(informational[0]);
        }
        else if (informational.Count > 1)
        {
            output.Add(BuildSummary(informational, currentSummary, tsundereQuotes));
        }

        if (latestActionable is { } actionable)
        {
            TimeSpan age = now - actionable.ReceivedAt;
            if (age <= _maxActionableAge)
            {
                output.Add(actionable.Notification);
            }
        }

        return output;
    }

    private string? FormatLatestState(IReadOnlyList<BackendNotification> held, SummarySnapshot? currentSummary)
    {
        if (currentSummary is not null)
        {
            if (string.Equals(currentSummary.ActiveLink, ActiveLinkKind.Primary, StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrWhiteSpace(currentSummary.PrimaryName)
                    ? _localizer.Format("Notify.Summary.StateBackOn", currentSummary.PrimaryName)
                    : _localizer["Notify.Summary.StateBackPrimary"];
            }

            if (string.Equals(currentSummary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrWhiteSpace(currentSummary.SecondaryName)
                    ? _localizer.Format("Notify.Summary.StateNowOn", currentSummary.SecondaryName)
                    : _localizer["Notify.Summary.StateOnSecondary"];
            }

            if (string.Equals(currentSummary.ActiveLink, ActiveLinkKind.None, StringComparison.OrdinalIgnoreCase))
            {
                return _localizer["Notify.Summary.StateNone"];
            }
        }

        if (held.Count > 0)
        {
            string lastKind = held[^1].Kind;
            if (string.Equals(lastKind, NotificationKinds.Recovered, StringComparison.OrdinalIgnoreCase))
            {
                return _localizer["Notify.Summary.StateBackPrimary"];
            }

            if (string.Equals(lastKind, NotificationKinds.Failover, StringComparison.OrdinalIgnoreCase))
            {
                return _localizer["Notify.Summary.StateOnSecondary"];
            }
        }

        return null;
    }

    private readonly record struct HeldNotification(BackendNotification Notification, DateTimeOffset ReceivedAt);
}
