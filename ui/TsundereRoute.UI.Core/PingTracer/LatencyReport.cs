using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.PingTracer;

public sealed record LatencyReportInput(
    IReadOnlyList<PingTargetSamples> Targets,
    long StartMs,
    long EndMs,
    long IntervalMs,
    double HighPingMs,
    string ConnectionName,
    string AppVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<PingVpnChange>? VpnChanges = null,
    bool HasWifiLane = false);

public sealed record ReportChip(string Label, string Value, bool IsCritical);

public sealed record ReportEventRow(string Range, string Duration, string Hosts);

public sealed record ReportVpnEventRow(string Time, string Description, PingVpnMarkerKind Kind);

public sealed record ReportHostRtoRow(string Host, string Events, string Duration, string Loss, bool HasRto);

public sealed record ReportDetailPlan(
    int CanvasSizePx,
    int PlotHeightPx,
    int WifiLaneHeightPx,
    int LegendRows,
    int MaxHostRows,
    int MaxVpnRows,
    int MaxSignificantRows,
    int AvailableDetailRows);

/// <summary>Every text of the exported image, already localized.</summary>
public sealed record LatencyReport(
    string Title,
    string Subtitle,
    string Brand,
    string PageName,
    IReadOnlyList<ReportChip> Chips,
    string AboveLimitLegend,
    string RtoLegend,
    string EventsTitle,
    IReadOnlyList<ReportEventRow> Events,
    string? EventsNote,
    string Footer,
    string Exported,
    string FileName,
    string? WifiSignalLegend = null,
    string? VpnEventsTitle = null,
    IReadOnlyList<ReportVpnEventRow>? VpnEvents = null,
    string? VpnEventsMoreNote = null,
    string? HostSummaryTitle = null,
    string? HostSummaryHostHeader = null,
    string? HostSummaryEventsHeader = null,
    string? HostSummaryTotalRtoHeader = null,
    string? HostSummaryLossHeader = null,
    IReadOnlyList<ReportHostRtoRow>? HostSummaryRows = null,
    string? HostSummaryMoreNote = null,
    string? MinorEventsNote = null,
    ReportDetailPlan? LayoutPlan = null,
    string? StripLabel = null,
    string? MedianLegend = null,
    string? RangeLegend = null);

public static class LatencyReportBuilder
{
    public const int CanvasSizePx = 1200;
    public const int ChartHeightPx = 260;
    public const int WifiLaneHeightPx = 48;
    public const int RtoStripHeightPx = 22;
    public const int MaxHostSummaryCap = 5;
    public const int MaxVpnEventsCap = 3;
    public const int MinSignificantEventsCap = 3;
    public const int MaxEventRows = 200;

    private const int RowHeightPx = 22;

    public static string ConnectionName(SummarySnapshot? summary, ILocalizer loc)
    {
        if (summary is null)
        {
            return "—";
        }

        string name = summary.ActiveLink switch
        {
            ActiveLinkKind.Primary => summary.PrimaryName,
            ActiveLinkKind.Secondary => summary.SecondaryName,
            _ => loc["PingTracer.Connection.None"]
        };
        return string.IsNullOrWhiteSpace(name) ? "—" : name;
    }

    public static string FileName(DateTimeOffset exportedAt) =>
        "TsundereRoute-latency-" + exportedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    public static string LongDate(long unixMs, CultureInfo culture, TimeZoneInfo? timeZone = null) =>
        PingTimeAxis.ToLocal(unixMs, timeZone).ToString("D", culture);

    public static int EstimateLegendRows(int targetCount, bool hasWifiLane)
    {
        // Targets + above-limit + RTO (+ Wi-Fi legend when shown) + summary median/range; ~4-5 items fit per 1120px row.
        int itemCount = Math.Max(0, targetCount) + 2 + (hasWifiLane ? 1 : 0);
        if (itemCount <= 5)
        {
            return 1;
        }
        if (itemCount <= 10)
        {
            return 2;
        }
        return (int)Math.Ceiling(itemCount / 5.0);
    }

