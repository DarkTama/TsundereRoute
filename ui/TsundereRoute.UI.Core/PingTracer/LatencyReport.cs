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
    IReadOnlyList<PingVpnChange>? VpnChanges = null);

public sealed record ReportChip(string Label, string Value, bool IsCritical);

public sealed record ReportEventRow(string Range, string Duration, string Hosts);

public sealed record ReportVpnEventRow(string Time, string Description, PingVpnMarkerKind Kind);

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
    IReadOnlyList<ReportVpnEventRow>? VpnEvents = null);

public static class LatencyReportBuilder
{
    /// <summary>Keeps the image within what Windows can render on a very flaky link.</summary>
    public const int MaxEventRows = 200;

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

    public static LatencyReport Build(
        LatencyReportInput input,
        ILocalizer loc,
        CultureInfo culture,
        TimeZoneInfo? timeZone = null)
    {
        string Text(string key, params object[] args) => string.Format(culture, loc[key], args);
        string Clock(long ms) => PingTimeAxis.FormatClock(ms, culture, timeZone);

        IReadOnlyList<PingRtoEvent> events =
            PingRtoAnalysis.FindEvents(input.Targets, input.IntervalMs, input.EndMs);
        int totalSeconds = events.Sum(e => e.Seconds);
        double loss = PingRtoAnalysis.AverageLossPct(input.Targets);

        ReportChip[] chips =
        {
            new(loc["Report.Chip.Connection"], input.ConnectionName, false),
            new(loc["Report.Chip.AverageLoss"], loss.ToString("0.0", culture) + "%", false),
            new(loc["Report.Chip.Events"], Text("Report.Value.Events", events.Count), events.Count > 0),
            new(loc["Report.Chip.TotalRto"], Text("Report.Value.Seconds", totalSeconds), events.Count > 0),
            new(loc["Report.Chip.Targets"], Text(input.Targets.Count == 1 ? "Report.Value.OneHost" : "Report.Value.Hosts", input.Targets.Count), false)
        };

        int skipped = Math.Max(0, events.Count - MaxEventRows);
        ReportEventRow[] rows = events
            .Skip(skipped)
            .Select(e => new ReportEventRow(
                $"{Clock(e.StartMs)}–{Clock(e.EndMs)}",
                Text("Report.Value.Duration", e.Seconds),
                string.Join(", ", e.Hosts)))
            .ToArray();

        string? note = events.Count == 0
            ? loc["PingTracer.Events.None"]
            : skipped > 0 ? Text("PingTracer.Events.Earlier", skipped) : null;

        ReportVpnEventRow[] vpnRows = input.VpnChanges is { Count: > 0 } changes
            ? PingVpnMarkers
                .ComputeMarkers(changes, input.IntervalMs, input.StartMs, input.EndMs)
                .TakeLast(MaxEventRows)
                .Select(m => new ReportVpnEventRow(
                    Clock(m.TimestampMs),
                    PingVpnMarkers.FormatEventDescription(m, loc),
                    m.Kind))
                .ToArray()
            : [];

        return new LatencyReport(
            Title: loc["Report.Title"],
            Subtitle: $"{LongDate(input.StartMs, culture, timeZone)} · {Clock(input.StartMs)}–{Clock(input.EndMs)}",
            Brand: "TsundereRoute",
            PageName: loc["PingTracer.Title"],
            Chips: chips,
            AboveLimitLegend: Text("Report.Legend.Above", input.HighPingMs),
            RtoLegend: loc["PingTracer.Chart.Rto"],
            EventsTitle: loc["PingTracer.Events.Title"],
            Events: rows,
            EventsNote: note,
            Footer: Text("Report.Footer", input.AppVersion),
            Exported: Text("Report.Exported", input.ExportedAt.ToString("d MMM yyyy HH:mm:ss", culture)),
            FileName: FileName(input.ExportedAt),
            WifiSignalLegend: loc["PingTracer.Chart.WifiSignal"],
            VpnEventsTitle: loc["PingTracer.VpnEvents.Title"],
            VpnEvents: vpnRows);
    }
}
