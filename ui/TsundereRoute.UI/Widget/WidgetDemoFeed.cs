#if DEBUG
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Widget;

/// <summary>
/// Debug-only synthetic PingMon stream feed enabled via --widget-demo for visual
/// verification of down alerts, alert recovery, and never-replied host suppression
/// without modifying the live backend's Ping Tracer configuration.
/// </summary>
internal sealed class WidgetDemoFeed
{
    private const int StatusOk = 0;
    private const int StatusTimeout = 1;

    private readonly long _baseNowMs;
    private int _tick;

    private int _googleOkCount = 20;
    private int _googleFailCount;
    private int _silentFailCount = 20;

    public WidgetDemoFeed()
    {
        _baseNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    public PingMonStreamPayload NextPayload()
    {
        int tick = _tick++;
        long nowMs = _baseNowMs + tick * 1_000L;

        double gwRtt = 0.7 + (tick % 3) * 0.15;
        double cfRtt = 18.2 + Math.Sin(tick * 0.8) * 2.4;
        double g8Rtt = 15.9 + Math.Cos(tick * 0.7) * 1.8;

        // google.com starts healthy (tick 0), loses ticks 1..10 (down from tick 3..10), recovers tick 11+
        bool googleDown = tick is >= 1 and <= 10;
        double googleRtt = googleDown ? -1.0 : (20.4 + (tick % 4) * 0.6);
        int googleCode = googleDown ? StatusTimeout : StatusOk;
        if (googleDown)
        {
            _googleFailCount++;
        }
        else if (tick > 0)
        {
            _googleOkCount++;
        }

        // 192.0.2.1 never replies (OkTotal always 0) -> must never alert.
        if (tick > 0)
        {
            _silentFailCount++;
        }

        Dictionary<string, List<double[]>> delta = new(StringComparer.Ordinal);
        if (tick == 0)
        {
            delta["gateway"] = BuildInitialHistory(nowMs, 0.8, 0.2);
            delta["1.1.1.1"] = BuildInitialHistory(nowMs, 18.5, 2.5);
            delta["8.8.8.8"] = BuildInitialHistory(nowMs, 16.0, 1.8);
            delta["google.com"] = [[nowMs, 20.6, StatusOk]];
            delta["192.0.2.1"] = [[nowMs, -1, StatusTimeout]];
        }
        else
        {
            delta["gateway"] = [[nowMs, gwRtt, StatusOk]];
            delta["1.1.1.1"] = [[nowMs, cfRtt, StatusOk]];
            delta["8.8.8.8"] = [[nowMs, g8Rtt, StatusOk]];
            delta["google.com"] = [[nowMs, googleRtt, googleCode]];
            delta["192.0.2.1"] = [[nowMs, -1, StatusTimeout]];
        }

        int baseSamples = 20 + tick;
        PingMonTargetStatus[] targets =
        [
            new()
            {
                Id = "gateway",
                Name = "gateway",
                Ip = "192.168.1.1",
                Display = "gateway [192.168.1.1]",
                Samples = baseSamples,
                OkTotal = (ulong)baseSamples,
                LastStatus = "ok",
                Stats = new PingMonStats
                {
                    Sent = baseSamples,
                    Ok = baseSamples,
                    Failed = 0,
                    LossPct = 0.0,
                    LastMs = gwRtt,
                    AvgMs = 0.8,
                    MinMs = 0.5,
                    MaxMs = 1.4,
                    JitterMs = 0.2
                }
            },
            new()
            {
                Id = "1.1.1.1",
                Name = "1.1.1.1",
                Ip = "1.1.1.1",
                Display = "1.1.1.1",
                Samples = baseSamples,
                OkTotal = (ulong)baseSamples,
                LastStatus = "ok",
                Stats = new PingMonStats
                {
                    Sent = baseSamples,
                    Ok = baseSamples,
                    Failed = 0,
                    LossPct = 0.0,
                    LastMs = cfRtt,
                    AvgMs = 18.4,
                    MinMs = 15.1,
                    MaxMs = 22.8,
                    JitterMs = 1.4
                }
            },
            new()
            {
                Id = "8.8.8.8",
                Name = "8.8.8.8",
                Ip = "8.8.8.8",
                Display = "8.8.8.8",
                Samples = baseSamples,
                OkTotal = (ulong)baseSamples,
                LastStatus = "ok",
                Stats = new PingMonStats
                {
                    Sent = baseSamples,
                    Ok = baseSamples,
                    Failed = 0,
                    LossPct = 0.0,
                    LastMs = g8Rtt,
                    AvgMs = 16.0,
                    MinMs = 13.8,
                    MaxMs = 19.2,
                    JitterMs = 1.1
                }
            },
            new()
            {
                Id = "google.com",
                Name = "google.com",
                Ip = "142.250.4.138",
                Display = "google.com [142.250.4.138]",
                Samples = _googleOkCount + _googleFailCount,
                OkTotal = (ulong)_googleOkCount,
                FailTotal = (ulong)_googleFailCount,
                LastStatus = googleDown ? "timeout" : "ok",
                Stats = new PingMonStats
                {
                    Sent = _googleOkCount + _googleFailCount,
                    Ok = _googleOkCount,
                    Failed = _googleFailCount,
                    LossPct = (_googleOkCount + _googleFailCount) > 0
                        ? _googleFailCount * 100.0 / (_googleOkCount + _googleFailCount)
                        : 0.0,
                    LastMs = googleRtt,
                    AvgMs = 20.6,
                    MinMs = 18.9,
                    MaxMs = 24.1,
                    JitterMs = 1.3
                }
            },
            new()
            {
                Id = "192.0.2.1",
                Name = "192.0.2.1",
                Ip = "192.0.2.1",
                Display = "192.0.2.1",
                Samples = _silentFailCount,
                OkTotal = 0,
                FailTotal = (ulong)_silentFailCount,
                LastStatus = "timeout",
                Stats = new PingMonStats
                {
                    Sent = _silentFailCount,
                    Ok = 0,
                    Failed = _silentFailCount,
                    LossPct = 100.0,
                    LastMs = -1,
                    AvgMs = -1,
                    MinMs = -1,
                    MaxMs = -1,
                    JitterMs = -1
                }
            }
        ];

        return new PingMonStreamPayload
        {
            Delta = delta,
            Status = new PingMonStatus
            {
                Running = true,
                Gen = 1,
                NowMs = nowMs,
                Preset = "Demo",
                IntervalMs = 1000,
                TimeoutMs = 1000,
                Targets = targets
            }
        };
    }

    private static List<double[]> BuildInitialHistory(long nowMs, double baselineMs, double swingMs)
    {
        List<double[]> points = new(24);
        for (int i = 23; i >= 0; i--)
        {
            long ts = nowMs - i * 1_000L;
            double rtt = Math.Max(0.2, baselineMs + Math.Sin(i * 0.7) * swingMs + Math.Cos(i * 1.3) * (swingMs * 0.4));
            points.Add([ts, rtt, StatusOk]);
        }

        return points;
    }
}
#endif
