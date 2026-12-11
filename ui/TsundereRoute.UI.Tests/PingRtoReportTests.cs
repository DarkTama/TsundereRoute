using System.Globalization;
using System.Text.RegularExpressions;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using Xunit;

namespace TsundereRoute.UI.Tests;

public class PingRtoReportTests
{
    private const long Base = 1_000_000_000_000L;

    // One sample per second; a negative value is a timeout.
    private static PingSamplePoint[] Samples(params double[] latencies) =>
        latencies
            .Select((ms, i) => new PingSamplePoint(
                Base + i * 1000,
                ms,
                ms < 0 ? PingSampleStatus.Timeout : PingSampleStatus.Ok))
            .ToArray();

    [Fact]
    public void Spans_RunFromFirstLossToNextReply()
    {
        PingTimeoutSpan span = Assert.Single(
            PingRtoAnalysis.FindSpans(Samples(10, -1, -1, -1, 10), 1000, Base + 4000));

        Assert.Equal((1, 3), (span.FirstIndex, span.LastIndex));
        Assert.Equal(Base + 1000, span.StartMs);
        Assert.Equal(Base + 4000, span.EndMs);
        Assert.Equal(3, span.Seconds);
    }

    [Fact]
    public void Spans_OngoingLossEndsAtWindowEnd_AndPauseSplitsThem()
    {
        PingTimeoutSpan ongoing = Assert.Single(PingRtoAnalysis.FindSpans(Samples(10, -1), 1000, Base + 1500));
        Assert.Equal(Base + 1500, ongoing.EndMs);

        PingSamplePoint[] paused =
        {
            new(Base, -1, PingSampleStatus.Timeout),
            new(Base + 60_000, -1, PingSampleStatus.Timeout)
        };
        Assert.Equal(2, PingRtoAnalysis.FindSpans(paused, 1000, Base + 70_000).Count);
    }

    [Fact]
    public void Events_MergeOverlappingTargetsAndKeepSeparateSpansApart()
    {
        PingTargetSamples[] targets =
        {
            new("a", Samples(10, -1, -1, 10, 10, 10, -1, 10)),
            new("b", Samples(10, 10, -1, -1, 10, 10, 10, 10))
        };

        IReadOnlyList<PingRtoEvent> events = PingRtoAnalysis.FindEvents(targets, 1000, Base + 8000);

        Assert.Equal(2, events.Count);
        Assert.Equal(new[] { "a", "b" }, events[0].Hosts);
        Assert.Equal(3, events[0].Seconds);
        Assert.Equal(new[] { "a" }, events[1].Hosts);
        Assert.Equal(1, events[1].Seconds);
    }

    [Fact]
    public void Events_NoLossMeansNoEvents()
    {
        PingTargetSamples[] targets = { new("a", Samples(10, 11)), new("b", Samples()) };
        Assert.Empty(PingRtoAnalysis.FindEvents(targets, 1000, Base + 2000));
    }

    [Fact]
    public void AverageLoss_IsMeanOfTargetsWithSamples()
    {
        PingTargetSamples[] targets =
        {
            new("a", Samples(-1, 10)),
            new("b", Samples(10, 10, 10, 10)),
            new("empty", Samples())
        };

        Assert.Equal(25.0, PingRtoAnalysis.AverageLossPct(targets), 3);
        Assert.Equal(0.0, PingRtoAnalysis.AverageLossPct(Array.Empty<PingTargetSamples>()));
    }

    [Fact]
    public void HighLatency_RangesIncludeSuccessfulNeighboursOnly()
    {
        // Exactly at the limit is not high; a timeout is not a neighbour.
        IReadOnlyList<PingSampleRange> ranges =
            PingHighLatency.FindRanges(Samples(100, 150, 160, 20, -1, 200, -1), 100);

        Assert.Equal(new[] { new PingSampleRange(0, 3), new PingSampleRange(5, 5) }, ranges);
        Assert.Empty(PingHighLatency.FindRanges(Samples(10, 100), 100));
    }

