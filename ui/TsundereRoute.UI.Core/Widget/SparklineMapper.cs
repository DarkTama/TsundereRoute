namespace TsundereRoute.UI.Core.Widget;

public readonly record struct SparklinePoint(double X, double Y);

public sealed record SparklineResult(
    IReadOnlyList<IReadOnlyList<SparklinePoint>> Segments,
    double? MinLatencyMs,
    double? MaxLatencyMs,
    bool IsFlatLine)
{
    public static SparklineResult Empty { get; } = new([], null, null, false);

    public bool HasPoints => Segments.Count > 0;

    /// <summary>X centre of every lost sample (timeout/RTO), in viewport coordinates.</summary>
    public IReadOnlyList<double> LossMarkers { get; init; } = Array.Empty<double>();

    /// <summary>Horizontal distance between two samples, used to size the loss markers.</summary>
    public double SlotWidth { get; init; }

    public bool HasLoss => LossMarkers.Count > 0;
}

public static class SparklineMapper
{
    private const double FlatLineEpsilon = 1e-6;

    /// <summary>
    /// Maps chronological latency samples into polyline segments within a (width x height) viewport.
    /// When <paramref name="slotCount"/> is provided (e.g. 60), samples are right-aligned to the newest edge.
    /// Null samples split the curve into separate segments.
    /// </summary>
    public static SparklineResult Map(
        IReadOnlyList<double?> samples,
        double width,
        double height,
        double verticalPadding = 2.0,
        int? slotCount = null)
    {
        if (samples is null || samples.Count == 0 || width <= 0 || height <= 0)
        {
            return SparklineResult.Empty;
        }

        int totalSlots = slotCount.HasValue
            ? Math.Max(slotCount.Value, samples.Count)
            : samples.Count;
        int offset = totalSlots - samples.Count;
        double slotWidth = totalSlots <= 1 ? width : width / (totalSlots - 1);

        List<double> lossMarkers = new();
        for (int i = 0; i < samples.Count; i++)
        {
            double? s = samples[i];
            if (!s.HasValue || double.IsNaN(s.Value) || double.IsInfinity(s.Value) || s.Value < 0)
            {
                lossMarkers.Add(SlotX(offset + i, totalSlots, width));
            }
        }

        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;
        int validCount = 0;

        for (int i = 0; i < samples.Count; i++)
        {
            double? s = samples[i];
            if (!s.HasValue)
            {
                continue;
            }

            double v = s.Value;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0)
            {
                continue;
            }

            if (v < min)
            {
                min = v;
            }

            if (v > max)
            {
                max = v;
            }

            validCount++;
        }

        if (validCount == 0)
        {
            return SparklineResult.Empty with { LossMarkers = lossMarkers.ToArray(), SlotWidth = slotWidth };
        }

        double clampedPadding = Math.Clamp(verticalPadding, 0, height / 2.0);
        double usableHeight = Math.Max(0, height - 2.0 * clampedPadding);
        bool isFlatLine = (max - min) < FlatLineEpsilon;

        List<IReadOnlyList<SparklinePoint>> segments = [];
        List<SparklinePoint>? currentSegment = null;

        for (int i = 0; i < samples.Count; i++)
        {
            double? raw = samples[i];
            if (!raw.HasValue || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value) || raw.Value < 0)
            {
                if (currentSegment is not null)
                {
                    segments.Add(currentSegment);
                    currentSegment = null;
                }

                continue;
            }

            int slotIndex = offset + i;
            double x = SlotX(slotIndex, totalSlots, width);

            double y = isFlatLine
                ? clampedPadding + usableHeight / 2.0
                : clampedPadding + (1.0 - (raw.Value - min) / (max - min)) * usableHeight;

            currentSegment ??= [];
            currentSegment.Add(new SparklinePoint(x, y));
        }

        if (currentSegment is not null)
        {
            segments.Add(currentSegment);
        }

        return new SparklineResult(segments, min, max, isFlatLine)
        {
            LossMarkers = lossMarkers.ToArray(),
            SlotWidth = slotWidth
        };
    }

    private static double SlotX(int slotIndex, int totalSlots, double width) =>
        totalSlots <= 1 ? width : (slotIndex / (double)(totalSlots - 1)) * width;
}
