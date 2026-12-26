namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>Median and range of the external targets at one moment.</summary>
public readonly record struct PingSummaryPoint(long TimestampMs, double Median, double Min, double Max);

/// <summary>A single host that stood out from the others, labelled on the summary chart.</summary>
public sealed record PingSpike(string Host, string TargetId, long TimestampMs, double LatencyMs);

public sealed record PingSummarySeries(
    IReadOnlyList<IReadOnlyList<PingSummaryPoint>> Segments,
    IReadOnlyList<PingSpike> Spikes);

public sealed record PingSummaryInput(string Id, string Name, IReadOnlyList<PingSamplePoint> Samples, bool IsGateway);

public static class PingSummary
{
    public const int MaxSpikeLabels = 3;
    private const double SpikeRatio = 1.8;
    private const double SpikeMinExtraMs = 8.0;

    /// <summary>
    /// Samples of all external (non-gateway) targets are grouped by interval slot; each slot gives
    /// a median and a min-max range. A missing slot breaks the line.
    /// </summary>
    public static PingSummarySeries Build(
        IReadOnlyList<PingSummaryInput> targets,
        long startMs,
        long endMs,
        long intervalMs,
        int maxSpikeLabels = MaxSpikeLabels)
    {
        long slotMs = intervalMs > 0 ? intervalMs : 1000;
        SortedDictionary<long, List<(double Value, int Target, long Ts)>> slots = [];
        for (int t = 0; t < targets.Count; t++)
        {
            if (targets[t].IsGateway)
            {
                continue;
            }

            foreach (PingSamplePoint s in targets[t].Samples)
            {
                if (!s.IsSuccess || s.TimestampMs < startMs || s.TimestampMs > endMs)
                {
                    continue;
                }

                long slot = (long)Math.Round((double)(s.TimestampMs - startMs) / slotMs);
                if (!slots.TryGetValue(slot, out List<(double, int, long)>? list))
                {
                    list = [];
                    slots[slot] = list;
                }

                list.Add((s.LatencyMs, t, s.TimestampMs));
            }
        }

        List<IReadOnlyList<PingSummaryPoint>> segments = [];
        List<PingSummaryPoint> current = [];
        List<(PingSpike Spike, double Excess)> candidates = [];
        long previousSlot = long.MinValue;
        foreach ((long slot, List<(double Value, int Target, long Ts)> list) in slots)
        {
            if (current.Count > 0 && slot - previousSlot > 1)
            {
                segments.Add(current);
                current = [];
            }

            previousSlot = slot;
            double[] sorted = list.Select(x => x.Value).OrderBy(v => v).ToArray();
            double median = Median(sorted);
            long ts = (long)list.Average(x => (double)x.Ts);
            current.Add(new PingSummaryPoint(ts, median, sorted[0], sorted[^1]));

            if (list.Count >= 3)
            {
                (double value, int target, long sampleTs) = list.OrderByDescending(x => x.Value).First();
                int elevated = list.Count(x => x.Value > median * SpikeRatio && x.Value - median >= SpikeMinExtraMs);
                if (elevated == 1 && value > median * SpikeRatio && value - median >= SpikeMinExtraMs)
                {
                    candidates.Add((new PingSpike(targets[target].Name, targets[target].Id, sampleTs, value), value - median));
                }
            }
        }

        if (current.Count > 0)
        {
            segments.Add(current);
        }

        // Keep the strongest spikes that do not sit on top of each other.
        long minSeparationMs = Math.Max(1000, (endMs - startMs) / 12);
        List<PingSpike> spikes = [];
        foreach ((PingSpike spike, _) in candidates.OrderByDescending(c => c.Excess))
        {
            if (spikes.Count >= maxSpikeLabels)
            {
                break;
            }

            if (spikes.All(s => Math.Abs(s.TimestampMs - spike.TimestampMs) >= minSeparationMs))
            {
                spikes.Add(spike);
            }
        }

        return new PingSummarySeries(segments, spikes.OrderBy(s => s.TimestampMs).ToArray());
    }

    private static double Median(double[] sorted)
    {
        int n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    }
}

/// <summary>One line of the hover tooltip: a host and its value at the pointer time (null = timed out).</summary>
public sealed record PingHoverRow(string Host, string TargetId, double? LatencyMs);

public static class PingHoverReadout
{
    /// <summary>
    /// The value of each target nearest to <paramref name="timestampMs"/> (within the tolerance),
    /// timeouts first, then slowest to fastest.
    /// </summary>
    public static IReadOnlyList<PingHoverRow> Build(
        IReadOnlyList<PingSummaryInput> targets,
        long timestampMs,
        long toleranceMs)
    {
        List<PingHoverRow> rows = [];
        foreach (PingSummaryInput target in targets)
        {
            PingSamplePoint? nearest = null;
            long best = long.MaxValue;
            foreach (PingSamplePoint s in target.Samples)
            {
                long distance = Math.Abs(s.TimestampMs - timestampMs);
                if (distance <= toleranceMs && distance < best)
                {
                    best = distance;
                    nearest = s;
                }
            }

            if (nearest is { } sample)
            {
                rows.Add(new PingHoverRow(target.Name, target.Id, sample.IsSuccess ? sample.LatencyMs : null));
            }
        }

        return rows
            .OrderByDescending(r => r.LatencyMs is null)
            .ThenByDescending(r => r.LatencyMs ?? 0)
            .ThenBy(r => r.Host, StringComparer.Ordinal)
            .ToArray();
    }
}
