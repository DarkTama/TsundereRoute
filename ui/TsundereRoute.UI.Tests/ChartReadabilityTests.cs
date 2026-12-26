using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public class ChartReadabilityTests : IDisposable
{
    private const long Base = 1_000_000_000_000L;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "tr-chart-" + Guid.NewGuid().ToString("N"));

    private static PingSamplePoint[] Series(int count, double ms, params (int From, int To)[] lost)
    {
        PingSamplePoint[] result = new PingSamplePoint[count];
        for (int i = 0; i < count; i++)
        {
            bool isLost = lost.Any(l => i >= l.From && i <= l.To);
            result[i] = new PingSamplePoint(Base + i * 1000L, isLost ? -1 : ms, isLost ? PingSampleStatus.Timeout : PingSampleStatus.Ok);
        }

        return result;
    }

    private static Localizer Loc(string lang)
    {
        Localizer loc = new(osCultureProvider: () => new CultureInfo("en-US"));
        loc.SetLanguage(lang);
        return loc;
    }

    // ---- axis

    [Fact]
    public void DataScale_FitsDataAndIgnoresTheLimit()
    {
        PingSamplePoint[] data = Series(60, 18);
        PingYScale scale = PingNiceAxis.ComputeDataScale(data);

        Assert.InRange(scale.YMax, 20, 40);
        Assert.False(scale.Contains(100));
        Assert.True(scale.Contains(scale.YMax));
    }

    [Fact]
    public void DataScale_HasAFloorAndClipsSingleOutliers()
    {
        Assert.InRange(PingNiceAxis.ComputeDataScale(Series(10, 1)).YMax, 20, 30);
        Assert.InRange(PingNiceAxis.ComputeDataScale([]).YMax, 20, 30);

        List<PingSamplePoint> spike = Series(59, 20).ToList();
        spike.Add(new PingSamplePoint(Base + 60_000, 900, PingSampleStatus.Ok));
        PingYScale scale = PingNiceAxis.ComputeDataScale(spike);
        Assert.InRange(scale.YMax, 20, 40);
        Assert.True(scale.HasOutliers);
    }

    [Fact]
    public void DataScale_HighLatencyKeepsTheLimitVisible()
    {
        PingYScale scale = PingNiceAxis.ComputeDataScale(Series(60, 140));
        Assert.True(scale.YMax >= 140);
        Assert.True(scale.Contains(100));
    }

    // ---- strip

    [Fact]
    public void Strip_ClassifiesMajorAndMinorAndMergesByPixelGap()
    {
        PingRtoEvent[] events =
        {
            new(Base + 10_000, Base + 11_000, ["a"]),                         // minor
            new(Base + 11_500, Base + 12_000, ["b"]),                         // minor, merges (close)
            new(Base + 100_000, Base + 102_000, ["a", "b"]),                  // major (2 hosts)
            new(Base + 200_000, Base + 204_000, ["a"]),                       // major (>= 3 s)
            new(Base + 250_000, Base + 251_000, ["gateway"], IncludesGateway: true) // major (gateway)
        };

        IReadOnlyList<PingRtoStripItem> items = PingRtoStrip.Build(events, Base, Base + 300_000, 600);

        Assert.Equal(4, items.Count);
        Assert.False(items[0].IsMajor);
        Assert.Equal(new[] { "a", "b" }, items[0].Hosts);
        Assert.True(items[1].IsMajor);
        Assert.True(items[2].IsMajor);
        Assert.True(items[3].IsMajor);
        Assert.True(items[3].IncludesGateway);
        Assert.All(items, i => Assert.True(i.WidthPx >= PingRtoStrip.MinMarkWidthPx));
    }

    [Fact]
    public void Strip_EmptyAndZeroWidthGiveNothing()
    {
        Assert.Empty(PingRtoStrip.Build([], Base, Base + 1000, 500));
        Assert.Empty(PingRtoStrip.Build([new PingRtoEvent(Base, Base + 1000, ["a"])], Base, Base + 1000, 0));
    }

    // ---- summary

    [Fact]
    public void Summary_BuildsMedianBandGatewayExcludedAndLabelsOneSpike()
    {
        PingSummaryInput gateway = new("gateway", "gateway", Series(30, 1), true);
        PingSamplePoint[] a = Series(30, 16);
        PingSamplePoint[] b = Series(30, 18);
        PingSamplePoint[] c = Series(30, 20);
        c[12] = new PingSamplePoint(Base + 12_000, 60, PingSampleStatus.Ok);
        PingSummarySeries summary = PingSummary.Build(
            [gateway, new("a", "a", a, false), new("b", "b", b, false), new("c", "c", c, false)],
            Base, Base + 30_000, 1000);

        IReadOnlyList<PingSummaryPoint> line = Assert.Single(summary.Segments);
        Assert.Equal(30, line.Count);
        Assert.All(line, p => Assert.InRange(p.Median, 16, 20));
        Assert.Equal(60, line[12].Max);
        PingSpike spike = Assert.Single(summary.Spikes);
        Assert.Equal("c", spike.Host);
        Assert.Equal(60, spike.LatencyMs);
    }

    [Fact]
    public void Summary_BreaksTheLineWhereNoExternalHostAnswers()
    {
        PingSummaryInput a = new("a", "a", Series(20, 10, (5, 9)), false);
        PingSummaryInput b = new("b", "b", Series(20, 12, (5, 9)), false);
        PingSummarySeries summary = PingSummary.Build([a, b], Base, Base + 20_000, 1000);
        Assert.Equal(2, summary.Segments.Count);
        Assert.Empty(summary.Spikes);
    }

    [Fact]
    public void Summary_DoesNotLabelSpikesThatHitSeveralHosts()
    {
        PingSamplePoint[] Spiky() { PingSamplePoint[] s = Series(20, 10); s[8] = new PingSamplePoint(Base + 8000, 80, PingSampleStatus.Ok); return s; }
        PingSummarySeries summary = PingSummary.Build(
            [new("a", "a", Spiky(), false), new("b", "b", Spiky(), false), new("c", "c", Series(20, 10), false)],
            Base, Base + 20_000, 1000);
        Assert.Empty(summary.Spikes);
    }

    // ---- hover

    [Fact]
    public void Hover_ListsRtoFirstThenSlowestToFastest()
    {
        PingSummaryInput[] targets =
        {
            new("a", "a", Series(10, 10), false),
            new("b", "b", Series(10, 30), false),
            new("c", "c", Series(10, 20, (4, 6)), false),
            new("old", "old", [new PingSamplePoint(Base - 600_000, 5, PingSampleStatus.Ok)], false)
        };

        IReadOnlyList<PingHoverRow> rows = PingHoverReadout.Build(targets, Base + 5000, 1500);

        Assert.Equal(new[] { "c", "b", "a" }, rows.Select(r => r.Host));
        Assert.Null(rows[0].LatencyMs);
        Assert.Equal(30, rows[1].LatencyMs);
    }

    // ---- timeline

    [Fact]
    public void Timeline_FlagsBlocksByTheirEvent()
    {
        PingTargetSamples[] targets =
        {
            new("a", Series(60, 10, (5, 6), (30, 30))),
            new("b", Series(60, 10, (5, 6)))
        };

        IReadOnlyList<IReadOnlyList<PingHostRtoBlock>> blocks = PingRtoTimeline.BuildBlocks(targets, 1000, Base + 60_000);

        Assert.Equal(2, blocks[0].Count);
        Assert.True(blocks[0][0].IsMajor);
        Assert.False(blocks[0][1].IsMajor);
        Assert.True(Assert.Single(blocks[1]).IsMajor);
    }

    // ---- verdict

    private static ReportVerdictResult Verdict(PingTargetSamples[] targets, string lang = "en") =>
        ReportVerdict.Build(targets, 1000, Base + 120_000, Loc(lang), CultureInfo.InvariantCulture);

    private static PingTargetSamples Gw(params (int, int)[] lost) => new("gateway", Series(120, 1, lost), true);

    [Fact]
    public void Verdict_AllGood()
    {
        ReportVerdictResult v = Verdict([Gw(), new("a", Series(120, 15)), new("b", Series(120, 15))]);
        Assert.Equal(ReportVerdictKind.AllGood, v.Kind);
        Assert.False(v.IsProblem);
        Assert.Contains("0% loss", v.Findings);
        Assert.Contains("No RTO", v.Findings);
    }

    [Fact]
    public void Verdict_LocalNetworkWhenGatewayFails()
    {
        ReportVerdictResult v = Verdict([Gw((40, 49)), new("a", Series(120, 15, (40, 49))), new("b", Series(120, 15, (40, 49)))]);
        Assert.Equal(ReportVerdictKind.LocalNetwork, v.Kind);
        Assert.Contains("failing", v.Findings);
        Assert.Contains("local network", v.Conclusion);
    }

    [Fact]
    public void Verdict_UpstreamWhenGatewayFineAndSeveralHostsFailTogether()
    {
        ReportVerdictResult v = Verdict([Gw(), new("a", Series(120, 15, (60, 64))), new("b", Series(120, 15, (60, 64))), new("c", Series(120, 15))]);
        Assert.Equal(ReportVerdictKind.UpstreamIsp, v.Kind);
        Assert.Contains("stable", v.Findings);
        Assert.Contains("1", v.Findings);
        Assert.Contains("Worst: ", v.Findings);
        Assert.Contains("(5 s, 2 of 4 hosts)", v.Findings);
        Assert.Contains("ISP", v.Conclusion);
    }

    [Fact]
    public void Verdict_SingleDestinationWhenOnlyOneHostFails()
    {
        ReportVerdictResult v = Verdict([Gw(), new("a", Series(120, 15, (60, 70))), new("b", Series(120, 15)), new("c", Series(120, 15))]);
        Assert.Equal(ReportVerdictKind.SingleDestination, v.Kind);
        Assert.Contains("(a)", v.Conclusion);
    }

    [Fact]
    public void Verdict_WithoutGatewayStillSeparatesCases()
    {
        ReportVerdictResult together = Verdict([new("a", Series(120, 15, (60, 62))), new("b", Series(120, 15, (60, 62)))]);
        Assert.Equal(ReportVerdictKind.SeveralDestinationsNoGateway, together.Kind);
        Assert.Contains("not monitored", together.Findings);

        ReportVerdictResult single = Verdict([new("a", Series(120, 15, (60, 62))), new("b", Series(120, 15))]);
        Assert.Equal(ReportVerdictKind.SingleDestination, single.Kind);
    }

    [Fact]
    public void Verdict_IsLocalizedInIndonesianAndEveryKeyExists()
    {
        ReportVerdictResult v = Verdict([Gw(), new("a", Series(120, 15, (60, 64))), new("b", Series(120, 15, (60, 64)))], "id");
        Assert.Equal("Kesimpulan:", v.Label);
        Assert.Contains("ISP", v.Conclusion);
        Assert.Contains("Gateway", v.Findings);

        foreach (string key in StringCatalog.English.Keys.Where(k => k.StartsWith("Report.Verdict.", StringComparison.Ordinal)))
        {
            Assert.True(StringCatalog.Indonesian.ContainsKey(key), key);
        }
    }

    // ---- full report

    private static LatencyReportInput ReportInput(int hosts, int majorEvents, int minorEvents)
    {
        List<PingTargetSamples> targets = [new("gateway", Series(600, 1), true)];
        for (int h = 0; h < hosts; h++)
        {
            List<(int, int)> lost = [];
            for (int e = 0; e < majorEvents; e++)
            {
                lost.Add((10 + e * 20, 11 + e * 20));
            }

            for (int e = 0; e < minorEvents; e++)
            {
                if (h == 0)
                {
                    lost.Add((500 + e * 3, 500 + e * 3));
                }
            }

            targets.Add(new($"host{h}", Series(600, 15, lost.ToArray())));
        }

        return new LatencyReportInput(targets, Base, Base + 600_000, 1000, 100, "Ethernet", "1.0.0", DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void FullReport_PlansTheHeightWithinTheBudgetAndGrowsWithHosts()
    {
        FullReportLayoutPlan eight = FullReportBuilder.PlanLayout(8, 9, 37);
        FullReportLayoutPlan two = FullReportBuilder.PlanLayout(2, 9, 37);

        Assert.Equal(FullReportBuilder.WidthPx, eight.WidthPx);
        Assert.InRange(eight.EstimatedHeightPx, 1100, 1700);
        Assert.True(eight.EstimatedHeightPx > two.EstimatedHeightPx);
        Assert.Equal(9, eight.MaxEventRows);

        FullReportLayoutPlan crowded = FullReportBuilder.PlanLayout(40, 500, 500);
        Assert.True(crowded.EstimatedHeightPx <= FullReportBuilder.MaxHeightPx);
        Assert.Equal(FullReportBuilder.MaxHostRowsCap, crowded.MaxHostRows);
        Assert.True(crowded.MaxEventRows <= FullReportBuilder.MaxEventRowsCap);
    }

    [Fact]
    public void FullReport_BuildsRowsNotesAndTimeZoneAwareRanges()
    {
        FullReport report = FullReportBuilder.Build(
            ReportInput(hosts: 3, majorEvents: 14, minorEvents: 5),
            Loc("en"),
            CultureInfo.GetCultureInfo("en-US"),
            TimeZoneInfo.Utc);

        Assert.Equal(4, report.Hosts.Count);
        Assert.Equal(FullReportBuilder.MaxEventRowsCap, report.Events.Count);
        Assert.Contains("+2 more major and 5 minor", report.EventsNote);
        Assert.Contains("CSV", report.EventsNote);
        Assert.Contains("(10 min)", report.Subtitle);
        Assert.Equal(ReportVerdictKind.UpstreamIsp, report.Verdict.Kind);
        Assert.StartsWith("TsundereRoute-latency-", report.FileName);
    }

    [Fact]
    public void FullReport_QuietRunHasNoEventRows()
    {
        FullReport report = FullReportBuilder.Build(
            ReportInput(2, 0, 0), Loc("id"), CultureInfo.GetCultureInfo("id-ID"), TimeZoneInfo.Utc);

        Assert.Empty(report.Events);
        Assert.Equal(ReportVerdictKind.AllGood, report.Verdict.Kind);
        Assert.Equal("Tidak ada kejadian RTO.", report.Verdict.Findings.Split(". ").Last().Trim());
    }

    // ---- settings

    [Fact]
    public void ViewSettings_ParseDefaultsAndRoundTripThroughTheStore()
    {
        Assert.Equal(PingChartViewMode.AllLines, PingChartViewSettings.ParseView(null));
        Assert.Equal(PingChartViewMode.AllLines, PingChartViewSettings.ParseView("junk"));
        Assert.Equal(PingChartViewMode.Summary, PingChartViewSettings.ParseView("summary"));
        Assert.Equal(PingReportContent.Full, PingChartViewSettings.ParseContent(""));
        Assert.Equal(PingReportContent.SameAsScreen, PingChartViewSettings.ParseContent("screen"));

        Directory.CreateDirectory(_tempDir);
        WindowStateStore store = new(Path.Combine(_tempDir, "state.json"));
        PingTracerUiState fresh = store.LoadPingTracerState();
        Assert.Equal("all", fresh.ChartView);
        Assert.Equal("full", fresh.ReportContent);

        store.SavePingTracerState(new PingTracerUiState
        {
            ChartView = PingChartViewSettings.ToValue(PingChartViewMode.Summary),
            ReportContent = PingChartViewSettings.ToValue(PingReportContent.SameAsScreen)
        });
        PingTracerUiState saved = new WindowStateStore(Path.Combine(_tempDir, "state.json")).LoadPingTracerState();
        Assert.Equal(PingChartViewMode.Summary, PingChartViewSettings.ParseView(saved.ChartView));
        Assert.Equal(PingReportContent.SameAsScreen, PingChartViewSettings.ParseContent(saved.ReportContent));
        Assert.True(saved.ShowWifiSignal);
    }

    [Fact]
    public void FocusRequests_KeepThePendingTargetUntilTaken()
    {
        PingTracerFocusRequests requests = new();
        string? seen = null;
        requests.Requested += (_, id) => seen = id;
        requests.Request("1.1.1.1");
        Assert.Equal("1.1.1.1", seen);
        Assert.Equal("1.1.1.1", requests.TakePending());
        Assert.Null(requests.TakePending());
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch (Exception) { }
    }
}
