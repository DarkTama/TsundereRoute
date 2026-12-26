using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Widget;

/// <summary>What the Win32 side saw: the foreground window and the monitors involved.</summary>
public readonly record struct WidgetFullscreenInput(
    bool HasForeground,
    bool IsIgnoredWindow,
    long ForegroundMonitorId,
    PixelRect ForegroundRect,
    PixelRect ForegroundMonitorBounds,
    bool IsMaximizedWithCaption,
    long WidgetMonitorId);

/// <summary>
/// Decides when the widget steps aside for a fullscreen app on its own monitor, and the 5 second
/// peek when the link fails over or goes down. No Win32 and no clock: the caller passes both in.
/// </summary>
public sealed class WidgetFullscreenGate
{
    public const long AttentionMs = 5000;

    private bool _hasBaseline;
    private bool _wasFailover;
    private bool _wasAllDown;
    private long _attentionUntilMs;

    /// <summary>True when the foreground window covers the whole monitor the widget is on.</summary>
    public static bool IsFullscreenOnWidgetMonitor(WidgetFullscreenInput input)
    {
        if (!input.HasForeground || input.IsIgnoredWindow || input.IsMaximizedWithCaption)
        {
            return false;
        }

        if (input.ForegroundMonitorId != input.WidgetMonitorId)
        {
            return false;
        }

        PixelRect monitor = input.ForegroundMonitorBounds;
        PixelRect window = input.ForegroundRect;
        if (monitor.Width <= 0 || monitor.Height <= 0 || window.Width <= 0 || window.Height <= 0)
        {
            return false;
        }

        return window.Left <= monitor.Left &&
               window.Top <= monitor.Top &&
               window.Right >= monitor.Right &&
               window.Bottom >= monitor.Bottom;
    }

    /// <summary>
    /// Feed the current link state. A new failover or a new "all links down" opens the 5 second
    /// peek; the first call only records the starting state. Ordinary timeouts never get here.
    /// </summary>
    public void UpdateAttention(bool failoverActive, bool allLinksDown, long nowMs)
    {
        if (_hasBaseline)
        {
            bool newFailover = failoverActive && !_wasFailover;
            bool newOutage = allLinksDown && !_wasAllDown;
            if (newFailover || newOutage)
            {
                _attentionUntilMs = nowMs + AttentionMs;
            }
        }

        _hasBaseline = true;
        _wasFailover = failoverActive;
        _wasAllDown = allLinksDown;
    }

    /// <summary>Milliseconds of the peek left, or null when it is not running.</summary>
    public long? AttentionRemainingMs(long nowMs) =>
        nowMs < _attentionUntilMs ? _attentionUntilMs - nowMs : null;

    public bool ShouldHide(bool enabled, WidgetFullscreenInput input, long nowMs)
    {
        if (!enabled || !IsFullscreenOnWidgetMonitor(input))
        {
            return false;
        }

        return AttentionRemainingMs(nowMs) is null;
    }

    public static bool IsAllLinksDown(SummarySnapshot? summary)
    {
        if (summary is null)
        {
            return false;
        }

        string active = summary.ActiveLink?.Trim().ToLowerInvariant() ?? ActiveLinkKind.None;
        if (active == ActiveLinkKind.None)
        {
            return true;
        }

        bool secondaryDown = IsDown(summary.SecondaryState);
        return summary.WifiOnly
            ? secondaryDown
            : IsDown(summary.PrimaryState) && secondaryDown;
    }

    private static bool IsDown(string? state)
    {
        string normalized = state?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized is ProbeStateKind.Down or ProbeStateKind.Disconnected;
    }
}

/// <summary>Windows that are never treated as a fullscreen app: the desktop, the shell and the lock screen.</summary>
public static class WidgetFullscreenWindowFilter
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd"
    };

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LockApp.exe",
        "LogonUI.exe"
    };

    public static bool IsIgnored(string? className, string? processFileName, bool isOwnProcess)
    {
        if (isOwnProcess)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(className) && IgnoredClasses.Contains(className))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(processFileName))
        {
            string name = processFileName.Replace('/', '\\');
            int slash = name.LastIndexOf('\\');
            if (slash >= 0)
            {
                name = name[(slash + 1)..];
            }

            if (IgnoredProcesses.Contains(name))
            {
                return true;
            }
        }

        return false;
    }
}