    /// <summary>
    /// Allocates square (1200x1200) vertical row caps across Per-host summary (max 5),
    /// VPN events (max 3), and Significant RTO events (min 3 before shrinking host rows).
    /// </summary>
    public static ReportDetailPlan PlanDetailLayout(
        int targetCount,
        bool hasWifiLane,
        int vpnEventCount,
        int significantEventCount,
        int minorEventCount,
        int? legendRowsOverride = null)
    {
        int legendRows = Math.Max(1, legendRowsOverride ?? EstimateLegendRows(targetCount, hasWifiLane));
        int wifiPx = hasWifiLane ? WifiLaneHeightPx : 0;
        int wifiTotalPx = hasWifiLane ? WifiLaneHeightPx + 8 : 0;

        // Fixed heights: margins (22+14), header (64), dividers (2), chips (52),
        // legend (24*rows), chart (290 + RTO strip 30 + wifiTotal + xAxis 26), footer (20), stack gaps (84).
        int fixedPx = 36 + 64 + 2 + 52 + legendRows * 24 + ChartHeightPx + RtoStripHeightPx + 8 + wifiTotalPx + 26 + 20 + 84;

        // Section chrome inside the detail blocks (titles, dividers, spacing, overflow lines).
        int hostChromePx = targetCount > 0 ? 65 : 0;
        int vpnChromePx = vpnEventCount > 0 ? 39 : 0;
        bool hasEmptyOrSummaryNote = significantEventCount == 0 || minorEventCount > 0 || significantEventCount > MinSignificantEventsCap;
        int rtoChromePx = 34 + (hasEmptyOrSummaryNote ? 24 : 0);

        int remainingDetailPx = Math.Max(0, CanvasSizePx - fixedPx - hostChromePx - vpnChromePx - rtoChromePx);
        int totalRows = Math.Max(0, remainingDetailPx / RowHeightPx);

        int vpnRows = vpnEventCount <= 0 ? 0 : Math.Min(MaxVpnEventsCap, vpnEventCount);
        int vpnOverflowLine = vpnEventCount > MaxVpnEventsCap ? 1 : 0;

        int hostRows = Math.Min(MaxHostSummaryCap, Math.Max(0, targetCount));
        int hostOverflowLine = targetCount > hostRows ? 1 : 0;

        int usedByVpn = vpnRows + vpnOverflowLine;
        int availableAfterVpn = Math.Max(0, totalRows - usedByVpn);

        // Reserve at least MinSignificantEventsCap rows for significant RTOs if needed, shrinking host rows first.
        int minDesiredSig = significantEventCount <= 0 ? 0 : Math.Min(significantEventCount, MinSignificantEventsCap);
        while (hostRows > 0 && hostRows + hostOverflowLine + minDesiredSig > availableAfterVpn)
        {
            hostRows--;
            hostOverflowLine = targetCount > hostRows ? 1 : 0;
        }

        while (vpnRows > 0 && hostRows + hostOverflowLine + vpnRows + vpnOverflowLine + minDesiredSig > totalRows)
        {
            vpnRows--;
            vpnOverflowLine = vpnEventCount > vpnRows ? 1 : 0;
        }

        int sigCap = Math.Max(0, totalRows - (hostRows + hostOverflowLine) - (vpnRows + vpnOverflowLine));
        return new ReportDetailPlan(
            CanvasSizePx: CanvasSizePx,
            PlotHeightPx: ChartHeightPx,
            WifiLaneHeightPx: wifiPx,
            LegendRows: legendRows,
            MaxHostRows: hostRows,
            MaxVpnRows: vpnRows,
            MaxSignificantRows: sigCap,
            AvailableDetailRows: totalRows);
    }

    /// <summary>
    /// Selects the most severe events (gateway first, then hosts * duration, then duration),
    /// returning the selected events ordered chronologically.
    /// </summary>
    public static IReadOnlyList<PingRtoEvent> SelectTopSevereEvents(
        IReadOnlyList<PingRtoEvent> events,
        int maxCount)
    {
        if (maxCount <= 0 || events.Count == 0)
        {
            return [];
        }

        if (events.Count <= maxCount)
        {
            return events;
        }

        return events
            .Select((ev, idx) => (Event: ev, Index: idx))
            .OrderByDescending(x => x.Event.IncludesGateway ? 1 : 0)
            .ThenByDescending(x => (long)x.Event.Hosts.Count * x.Event.Seconds)
            .ThenByDescending(x => x.Event.Seconds)
            .ThenBy(x => x.Event.StartMs)
            .ThenBy(x => x.Index)
            .Take(maxCount)
            .OrderBy(x => x.Event.StartMs)
            .ThenBy(x => x.Index)
            .Select(x => x.Event)
            .ToArray();
    }

