namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>One lost span of one host; major when it belongs to a major event.</summary>
public readonly record struct PingHostRtoBlock(long StartMs, long EndMs, bool IsMajor);

public static class PingRtoTimeline
{
    /// <summary>The lost spans of each target (same order), flagged by the event they belong to.</summary>
    public static IReadOnlyList<IReadOnlyList<PingHostRtoBlock>> BuildBlocks(
        IReadOnlyList<PingTargetSamples> targets,
        long intervalMs,
        long windowEndMs)
    {
        IReadOnlyList<PingRtoEvent> events = PingRtoAnalysis.FindEvents(targets, intervalMs, windowEndMs);
        long slack = (intervalMs > 0 ? intervalMs : 1000) / 2;
        List<IReadOnlyList<PingHostRtoBlock>> result = new(targets.Count);
        foreach (PingTargetSamples target in targets)
        {
            List<PingHostRtoBlock> blocks = [];
            foreach (PingTimeoutSpan span in PingRtoAnalysis.FindSpans(target.Samples, intervalMs, windowEndMs))
            {
                PingRtoEvent? owner = events.FirstOrDefault(e =>
                    span.StartMs >= e.StartMs - slack &&
                    span.StartMs <= e.EndMs + slack &&
                    e.Hosts.Contains(target.Name, StringComparer.Ordinal));
                blocks.Add(new PingHostRtoBlock(span.StartMs, span.EndMs, owner is not null && PingRtoAnalysis.IsSignificant(owner)));
            }

            result.Add(blocks);
        }

        return result;
    }
}