    [Theory]
    [InlineData("en-US", "14:30:05")]
    [InlineData("id-ID", "14.30.05")]
    public void ClockLabels_Use24HoursWithCultureSeparator(string cultureName, string expected)
    {
        long ms = new DateTimeOffset(2026, 12, 9, 14, 30, 5, TimeSpan.Zero).ToUnixTimeMilliseconds();
        CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);

        Assert.Equal(expected.Replace(".", culture.DateTimeFormat.TimeSeparator), PingTimeAxis.FormatClock(ms, culture, TimeZoneInfo.Utc));
    }

    [Fact]
    public void AxisLabels_FewerOnNarrowPlots_AndCultureFollowsAppLanguage()
    {
        Assert.Equal(3, PingTimeAxis.LabelFractions(400).Count);
        Assert.Equal(6, PingTimeAxis.LabelFractions(900).Count);

        CultureInfo user = CultureInfo.GetCultureInfo("en-GB");
        Assert.Same(user, PingTimeAxis.CultureFor("en", user));
        Assert.Equal("id-ID", PingTimeAxis.CultureFor("id", user).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Palette_ColorsAreFarApartAndAwayFromMarkers(bool isDark)
    {
        IReadOnlyList<RgbColor> palette = PingChartPalette.GetPalette(isDark);
        for (int i = 0; i < palette.Count; i++)
        {
            for (int j = i + 1; j < palette.Count; j++)
            {
                double distance = DeltaE2000(palette[i], palette[j]);
                Assert.True(distance >= 25, $"Colors {i} and {j} are too alike ({distance:0.0})");
            }

            Assert.True(DeltaE2000(palette[i], PingChartPalette.Critical(isDark)) >= 20, $"Color {i} looks like RTO red");
            Assert.True(DeltaE2000(palette[i], HighPingColor(isDark)) >= 20, $"Color {i} looks like high ping orange");
        }
    }

    [Fact]
    public void Report_BuildsLocalizedLayout()
    {
        Localizer loc = new();
        loc.SetLanguage("id");
        CultureInfo culture = CultureInfo.GetCultureInfo("id-ID");
        long start = new DateTimeOffset(2026, 12, 9, 14, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        PingSamplePoint[] samples =
        {
            new(start, 10, PingSampleStatus.Ok),
            new(start + 1000, -1, PingSampleStatus.Timeout),
            new(start + 2000, 10, PingSampleStatus.Ok),
            new(start + 3000, 10, PingSampleStatus.Ok)
        };

        LatencyReport report = LatencyReportBuilder.Build(
            new LatencyReportInput(
                new[] { new PingTargetSamples("1.1.1.1", samples, IsGateway: true) },
                start,
                start + 300_000,
                1000,
                100,
                "Ethernet",
                "1.2.3",
                new DateTimeOffset(2026, 12, 9, 14, 35, 12, TimeSpan.Zero)),
            loc,
            culture,
            TimeZoneInfo.Utc);

        Assert.Equal("Laporan latency", report.Title);
        Assert.StartsWith("Rabu, ", report.Subtitle);
        Assert.Equal(
            new[] { "Ethernet", "25,0%", "1×", "1 detik", "1 host" },
            report.Chips.Select(c => c.Value));
        Assert.Equal(new[] { false, false, true, true, false }, report.Chips.Select(c => c.IsCritical));
        ReportEventRow row = Assert.Single(report.Events);
        Assert.Equal("1.1.1.1", row.Hosts);
        Assert.Equal("1 dtk", row.Duration);
        Assert.Null(report.EventsNote);
        Assert.Null(report.MinorEventsNote);
        Assert.Contains("TsundereRoute 1.2.3 · github.com/DarkTama/TsundereRoute", report.Footer);
        Assert.Equal("TsundereRoute-latency-20261209-143512", report.FileName);
    }

    [Fact]
    public void Report_CapsEventRowsAndNotesAnEmptyList()
    {
        Localizer loc = new();
        loc.SetLanguage("en");
        // 3 consecutive timeouts (3s each -> significant) every 4 samples: 250 significant events.
        PingSamplePoint[] flaky = Samples(Enumerable.Range(0, 1000).Select(i => i % 4 == 3 ? 10.0 : -1.0).ToArray());

        LatencyReport Build(PingSamplePoint[] samples) => LatencyReportBuilder.Build(
            new LatencyReportInput(
                new[] { new PingTargetSamples("a", samples) },
                Base, Base + 1_200_000, 1000, 100, "Ethernet", "1.0.0", DateTimeOffset.UnixEpoch),
            loc,
            CultureInfo.GetCultureInfo("en-US"),
            TimeZoneInfo.Utc);

        LatencyReport many = Build(flaky);
        Assert.NotNull(many.LayoutPlan);
        Assert.Equal(many.LayoutPlan!.MaxSignificantRows, many.Events.Count);
        Assert.Contains("more significant", many.MinorEventsNote, StringComparison.Ordinal);

        LatencyReport none = Build(Samples(10, 10));
        Assert.Empty(none.Events);
        Assert.Equal("No RTO in this time range.", none.EventsNote);
    }

    [Fact]
    public void Report_ConnectionNameFollowsActiveLink()
    {
        Localizer loc = new();
        loc.SetLanguage("en");
        SummarySnapshot summary = new() { PrimaryName = "Ethernet", SecondaryName = "Wi-Fi" };

        Assert.Equal("Ethernet", LatencyReportBuilder.ConnectionName(summary with { ActiveLink = ActiveLinkKind.Primary }, loc));
        Assert.Equal("Wi-Fi", LatencyReportBuilder.ConnectionName(summary with { ActiveLink = ActiveLinkKind.Secondary }, loc));
        Assert.Equal("None", LatencyReportBuilder.ConnectionName(summary, loc));
        Assert.Equal("—", LatencyReportBuilder.ConnectionName(null, loc));
    }

    [Fact]
    public void ReportLayoutPlanner_RespectsSquareBudgetAndShrinksHostsIfNeeded()
    {
        // 0 events, 5 hosts, 0 VPN
        ReportDetailPlan emptyPlan = LatencyReportBuilder.PlanDetailLayout(
            targetCount: 5, hasWifiLane: false, vpnEventCount: 0, significantEventCount: 0, minorEventCount: 0);
        Assert.Equal(LatencyReportBuilder.CanvasSizePx, emptyPlan.CanvasSizePx);
        Assert.Equal(5, emptyPlan.MaxHostRows);
        Assert.Equal(0, emptyPlan.MaxVpnRows);

        // 5 hosts, 5 significant, 0 VPN -> all 5 fit cleanly
        ReportDetailPlan modestPlan = LatencyReportBuilder.PlanDetailLayout(
            targetCount: 5, hasWifiLane: true, vpnEventCount: 0, significantEventCount: 5, minorEventCount: 0);
        Assert.Equal(5, modestPlan.MaxHostRows);
        Assert.True(modestPlan.MaxSignificantRows >= 5);

        // 9 hosts + 10 VPN + 40 significant + Wi-Fi -> capped to 5 hosts, 3 VPN, and >=3 significant rows
        ReportDetailPlan crowdedPlan = LatencyReportBuilder.PlanDetailLayout(
            targetCount: 9, hasWifiLane: true, vpnEventCount: 10, significantEventCount: 40, minorEventCount: 8);
        Assert.InRange(crowdedPlan.MaxHostRows, 1, LatencyReportBuilder.MaxHostSummaryCap);
        Assert.Equal(LatencyReportBuilder.MaxVpnEventsCap, crowdedPlan.MaxVpnRows);
        Assert.True(crowdedPlan.MaxSignificantRows >= LatencyReportBuilder.MinSignificantEventsCap);

        // Extreme legend wrapping shrinks per-host rows first to keep >= 3 significant rows
        ReportDetailPlan tightPlan = LatencyReportBuilder.PlanDetailLayout(
            targetCount: 9, hasWifiLane: true, vpnEventCount: 10, significantEventCount: 40, minorEventCount: 8, legendRowsOverride: 7);
        Assert.True(tightPlan.MaxHostRows < LatencyReportBuilder.MaxHostSummaryCap);
        Assert.True(tightPlan.MaxSignificantRows >= LatencyReportBuilder.MinSignificantEventsCap);
    }

    [Fact]
    public void ReportBuilder_CapsSectionsAndOrdersSevereEventsChronologically()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        // Build 9 targets where 40 significant events occur cleanly, plus minor 1s glitches.
        // Event 0: minor 1s on google.com; Event 10: 5s on 3 hosts; Event 25: 1s gateway.
        List<PingTargetSamples> targets = [];
        for (int t = 0; t < 9; t++)
        {
            double[] rtts = new double[220];
            Array.Fill(rtts, 15.0);
            for (int e = 0; e < 40; e++)
            {
                int idx = 10 + e * 5;
                if (t == 0 && e == 12)
                {
                    rtts[idx] = -1; // gateway outage -> highest severity
                }
                else if (t >= 1 && t <= 3 && e == 5)
                {
                    rtts[idx] = -1; rtts[idx + 1] = -1; rtts[idx + 2] = -1; // multi-host 3s -> score 9
                }
                else if (t == 1)
                {
                    rtts[idx] = -1; rtts[idx + 1] = -1; rtts[idx + 2] = -1; // single host 3s -> score 3
                }
            }
            if (t == 4)
            {
                rtts[2] = -1; // 1s minor event
            }
            targets.Add(new PingTargetSamples(
                t == 0 ? "gateway [192.168.1.1]" : $"host-example-{t}.internal.domain",
                Samples(rtts),
                IsGateway: t == 0));
        }

        PingVpnChange[] vpnChanges = Enumerable.Range(0, 11)
            .Select(i => new PingVpnChange(Base + i * 5_000L, i % 2 == 0 ? $"VPN-{i}" : string.Empty))
            .ToArray();

        LatencyReport reportEn = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, Base, Base + 220_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow, vpnChanges, HasWifiLane: true),
            en, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);

        Assert.Equal(5, reportEn.HostSummaryRows!.Count);
        Assert.Equal("+4 more hosts", reportEn.HostSummaryMoreNote);
        Assert.Equal(3, reportEn.VpnEvents!.Count);
        Assert.Equal("+7 more VPN changes", reportEn.VpnEventsMoreNote);
        Assert.Equal(reportEn.LayoutPlan!.MaxSignificantRows, reportEn.Events.Count);
        Assert.Contains("more significant", reportEn.MinorEventsNote, StringComparison.Ordinal);
        Assert.Contains("minor", reportEn.MinorEventsNote, StringComparison.Ordinal);

        // Verify severity picked both the gateway event and the 3-host 3s event, sorted chronologically (range strings ascending).
        Assert.Contains(reportEn.Events, r => r.Hosts.Contains("gateway", StringComparison.Ordinal));
        for (int i = 1; i < reportEn.Events.Count; i++)
        {
            Assert.True(string.CompareOrdinal(reportEn.Events[i - 1].Range, reportEn.Events[i].Range) <= 0);
        }

        LatencyReport reportId = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, Base, Base + 220_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow, vpnChanges, HasWifiLane: true),
            id, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.Equal("+4 host lainnya", reportId.HostSummaryMoreNote);
        Assert.Equal("+7 perubahan VPN lainnya", reportId.VpnEventsMoreNote);
        Assert.Contains("kejadian minor", reportId.MinorEventsNote, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatHostsSingleLine_TruncatesWithEllipsisAndHiddenCount()
    {
        string[] hosts =
        [
            "gateway [192.168.1.1]",
            "cloudflare-dns.com",
            "dns.google",
            "dns.quad9.net",
            "resolver1.opendns.com"
        ];

        string formatted = LatencyReportBuilder.FormatHostsSingleLine(hosts, maxChars: 55);
        Assert.True(formatted.Length <= 55, $"Expected <= 55 chars, got {formatted.Length}: {formatted}");
        Assert.Contains("\u2026 (+", formatted, StringComparison.Ordinal);

        Assert.Equal("1.1.1.1, 8.8.8.8", LatencyReportBuilder.FormatHostsSingleLine(["1.1.1.1", "8.8.8.8"], maxChars: 55));
    }

    // The orange lives in App.xaml (shared with the widget), so read it from there.
    private static RgbColor HighPingColor(bool isDark)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TsundereRoute.UI", "App.xaml")))
        {
            dir = dir.Parent;
        }

        MatchCollection matches = Regex.Matches(
            File.ReadAllText(Path.Combine(dir!.FullName, "TsundereRoute.UI", "App.xaml")),
            "x:Key=\"StatusHighPingBrush\" Color=\"#([0-9A-Fa-f]{6})\"");
        // Light theme dictionary first, then the dark ("Default") one.
        Assert.Equal(2, matches.Count);
        int rgb = Convert.ToInt32(matches[isDark ? 1 : 0].Groups[1].Value, 16);
        return new RgbColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static double DeltaE2000(RgbColor x, RgbColor y)
    {
        (double L1, double a1, double b1) = Lab(x);
        (double L2, double a2, double b2) = Lab(y);
        const double Rad = Math.PI / 180;

        double cm = (Math.Sqrt(a1 * a1 + b1 * b1) + Math.Sqrt(a2 * a2 + b2 * b2)) / 2;
        double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cm, 7) / (Math.Pow(cm, 7) + Math.Pow(25, 7))));
        double ap1 = (1 + g) * a1;
        double ap2 = (1 + g) * a2;
        double c1 = Math.Sqrt(ap1 * ap1 + b1 * b1);
        double c2 = Math.Sqrt(ap2 * ap2 + b2 * b2);

        static double Hue(double a, double b)
        {
            double h = Math.Atan2(b, a) * 180 / Math.PI;
            return h < 0 ? h + 360 : h;
        }

        double h1 = Hue(ap1, b1);
        double h2 = Hue(ap2, b2);
        double dh = h2 - h1;
        double hm = h1 + h2;
        if (c1 * c2 == 0)
        {
            dh = 0;
        }
        else
        {
            if (dh > 180) dh -= 360;
            if (dh < -180) dh += 360;
            if (Math.Abs(h1 - h2) > 180) hm += hm < 360 ? 360 : -360;
            hm /= 2;
        }

        double lm = (L1 + L2) / 2;
        double cpm = (c1 + c2) / 2;
        double t = 1 - 0.17 * Math.Cos((hm - 30) * Rad) + 0.24 * Math.Cos(2 * hm * Rad)
            + 0.32 * Math.Cos((3 * hm + 6) * Rad) - 0.2 * Math.Cos((4 * hm - 63) * Rad);
        double rc = 2 * Math.Sqrt(Math.Pow(cpm, 7) / (Math.Pow(cpm, 7) + Math.Pow(25, 7)));
        double rt = -Math.Sin(60 * Math.Exp(-Math.Pow((hm - 275) / 25, 2)) * Rad) * rc;
        double sl = 1 + 0.015 * Math.Pow(lm - 50, 2) / Math.Sqrt(20 + Math.Pow(lm - 50, 2));
        double dl = (L2 - L1) / sl;
        double dc = (c2 - c1) / (1 + 0.045 * cpm);
        double dH = 2 * Math.Sqrt(c1 * c2) * Math.Sin(dh / 2 * Rad) / (1 + 0.015 * cpm * t);
        return Math.Sqrt(dl * dl + dc * dc + dH * dH + rt * dc * dH);
    }

    private static (double L, double A, double B) Lab(RgbColor color)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;

        double r = Linear(color.R);
        double g = Linear(color.G);
        double b = Linear(color.B);
        double x = F((0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047);
        double y = F(0.2126 * r + 0.7152 * g + 0.0722 * b);
        double z = F((0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }
}