    public static string FormatHostsSingleLine(IReadOnlyList<string> hosts, int maxChars = 72)
    {
        if (hosts.Count == 0)
        {
            return string.Empty;
        }

        if (hosts.Count == 1)
        {
            return hosts[0];
        }

        string joined = string.Join(", ", hosts);
        if (joined.Length <= maxChars)
        {
            return joined;
        }

        List<string> kept = [];
        int usedLen = 0;
        for (int i = 0; i < hosts.Count; i++)
        {
            int remainingIfStoppedHere = hosts.Count - kept.Count;
            string part = hosts[i];
            int sepLen = kept.Count > 0 ? 2 : 0;

            if (i == hosts.Count - 1)
            {
                if (usedLen + sepLen + part.Length <= maxChars)
                {
                    kept.Add(part);
                }
                break;
            }

            int suffixLen = $"\u2026 (+{hosts.Count - (i + 1)})".Length;
            if (kept.Count > 0 && usedLen + sepLen + part.Length + suffixLen > maxChars)
            {
                break;
            }

            kept.Add(part);
            usedLen += sepLen + part.Length;

            int suffixCheck = $"\u2026 (+{remainingIfStoppedHere - 1})".Length;
            if (usedLen + suffixCheck >= maxChars)
            {
                break;
            }
        }

        int hidden = hosts.Count - kept.Count;
        if (hidden <= 0)
        {
            return string.Join(", ", kept);
        }

        string prefix = string.Join(", ", kept);
        string suffix = $"\u2026 (+{hidden})";
        if (prefix.Length + suffix.Length > maxChars && kept.Count == 1)
        {
            int budget = Math.Max(4, maxChars - suffix.Length);
            if (prefix.Length > budget)
            {
                prefix = prefix[..budget].TrimEnd();
            }
        }

        return prefix + suffix;
    }

    public static string? FormatMinorEventsNote(int minorCount, ILocalizer loc, CultureInfo culture) =>
        minorCount switch
        {
            <= 0 => null,
            1 => loc["PingTracer.Events.MinorOne"],
            _ => string.Format(culture, loc["PingTracer.Events.MinorMany"], minorCount)
        };

    public static string? FormatOverflowSummaryNote(
        int hiddenSignificantCount,
        int minorCount,
        ILocalizer loc,
        CultureInfo culture)
    {
        if (hiddenSignificantCount <= 0 && minorCount <= 0)
        {
            return null;
        }

        if (hiddenSignificantCount > 0 && minorCount > 0)
        {
            return string.Format(culture, loc["PingTracer.Events.MoreSigAndMinor"], hiddenSignificantCount, minorCount);
        }

        if (hiddenSignificantCount > 0)
        {
            return hiddenSignificantCount == 1
                ? loc["PingTracer.Events.MoreSignificantOne"]
                : string.Format(culture, loc["PingTracer.Events.MoreSignificantMany"], hiddenSignificantCount);
        }

        return FormatMinorEventsNote(minorCount, loc, culture);
    }

    public static string? FormatMoreHostsNote(int hiddenHosts, ILocalizer loc, CultureInfo culture) =>
        hiddenHosts switch
        {
            <= 0 => null,
            1 => loc["Report.HostSummary.MoreOne"],
            _ => string.Format(culture, loc["Report.HostSummary.MoreMany"], hiddenHosts)
        };

    public static string? FormatMoreVpnNote(int hiddenVpn, ILocalizer loc, CultureInfo culture) =>
        hiddenVpn switch
        {
            <= 0 => null,
            1 => loc["Report.VpnEvents.MoreOne"],
            _ => string.Format(culture, loc["Report.VpnEvents.MoreMany"], hiddenVpn)
        };

