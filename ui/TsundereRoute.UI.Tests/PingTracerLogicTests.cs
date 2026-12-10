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
}
