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
}
