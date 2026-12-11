using System.Globalization;
using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Widget;

public enum WidgetVisualTone
{
    Healthy,
    Warning,
    Down,
    Offline
}

public enum WidgetBadgeKind
{
    None,
    Failover,
    AwaitingChoice
}

public sealed record WidgetVisualMapping(
    WidgetVisualTone Tone,
    WidgetBadgeKind Badge,
    bool IsOffline,
    bool IsAmberAccent,
    string EffectiveProbeState,
    bool IsFailoverActive);

public sealed record WidgetVpnIndicator(bool IsVisible, string TooltipText);

public static class WidgetPresentation
{
    public const string MiddleDotSeparator = " \u00B7 ";
    public const string TimeoutDash = "\u2014";

    public static string FormatLinkLabel(
        SummarySnapshot? summary,
        ConnectionState connectionState,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        if (connectionState is ConnectionState.BackendNotRunning or ConnectionState.Unauthorized)
        {
            return localizer["Widget.Offline"];
        }

        if (summary is null)
        {
            return connectionState == ConnectionState.Connecting
                ? localizer["Widget.Connecting"]
                : localizer["Widget.Offline"];
        }

        string cableWord = localizer["Widget.LinkKind.Cable"];
        string wifiWord = localizer["Widget.LinkKind.Wifi"];
        string noneWord = localizer["Widget.LinkKind.None"];

        return FormatLinkLabel(
            summary.ActiveLink,
            summary.PrimaryName,
            summary.SecondaryName,
            summary.ActiveSsid,
            cableWord,
            wifiWord,
            noneWord);
    }

    public static string FormatLinkLabel(
        string? activeLink,
        string? primaryName,
        string? secondaryName,
        string? activeSsid,
        string cableWord,
        string wifiWord,
        string noneWord)
    {
        string normalized = activeLink?.Trim().ToLowerInvariant() ?? ActiveLinkKind.None;

        switch (normalized)
        {
            case ActiveLinkKind.Primary:
            {
                string trimmed = primaryName?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(trimmed) ||
                    string.Equals(trimmed, cableWord, StringComparison.OrdinalIgnoreCase))
                {
                    return cableWord;
                }

                return $"{cableWord}{MiddleDotSeparator}{trimmed}";
            }

            case ActiveLinkKind.Secondary:
            {
                string ssid = activeSsid?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(ssid))
                {
                    return $"{wifiWord}{MiddleDotSeparator}{ssid}";
                }

                string adapter = secondaryName?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(adapter) ||
                    string.Equals(adapter, wifiWord, StringComparison.OrdinalIgnoreCase))
                {
                    return wifiWord;
                }

