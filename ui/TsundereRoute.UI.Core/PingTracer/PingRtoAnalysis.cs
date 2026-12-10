namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>One target's run of lost pings. The indices point into the analysed sample list.</summary>
public readonly record struct PingTimeoutSpan(int FirstIndex, int LastIndex, long StartMs, long EndMs)
{
    public int Seconds => PingRtoAnalysis.ToSeconds(StartMs, EndMs);
}

public sealed record PingTargetSamples(string Name, IReadOnlyList<PingSamplePoint> Samples);

/// <summary>A contiguous span in which at least one target timed out.</summary>
public sealed record PingRtoEvent(long StartMs, long EndMs, IReadOnlyList<string> Hosts)
{
    public int Seconds => PingRtoAnalysis.ToSeconds(StartMs, EndMs);
}

public static class PingRtoAnalysis
{
    private const long DefaultIntervalMs = 1000;

    public static int ToSeconds(long startMs, long endMs) =>
        (int)Math.Max(1, Math.Round((endMs - startMs) / 1000.0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// A span runs from the first lost ping to the next reply, or one interval after the last
    /// lost ping when there is no reply (yet).
    /// </summary>
    public static IReadOnlyList<PingTimeoutSpan> FindSpans(
        IReadOnlyList<PingSamplePoint> samples,
        long intervalMs,
        long windowEndMs)
    {
        long interval = intervalMs > 0 ? intervalMs : DefaultIntervalMs;
        // A larger hole than this means monitoring paused, not that the loss went on.
        long maxGap = 3 * Math.Max(interval, DefaultIntervalMs);
        List<PingTimeoutSpan> spans = new();

        int i = 0;
        while (i < samples.Count)
        {
            if (samples[i].IsSuccess || samples[i].TimestampMs > windowEndMs)
            {
                i++;
                continue;
            }

            int last = i;
            while (last + 1 < samples.Count &&
                   !samples[last + 1].IsSuccess &&
                   samples[last + 1].TimestampMs <= windowEndMs &&
                   samples[last + 1].TimestampMs - samples[last].TimestampMs <= maxGap)
            {
                last++;
            }

            long end = samples[last].TimestampMs + interval;
            if (last + 1 < samples.Count && samples[last + 1].IsSuccess &&
                samples[last + 1].TimestampMs - samples[last].TimestampMs <= maxGap)
            {
                end = samples[last + 1].TimestampMs;
            }

            long start = samples[i].TimestampMs;
            spans.Add(new PingTimeoutSpan(i, last, start, Math.Max(start, Math.Min(end, windowEndMs))));
            i = last + 1;
        }

        return spans;
    }

    /// <summary>Merges the spans of all targets; spans less than half an interval apart are one event.</summary>
    public static IReadOnlyList<PingRtoEvent> FindEvents(
        IReadOnlyList<PingTargetSamples> targets,
        long intervalMs,
        long windowEndMs)
    {
        long slack = (intervalMs > 0 ? intervalMs : DefaultIntervalMs) / 2;
        List<(long Start, long End, int Target)> spans = new();
        for (int t = 0; t < targets.Count; t++)
        {
            foreach (PingTimeoutSpan span in FindSpans(targets[t].Samples, intervalMs, windowEndMs))
            {
                spans.Add((span.StartMs, span.EndMs, t));
            }
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));

        List<PingRtoEvent> events = new();
        SortedSet<int> affected = new();
        long start = 0;
        long end = 0;

        void Close()
        {
            if (affected.Count > 0)
            {
                events.Add(new PingRtoEvent(start, end, affected.Select(t => targets[t].Name).ToArray()));
                affected.Clear();
            }
        }

        foreach ((long spanStart, long spanEnd, int target) in spans)
        {
            if (affected.Count == 0 || spanStart > end + slack)
            {
                Close();
                start = spanStart;
                end = spanEnd;
            }
            else
            {
                end = Math.Max(end, spanEnd);
            }

            affected.Add(target);
        }

        Close();
        return events;
    }

    /// <summary>Mean of the per-target loss percentages; targets without samples do not count.</summary>
    public static double AverageLossPct(IReadOnlyList<PingTargetSamples> targets)
    {
        double sum = 0;
        int count = 0;
        foreach (PingTargetSamples target in targets)
        {
            if (target.Samples.Count > 0)
            {
                sum += PingStatsCalculator.Compute(target.Samples).LossPct;
                count++;
            }
        }

        return count == 0 ? 0 : sum / count;
    }
}
