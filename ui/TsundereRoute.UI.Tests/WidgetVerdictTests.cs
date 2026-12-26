using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetVerdictTests
{
    private static WidgetTargetHealth T(string id, WidgetTargetHealthState state, bool gateway = false) =>
        new(id, id, gateway, state);

    private static Localizer En() => new(osCultureProvider: () => new System.Globalization.CultureInfo("en-US"));

    private static PingMonTargetStatus Target(string id, double lastMs, int samples = 5, ulong okTotal = 5, bool blocked = false) =>
        new()
        {
            Id = id,
            Name = id,
            Samples = samples,
            OkTotal = okTotal,
            Blocked = blocked,
            Stats = new PingMonStats { LastMs = lastMs, Sent = samples, Ok = (int)okTotal }
        };

    [Fact]
    public void Classify_UsesHighLimitDownRuleAndBlocked()
    {
        Assert.Equal(WidgetTargetHealthState.Ok, WidgetVerdict.Classify(Target("a", 99), false, 100));
        Assert.Equal(WidgetTargetHealthState.Ok, WidgetVerdict.Classify(Target("a", 100), false, 100));
        Assert.Equal(WidgetTargetHealthState.Slow, WidgetVerdict.Classify(Target("a", 101), false, 100));
        Assert.Equal(WidgetTargetHealthState.Down, WidgetVerdict.Classify(Target("a", -1), true, 100));
        // One lost probe is not a verdict.
        Assert.Equal(WidgetTargetHealthState.Unknown, WidgetVerdict.Classify(Target("a", -1), false, 100));
        // Never replied: unknown, not a problem.
        Assert.Equal(WidgetTargetHealthState.Unknown, WidgetVerdict.Classify(Target("a", -1, okTotal: 0), false, 100));
        Assert.Equal(WidgetTargetHealthState.Unknown, WidgetVerdict.Classify(Target("a", 500, blocked: true), true, 100));
    }

    [Fact]
    public void BuildHealth_SkipsIgnoredTargetsAndMarksGateway()
    {
        PingMonTargetStatus[] targets = [Target("gateway", 1), Target("x", 10), Target("y", 10)];
        IReadOnlyList<WidgetTargetHealth> health = WidgetVerdict.BuildHealth(targets, ["y"], _ => false, 100);

        Assert.Equal(2, health.Count);
        Assert.True(health[0].IsGateway);
        Assert.False(health[1].IsGateway);
    }

    [Fact]
    public void Evaluate_AllGood()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate(
            [T("gateway", WidgetTargetHealthState.Ok, true), T("a", WidgetTargetHealthState.Ok), T("b", WidgetTargetHealthState.Ok)],
            failoverActive: false, noActiveLink: false);

        Assert.Equal(WidgetVerdictKind.AllGood, result.Kind);
        Assert.Equal(WidgetVerdictSeverity.Good, result.Severity);
        Assert.False(result.HasProblems);
        Assert.Equal("All good. Gateway and 2 targets responding.", WidgetVerdict.FormatText(result, En()));
    }

    [Fact]
    public void Evaluate_NoData_StaysQuiet()
    {
        Assert.Equal(WidgetVerdictKind.None, WidgetVerdict.Evaluate([], false, false).Kind);
        Assert.Equal(
            WidgetVerdictKind.None,
            WidgetVerdict.Evaluate([T("a", WidgetTargetHealthState.Unknown)], false, false).Kind);
    }

    [Fact]
    public void Evaluate_Upstream_NamesSlowAndSilentDestinations()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate(
            [
                T("gateway", WidgetTargetHealthState.Ok, true),
                T("insta", WidgetTargetHealthState.Slow),
                T("x", WidgetTargetHealthState.Down)
            ],
            false, false);

        Assert.Equal(WidgetVerdictKind.Upstream, result.Kind);
        Assert.Equal(WidgetVerdictSeverity.Warning, result.Severity);
        Assert.Equal(2, result.Problems.Count);
        // Not replying is listed before slow.
        Assert.Equal("Gateway OK. x not replying, insta slow. Likely ISP/upstream.", WidgetVerdict.FormatText(result, En()));
    }

    [Fact]
    public void Evaluate_Upstream_ShowsAtMostTwoNamesThenCount()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate(
            [
                T("gateway", WidgetTargetHealthState.Ok, true),
                T("a", WidgetTargetHealthState.Slow),
                T("b", WidgetTargetHealthState.Slow),
                T("c", WidgetTargetHealthState.Slow),
                T("d", WidgetTargetHealthState.Slow)
            ],
            false, false);

        Assert.Equal(4, result.Problems.Count);
        Assert.Equal(
            "Gateway OK. a slow, b slow, +2 more. Likely ISP/upstream.",
            WidgetVerdict.FormatText(result, En()));
    }

    [Fact]
    public void Evaluate_LocalNetwork_WhenGatewayDown_EvenIfDestinationsAlsoFail()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate(
            [T("gateway", WidgetTargetHealthState.Down, true), T("a", WidgetTargetHealthState.Down)],
            failoverActive: false, noActiveLink: false);

        Assert.Equal(WidgetVerdictKind.LocalNetwork, result.Kind);
        Assert.Equal(WidgetVerdictSeverity.Bad, result.Severity);
        Assert.Contains("local network", WidgetVerdict.FormatText(result, En()));
    }

    [Fact]
    public void Evaluate_Failover_IsWarningUnlessGatewayIsDown()
    {
        WidgetVerdictResult plain = WidgetVerdict.Evaluate(
            [T("gateway", WidgetTargetHealthState.Ok, true), T("a", WidgetTargetHealthState.Ok)],
            failoverActive: true, noActiveLink: false);
        Assert.Equal(WidgetVerdictKind.Failover, plain.Kind);
        Assert.Equal(WidgetVerdictSeverity.Warning, plain.Severity);
        Assert.Equal("Cable failed. Using Wi-Fi.", WidgetVerdict.FormatText(plain, En()));

        WidgetVerdictResult withGatewayDown = WidgetVerdict.Evaluate(
            [T("gateway", WidgetTargetHealthState.Down, true)],
            failoverActive: true, noActiveLink: false);
        Assert.Equal(WidgetVerdictKind.LocalNetwork, withGatewayDown.Kind);
        Assert.Equal(WidgetVerdictSeverity.Bad, withGatewayDown.Severity);
        Assert.EndsWith("Using Wi-Fi.", WidgetVerdict.FormatText(withGatewayDown, En()));
    }

    [Fact]
    public void Evaluate_NoActiveLink_IsBad()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate([], failoverActive: false, noActiveLink: true);

        Assert.Equal(WidgetVerdictKind.NoLink, result.Kind);
        Assert.Equal(WidgetVerdictSeverity.Bad, result.Severity);
    }

    [Fact]
    public void Evaluate_SlowGatewayAlone_IsNotUpstreamAndNotAllGood()
    {
        WidgetVerdictResult result = WidgetVerdict.Evaluate(
            [T("gateway", WidgetTargetHealthState.Slow, true), T("a", WidgetTargetHealthState.Ok)],
            false, false);

        Assert.Equal(WidgetVerdictKind.None, result.Kind);
        Assert.Single(result.Problems);
    }

    [Fact]
    public void Texts_ExistInBothLanguages()
    {
        string[] keys =
        [
            "Widget.Verdict.Ok", "Widget.Verdict.OkGatewayOnly", "Widget.Verdict.OkNoGateway", "Widget.Verdict.Upstream",
            "Widget.Verdict.Slow", "Widget.Verdict.NoReply", "Widget.Verdict.More", "Widget.Verdict.Local",
            "Widget.Verdict.LocalFailover", "Widget.Verdict.Failover", "Widget.Verdict.NoLink"
        ];

        foreach (string key in keys)
        {
            Assert.True(StringCatalog.English.ContainsKey(key), key);
            Assert.True(StringCatalog.Indonesian.ContainsKey(key), key);
        }
    }

    [Fact]
    public void TryGetDown_FollowsThreeTimeoutRuleAndIgnoresHostsThatNeverReplied()
    {
        WidgetDownDetector detector = new();
        PingMonStatus status = new()
        {
            Running = true,
            Targets = [Target("a", -1, okTotal: 1), Target("never", -1, okTotal: 0)]
        };
        Dictionary<string, List<double[]>> delta = new()
        {
            ["a"] = [[1000, 5, 0], [2000, -1, 1], [3000, -1, 1], [4000, -1, 1]],
            ["never"] = [[1000, -1, 1], [2000, -1, 1], [3000, -1, 1], [4000, -1, 1]]
        };

        detector.ProcessPayload(status, delta);

        Assert.True(detector.TryGetDown("a", 10_000, out int seconds));
        Assert.Equal(8, seconds);
        Assert.False(detector.TryGetDown("never", 10_000, out _));
    }

    [Fact]
    public void GetTraceHost_UsesIpForGatewayAndNameOtherwise()
    {
        PingMonTargetStatus gateway = new() { Id = "gateway", Name = "gateway", Ip = "192.0.2.1" };
        PingMonTargetStatus site = new() { Id = "t1", Name = "example.com", Ip = "203.0.113.5" };
        PingMonTargetStatus ipOnly = new() { Id = "t2", Name = "", Ip = "198.51.100.7" };

        Assert.Equal("192.0.2.1", WidgetTargetSelection.GetTraceHost(gateway));
        Assert.Equal("example.com", WidgetTargetSelection.GetTraceHost(site));
        Assert.Equal("198.51.100.7", WidgetTargetSelection.GetTraceHost(ipOnly));
    }

    [Fact]
    public void TracerouteHandoff_KeepsHostUntilTaken()
    {
        TracerouteHandoffRequests requests = new();
        string? raised = null;
        requests.Requested += (_, host) => raised = host;

        requests.Request("  example.com ");
        requests.Request("   ");

        Assert.Equal("example.com", raised);
        Assert.Equal("example.com", requests.TakePending());
        Assert.Null(requests.TakePending());
    }

    [Fact]
    public void RingBuffer_KeepsTimestampsAndSparklineHitTestMatchesLayout()
    {
        LatencyRingBuffer buffer = new(4);
        for (int i = 1; i <= 6; i++)
        {
            buffer.Push(i * 10, i * 1000);
        }

        Assert.Equal(4, buffer.Count);
        Assert.Equal(3000, buffer.GetTimestamp(0));
        Assert.Equal(6000, buffer.GetTimestamp(3));
        buffer.Clear();
        buffer.Push(5);
        Assert.Equal(0, buffer.GetTimestamp(0));

        // 60 slots, 3 samples: they sit at the right edge.
        (int Index, double X)? hit = SparklineMapper.HitTest(pointerX: 100, width: 100, sampleCount: 3, slotCount: 60);
        Assert.Equal(2, hit!.Value.Index);
        Assert.Equal(100.0, hit.Value.X);
        hit = SparklineMapper.HitTest(0, 100, 3, 60);
        Assert.Equal(0, hit!.Value.Index);
        Assert.Null(SparklineMapper.HitTest(10, 100, 0, 60));
    }
}