                return $"{wifiWord}{MiddleDotSeparator}{adapter}";
            }

            default:
                return noneWord;
        }
    }

    public static WidgetVisualMapping MapVisualState(SummarySnapshot? summary, ConnectionState connectionState)
    {
        if (connectionState != ConnectionState.Connected || summary is null)
        {
            return new WidgetVisualMapping(
                Tone: WidgetVisualTone.Offline,
                Badge: WidgetBadgeKind.None,
                IsOffline: true,
                IsAmberAccent: false,
                EffectiveProbeState: ProbeStateKind.Unknown,
                IsFailoverActive: false);
        }

        string activeLink = summary.ActiveLink?.Trim().ToLowerInvariant() ?? ActiveLinkKind.None;
        bool isFailover = activeLink == ActiveLinkKind.Secondary && !summary.WifiOnly;
        bool isPending = summary.Pending;

        string activeState = activeLink switch
        {
            ActiveLinkKind.Primary => summary.PrimaryState?.Trim().ToUpperInvariant() ?? ProbeStateKind.Unknown,
            ActiveLinkKind.Secondary => summary.SecondaryState?.Trim().ToUpperInvariant() ?? ProbeStateKind.Unknown,
            _ => ProbeStateKind.Down
        };

        WidgetBadgeKind badge = isPending
            ? WidgetBadgeKind.AwaitingChoice
            : isFailover
                ? WidgetBadgeKind.Failover
                : WidgetBadgeKind.None;

        if (isPending)
        {
            return new WidgetVisualMapping(
                Tone: WidgetVisualTone.Warning,
                Badge: badge,
                IsOffline: false,
                IsAmberAccent: true,
                EffectiveProbeState: ProbeStateKind.Degraded,
                IsFailoverActive: isFailover);
        }

        if (activeLink == ActiveLinkKind.None ||
            activeState is ProbeStateKind.Down or ProbeStateKind.Disconnected)
        {
            return new WidgetVisualMapping(
                Tone: WidgetVisualTone.Down,
                Badge: badge,
                IsOffline: false,
                IsAmberAccent: isFailover,
                EffectiveProbeState: ProbeStateKind.Down,
                IsFailoverActive: isFailover);
        }

        if (isFailover || activeState == ProbeStateKind.Degraded)
        {
            return new WidgetVisualMapping(
                Tone: WidgetVisualTone.Warning,
                Badge: badge,
                IsOffline: false,
                IsAmberAccent: isFailover,
                EffectiveProbeState: ProbeStateKind.Degraded,
                IsFailoverActive: isFailover);
        }

        if (activeState == ProbeStateKind.Healthy)
        {
            return new WidgetVisualMapping(
                Tone: WidgetVisualTone.Healthy,
                Badge: badge,
                IsOffline: false,
                IsAmberAccent: false,
                EffectiveProbeState: ProbeStateKind.Healthy,
                IsFailoverActive: false);
        }

        return new WidgetVisualMapping(
            Tone: WidgetVisualTone.Offline,
            Badge: badge,
            IsOffline: false,
            IsAmberAccent: false,
            EffectiveProbeState: ProbeStateKind.Unknown,
            IsFailoverActive: false);
    }

    public static string? GetBadgeLabel(WidgetBadgeKind badge, ILocalizer localizer) =>
        badge switch
        {
            WidgetBadgeKind.Failover => localizer["Widget.Badge.Failover"],
            WidgetBadgeKind.AwaitingChoice => localizer["Widget.Badge.AwaitingChoice"],
            _ => null
        };

    public static WidgetVpnIndicator MapVpnIndicator(
        SummarySnapshot? summary,
        EngineStatus? status,
        ConnectionState connectionState,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        if (connectionState != ConnectionState.Connected || summary is null || status is null)
        {
            return new WidgetVpnIndicator(false, string.Empty);
        }

        InterfaceStats? activeStats = DashboardFormatting.GetActiveLinkStats(summary, status);
        if (!DashboardFormatting.ShouldShowVpnBadge(activeStats))
        {
            return new WidgetVpnIndicator(false, string.Empty);
        }

        return new WidgetVpnIndicator(true, localizer.Format("Widget.VpnTooltip", activeStats!.VpnDetected.Trim()));
    }

    public static string FormatLatencyNumber(double? latencyMs, CultureInfo? culture = null)
    {
        if (!latencyMs.HasValue || double.IsNaN(latencyMs.Value) || double.IsInfinity(latencyMs.Value) || latencyMs.Value < 0)
        {
            return "--";
        }

        CultureInfo fmt = culture ?? CultureInfo.CurrentCulture;
        double value = latencyMs.Value;
        return value >= 100.0
            ? Math.Round(value).ToString("0", fmt)
            : value.ToString("0.0", fmt);
    }

    public static string FormatLossPercent(double lossPct, CultureInfo? culture = null)
    {
        if (double.IsNaN(lossPct) || double.IsInfinity(lossPct) || lossPct < 0)
        {
            return "--";
        }

        CultureInfo fmt = culture ?? CultureInfo.CurrentCulture;
        return $"{lossPct.ToString("0.0", fmt)}%";
    }

    public static string FormatJitter(double jitterMs, string unit, CultureInfo? culture = null)
    {
        if (double.IsNaN(jitterMs) || double.IsInfinity(jitterMs) || jitterMs < 0)
        {
            return "--";
        }

        CultureInfo fmt = culture ?? CultureInfo.CurrentCulture;
        return $"{jitterMs.ToString("0.0", fmt)} {unit}";
    }

    public static (string Text, bool IsTimeout) FormatCompactTargetLatency(
        PingMonTargetStatus target,
        string unit,
        CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (target.Stats.LastMs >= 0)
        {
            string number = FormatLatencyNumber(target.Stats.LastMs, culture);
            return ($"{number} {unit}", false);
        }

        if (target.Samples > 0)
        {
            return (TimeoutDash, true);
        }

        return ("--", false);
    }

    public static string FormatAlertSuffix(int durationSeconds, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer.Format("Widget.Alert.NoReplySuffix", Math.Max(0, durationSeconds));
    }

    public static string FormatAlertFullText(string hostDisplay, int durationSeconds, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer.Format("Widget.Alert.NoReply", hostDisplay, Math.Max(0, durationSeconds));
    }

    public static string FormatAlertOverflow(int overflowCount, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer.Format("Widget.Alert.MoreCount", Math.Max(1, overflowCount));
    }
}
