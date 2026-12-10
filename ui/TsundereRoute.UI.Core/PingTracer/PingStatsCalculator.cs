namespace TsundereRoute.UI.Core.PingTracer;

public sealed record ComputedPingStats(
    int Sent,
    int Ok,
    int Failed,
    double LossPct,
    double CurrentMs,
    double AvgMs,
    double MinMs,
    double MaxMs,
    double JitterMs);

public static class PingStatsCalculator
{
    public static ComputedPingStats Compute(IReadOnlyList<PingSamplePoint> samples)
    {
        if (samples is null || samples.Count == 0)
        {
            return new ComputedPingStats(
                Sent: 0,
                Ok: 0,
                Failed: 0,
                LossPct: 0,
                CurrentMs: -1,
                AvgMs: -1,
                MinMs: -1,
                MaxMs: -1,
                JitterMs: -1);
        }

        int sent = samples.Count;
        int ok = 0;
        double sum = 0;
        double min = double.MaxValue;
        double max = double.MinValue;
        double jitterSum = 0;
        int jitterPairs = 0;
        double? prevOkLatency = null;

        for (int i = 0; i < samples.Count; i++)
        {
            PingSamplePoint s = samples[i];
            if (!s.IsSuccess)
            {
                continue;
            }

            ok++;
            sum += s.LatencyMs;
            if (s.LatencyMs < min)
            {
                min = s.LatencyMs;
            }

            if (s.LatencyMs > max)
            {
                max = s.LatencyMs;
            }

            if (prevOkLatency.HasValue)
            {
                jitterSum += Math.Abs(s.LatencyMs - prevOkLatency.Value);
                jitterPairs++;
            }

            prevOkLatency = s.LatencyMs;
        }

        int failed = sent - ok;
        double lossPct = (double)failed / sent * 100.0;
        PingSamplePoint latest = samples[^1];
        double currentMs = latest.IsSuccess ? latest.LatencyMs : -1;

        if (ok == 0)
        {
            return new ComputedPingStats(
                Sent: sent,
                Ok: 0,
                Failed: failed,
                LossPct: lossPct,
                CurrentMs: -1,
                AvgMs: -1,
                MinMs: -1,
                MaxMs: -1,
                JitterMs: -1);
        }

        return new ComputedPingStats(
            Sent: sent,
            Ok: ok,
            Failed: failed,
            LossPct: lossPct,
            CurrentMs: currentMs,
            AvgMs: sum / ok,
            MinMs: min,
            MaxMs: max,
            JitterMs: jitterPairs > 0 ? jitterSum / jitterPairs : -1);
    }
}
