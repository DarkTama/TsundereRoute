using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class PingTracerLogicTests
{
    [Fact]
    public void ComputeStats_EmptySamples_ReturnsSentinelValues()
    {
        ComputedPingStats stats = PingStatsCalculator.Compute([]);

        Assert.Equal(0, stats.Sent);
        Assert.Equal(0, stats.Ok);
        Assert.Equal(0, stats.Failed);
        Assert.Equal(0, stats.LossPct);
        Assert.Equal(-1, stats.CurrentMs);
        Assert.Equal(-1, stats.AvgMs);
        Assert.Equal(-1, stats.MinMs);
        Assert.Equal(-1, stats.MaxMs);
        Assert.Equal(-1, stats.JitterMs);
    }

    [Fact]
    public void ComputeStats_AllTimeouts_ReturnsHundredPercentLossAndSentinelLatencies()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, -1, PingSampleStatus.Timeout),
            new(2000, -1, PingSampleStatus.Timeout),
            new(3000, -1, PingSampleStatus.Error)
        ];

        ComputedPingStats stats = PingStatsCalculator.Compute(samples);

        Assert.Equal(3, stats.Sent);
        Assert.Equal(0, stats.Ok);
        Assert.Equal(3, stats.Failed);
        Assert.Equal(100, stats.LossPct, 3);
        Assert.Equal(-1, stats.CurrentMs);
        Assert.Equal(-1, stats.AvgMs);
        Assert.Equal(-1, stats.MinMs);
        Assert.Equal(-1, stats.MaxMs);
        Assert.Equal(-1, stats.JitterMs);
    }

    [Fact]
    public void ComputeStats_MixedSamples_ComputesAvgMinMaxJitterAndLoss()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, 10.0, PingSampleStatus.Ok),
            new(2000, -1, PingSampleStatus.Timeout),
            new(3000, 16.0, PingSampleStatus.Ok),
            new(4000, 13.0, PingSampleStatus.Ok)
        ];

        ComputedPingStats stats = PingStatsCalculator.Compute(samples);

        Assert.Equal(4, stats.Sent);
        Assert.Equal(3, stats.Ok);
        Assert.Equal(1, stats.Failed);
        Assert.Equal(25.0, stats.LossPct, 3);
        Assert.Equal(13.0, stats.CurrentMs, 3);
        Assert.Equal(13.0, stats.AvgMs, 3);
        Assert.Equal(10.0, stats.MinMs, 3);
        Assert.Equal(16.0, stats.MaxMs, 3);
        // Consecutive successful diffs: |16-10| = 6, |13-16| = 3 => mean = 4.5
        Assert.Equal(4.5, stats.JitterMs, 3);
    }

    [Fact]
    public void SeriesBuffer_TrimsAndDeduplicatesByTimestamp()
    {
        PingSeriesBuffer buffer = new();
        buffer.ReplaceHistory("1.1.1.1",
        [
            [1000, 10, PingSampleStatus.Ok],
            [2000, 12, PingSampleStatus.Ok],
            [3000, 14, PingSampleStatus.Ok]
        ]);

        // Duplicate 3000 should be ignored, 4000 appended
        buffer.AppendDelta("1.1.1.1",
        [
            [3000, 99, PingSampleStatus.Ok],
            [4000, 16, PingSampleStatus.Ok]
        ]);

        IReadOnlyList<PingSamplePoint> all = buffer.GetSamples("1.1.1.1");
        Assert.Equal(4, all.Count);
        Assert.Equal(14, all[2].LatencyMs);

        // Trim older than 2500 -> keeps 3000 and 4000
        buffer.TrimOlderThan(2500);
        IReadOnlyList<PingSamplePoint> trimmed = buffer.GetSamples("1.1.1.1");
        Assert.Equal(2, trimmed.Count);
        Assert.Equal(3000, trimmed[0].TimestampMs);
        Assert.Equal(4000, trimmed[1].TimestampMs);

        // Window query since 3500 -> keeps only 4000
        IReadOnlyList<PingSamplePoint> window = buffer.GetSamples("1.1.1.1", sinceMs: 3500);
        Assert.Single(window);
        Assert.Equal(4000, window[0].TimestampMs);
    }

    [Fact]
    public void Palette_HasAtLeastTenDistinctColorsAndReadableContrast()
    {
        Assert.True(PingChartPalette.Count >= 10);

        IReadOnlyList<RgbColor> light = PingChartPalette.GetPalette(isDarkTheme: false);
        IReadOnlyList<RgbColor> dark = PingChartPalette.GetPalette(isDarkTheme: true);

        Assert.Equal(PingChartPalette.Count, light.Count);
        Assert.Equal(PingChartPalette.Count, dark.Count);
        Assert.Equal(light.Count, light.Distinct().Count());
        Assert.Equal(dark.Count, dark.Distinct().Count());

        // Fluent CardBackgroundFillColorSecondaryBrush approximations
        RgbColor lightCardBg = new(243, 243, 243);
        RgbColor darkCardBg = new(44, 44, 44);

        foreach (RgbColor c in light)
        {
            Assert.True(PingChartPalette.GetContrastRatio(c, lightCardBg) >= 3.0, $"Light color {c} contrast < 3:1");
        }

        foreach (RgbColor c in dark)
        {
            Assert.True(PingChartPalette.GetContrastRatio(c, darkCardBg) >= 3.0, $"Dark color {c} contrast < 3:1");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Palette_IsDeterministicAndStableByIndex(bool isDarkTheme)
    {
        for (int i = 0; i < PingChartPalette.Count * 2; i++)
        {
            RgbColor first = PingChartPalette.GetColorForIndex(i, isDarkTheme);
            RgbColor second = PingChartPalette.GetColorForIndex(i, isDarkTheme);
            Assert.Equal(first, second);
            Assert.Equal(
                PingChartPalette.GetColorForIndex(i % PingChartPalette.Count, isDarkTheme),
                first);
        }
    }

    [Fact]
    public void LossSegmenter_NoLosses_ReturnsEmptySegments()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, 10, PingSampleStatus.Ok),
            new(2000, 12, PingSampleStatus.Ok),
            new(3000, 11, PingSampleStatus.Ok)
        ];

        PingLossAnalysis result = PingLossSegmenter.Analyze(samples, 1000, 3000);

        Assert.Empty(result.Segments);
        Assert.False(result.HasLosses);
        Assert.False(result.IsAllLost);
        Assert.True(result.HasAnyVisibleSample);
        Assert.True(result.HasAnyVisibleSuccess);
    }

    [Fact]
    public void LossSegmenter_IsolatedLosses_ProduceSeparateSegments()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, 10, PingSampleStatus.Ok),
            new(2000, -1, PingSampleStatus.Timeout),
            new(3000, 12, PingSampleStatus.Ok),
            new(4000, -1, PingSampleStatus.Error),
            new(5000, 11, PingSampleStatus.Ok)
        ];

        PingLossAnalysis result = PingLossSegmenter.Analyze(samples, 1000, 5000);

        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(new PingLossSegment(2000, 2000), result.Segments[0]);
        Assert.Equal(new PingLossSegment(4000, 4000), result.Segments[1]);
        Assert.False(result.IsAllLost);
    }

    [Fact]
    public void LossSegmenter_ConsecutiveLosses_MergeIntoSingleSegment()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, 10, PingSampleStatus.Ok),
            new(2000, -1, PingSampleStatus.Timeout),
            new(3000, -1, PingSampleStatus.Timeout),
            new(4000, -1, PingSampleStatus.Blocked),
            new(5000, 15, PingSampleStatus.Ok)
        ];

        PingLossAnalysis result = PingLossSegmenter.Analyze(samples, 1000, 5000);

        PingLossSegment seg = Assert.Single(result.Segments);
        Assert.Equal(new PingLossSegment(2000, 4000), seg);
        Assert.False(result.IsAllLost);
    }

    [Fact]
    public void LossSegmenter_AllLost_ReturnsSingleContinuousSegmentAndIsAllLost()
    {
        List<PingSamplePoint> samples =
        [
            new(1000, -1, PingSampleStatus.Timeout),
            new(2000, -1, PingSampleStatus.Timeout),
            new(3000, -1, PingSampleStatus.Timeout),
            new(4000, -1, PingSampleStatus.Timeout)
        ];

        PingLossAnalysis result = PingLossSegmenter.Analyze(samples, 1000, 4000);

        PingLossSegment seg = Assert.Single(result.Segments);
        Assert.Equal(new PingLossSegment(1000, 4000), seg);
        Assert.True(result.IsAllLost);
    }

    [Fact]
    public void LossSegmenter_WindowBoundaryInsideSegment_ClipsToWindow()
    {
        List<PingSamplePoint> samples =
        [
            new(500, -1, PingSampleStatus.Timeout),
            new(1500, -1, PingSampleStatus.Timeout),
            new(2500, 12, PingSampleStatus.Ok),
            new(4500, -1, PingSampleStatus.Timeout),
            new(5500, -1, PingSampleStatus.Timeout)
        ];

        PingLossAnalysis result = PingLossSegmenter.Analyze(samples, 1000, 5000);

        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(new PingLossSegment(1000, 1500), result.Segments[0]);
        Assert.Equal(new PingLossSegment(4500, 5000), result.Segments[1]);
    }

    [Theory]
    [InlineData(7.0)]
    [InlineData(38.0)]
    [InlineData(75.0)]
    [InlineData(480.0)]
    [InlineData(2300.0)]
    public void NiceAxis_ProducesThreeToFiveNiceTicksStartingAtZero(double maxObservedMs)
    {
        IReadOnlyList<double> ticks = PingNiceAxis.ComputeTicks(maxObservedMs);

        Assert.InRange(ticks.Count, 3, 5);
        Assert.Equal(0.0, ticks[0]);
        Assert.True(ticks[^1] >= maxObservedMs);

        double step = ticks[1] - ticks[0];
        Assert.True(step > 0);
        for (int i = 2; i < ticks.Count; i++)
        {
            Assert.Equal(step, ticks[i] - ticks[i - 1], 6);
        }

        // Verify step is 1, 2, or 5 * 10^n
        double exp = Math.Floor(Math.Log10(step));
        double mantissa = step / Math.Pow(10.0, exp);
        Assert.True(
            Math.Abs(mantissa - 1.0) < 1e-6 ||
            Math.Abs(mantissa - 2.0) < 1e-6 ||
            Math.Abs(mantissa - 5.0) < 1e-6,
            $"Step {step} (mantissa {mantissa}) is not 1/2/5 * 10^n");
    }

    [Fact]
    public void StatsTableModel_UnchangedInput_EmitsNoCollectionOrPropertyNotifications()
    {
        PingStatsTableModel table = new();
        PingStatsRowSnapshot row1 = new("1.1.1.1", 0, "Cloudflare", "12.0 ms", "12.0 ms", "10.0 ms", "14.0 ms", "1.0 ms", "0.0%", "Remove Cloudflare");
        PingStatsRowSnapshot row2 = new("8.8.8.8", 1, "Google", "15.0 ms", "15.0 ms", "14.0 ms", "16.0 ms", "0.5 ms", "0.0%", "Remove Google");

        table.Update([row1, row2]);

        List<NotifyCollectionChangedEventArgs> collectionChanges = [];
        List<string?> propertyChanges = [];
        table.Rows.CollectionChanged += (_, args) => collectionChanges.Add(args);
        foreach (PingStatsRowModel r in table.Rows)
        {
            r.PropertyChanged += (_, args) => propertyChanges.Add(args.PropertyName);
        }

        table.Update(
        [
            new("1.1.1.1", 0, "Cloudflare", "12.0 ms", "12.0 ms", "10.0 ms", "14.0 ms", "1.0 ms", "0.0%", "Remove Cloudflare"),
            new("8.8.8.8", 1, "Google", "15.0 ms", "15.0 ms", "14.0 ms", "16.0 ms", "0.5 ms", "0.0%", "Remove Google")
        ]);

        Assert.Empty(collectionChanges);
        Assert.Empty(propertyChanges);
    }

    [Fact]
    public void StatsTableModel_ChangedStat_EmitsPropertyChangeOnlyWithNoReset()
    {
        PingStatsTableModel table = new();
        PingStatsRowSnapshot initial = new("1.1.1.1", 0, "Cloudflare", "12.0 ms", "12.0 ms", "10.0 ms", "14.0 ms", "1.0 ms", "0.0%", "Remove Cloudflare");
        table.Update([initial]);

        PingStatsRowModel existingRow = table.Rows[0];
        List<NotifyCollectionChangedEventArgs> collectionChanges = [];
        List<string?> propertyChanges = [];
        table.Rows.CollectionChanged += (_, args) => collectionChanges.Add(args);
        ((INotifyPropertyChanged)existingRow).PropertyChanged += (_, args) => propertyChanges.Add(args.PropertyName);

        PingStatsRowSnapshot updated = initial with { CurrentText = "18.5 ms", MaxText = "18.5 ms" };
        table.Update([updated]);

        Assert.Empty(collectionChanges);
        Assert.Same(existingRow, table.Rows[0]);
        Assert.Equal(["CurrentText", "MaxText"], propertyChanges);
        Assert.Equal("18.5 ms", existingRow.CurrentText);
        Assert.Equal("18.5 ms", existingRow.MaxText);
        Assert.Equal("12.0 ms", existingRow.AvgText);
    }

    [Fact]
    public void StatsTableModel_AddAndRemoveTarget_UpdatesInPlaceWithoutReset()
    {
        PingStatsTableModel table = new();
        PingStatsRowSnapshot row1 = new("1.1.1.1", 0, "Cloudflare", "12.0 ms", "12.0 ms", "10.0 ms", "14.0 ms", "1.0 ms", "0.0%", "Remove Cloudflare");
        PingStatsRowSnapshot row2 = new("8.8.8.8", 1, "Google", "15.0 ms", "15.0 ms", "14.0 ms", "16.0 ms", "0.5 ms", "0.0%", "Remove Google");
        table.Update([row1]);

        PingStatsRowModel firstRow = table.Rows[0];
        List<NotifyCollectionChangedEventArgs> collectionChanges = [];
        table.Rows.CollectionChanged += (_, args) => collectionChanges.Add(args);

        // Add second target
        table.Update([row1, row2]);
        NotifyCollectionChangedEventArgs addChange = Assert.Single(collectionChanges);
        Assert.Equal(NotifyCollectionChangedAction.Add, addChange.Action);
        Assert.Equal(1, addChange.NewStartingIndex);
        Assert.Same(firstRow, table.Rows[0]);

        collectionChanges.Clear();

        // Remove first target
        table.Update([row2 with { ColorIndex = 0 }]);
        NotifyCollectionChangedEventArgs removeChange = Assert.Single(collectionChanges);
        Assert.Equal(NotifyCollectionChangedAction.Remove, removeChange.Action);
        Assert.Equal(0, removeChange.OldStartingIndex);
        Assert.Single(table.Rows);
        Assert.Equal("8.8.8.8", table.Rows[0].Id);
        Assert.Equal(0, table.Rows[0].ColorIndex);
    }

    [Fact]
    public void SamplePoint_FromWire_ParsesOptionalWifiSignal()
    {
        PingSamplePoint? three = PingSamplePoint.FromWire([1000, 12.5, PingSampleStatus.Ok]);
        Assert.NotNull(three);
        Assert.Null(three.Value.WifiSignalPercent);

        PingSamplePoint? four = PingSamplePoint.FromWire([2000, 14.0, PingSampleStatus.Ok, 76]);
        Assert.NotNull(four);
        Assert.Equal(76, four.Value.WifiSignalPercent);

        PingSamplePoint? clamped = PingSamplePoint.FromWire([3000, -1, PingSampleStatus.Timeout, 130]);
        Assert.NotNull(clamped);
        Assert.Equal(100, clamped.Value.WifiSignalPercent);

        PingSamplePoint? nan = PingSamplePoint.FromWire([4000, 10.0, PingSampleStatus.Ok, double.NaN]);
        Assert.NotNull(nan);
        Assert.Null(nan.Value.WifiSignalPercent);
    }

    [Theory]
    [InlineData(0.0, 8.0, 200.0, 208.0)]
    [InlineData(100.0, 8.0, 200.0, 8.0)]
    [InlineData(50.0, 8.0, 200.0, 108.0)]
    [InlineData(-10.0, 8.0, 200.0, 208.0)]
    [InlineData(140.0, 8.0, 200.0, 8.0)]
    public void WifiSignal_MapY_ScalesZeroToHundredPercent(double pct, double padding, double height, double expectedY)
    {
        double y = WifiSignalSeries.MapY(pct, padding, height);
        Assert.Equal(expectedY, y, 3);
    }

    [Theory]
    [InlineData(0.0, 40.0, 0.0)]
    [InlineData(40.0, 40.0, 16.0)]
    [InlineData(59.0, 40.0, 23.6)]
    [InlineData(100.0, 40.0, 40.0)]
    [InlineData(-5.0, 40.0, 0.0)]
    [InlineData(130.0, 40.0, 40.0)]
    [InlineData(50.0, 0.0, 0.0)]
    public void WifiSignal_MapHeight_ScalesValueToLaneHeight(double pct, double laneHeight, double expectedHeight)
    {
        Assert.Equal(expectedHeight, WifiSignalSeries.MapHeight(pct, laneHeight), 3);
    }

    [Theory]
    [InlineData(100.0, WifiSignalQuality.Normal)]
    [InlineData(60.0, WifiSignalQuality.Normal)]
    [InlineData(59.9, WifiSignalQuality.Warning)]
    [InlineData(40.0, WifiSignalQuality.Warning)]
    [InlineData(39.9, WifiSignalQuality.Critical)]
    [InlineData(0.0, WifiSignalQuality.Critical)]
    [InlineData(-10.0, WifiSignalQuality.Critical)]
    [InlineData(120.0, WifiSignalQuality.Normal)]
    [InlineData(double.NaN, WifiSignalQuality.Critical)]
    public void WifiSignal_ClassifyQuality_UsesExpectedThresholds(double pct, WifiSignalQuality expected)
    {
        Assert.Equal(expected, WifiSignalSeries.ClassifyQuality(pct));
    }

    [Fact]
    public void WifiSignal_BuildLaneSpans_SplitsByQualityWithContinuousBoundary()
    {
        WifiSignalPoint[] segment =
        [
            new(1000, 80),
            new(2000, 65),
            new(3000, 50),
            new(4000, 30)
        ];

        IReadOnlyList<WifiSignalAreaSpan> spans = WifiSignalSeries.BuildLaneSpans(
            segment,
            startMs: 1000,
            windowMs: 3000,
            width: 300,
            laneHeight: 40,
            topPadding: 0);

        Assert.Equal(3, spans.Count);
        Assert.Equal(WifiSignalQuality.Normal, spans[0].Quality);
        Assert.Equal(3, spans[0].Points.Count);
        Assert.Equal(WifiSignalQuality.Warning, spans[1].Quality);
        Assert.Equal(3, spans[1].Points.Count);
        Assert.Equal(WifiSignalQuality.Critical, spans[2].Quality);
        Assert.Equal(2, spans[2].Points.Count);

        // Adjacent spans meet seamlessly at the midpoint.
        Assert.Equal(spans[0].Points[^1].X, spans[1].Points[0].X, 3);
        Assert.Equal(spans[0].Points[^1].Y, spans[1].Points[0].Y, 3);
        Assert.Equal(spans[1].Points[^1].X, spans[2].Points[0].X, 3);
        Assert.Equal(spans[1].Points[^1].Y, spans[2].Points[0].Y, 3);
    }

    [Fact]
    public void WifiSignal_BuildLaneSpans_SinglePointProducesVisibleWidth()
    {
        IReadOnlyList<WifiSignalAreaSpan> spans = WifiSignalSeries.BuildLaneSpans(
            [new WifiSignalPoint(2000, 50)],
            startMs: 1000,
            windowMs: 2000,
            width: 200,
            laneHeight: 40,
            topPadding: 0);

        WifiSignalAreaSpan span = Assert.Single(spans);
        Assert.Equal(WifiSignalQuality.Warning, span.Quality);
        Assert.Equal(2, span.Points.Count);
        Assert.True(span.Points[1].X > span.Points[0].X);
        Assert.Equal(20.0, span.Points[0].Y, 3);
    }

    [Fact]
    public void WifiSignal_ExtractSegments_MergesTargetsAndSplitsDisconnectGaps()
    {
        PingSamplePoint[] targetA =
        [
            new(1000, 10, PingSampleStatus.Ok, 82),
            new(2000, 11, PingSampleStatus.Ok, 78),
            new(3000, 15, PingSampleStatus.Ok, null), // Wi-Fi disconnected
            new(4000, 12, PingSampleStatus.Ok, 64),
            new(5000, 13, PingSampleStatus.Ok, 66)
        ];
        PingSamplePoint[] targetB =
        [
            new(1004, 20, PingSampleStatus.Ok, 82),
            new(2006, 21, PingSampleStatus.Ok, 78),
            new(3005, 25, PingSampleStatus.Ok, null),
            new(4004, 22, PingSampleStatus.Ok, 64),
            new(5005, 23, PingSampleStatus.Ok, 66)
        ];

        IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments =
            WifiSignalSeries.ExtractSegments([targetA, targetB], 1000, 5500, intervalMs: 1000);

        Assert.Equal(2, segments.Count);
        Assert.Equal(2, segments[0].Count);
        Assert.Equal(82, segments[0][0].SignalPercent);
        Assert.Equal(78, segments[0][1].SignalPercent);

        Assert.Equal(2, segments[1].Count);
        Assert.Equal(64, segments[1][0].SignalPercent);
        Assert.Equal(66, segments[1][1].SignalPercent);
        Assert.Equal(66, WifiSignalSeries.LatestValue(segments));

        WifiSignalPoint? near = WifiSignalSeries.FindNearestPoint(segments, 4150, maxDistanceMs: 500);
        Assert.NotNull(near);
        Assert.Equal(64, near.Value.SignalPercent);

        WifiSignalPoint? far = WifiSignalSeries.FindNearestPoint(segments, 3000, maxDistanceMs: 200);
        Assert.Null(far);
    }

    [Fact]
    public void WifiSignal_ExtractSegments_NoWifiData_ReturnsEmpty()
    {
        PingSamplePoint[] target =
        [
            new(1000, 10, PingSampleStatus.Ok),
            new(2000, 12, PingSampleStatus.Ok)
        ];

        IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments =
            WifiSignalSeries.ExtractSegments([target], 1000, 3000, intervalMs: 1000);

        Assert.Empty(segments);
        Assert.Null(WifiSignalSeries.LatestValue(segments));
    }

    [Fact]
    public void WifiSignal_PaletteColorHasReadableContrast()
    {
        RgbColor lightCardBg = new(243, 243, 243);
        RgbColor darkCardBg = new(44, 44, 44);
        Assert.True(PingChartPalette.GetContrastRatio(PingChartPalette.WifiSignal(false), lightCardBg) >= 3.0);
        Assert.True(PingChartPalette.GetContrastRatio(PingChartPalette.WifiSignal(true), darkCardBg) >= 3.0);
    }

    [Fact]
    public void VpnMarkers_ComputeMarkers_EmitsConnectDisconnectAndSwitch()
    {
        PingVpnChange[] changes =
        [
            new(1_000, string.Empty),
            new(5_000, "CloudflareWARP"),
            new(12_000, "Tailscale"),
            new(20_000, string.Empty)
        ];

        IReadOnlyList<PingVpnMarker> markers = PingVpnMarkers.ComputeMarkers(changes, intervalMs: 1_000);

        Assert.Equal(3, markers.Count);
        Assert.Equal(new PingVpnMarker(5_000, string.Empty, "CloudflareWARP", PingVpnMarkerKind.Connected), markers[0]);
        Assert.Equal(new PingVpnMarker(12_000, "CloudflareWARP", "Tailscale", PingVpnMarkerKind.Switched), markers[1]);
        Assert.Equal(new PingVpnMarker(20_000, "Tailscale", string.Empty, PingVpnMarkerKind.Disconnected), markers[2]);
    }

    [Fact]
    public void VpnMarkers_ComputeMarkers_DebouncesSingleAndTwoSampleBlips()
    {
        PingVpnChange[] changes =
        [
            new(1_000, string.Empty),
            new(5_000, "CloudflareWARP"),
            new(6_000, string.Empty),     // 1-sample blip (reverts after 1s <= 2s) -> ignored
            new(10_000, "CloudflareWARP"),
            new(12_000, string.Empty),    // 2-sample blip (reverts after 2s <= 2s) -> ignored
            new(20_000, "Tailscale"),     // sustained connect
            new(23_000, string.Empty),    // 1-sample disconnect blip -> ignored
            new(24_000, "Tailscale"),
            new(30_000, string.Empty)     // sustained disconnect (10s > 2s)
        ];

        IReadOnlyList<PingVpnMarker> markers = PingVpnMarkers.ComputeMarkers(changes, intervalMs: 1_000);

        Assert.Equal(2, markers.Count);
        Assert.Equal(new PingVpnMarker(20_000, string.Empty, "Tailscale", PingVpnMarkerKind.Connected), markers[0]);
        Assert.Equal(new PingVpnMarker(30_000, "Tailscale", string.Empty, PingVpnMarkerKind.Disconnected), markers[1]);
    }

    [Fact]
    public void VpnMarkers_ComputeSpans_And_TransitionBuffer_PreserveBaselineAcrossTrim()
    {
        PingVpnTransitionBuffer buffer = new();
        buffer.MergeHistory(
        [
            new(1_000, string.Empty),
            new(5_000, "CloudflareWARP"),
            new(12_000, string.Empty)
        ], trimCutoffMs: 0);

        // Trim older than 8_000: baseline at cutoff should remain CloudflareWARP from 5_000.
        buffer.AppendChanges([new(18_000, "Tailscale")], trimCutoffMs: 8_000);
        IReadOnlyList<PingVpnChange> changes = buffer.GetChanges();

        Assert.Equal(3, changes.Count);
        Assert.Equal(5_000, changes[0].TimestampMs);
        Assert.Equal("CloudflareWARP", changes[0].Vpn);

        IReadOnlyList<PingVpnMarker> windowMarkers = PingVpnMarkers.ComputeMarkers(changes, 1_000, sinceMs: 8_000, endMs: 25_000);
        Assert.Equal(2, windowMarkers.Count);
        Assert.Equal(PingVpnMarkerKind.Disconnected, windowMarkers[0].Kind);
        Assert.Equal(12_000, windowMarkers[0].TimestampMs);
        Assert.Equal(PingVpnMarkerKind.Connected, windowMarkers[1].Kind);
        Assert.Equal(18_000, windowMarkers[1].TimestampMs);

        IReadOnlyList<PingVpnSpan> spans = PingVpnMarkers.ComputeSpans(changes, 1_000, sinceMs: 8_000, endMs: 25_000);
        Assert.Equal(2, spans.Count);
        Assert.Equal(new PingVpnSpan(8_000, 12_000, "CloudflareWARP"), spans[0]);
        Assert.Equal(new PingVpnSpan(18_000, 25_000, "Tailscale"), spans[1]);
    }

    [Fact]
    public void VpnMarkers_FormatLabel_LocalizesEnglishAndIndonesian()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        PingVpnMarker on = new(1_000, string.Empty, "CloudflareWARP", PingVpnMarkerKind.Connected);
        PingVpnMarker off = new(2_000, "CloudflareWARP", string.Empty, PingVpnMarkerKind.Disconnected);
        PingVpnMarker sw = new(3_000, "CloudflareWARP", "Tailscale", PingVpnMarkerKind.Switched);

        Assert.Equal("VPN on: CloudflareWARP", PingVpnMarkers.FormatMarkerLabel(on, en));
        Assert.Equal("VPN off", PingVpnMarkers.FormatMarkerLabel(off, en));
        Assert.Equal("VPN: CloudflareWARP \u2192 Tailscale", PingVpnMarkers.FormatMarkerLabel(sw, en));

        Assert.Equal("VPN aktif: CloudflareWARP", PingVpnMarkers.FormatMarkerLabel(on, id));
        Assert.Equal("VPN mati", PingVpnMarkers.FormatMarkerLabel(off, id));
        Assert.Equal("VPN: CloudflareWARP \u2192 Tailscale", PingVpnMarkers.FormatMarkerLabel(sw, id));
    }

    [Fact]
    public void ImageExport_FormatExceptionMessage_FallsBackToTypeAndHResultWhenEmpty()
    {
        COMException emptyCom = new(string.Empty, unchecked((int)0x800401D0));
        COMException whitespaceCom = new("   \t ", unchecked((int)0x80004005));
        InvalidOperationException normal = new("disk full");

        Assert.Equal("COMException (0x800401D0)", ImageExportHelpers.FormatExceptionMessage(emptyCom));
        Assert.Equal("COMException (0x80004005)", ImageExportHelpers.FormatExceptionMessage(whitespaceCom));
        Assert.Equal("disk full", ImageExportHelpers.FormatExceptionMessage(normal));
    }

    [Fact]
    public async Task ImageExport_RetryOnComException_RetriesUpToLimitAndRethrowsLast()
    {
        int calls = 0;
        List<int> delays = [];
        await ImageExportHelpers.RetryOnComExceptionAsync(
            () =>
            {
                calls++;
                if (calls < 4)
                {
                    throw new COMException(string.Empty, unchecked((int)0x800401D0));
                }
            },
            maxRetries: 5,
            delayMs: 100,
            delayAsync: ms =>
            {
                delays.Add(ms);
                return Task.CompletedTask;
            });

        Assert.Equal(4, calls);
        Assert.Equal([100, 100, 100], delays);

        int failCalls = 0;
        COMException last = Assert.Throws<COMException>(() =>
            ImageExportHelpers.RetryOnComExceptionAsync(
                () =>
                {
                    failCalls++;
                    throw new COMException(string.Empty, unchecked((int)(0x800401D0 + failCalls)));
                },
                maxRetries: 5,
                delayMs: 100,
                delayAsync: _ => Task.CompletedTask).GetAwaiter().GetResult());

        Assert.Equal(6, failCalls);
        Assert.Equal(unchecked((int)0x800401D6), last.HResult);
    }

    [Fact]
    public void VpnMarkers_ClusterMarkers_GroupsCloseTransitionsAndFormatsSummary()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        // Window [0..60_000] on 600px width => 1px per 100ms, 90px == 9_000ms.
        PingVpnMarker[] markers =
        [
            new(5_000, string.Empty, "vpn kantor", PingVpnMarkerKind.Connected),
            new(9_000, "vpn kantor", "CloudflareWARP", PingVpnMarkerKind.Switched),
            new(14_000, "CloudflareWARP", string.Empty, PingVpnMarkerKind.Disconnected),
            new(40_000, string.Empty, "CloudflareWARP", PingVpnMarkerKind.Connected)
        ];

        IReadOnlyList<PingVpnCluster> clusters = PingVpnMarkers.ClusterMarkers(
            markers,
            startMs: 0,
            endMs: 60_000,
            plotWidth: 600.0,
            minGapPx: 90.0);

        Assert.Equal(2, clusters.Count);
        Assert.Equal(3, clusters[0].Items.Count);
        Assert.Equal(5_000, clusters[0].TimestampMs);
        Assert.Equal(PingVpnMarkerKind.Disconnected, clusters[0].VisualKind);
        Assert.Equal("VPN \u00D73 \u2192 off", PingVpnMarkers.FormatClusterLabel(clusters[0], en));
        Assert.Equal("VPN \u00D73 \u2192 mati", PingVpnMarkers.FormatClusterLabel(clusters[0], id));

        Assert.Single(clusters[1].Items);
        Assert.Equal("VPN on: CloudflareWARP", PingVpnMarkers.FormatClusterLabel(clusters[1], en));

        IReadOnlyList<string> tipLines = PingVpnMarkers.FormatClusterTooltipLines(
            clusters[0], en, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.Equal(
            [
                "00:00:05 \u00B7 Connected: vpn kantor",
                "00:00:09 \u00B7 Switched: vpn kantor \u2192 CloudflareWARP",
                "00:00:14 \u00B7 Disconnected"
            ],
            tipLines);
    }

    [Fact]
    public void VpnMarkers_LayoutLabels_UsesTwoRowsNeverOverlapsAndTruncatesWithEllipsis()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        double Measure(string text) => text.Length * 8.0 + 10.0;

        PingVpnCluster[] clusters =
        [
            new([new(1_000, string.Empty, "EnterpriseOfficeWireGuardLongNameOne", PingVpnMarkerKind.Connected)], 1_000, PingVpnMarkerKind.Connected),
            new([new(2_500, "EnterpriseOfficeWireGuardLongNameOne", "CloudflareWARP", PingVpnMarkerKind.Switched)], 2_500, PingVpnMarkerKind.Switched),
            new([new(4_000, "CloudflareWARP", "AnotherVeryLongCorporateTunnelNameEnd", PingVpnMarkerKind.Switched)], 4_000, PingVpnMarkerKind.Switched)
        ];

        const double plotWidth = 360.0;
        const double margin = 4.0;
        const double gap = 6.0;

        IReadOnlyList<PingVpnLabelPlacement> placements = PingVpnMarkers.LayoutLabels(
            clusters,
            startMs: 0,
            endMs: 10_000,
            plotWidth: plotWidth,
            c => PingVpnMarkers.FormatClusterLabel(c, en),
            Measure,
            horizontalGap: gap,
            margin: margin);

        Assert.NotEmpty(placements);
        Assert.All(placements, p =>
        {
            Assert.InRange(p.Row, 0, 1);
            Assert.True(p.Left >= margin);
            Assert.True(p.Left + p.Width <= plotWidth - margin + 0.01);
        });
        Assert.Contains(placements, p => p.Text.EndsWith("\u2026", StringComparison.Ordinal));

        foreach (int row in new[] { 0, 1 })
        {
            List<PingVpnLabelPlacement> rowItems = placements.Where(p => p.Row == row).ToList();
            for (int i = 1; i < rowItems.Count; i++)
            {
                Assert.True(rowItems[i - 1].Left + rowItems[i - 1].Width + gap <= rowItems[i].Left + 0.01);
            }
        }
    }

    [Fact]
    public void ReportBuilder_BuildsAndOmitsVpnEventsSection()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));
        PingTargetSamples[] targets = [new("1.1.1.1", [new(1_000, 10, PingSampleStatus.Ok)])];

        LatencyReport withoutVpn = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, 0, 60_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow),
            en, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.NotNull(withoutVpn.VpnEvents);
        Assert.Empty(withoutVpn.VpnEvents);

        PingVpnChange[] changes =
        [
            new(0, string.Empty),
            new(5_000, "vpn kantor"),
            new(15_000, "CloudflareWARP"),
            new(25_000, string.Empty)
        ];

        LatencyReport withVpnEn = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, 0, 60_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow, changes),
            en, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.Equal("VPN events", withVpnEn.VpnEventsTitle);
        Assert.Equal(3, withVpnEn.VpnEvents!.Count);
        Assert.Equal("00:00:05", withVpnEn.VpnEvents[0].Time);
        Assert.Equal("Connected: vpn kantor", withVpnEn.VpnEvents[0].Description);
        Assert.Equal("Switched: vpn kantor \u2192 CloudflareWARP", withVpnEn.VpnEvents[1].Description);
        Assert.Equal("Disconnected", withVpnEn.VpnEvents[2].Description);

        LatencyReport withVpnId = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, 0, 60_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow, changes),
            id, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.Equal("Kejadian VPN", withVpnId.VpnEventsTitle);
        Assert.Equal("Terhubung: vpn kantor", withVpnId.VpnEvents![0].Description);
        Assert.Equal("Beralih: vpn kantor \u2192 CloudflareWARP", withVpnId.VpnEvents[1].Description);
        Assert.Equal("Terputus", withVpnId.VpnEvents[2].Description);
    }

    [Theory]
    [InlineData(true, 1, 1_000, true)]    // gateway-only 1s -> significant
    [InlineData(false, 1, 1_000, false)]  // single non-gateway host 1s -> minor
    [InlineData(false, 2, 1_000, true)]   // 2 hosts 1s -> significant
    [InlineData(false, 1, 3_000, true)]   // 1 host 3s -> significant
    public void RtoAnalysis_IsSignificant_ClassifiesExpectedCases(
        bool includesGateway,
        int hostCount,
        long durationMs,
        bool expectedSignificant)
    {
        string[] hosts = Enumerable.Range(1, hostCount).Select(i => $"host-{i}").ToArray();
        PingRtoEvent ev = new(1_000, 1_000 + durationMs, hosts, includesGateway);

        Assert.Equal(expectedSignificant, PingRtoAnalysis.IsSignificant(ev));
    }

    [Fact]
    public void RtoAnalysis_Analyze_SummarizesPerHostAndCountsMinorEvents()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        PingSamplePoint[] gwSamples =
        [
            new(1_000, 2, PingSampleStatus.Ok),
            new(2_000, -1, PingSampleStatus.Timeout), // gateway 1s -> significant
            new(3_000, 2, PingSampleStatus.Ok),
            new(10_000, 2, PingSampleStatus.Ok)
        ];
        PingSamplePoint[] googleSamples =
        [
            new(1_000, 15, PingSampleStatus.Ok),
            new(4_000, -1, PingSampleStatus.Timeout), // minor 1 (1s, 1 host)
            new(5_000, 15, PingSampleStatus.Ok),
            new(7_000, -1, PingSampleStatus.Timeout), // 3s outage (significant)
            new(8_000, -1, PingSampleStatus.Timeout),
            new(9_000, -1, PingSampleStatus.Timeout),
            new(10_000, 15, PingSampleStatus.Ok)
        ];
        PingSamplePoint[] healthySamples =
        [
            new(1_000, 10, PingSampleStatus.Ok),
            new(10_000, 10, PingSampleStatus.Ok)
        ];

        PingTargetSamples[] targets =
        [
            new("1.1.1.1", healthySamples),
            new("google.com", googleSamples),
            new("gateway [192.168.1.1]", gwSamples, IsGateway: true)
        ];

        PingRtoBreakdown breakdown = PingRtoAnalysis.Analyze(targets, intervalMs: 1_000, windowEndMs: 12_000);

        Assert.Equal(3, breakdown.AllEvents.Count);
        Assert.Equal(2, breakdown.SignificantEvents.Count);
        Assert.Equal(1, breakdown.MinorEventCount);

        // Host summaries sorted by TotalSeconds descending, healthy hosts included.
        Assert.Equal(3, breakdown.HostSummaries.Count);
        Assert.Equal("google.com", breakdown.HostSummaries[0].Host);
        Assert.Equal(2, breakdown.HostSummaries[0].EventCount);
        Assert.Equal(4, breakdown.HostSummaries[0].TotalSeconds);
        Assert.Equal("gateway [192.168.1.1]", breakdown.HostSummaries[1].Host);
        Assert.Equal(1, breakdown.HostSummaries[1].EventCount);
        Assert.Equal(1, breakdown.HostSummaries[1].TotalSeconds);
        Assert.Equal("1.1.1.1", breakdown.HostSummaries[2].Host);
        Assert.Equal(0, breakdown.HostSummaries[2].EventCount);
        Assert.Equal(0, breakdown.HostSummaries[2].TotalSeconds);

        LatencyReport reportEn = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, 0, 12_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow),
            en, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);

        // Header stat chips keep total event counts (3 events, 5s total).
        Assert.Equal("3\u00D7", reportEn.Chips[2].Value);
        Assert.Equal("5 s", reportEn.Chips[3].Value);
        Assert.Equal(2, reportEn.Events.Count);
        Assert.Contains("+1 minor event", reportEn.MinorEventsNote, StringComparison.Ordinal);
        Assert.Equal(3, reportEn.HostSummaryRows!.Count);
        Assert.Equal("google.com", reportEn.HostSummaryRows[0].Host);

        LatencyReport reportId = LatencyReportBuilder.Build(
            new LatencyReportInput(targets, 0, 12_000, 1_000, 100, "Wi-Fi", "0.2.1-dev", DateTimeOffset.UtcNow),
            id, CultureInfo.InvariantCulture, TimeZoneInfo.Utc);
        Assert.Contains("+1 kejadian minor", reportId.MinorEventsNote, StringComparison.Ordinal);
    }

    [Fact]
    public void NiceAxis_ComputeRobustScale_HandlesNormalOutlierAndAllHigh()
    {
        // 1. No outliers: uses max cleanly without clipping.
        PingSamplePoint[] normal = Enumerable.Range(0, 20)
            .Select(i => new PingSamplePoint(i * 1_000L, 120 + (i % 4) * 20, PingSampleStatus.Ok))
            .ToArray();
        PingYScale normalScale = PingNiceAxis.ComputeRobustScale(normal, highPingMs: 100);
        Assert.True(normalScale.YMax >= 180);
        Assert.False(normalScale.HasOutliers);

        // 2. Single 800 ms spike among ~20 ms samples -> scale stays near limit+headroom, spike flagged clipped.
        List<PingSamplePoint> withSpike = Enumerable.Range(0, 29)
            .Select(i => new PingSamplePoint(i * 1_000L, 20.0, PingSampleStatus.Ok))
            .ToList();
        withSpike.Add(new PingSamplePoint(29_000L, 800.0, PingSampleStatus.Ok));
        PingYScale spikeScale = PingNiceAxis.ComputeRobustScale(withSpike, highPingMs: 100);
        Assert.InRange(spikeScale.YMax, 120.0, 200.0);
        Assert.True(spikeScale.HasOutliers);
        Assert.True(PingNiceAxis.IsClipped(800.0, spikeScale.YMax));
        Assert.False(PingNiceAxis.IsClipped(20.0, spikeScale.YMax));

        // 3. All samples high -> max within 1.5x of p98 -> no clipping.
        PingSamplePoint[] allHigh = Enumerable.Range(0, 20)
            .Select(i => new PingSamplePoint(i * 1_000L, 420 + (i % 5) * 20, PingSampleStatus.Ok))
            .ToArray();
        PingYScale allHighScale = PingNiceAxis.ComputeRobustScale(allHigh, highPingMs: 100);
        Assert.True(allHighScale.YMax >= 500);
        Assert.False(allHighScale.HasOutliers);
    }

    [Fact]
    public void WifiSignal_ShouldRenderWifiLane_HandlesWifiEthernetAndMixedWindows()
    {
        SummarySnapshot wifiSummary = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };
        SummarySnapshot ethernetSummary = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };

        // 1. Pure Wi-Fi window -> renders when checkbox is on, hides when checkbox is off.
        ActiveLinkTimeline wifiTimeline = new();
        wifiTimeline.Record(1_000, ActiveLinkKind.Secondary);
        Assert.True(WifiSignalSeries.ShouldRenderWifiLane(true, true, wifiTimeline, 1_000, 10_000, wifiSummary));
        Assert.False(WifiSignalSeries.ShouldRenderWifiLane(true, false, wifiTimeline, 1_000, 10_000, wifiSummary));

        // 2. Pure Ethernet window (standby Wi-Fi still supplies samples) -> never renders even when checkbox is on.
        ActiveLinkTimeline ethTimeline = new();
        ethTimeline.Record(1_000, ActiveLinkKind.Primary);
        Assert.False(WifiSignalSeries.ShouldRenderWifiLane(true, true, ethTimeline, 1_000, 10_000, ethernetSummary));
        Assert.False(WifiSignalSeries.ShouldRenderWifiLane(true, true, null, 1_000, 10_000, ethernetSummary));

        // 3. Mixed window (Ethernet -> Wi-Fi failover -> Ethernet) while currently back on Ethernet -> keeps lane.
        ActiveLinkTimeline mixedTimeline = new();
        mixedTimeline.Record(1_000, ActiveLinkKind.Primary);
        mixedTimeline.Record(3_000, ActiveLinkKind.Secondary);
        mixedTimeline.Record(5_000, ActiveLinkKind.Primary);
        Assert.True(WifiSignalSeries.ShouldRenderWifiLane(true, true, mixedTimeline, 1_000, 10_000, ethernetSummary));
        // Once the Wi-Fi failover interval scrolls out of the window -> hides again.
        Assert.False(WifiSignalSeries.ShouldRenderWifiLane(true, true, mixedTimeline, 6_000, 12_000, ethernetSummary));
    }
}
