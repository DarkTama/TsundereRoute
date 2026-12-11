using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Dashboard;

public static class DashboardFormatting
{
    public static string BuildFailoverReason(ILocalizer localizer, SummarySnapshot? summary)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        if (summary is null ||
            summary.WifiOnly ||
            !string.Equals(summary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string secondaryName = string.IsNullOrWhiteSpace(summary.SecondaryName)
            ? localizer["Dashboard.SecondaryLink"]
            : summary.SecondaryName;
        string primaryName = string.IsNullOrWhiteSpace(summary.PrimaryName)
            ? localizer["Dashboard.PrimaryLink"]
            : summary.PrimaryName;

        if (string.Equals(summary.Mode, LinkMode.ForceSecondary, StringComparison.OrdinalIgnoreCase))
        {
            return localizer.Format("Dashboard.Hero.WhyFailover.Forced", secondaryName);
        }

        string primaryState = summary.PrimaryState?.ToUpperInvariant() ?? ProbeStateKind.Unknown;
        if (primaryState is ProbeStateKind.Down or ProbeStateKind.Disconnected)
        {
            return localizer.Format("Dashboard.Hero.WhyFailover.StoppedResponding", secondaryName, primaryName);
        }

        if (primaryState == ProbeStateKind.Degraded)
        {
            return localizer.Format("Dashboard.Hero.WhyFailover.Degraded", secondaryName, primaryName);
        }

        return localizer.Format("Dashboard.Hero.WhyFailover.Generic", secondaryName);
    }

    public static bool ShouldShowPrimaryAction(string? mode, Recommendation? recommendation)
    {
        if (recommendation is null || string.IsNullOrWhiteSpace(recommendation.Action))
        {
            return false;
        }

        if (string.Equals(mode, LinkMode.Auto, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(recommendation.Action, "switch_primary", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static string GetPrimaryActionLabel(ILocalizer localizer, Recommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(recommendation);

        return recommendation.Action.ToLowerInvariant() switch
        {
            "switch_secondary" => localizer["Dashboard.Action.SwitchNow"],
            "switch_primary" => localizer["Dashboard.Action.SwitchBack"],
            "roam_wifi" => localizer["Dashboard.Action.SwitchWifi"],
            _ => localizer["Dashboard.Action.Confirm"]
        };
    }

    public static bool ShouldShowVpnBadge(InterfaceStats? stats) =>
        stats is not null &&
        string.Equals(stats.ProbeMode, "vpn_fallback", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(stats.VpnDetected);

    public static InterfaceStats? GetActiveLinkStats(SummarySnapshot? summary, EngineStatus? status)
    {
        if (summary is null || status is null)
        {
            return null;
        }

        return summary.ActiveLink.ToLowerInvariant() switch
        {
            ActiveLinkKind.Primary => status.Primary,
            ActiveLinkKind.Secondary => status.Secondary,
            _ => null
        };
    }

    public static string GetVpnBadgeText(ILocalizer localizer, InterfaceStats? stats)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ShouldShowVpnBadge(stats)
            ? localizer.Format("Dashboard.VpnBadge", stats!.VpnDetected.Trim())
            : string.Empty;
    }

    public static string GetVpnTooltipText(ILocalizer localizer, InterfaceStats? stats)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ShouldShowVpnBadge(stats)
            ? localizer.Format("Dashboard.VpnTooltip", stats!.VpnDetected.Trim())
            : string.Empty;
    }

    public static string GetLinkLatencyLabel(ILocalizer localizer, InterfaceStats? stats)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ShouldShowVpnBadge(stats)
            ? localizer["Dashboard.Link.GatewayLatencyVpn"]
            : localizer["Dashboard.Link.LastLatency"];
    }

    public static string GetHeroLatencyLabel(ILocalizer localizer, InterfaceStats? activeStats)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ShouldShowVpnBadge(activeStats)
            ? localizer["Dashboard.Link.GatewayLatencyVpn"]
            : localizer["Dashboard.Latency"];
    }

    public static string FormatDowntime(long totalSeconds)
    {
        if (totalSeconds <= 0)
        {
            return "0 s";
        }

        if (totalSeconds < 60)
        {
            return $"{totalSeconds} s";
        }

        if (totalSeconds < 3600)
        {
            long m = totalSeconds / 60;
            long s = totalSeconds % 60;
            return s == 0 ? $"{m} m" : $"{m} m {s} s";
        }

        long h = totalSeconds / 3600;
        long rem = totalSeconds % 3600;
        long mins = rem / 60;
        long secs = rem % 60;
        if (mins == 0 && secs == 0)
        {
            return $"{h} h";
        }
        if (secs == 0)
        {
            return $"{h} h {mins} m";
        }
        if (mins == 0)
        {
            return $"{h} h {secs} s";
        }
        return $"{h} h {mins} m {secs} s";
    }
}
