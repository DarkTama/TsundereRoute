namespace TsundereRoute.UI.Core.Widget;

/// <summary>Helpers for the pingmon.high_ping_ms limit shared by the widget and Ping Tracer.</summary>
public static class HighPingThreshold
{
    public const int DefaultMs = 100;
    public const int MinMs = 20;
    public const int MaxMs = 2000;

    /// <summary>Clamps a configured limit into 20..2000. A zero or negative value falls back to the default.</summary>
    public static int Normalize(int valueMs)
    {
        if (valueMs <= 0)
        {
            return DefaultMs;
        }

        return Math.Clamp(valueMs, MinMs, MaxMs);
    }

    /// <summary>True when the latency is a valid sample strictly above the limit.</summary>
    public static bool IsHigh(double? latencyMs, int thresholdMs)
    {
        if (!latencyMs.HasValue)
        {
            return false;
        }

        double value = latencyMs.Value;
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
        {
            return false;
        }

        return value > thresholdMs;
    }
}
