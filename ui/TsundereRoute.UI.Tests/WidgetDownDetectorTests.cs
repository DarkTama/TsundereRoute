using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetDownDetectorTests
{
    private const int StatusOk = 0;
    private const int StatusTimeout = 1;
    private const int StatusBlocked = 2;

    private static PingMonTargetStatus MakeTarget(
        string id,
        ulong okTotal = 0,
        ulong failTotal = 0,
        bool blocked = false,
        int samples = 1,
        string? display = null) =>
        new()
        {
            Id = id,
            Name = id,
            Display = display ?? id,
            OkTotal = okTotal,
            FailTotal = failTotal,
            Blocked = blocked,
            Samples = samples,
            Stats = new PingMonStats
            {
                Sent = (int)(okTotal + failTotal),
                Ok = (int)okTotal,
                Failed = (int)failTotal,
                LastMs = okTotal > 0 && failTotal == 0 ? 10.0 : -1
            }
        };

    private static PingMonStatus MakeStatus(long nowMs, params PingMonTargetStatus[] targets) =>
        new()
        {
            Running = true,
            NowMs = nowMs,
            Targets = targets
        };

    private static Dictionary<string, List<double[]>> Delta(params (string Id, List<double[]> Samples)[] entries)
    {
        Dictionary<string, List<double[]>> map = new(StringComparer.Ordinal);
        foreach ((string id, List<double[]> samples) in entries)
        {
            map[id] = samples;
        }

        return map;
    }

    [Fact]
    public void NeverRepliedHost_IsNeverConsideredDown()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus silent = MakeTarget("silent.host", okTotal: 0, failTotal: 5, samples: 5);
        PingMonTargetStatus blocked = MakeTarget("blocked.host", okTotal: 0, failTotal: 5, blocked: true, samples: 5);

        detector.ProcessPayload(
            MakeStatus(5_000, silent, blocked),
            Delta(
                ("silent.host", [[1_000, -1, StatusTimeout], [2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]]),
                ("blocked.host", [[1_000, -1, StatusBlocked], [2_000, -1, StatusBlocked], [3_000, -1, StatusBlocked]])));

        WidgetAlertSummary alerts = detector.GetAlerts([silent, blocked], pinnedTargetIds: [], ignoredTargetIds: [], nowMs: 6_000);

        Assert.Empty(alerts.VisibleAlerts);
        Assert.Equal(0, alerts.TotalDownCount);
    }

    [Fact]
    public void HostGoesDown_OnlyAfterThirdConsecutiveLoss_AndRecoversOnNextReply()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus target = MakeTarget("8.8.8.8", okTotal: 1, failTotal: 0, samples: 1);

        // Initial OK reply establishes HasEverReplied.
        detector.ProcessPayload(
            MakeStatus(1_000, target),
            Delta(("8.8.8.8", [[1_000, 14.2, StatusOk]])));

        // Loss #1 and #2 -> NOT down yet.
        detector.ProcessPayload(
            MakeStatus(3_000, target),
            Delta(("8.8.8.8", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout]])));

        WidgetAlertSummary afterTwo = detector.GetAlerts([target], pinnedTargetIds: [], ignoredTargetIds: [], nowMs: 3_000);
        Assert.Empty(afterTwo.VisibleAlerts);

        // Loss #3 -> DOWN!
        detector.ProcessPayload(
            MakeStatus(4_000, target),
            Delta(("8.8.8.8", [[4_000, -1, StatusTimeout]])));

        WidgetAlertSummary afterThree = detector.GetAlerts([target], pinnedTargetIds: [], ignoredTargetIds: [], nowMs: 4_000);
        Assert.Single(afterThree.VisibleAlerts);
        Assert.Equal("8.8.8.8", afterThree.VisibleAlerts[0].TargetId);
        Assert.Equal(2_000, afterThree.VisibleAlerts[0].DownSinceMs);
        Assert.Equal(2, afterThree.VisibleAlerts[0].DownDurationSeconds);

        // Duration counts upward as time advances without new samples.
        WidgetAlertSummary later = detector.GetAlerts([target], pinnedTargetIds: [], ignoredTargetIds: [], nowMs: 12_000);
        Assert.Single(later.VisibleAlerts);
        Assert.Equal(10, later.VisibleAlerts[0].DownDurationSeconds);

        // Single OK reply clears the alert immediately.
        detector.ProcessPayload(
            MakeStatus(13_000, target),
            Delta(("8.8.8.8", [[13_000, 15.1, StatusOk]])));

        WidgetAlertSummary recovered = detector.GetAlerts([target], pinnedTargetIds: [], ignoredTargetIds: [], nowMs: 13_000);
        Assert.Empty(recovered.VisibleAlerts);
    }

    [Fact]
    public void NeverRepliedHost_StartsAlertingAfterFirstReply()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus target = MakeTarget("flaky.host", okTotal: 0, failTotal: 3, samples: 3);

        // 3 losses before ever replying -> not down.
        detector.ProcessPayload(
            MakeStatus(3_000, target),
            Delta(("flaky.host", [[1_000, -1, StatusTimeout], [2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout]])));
        Assert.Empty(detector.GetAlerts([target], [], [], 3_000).VisibleAlerts);

        // 1 successful reply -> now eligible.
        detector.ProcessPayload(
            MakeStatus(4_000, target),
            Delta(("flaky.host", [[4_000, 20.0, StatusOk]])));

        // Subsequent 3 consecutive losses -> now alerts!
        detector.ProcessPayload(
            MakeStatus(7_000, target),
            Delta(("flaky.host", [[5_000, -1, StatusTimeout], [6_000, -1, StatusTimeout], [7_000, -1, StatusTimeout]])));

        WidgetAlertSummary alerts = detector.GetAlerts([target], [], [], 7_000);
        Assert.Single(alerts.VisibleAlerts);
        Assert.Equal("flaky.host", alerts.VisibleAlerts[0].TargetId);
    }

    [Fact]
    public void IgnoredAndPinnedHosts_AreExcludedFromAlerts()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus pinned = MakeTarget("1.1.1.1", okTotal: 5);
        PingMonTargetStatus ignored = MakeTarget("8.8.8.8", okTotal: 5);
        PingMonTargetStatus visible = MakeTarget("9.9.9.9", okTotal: 5);

        detector.ProcessPayload(
            MakeStatus(4_000, pinned, ignored, visible),
            Delta(
                ("1.1.1.1", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]]),
                ("8.8.8.8", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]]),
                ("9.9.9.9", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]])));

        WidgetAlertSummary alerts = detector.GetAlerts(
            [pinned, ignored, visible],
            pinnedTargetIds: ["1.1.1.1"],
            ignoredTargetIds: ["8.8.8.8"],
            nowMs: 5_000);

        Assert.Single(alerts.VisibleAlerts);
        Assert.Equal("9.9.9.9", alerts.VisibleAlerts[0].TargetId);
        Assert.Equal(0, alerts.OverflowCount);
    }

    [Fact]
    public void AlertOrdering_LongestDownFirst_AndCapsAtThreeWithOverflowCount()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus t1 = MakeTarget("host1", okTotal: 5);
        PingMonTargetStatus t2 = MakeTarget("host2", okTotal: 5);
        PingMonTargetStatus t3 = MakeTarget("host3", okTotal: 5);
        PingMonTargetStatus t4 = MakeTarget("host4", okTotal: 5);
        PingMonTargetStatus t5 = MakeTarget("host5", okTotal: 5);

        // Down start times (earliest = longest down):
        // host3: 1000ms (longest)
        // host5: 2000ms (2nd)
        // host1: 3000ms (3rd)
        // host4: 4000ms (4th -> overflow)
        // host2: 5000ms (5th -> overflow)
        detector.ProcessPayload(
            MakeStatus(10_000, t1, t2, t3, t4, t5),
            Delta(
                ("host3", [[1_000, -1, StatusTimeout], [2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout]]),
                ("host5", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]]),
                ("host1", [[3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout], [5_000, -1, StatusTimeout]]),
                ("host4", [[4_000, -1, StatusTimeout], [5_000, -1, StatusTimeout], [6_000, -1, StatusTimeout]]),
                ("host2", [[5_000, -1, StatusTimeout], [6_000, -1, StatusTimeout], [7_000, -1, StatusTimeout]])));

        WidgetAlertSummary alerts = detector.GetAlerts([t1, t2, t3, t4, t5], [], [], nowMs: 11_000);

        Assert.Equal(5, alerts.TotalDownCount);
        Assert.Equal(WidgetDownDetector.MaxVisibleAlertRows, alerts.VisibleAlerts.Count);
        Assert.Equal(2, alerts.OverflowCount);
        Assert.Equal(["host3", "host5", "host1"], alerts.VisibleAlerts.Select(a => a.TargetId).ToArray());
        Assert.Equal([10, 9, 8], alerts.VisibleAlerts.Select(a => a.DownDurationSeconds).ToArray());
    }

    [Fact]
    public void StoppedPingMon_ClearsTrackedDownState()
    {
        WidgetDownDetector detector = new();
        PingMonTargetStatus t = MakeTarget("8.8.8.8", okTotal: 5);

        detector.ProcessPayload(
            MakeStatus(4_000, t),
            Delta(("8.8.8.8", [[2_000, -1, StatusTimeout], [3_000, -1, StatusTimeout], [4_000, -1, StatusTimeout]])));

        Assert.Single(detector.GetAlerts([t], [], [], 5_000).VisibleAlerts);

        // Ping Tracer stops -> detector resets.
        detector.ProcessPayload(new PingMonStatus { Running = false, Targets = [t] }, null);

        Assert.Empty(detector.GetAlerts([t], [], [], 6_000).VisibleAlerts);
    }
}
