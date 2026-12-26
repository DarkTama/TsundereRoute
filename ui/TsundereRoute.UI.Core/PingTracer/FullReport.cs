using System.Globalization;
using TsundereRoute.UI.Core.Localization;

namespace TsundereRoute.UI.Core.PingTracer;

public enum ReportLossSeverity
{
    /// <summary>No loss: shown in a neutral colour.</summary>
    None,
    /// <summary>Some loss, under <see cref="ReportLoss.CriticalPct"/>: amber.</summary>
    Warning,
    /// <summary>Loss at or above <see cref="ReportLoss.CriticalPct"/>: red.</summary>
    Critical
}

public static class ReportLoss
{
    public const double CriticalPct = 2.0;

    public static ReportLossSeverity Classify(double lossPct) =>
        lossPct <= 0 || double.IsNaN(lossPct) ? ReportLossSeverity.None
        : lossPct < CriticalPct ? ReportLossSeverity.Warning
        : ReportLossSeverity.Critical;
}

public sealed record FullReportHostRow(
    string Name,
    string AverageText,
    string LossText,
    bool HasLoss,
    ReportLossSeverity LossSeverity = ReportLossSeverity.None);

public sealed record FullReportEventRow(string Range, string Duration, string Hosts);

/// <summary>Sizes of the full report; the image is 1200 px wide and grows with its content.</summary>
public sealed record FullReportLayoutPlan(int WidthPx, int EstimatedHeightPx, int MaxEventRows, int MaxHostRows);

/// <summary>Every text of the full report image, already localized.</summary>
public sealed record FullReport(
    string Title,
    string Subtitle,
    string Brand,
    string PageName,
    ReportVerdictResult Verdict,
    string SummaryTitle,
    string GatewayLegend,
    string MedianLegend,
    string RangeLegend,
    string LimitNote,
    string HostsTitle,
    string HostsHint,
    IReadOnlyList<FullReportHostRow> Hosts,
    string? HostsMoreNote,
    string EventsTitle,
    IReadOnlyList<FullReportEventRow> Events,
    string? EventsNote,
    string Footer,
    string Exported,
    string FileName,
    FullReportLayoutPlan Layout);

public static class FullReportBuilder
{
    public const int WidthPx = 1200;
    public const int MaxHeightPx = 2400;
    public const int MaxHostRowsCap = 20;
    public const int MaxEventRowsCap = 12;

    // Section heights in px; the image is measured at render time, this keeps the budget honest.
    internal const int HeaderPx = 100;
    internal const int VerdictPx = 140;
    internal const int SummaryChartPx = 330;
    internal const int HostsChromePx = 70;
    internal const int HostRowPx = 38;
    internal const int HostTimeAxisPx = 26;
    internal const int EventsChromePx = 60;
    internal const int EventRowPx = 24;
    internal const int FooterPx = 60;

    public static FullReportLayoutPlan PlanLayout(int hostCount, int majorEventCount, int minorEventCount)
    {
        int hosts = Math.Clamp(hostCount, 0, MaxHostRowsCap);
        int fixedPx = HeaderPx + VerdictPx + SummaryChartPx + HostsChromePx + hosts * HostRowPx + HostTimeAxisPx
            + EventsChromePx + FooterPx;
        int note = minorEventCount > 0 || majorEventCount > MaxEventRowsCap ? EventRowPx : 0;
        int budgetRows = Math.Max(0, (MaxHeightPx - fixedPx - note) / EventRowPx);
        int eventRows = Math.Min(Math.Min(majorEventCount, MaxEventRowsCap), budgetRows);
        int shownNote = (minorEventCount > 0 || majorEventCount > eventRows) ? EventRowPx : 0;
        int height = fixedPx + eventRows * EventRowPx + shownNote;
        return new FullReportLayoutPlan(WidthPx, height, eventRows, hosts);
    }

