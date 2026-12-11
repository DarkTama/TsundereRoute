using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Tray;

public enum TrayIconState
{
    Ok,
    Failover,
    Down,
    Idle
}

/// <summary>What the tray shows: icon dot, disabled status menu line and tooltip.</summary>
public sealed record TrayPresentation(TrayIconState State, string Status, string Tooltip)
{
    // NOTIFYICONDATA.szTip holds 128 characters including the terminator.
    public const int MaxTooltipLength = 127;

    public static TrayPresentation Build(SummarySnapshot? summary, bool connected, bool isAdmin, ILocalizer loc)
    {
        if (!connected)
        {
            string offline = loc["Connection.BackendNotRunning"];
            return new TrayPresentation(TrayIconState.Idle, offline, MakeTooltip(offline, loc));
        }

        (TrayIconState state, string status) = Describe(summary, loc);
        string detail = state switch
        {
            TrayIconState.Down or TrayIconState.Idle => status,
            _ => LinkDetail(summary!)
        };

        if (state is TrayIconState.Ok or TrayIconState.Failover)
        {
            status = WithLatency(status, summary!.LatencyMs);
        }

        if (!isAdmin)
        {
            status = loc["Tray.Status.ReadOnly"];
        }

        return new TrayPresentation(state, status, MakeTooltip(detail, loc));
    }

    private static (TrayIconState, string) Describe(SummarySnapshot? s, ILocalizer loc)
    {
        (TrayIconState, string) starting = (TrayIconState.Idle, loc["Tray.Status.Starting"]);
        (TrayIconState, string) none = (TrayIconState.Down, loc["Tray.Status.None"]);

        if (s is null || (IsUnknown(s.PrimaryState) && IsUnknown(s.SecondaryState)))
        {
            return starting;
        }

        if ((IsDown(s.PrimaryState) && IsDown(s.SecondaryState)) || s.ActiveLink == ActiveLinkKind.None)
        {
            return none;
        }

        if (s.ActiveLink == ActiveLinkKind.Secondary)
        {
            if (IsDown(s.SecondaryState))
            {
                return none;
            }

            if (!s.WifiOnly)
            {
                return (TrayIconState.Failover, loc.Format("Tray.Status.Secondary", s.SecondaryName));
            }

            // Wi-Fi is the normal link here, not a failover.
            return s.SecondaryState == ProbeStateKind.Degraded
                ? (TrayIconState.Failover, loc.Format("Tray.Status.Degraded", s.SecondaryName))
                : (TrayIconState.Ok, loc.Format("Tray.Status.Primary", s.SecondaryName));
        }

        return s.PrimaryState switch
        {
            ProbeStateKind.Healthy => (TrayIconState.Ok, loc.Format("Tray.Status.Primary", s.PrimaryName)),
            ProbeStateKind.Degraded => (TrayIconState.Failover, loc.Format("Tray.Status.Degraded", s.PrimaryName)),
            _ when IsDown(s.PrimaryState) => none,
            _ => starting
        };
    }

    private static string LinkDetail(SummarySnapshot s)
    {
        string name = s.ActiveLink == ActiveLinkKind.Secondary ? s.SecondaryName : s.PrimaryName;
        if (name.Length == 0)
        {
            name = s.ActiveLink;
        }

        string ssid = s.ActiveSsid.Trim();
        return WithLatency(ssid.Length > 0 ? $"{name} ({ssid})" : name, s.LatencyMs);
    }

    private static string WithLatency(string text, double latencyMs) =>
        latencyMs > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{text} · {latencyMs:0} ms")
            : text;

    private static string MakeTooltip(string detail, ILocalizer loc)
    {
        string tooltip = loc.Format("Tray.Tooltip", detail);
        return tooltip.Length <= MaxTooltipLength
            ? tooltip
            : string.Concat(tooltip.AsSpan(0, MaxTooltipLength - 1), "…");
    }

    private static bool IsUnknown(string state) => state.Length == 0 || state == ProbeStateKind.Unknown;

    private static bool IsDown(string state) => state is ProbeStateKind.Down or ProbeStateKind.Disconnected;
}
