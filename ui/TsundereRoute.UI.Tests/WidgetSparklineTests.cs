using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetSparklineTests
{
    [Fact]
    public void RingBuffer_FixedCapacity_EvictsOldestChronologically()
    {
        LatencyRingBuffer ring = new(capacity: 3);
        Assert.True(ring.IsEmpty);
        Assert.Null(ring.LatestValid);

        ring.Push(10);
        ring.Push(20);
        ring.Push(30);
        ring.Push(40);

        Assert.Equal(3, ring.Count);
        Assert.Equal([20d, 30d, 40d], ring.Snapshot());
        Assert.Equal(40d, ring.LatestValid);
    }

    [Fact]
    public void RingBuffer_NormalizesInvalidSamplesToNull()
    {
        LatencyRingBuffer ring = new(capacity: 5);
        ring.Push(12.5);
        ring.Push(-1);
        ring.Push(double.NaN);
        ring.Push(double.PositiveInfinity);
        ring.Push(null);

        Assert.Equal(5, ring.Count);
        Assert.Equal([12.5, null, null, null, null], ring.Snapshot());
        Assert.Equal(12.5, ring.LatestValid);
    }

    [Fact]
    public void SparklineMapper_EmptyOrAllNull_ReturnsEmptyResult()
    {
        SparklineResult empty = SparklineMapper.Map([], 120, 30);
        Assert.False(empty.HasPoints);
        Assert.Empty(empty.Segments);
        Assert.Null(empty.MinLatencyMs);
        Assert.Null(empty.MaxLatencyMs);

        SparklineResult allNull = SparklineMapper.Map([null, null, null], 120, 30);
        Assert.False(allNull.HasPoints);
        Assert.Empty(allNull.Segments);

        SparklineResult zeroViewport = SparklineMapper.Map([10, 20], 0, 30);
        Assert.False(zeroViewport.HasPoints);
    }

    [Fact]
    public void SparklineMapper_LostSamples_BecomeLossMarkersAtTheirSlot()
    {
        // 5 slots over 100 px: slot i sits at x = 25 * i. Samples are right-aligned, so 3 samples use slots 2..4.
        SparklineResult result = SparklineMapper.Map([10.0, null, 12.0], width: 100, height: 30, slotCount: 5);

        Assert.True(result.HasLoss);
        Assert.Equal([75d], result.LossMarkers);
        Assert.Equal(25d, result.SlotWidth);
        Assert.Equal(2, result.Segments.Count);
    }

    [Fact]
    public void SparklineMapper_AllLost_StillReportsLossMarkers()
    {
        SparklineResult result = SparklineMapper.Map([null, null], width: 100, height: 30);

        Assert.False(result.HasPoints);
        Assert.Equal([0d, 100d], result.LossMarkers);
    }

    [Fact]
    public void SparklineMapper_NoLoss_HasNoMarkers()
    {
        SparklineResult result = SparklineMapper.Map([10.0, 11.0], width: 100, height: 30);

        Assert.False(result.HasLoss);
    }

    [Fact]
    public void SparklineMapper_MinMaxScaling_MapsMinToBottomAndMaxToTop()
    {
        SparklineResult result = SparklineMapper.Map([10.0, 20.0, 30.0], width: 100, height: 40, verticalPadding: 4);

        Assert.True(result.HasPoints);
        Assert.False(result.IsFlatLine);
        Assert.Equal(10.0, result.MinLatencyMs);
        Assert.Equal(30.0, result.MaxLatencyMs);

        IReadOnlyList<SparklinePoint> pts = Assert.Single(result.Segments);
        Assert.Equal(3, pts.Count);

        // Min (10) -> bottom (40 - 4 = 36), Mid (20) -> center (20), Max (30) -> top (4)
        Assert.Equal(0.0, pts[0].X, precision: 4);
        Assert.Equal(36.0, pts[0].Y, precision: 4);

        Assert.Equal(50.0, pts[1].X, precision: 4);
        Assert.Equal(20.0, pts[1].Y, precision: 4);

        Assert.Equal(100.0, pts[2].X, precision: 4);
        Assert.Equal(4.0, pts[2].Y, precision: 4);
    }

    [Fact]
    public void SparklineMapper_FlatLineAndSinglePoint_CenterVerticallyWithoutNaN()
    {
        SparklineResult flat = SparklineMapper.Map([15.0, 15.0, 15.0], width: 120, height: 30, verticalPadding: 3);

        Assert.True(flat.IsFlatLine);
        IReadOnlyList<SparklinePoint> pts = Assert.Single(flat.Segments);
        Assert.All(pts, p =>
        {
            Assert.False(double.IsNaN(p.X));
            Assert.False(double.IsNaN(p.Y));
            Assert.Equal(15.0, p.Y, precision: 4);
        });

        SparklineResult single = SparklineMapper.Map([22.0], width: 120, height: 30, verticalPadding: 2, slotCount: 60);
        Assert.True(single.IsFlatLine);
        IReadOnlyList<SparklinePoint> singlePts = Assert.Single(single.Segments);
        Assert.Single(singlePts);
        Assert.Equal(120.0, singlePts[0].X, precision: 4);
        Assert.Equal(15.0, singlePts[0].Y, precision: 4);
    }

    [Fact]
    public void SparklineMapper_SplitsSegmentsOnNullGapsAndRightAlignsToSlotCount()
    {
        SparklineResult result = SparklineMapper.Map(
            [10.0, 20.0, null, 30.0, 40.0],
            width: 118,
            height: 30,
            verticalPadding: 2,
            slotCount: 60);

        Assert.Equal(2, result.Segments.Count);
        Assert.Equal(2, result.Segments[0].Count);
        Assert.Equal(2, result.Segments[1].Count);

        // Last sample sits on right edge (slot 59 of 60 -> X = width = 118)
        Assert.Equal(118.0, result.Segments[1][1].X, precision: 4);
        // Second-to-last sits at slot 58 -> X = 58 / 59 * 118 = 116
        Assert.Equal(116.0, result.Segments[1][0].X, precision: 4);
    }
}