    public static FullReport Build(
        LatencyReportInput input,
        ILocalizer loc,
        CultureInfo culture,
        TimeZoneInfo? timeZone = null,
        int? maxEventRowsOverride = null)
    {
        string Text(string key, params object[] args) => string.Format(culture, loc[key], args);
        string Clock(long ms) => PingTimeAxis.FormatClock(ms, culture, timeZone);

        PingRtoBreakdown breakdown = PingRtoAnalysis.Analyze(input.Targets, input.IntervalMs, input.EndMs);
        ReportVerdictResult verdict = ReportVerdict.Build(input.Targets, input.IntervalMs, input.EndMs, loc, culture);
        FullReportLayoutPlan plan = PlanLayout(input.Targets.Count, breakdown.SignificantEvents.Count, breakdown.MinorEventCount);
        if (maxEventRowsOverride is int cap)
        {
            plan = plan with { MaxEventRows = Math.Clamp(cap, 0, plan.MaxEventRows) };
        }


        int externalCount = input.Targets.Count(t => !t.IsGateway);
        int durationSeconds = (int)Math.Max(1, Math.Round((input.EndMs - input.StartMs) / 1000.0));
        string duration = durationSeconds >= 120
            ? Text("Report.Full.Minutes", Math.Round(durationSeconds / 60.0))
            : Text("Report.Value.Seconds", durationSeconds);
        string interval = Text("Report.Full.Interval", (input.IntervalMs / 1000.0).ToString("0.#", culture));
        string subtitle = string.Join(" · ", new[]
        {
            LatencyReportBuilder.LongDate(input.StartMs, culture, timeZone),
            $"{Clock(input.StartMs)}–{Clock(input.EndMs)} ({duration})",
            $"{loc["Report.Chip.Connection"]}: {input.ConnectionName}",
            interval
        });

        FullReportHostRow[] hosts = input.Targets
            .Take(plan.MaxHostRows)
            .Select(t =>
            {
                ComputedPingStats stats = t.Samples.Count > 0
                    ? PingStatsCalculator.Compute(t.Samples)
                    : new ComputedPingStats(0, 0, 0, 0, -1, -1, -1, -1, 0);
                string avg = stats.AvgMs >= 0 ? stats.AvgMs.ToString("0.0", culture) + " ms" : "--";
                return new FullReportHostRow(
                    t.Name,
                    avg,
                    Text("Report.Full.Loss", stats.LossPct.ToString("0.0", culture)),
                    stats.LossPct > 0,
                    ReportLoss.Classify(stats.LossPct));
            })
            .ToArray();
        string? hostsMore = LatencyReportBuilder.FormatMoreHostsNote(input.Targets.Count - hosts.Length, loc, culture);

        IReadOnlyList<PingRtoEvent> shown = LatencyReportBuilder.SelectTopSevereEvents(breakdown.SignificantEvents, plan.MaxEventRows);
        FullReportEventRow[] events = shown
            .Select(e => new FullReportEventRow(
                $"{Clock(e.StartMs)}–{Clock(e.EndMs)}",
                Text("Report.Value.Duration", e.Seconds),
                LatencyReportBuilder.FormatHostsSingleLine(e.Hosts)))
            .ToArray();
        int hiddenMajor = breakdown.SignificantEvents.Count - events.Length;
        string? eventsNote = breakdown.SignificantEvents.Count == 0
            ? (breakdown.AllEvents.Count == 0 ? loc["PingTracer.Events.None"] : null)
            : null;
        string? tail = null;
        if (hiddenMajor > 0 && breakdown.MinorEventCount > 0)
        {
            tail = Text("Report.Full.MoreMajorAndMinor", hiddenMajor, breakdown.MinorEventCount);
        }
        else if (hiddenMajor > 0)
        {
            tail = Text("Report.Full.MoreMajor", hiddenMajor);
        }
        else if (breakdown.MinorEventCount > 0)
        {
            tail = Text("Report.Full.Minor", breakdown.MinorEventCount);
        }

        return new FullReport(
            Title: loc["Report.Title"],
            Subtitle: subtitle,
            Brand: "TsundereRoute",
            PageName: loc["PingTracer.Title"],
            Verdict: verdict,
            SummaryTitle: loc["Report.Full.SummaryTitle"],
            GatewayLegend: loc["Report.Full.GatewayLegend"],
            MedianLegend: Text("Report.Full.MedianLegend", externalCount),
            RangeLegend: loc["Report.Full.RangeLegend"],
            LimitNote: Text("Report.Full.LimitNote", input.HighPingMs),
            HostsTitle: loc["Report.Full.HostsTitle"],
            HostsHint: loc["Report.Full.HostsHint"],
            Hosts: hosts,
            HostsMoreNote: hostsMore,
            EventsTitle: loc["Report.Full.EventsTitle"],
            Events: events,
            EventsNote: eventsNote ?? tail,
            Footer: Text("Report.Footer", input.AppVersion),
            Exported: Text("Report.Exported", input.ExportedAt.ToString("d MMM yyyy HH:mm:ss", culture)),
            FileName: LatencyReportBuilder.FileName(input.ExportedAt),
            Layout: plan);
    }
}
