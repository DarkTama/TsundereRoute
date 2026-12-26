namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>One mark on the RTO strip: one event, or several events that sit too close to tell apart.</summary>
public sealed record PingRtoStripItem(
    long StartMs,
    long EndMs,
    IReadOnlyList<string> Hosts,
    bool IsMajor,
    bool IncludesGateway,
    double LeftPx,
    double WidthPx)
{
    public int Seconds => PingRtoAnalysis.ToSeconds(StartMs, EndMs);
}

public static class PingRtoStrip
{
    public const double MinMarkWidthPx = 3.0;
    public const double DefaultMinGapPx = 4.0;

    /// <summary>
    /// Turns the RTO events of the window into strip marks. Events closer than
    /// <paramref name="minGapPx"/> on screen merge into one mark; a mark is major when any member
    /// is (two hosts or more, 3 s or more, or the gateway).
    /// </summary>
    public static IReadOnlyList<PingRtoStripItem> Build(
        IReadOnlyList<PingRtoEvent> events,
        long startMs,
        long endMs,
        double widthPx,
        double minGapPx = DefaultMinGapPx)
    {
        if (events.Count == 0 || widthPx <= 0.0)
        {
            return [];
        }

        long windowMs = Math.Max(1000L, endMs - startMs);
        double MapX(long ms) => Math.Clamp((double)(ms - startMs) / windowMs, 0.0, 1.0) * widthPx;

        List<PingRtoEvent> ordered = events
            .Where(e => e.EndMs >= startMs && e.StartMs <= endMs)
            .OrderBy(e => e.StartMs)
            .ToList();

        List<PingRtoStripItem> items = [];
        List<PingRtoEvent> group = [];
        double groupRight = 0;

        void Flush()
        {
            if (group.Count == 0)
            {
                return;
            }

            long gStart = group.Min(e => e.StartMs);
            long gEnd = group.Max(e => e.EndMs);
            List<string> hosts = [];
            foreach (PingRtoEvent e in group)
            {
                foreach (string host in e.Hosts)
                {
                    if (!hosts.Contains(host, StringComparer.Ordinal))
                    {
                        hosts.Add(host);
                    }
                }
            }

            bool major = group.Any(PingRtoAnalysis.IsSignificant);
            double left = MapX(gStart);
            double width = Math.Max(MinMarkWidthPx, MapX(gEnd) - left);
            left = Math.Min(left, Math.Max(0.0, widthPx - width));
            items.Add(new PingRtoStripItem(gStart, gEnd, hosts, major, group.Any(e => e.IncludesGateway), left, width));
            group.Clear();
        }

        foreach (PingRtoEvent ev in ordered)
        {
            double left = MapX(ev.StartMs);
            double right = Math.Max(left + MinMarkWidthPx, MapX(ev.EndMs));
            if (group.Count > 0 && left - groupRight >= minGapPx)
            {
                Flush();
            }

            group.Add(ev);
            groupRight = group.Count == 1 ? right : Math.Max(groupRight, right);
        }

        Flush();
        return items;
    }

    public static bool InvolvesHost(PingRtoStripItem item, string? displayName) =>
        displayName is not null && item.Hosts.Contains(displayName, StringComparer.Ordinal);
}
