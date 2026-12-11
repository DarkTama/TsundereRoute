namespace TsundereRoute.UI.Core.PingTracer;

public readonly record struct WifiSignalPoint(long TimestampMs, double SignalPercent);

public static class WifiSignalSeries
{
    public static readonly double[] AxisTicks = [0.0, 25.0, 50.0, 75.0, 100.0];

    public static double MapY(double signalPercent, double verticalPadding, double plotHeight)
    {
        double clamped = Math.Clamp(signalPercent, 0.0, 100.0);
        return verticalPadding + (1.0 - clamped / 100.0) * Math.Max(1.0, plotHeight);
    }

    public static IReadOnlyList<IReadOnlyList<WifiSignalPoint>> ExtractSegments(
        IEnumerable<IReadOnlyList<PingSamplePoint>> targetSeries,
        long startMs,
        long endMs,
        long intervalMs)
    {
        ArgumentNullException.ThrowIfNull(targetSeries);
        if (endMs < startMs)
        {
            return [];
        }

        List<(long TimestampMs, double? SignalPercent)> raw = [];
        foreach (IReadOnlyList<PingSamplePoint> series in targetSeries)
        {
            for (int i = 0; i < series.Count; i++)
            {
                PingSamplePoint sample = series[i];
                if (sample.TimestampMs >= startMs && sample.TimestampMs <= endMs)
                {
                    raw.Add((sample.TimestampMs, sample.WifiSignalPercent));
                }
            }
        }

        if (raw.Count == 0)
        {
            return [];
        }

        raw.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));

        long safeIntervalMs = Math.Max(200L, intervalMs);
        long bucketMs = Math.Clamp(safeIntervalMs / 2L, 150L, 500L);
        long maxGapMs = Math.Max(safeIntervalMs * 3L, 5000L);

        List<List<WifiSignalPoint>> segments = [];
        List<WifiSignalPoint>? current = null;

        int idx = 0;
        while (idx < raw.Count)
        {
            long bucketStart = raw[idx].TimestampMs;
            double? bucketSignal = raw[idx].SignalPercent;
            idx++;

            while (idx < raw.Count && raw[idx].TimestampMs - bucketStart <= bucketMs)
            {
                if (raw[idx].SignalPercent.HasValue)
                {
                    bucketSignal = raw[idx].SignalPercent;
                }
                idx++;
            }

            if (!bucketSignal.HasValue)
            {
                if (current is { Count: > 0 })
                {
                    segments.Add(current);
                    current = null;
                }
                continue;
            }

            double clamped = Math.Clamp(bucketSignal.Value, 0.0, 100.0);
            if (current is { Count: > 0 } && bucketStart - current[^1].TimestampMs > maxGapMs)
            {
                segments.Add(current);
                current = null;
            }

            current ??= [];
            current.Add(new WifiSignalPoint(bucketStart, clamped));
        }

        if (current is { Count: > 0 })
        {
            segments.Add(current);
        }

        return segments;
    }

    public static double? LatestValue(IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments)
    {
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            IReadOnlyList<WifiSignalPoint> seg = segments[i];
            if (seg.Count > 0)
            {
                return seg[^1].SignalPercent;
            }
        }

        return null;
    }

    public static WifiSignalPoint? FindNearestPoint(
        IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments,
        long targetMs,
        long maxDistanceMs)
    {
        if (segments.Count == 0 || maxDistanceMs < 0)
        {
            return null;
        }

        WifiSignalPoint? best = null;
        long bestDiff = long.MaxValue;

        for (int s = 0; s < segments.Count; s++)
        {
            IReadOnlyList<WifiSignalPoint> seg = segments[s];
            for (int i = 0; i < seg.Count; i++)
            {
                long diff = Math.Abs(seg[i].TimestampMs - targetMs);
                if (diff <= maxDistanceMs && diff < bestDiff)
                {
                    bestDiff = diff;
                    best = seg[i];
                }
            }
        }

        return best;
    }
}
