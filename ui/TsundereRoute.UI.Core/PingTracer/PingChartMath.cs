namespace TsundereRoute.UI.Core.PingTracer;

public readonly record struct PingLossSegment(long StartMs, long EndMs);

public sealed record PingLossAnalysis(
    IReadOnlyList<PingLossSegment> Segments,
    bool HasAnyVisibleSample,
    bool HasAnyVisibleSuccess)
{
    public bool IsAllLost => HasAnyVisibleSample && !HasAnyVisibleSuccess;
    public bool HasLosses => Segments.Count > 0;
}

public static class PingLossSegmenter
{
    public static PingLossAnalysis Analyze(
        IReadOnlyList<PingSamplePoint> samples,
        long windowStartMs,
        long windowEndMs)
    {
        if (samples is null || samples.Count == 0 || windowEndMs < windowStartMs)
        {
            return new PingLossAnalysis([], false, false);
        }

        List<PingLossSegment> segments = [];
        bool hasAnyVisibleSample = false;
        bool hasAnyVisibleSuccess = false;
        long? openSegStart = null;
        long openSegEnd = 0;

        for (int i = 0; i < samples.Count; i++)
        {
            PingSamplePoint sample = samples[i];
            if (sample.TimestampMs >= windowStartMs && sample.TimestampMs <= windowEndMs)
            {
                hasAnyVisibleSample = true;
                if (sample.IsSuccess)
                {
                    hasAnyVisibleSuccess = true;
                }
            }

            if (!sample.IsSuccess)
            {
                if (!openSegStart.HasValue)
                {
                    openSegStart = sample.TimestampMs;
                }

                openSegEnd = sample.TimestampMs;
            }
            else if (openSegStart.HasValue)
            {
                AddClippedSegment(segments, openSegStart.Value, openSegEnd, windowStartMs, windowEndMs);
                openSegStart = null;
            }
        }

        if (openSegStart.HasValue)
        {
            AddClippedSegment(segments, openSegStart.Value, openSegEnd, windowStartMs, windowEndMs);
        }

        return new PingLossAnalysis(segments, hasAnyVisibleSample, hasAnyVisibleSuccess);
    }

    private static void AddClippedSegment(
        List<PingLossSegment> segments,
        long segStart,
        long segEnd,
        long windowStartMs,
        long windowEndMs)
    {
        if (segEnd < windowStartMs || segStart > windowEndMs)
        {
            return;
        }

        long clippedStart = Math.Max(segStart, windowStartMs);
        long clippedEnd = Math.Min(segEnd, windowEndMs);
        if (clippedStart <= clippedEnd)
        {
            segments.Add(new PingLossSegment(clippedStart, clippedEnd));
        }
    }
}

public static class PingNiceAxis
{
    private static readonly double[] NiceMultipliers = [1.0, 2.0, 5.0];

    public static IReadOnlyList<double> ComputeTicks(double maxObservedMs, double defaultMaxMs = 100.0)
    {
        double effectiveMax = maxObservedMs > 0 && !double.IsNaN(maxObservedMs) && !double.IsInfinity(maxObservedMs)
            ? maxObservedMs
            : defaultMaxMs;

        int baseExponent = (int)Math.Floor(Math.Log10(effectiveMax)) - 1;

        for (int exp = baseExponent; exp <= baseExponent + 3; exp++)
        {
            double magnitude = Math.Pow(10.0, exp);
            foreach (double mult in NiceMultipliers)
            {
                double step = mult * magnitude;
                int intervals = (int)Math.Ceiling(effectiveMax / step);
                if (intervals is >= 2 and <= 4)
                {
                    double[] ticks = new double[intervals + 1];
                    for (int i = 0; i <= intervals; i++)
                    {
                        ticks[i] = Math.Round(i * step, 6);
                    }

                    return ticks;
                }
            }
        }

        double fallbackStep = Math.Ceiling(effectiveMax / 4.0);
        return [0.0, fallbackStep, fallbackStep * 2.0, fallbackStep * 3.0, fallbackStep * 4.0];
    }

    public static PingYScale ComputeRobustScale(
        IEnumerable<PingSamplePoint> samples,
        double highPingMs,
        double percentile = 0.98,
        double outlierFactor = 1.5,
        double defaultMaxMs = 100.0)
    {
        double limitHeadroom = highPingMs > 0 && !double.IsNaN(highPingMs) && !double.IsInfinity(highPingMs)
            ? highPingMs * 1.2
            : defaultMaxMs;

        List<double> values = [];
        foreach (PingSamplePoint s in samples)
        {
            if (s.IsSuccess && s.LatencyMs >= 0 && !double.IsNaN(s.LatencyMs) && !double.IsInfinity(s.LatencyMs))
            {
                values.Add(s.LatencyMs);
            }
        }

        if (values.Count == 0)
        {
            IReadOnlyList<double> emptyTicks = ComputeTicks(limitHeadroom, defaultMaxMs);
            return new PingYScale(emptyTicks, emptyTicks[^1], false);
        }

        values.Sort();
        double absMax = values[^1];
        int pIdx = (int)Math.Floor(Math.Clamp(percentile, 0.0, 1.0) * (values.Count - 1));
        double pVal = values[pIdx];

        double robustMax = absMax <= pVal * outlierFactor ? absMax : pVal;
        double targetMax = Math.Max(robustMax, limitHeadroom);
        IReadOnlyList<double> ticks = ComputeTicks(targetMax, defaultMaxMs);
        double yMax = ticks[^1];
        return new PingYScale(ticks, yMax, absMax > yMax);
    }


    /// <summary>
    /// Scale fitted to the data: robust maximum plus headroom, never below <paramref name="floorMs"/>.
    /// The high ping limit does not stretch the axis; use <see cref="PingYScale.Contains"/> to see
    /// whether the limit line fits.
    /// </summary>
    public static PingYScale ComputeDataScale(
        IEnumerable<PingSamplePoint> samples,
        double percentile = 0.98,
        double outlierFactor = 1.5,
        double headroom = 1.15,
        double floorMs = 22.0)
    {
        List<double> values = [];
        foreach (PingSamplePoint s in samples)
        {
            if (s.IsSuccess && !double.IsNaN(s.LatencyMs) && !double.IsInfinity(s.LatencyMs))
            {
                values.Add(s.LatencyMs);
            }
        }

        double robustMax = 0.0;
        double absMax = 0.0;
        if (values.Count > 0)
        {
            values.Sort();
            absMax = values[^1];
            double pVal = values[(int)Math.Floor(Math.Clamp(percentile, 0.0, 1.0) * (values.Count - 1))];
            robustMax = absMax <= pVal * outlierFactor ? absMax : pVal;
        }

        double target = Math.Max(robustMax * headroom, floorMs);
        IReadOnlyList<double> ticks = ComputeTicks(target, floorMs);
        double yMax = ticks[^1];
        return new PingYScale(ticks, yMax, absMax > yMax);
    }

    public static bool IsClipped(double latencyMs, double yMax) => latencyMs > yMax;
}

public sealed record PingYScale(
    IReadOnlyList<double> Ticks,
    double YMax,
    bool HasOutliers)
{
    /// <summary>True when a value (for example the high ping limit) lies inside the axis range.</summary>
    public bool Contains(double valueMs) => valueMs > 0 && valueMs <= YMax;
}