    public static LatencyReport Build(
        LatencyReportInput input,
        ILocalizer loc,
        CultureInfo culture,
        TimeZoneInfo? timeZone = null,
        int? maxSignificantRowsOverride = null,
        int? maxHostRowsOverride = null,
        int? maxVpnRowsOverride = null)
    {
        string Text(string key, params object[] args) => string.Format(culture, loc[key], args);
        string Clock(long ms) => PingTimeAxis.FormatClock(ms, culture, timeZone);

        PingRtoBreakdown breakdown = PingRtoAnalysis.Analyze(input.Targets, input.IntervalMs, input.EndMs);
        int totalSeconds = breakdown.AllEvents.Sum(e => e.Seconds);
        double loss = PingRtoAnalysis.AverageLossPct(input.Targets);

        IReadOnlyList<PingVpnMarker> vpnMarkers = input.VpnChanges is { Count: > 0 } changes
            ? PingVpnMarkers.ComputeMarkers(changes, input.IntervalMs, input.StartMs, input.EndMs)
            : [];

        ReportDetailPlan plan = PlanDetailLayout(
            breakdown.HostSummaries.Count,
            input.HasWifiLane,
            vpnMarkers.Count,
            breakdown.SignificantEvents.Count,
            breakdown.MinorEventCount);

        int hostCap = maxHostRowsOverride ?? plan.MaxHostRows;
        int vpnCap = maxVpnRowsOverride ?? plan.MaxVpnRows;
        int sigCap = maxSignificantRowsOverride ?? plan.MaxSignificantRows;

        ReportChip[] chips =
        {
            new(loc["Report.Chip.Connection"], input.ConnectionName, false),
            new(loc["Report.Chip.AverageLoss"], loss.ToString("0.0", culture) + "%", false),
            new(loc["Report.Chip.Events"], Text("Report.Value.Events", breakdown.AllEvents.Count), breakdown.AllEvents.Count > 0),
            new(loc["Report.Chip.TotalRto"], Text("Report.Value.Seconds", totalSeconds), breakdown.AllEvents.Count > 0),
            new(loc["Report.Chip.Targets"], Text(input.Targets.Count == 1 ? "Report.Value.OneHost" : "Report.Value.Hosts", input.Targets.Count), false)
        };

        IReadOnlyList<PingRtoEvent> selectedSig = SelectTopSevereEvents(breakdown.SignificantEvents, sigCap);
        ReportEventRow[] rows = selectedSig
            .Select(e => new ReportEventRow(
                $"{Clock(e.StartMs)}–{Clock(e.EndMs)}",
                Text("Report.Value.Duration", e.Seconds),
                FormatHostsSingleLine(e.Hosts)))
            .ToArray();

        int hiddenSig = Math.Max(0, breakdown.SignificantEvents.Count - rows.Length);
        string? note = breakdown.SignificantEvents.Count == 0
            ? (breakdown.AllEvents.Count == 0 ? loc["PingTracer.Events.None"] : loc["PingTracer.Events.NoneSignificant"])
            : null;
        string? summaryNote = FormatOverflowSummaryNote(hiddenSig, breakdown.MinorEventCount, loc, culture);

        ReportHostRtoRow[] hostSummaryRows = breakdown.HostSummaries
            .Take(hostCap)
            .Select(h => new ReportHostRtoRow(
                h.Host,
                Text("Report.Value.Events", h.EventCount),
                Text("Report.Value.Duration", h.TotalSeconds),
                h.LossPct.ToString("0.0", culture) + "%",
                h.EventCount > 0))
            .ToArray();
        string? hostMoreNote = FormatMoreHostsNote(breakdown.HostSummaries.Count - hostSummaryRows.Length, loc, culture);

        ReportVpnEventRow[] vpnRows = vpnMarkers
            .Take(vpnCap)
            .Select(m => new ReportVpnEventRow(
                Clock(m.TimestampMs),
                PingVpnMarkers.FormatEventDescription(m, loc),
                m.Kind))
            .ToArray();
        string? vpnMoreNote = FormatMoreVpnNote(vpnMarkers.Count - vpnRows.Length, loc, culture);

        return new LatencyReport(
            Title: loc["Report.Title"],
            Subtitle: $"{LongDate(input.StartMs, culture, timeZone)} · {Clock(input.StartMs)}–{Clock(input.EndMs)}",
            Brand: "TsundereRoute",
            PageName: loc["PingTracer.Title"],
            Chips: chips,
            AboveLimitLegend: Text("Report.Legend.Above", input.HighPingMs),
            RtoLegend: loc["PingTracer.Chart.Rto"],
            EventsTitle: loc["PingTracer.Events.SignificantTitle"],
            Events: rows,
            EventsNote: note,
            Footer: Text("Report.Footer", input.AppVersion),
            Exported: Text("Report.Exported", input.ExportedAt.ToString("d MMM yyyy HH:mm:ss", culture)),
            FileName: FileName(input.ExportedAt),
            WifiSignalLegend: loc["PingTracer.Chart.WifiSignal"],
            VpnEventsTitle: loc["PingTracer.VpnEvents.Title"],
            VpnEvents: vpnRows,
            VpnEventsMoreNote: vpnMoreNote,
            HostSummaryTitle: loc["Report.HostSummary.Title"],
            HostSummaryHostHeader: loc["Report.HostSummary.Host"],
            HostSummaryEventsHeader: loc["Report.HostSummary.Events"],
            HostSummaryTotalRtoHeader: loc["Report.HostSummary.TotalRto"],
            HostSummaryLossHeader: loc["Report.HostSummary.Loss"],
            HostSummaryRows: hostSummaryRows,
            HostSummaryMoreNote: hostMoreNote,
            MinorEventsNote: summaryNote,
            LayoutPlan: plan,
            StripLabel: loc["PingTracer.Chart.StripLabel"],
            MedianLegend: Text("Report.Full.MedianLegend", input.Targets.Count(t => !t.IsGateway)),
            RangeLegend: loc["Report.Full.RangeLegend"]);
    }
}
