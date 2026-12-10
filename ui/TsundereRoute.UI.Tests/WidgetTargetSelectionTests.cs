using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetTargetSelectionTests
{
    private static PingMonTargetStatus MakeTarget(
        string id,
        string? name = null,
        string? ip = null,
        string? display = null,
        int samples = 10,
        bool blocked = false,
        double lastMs = 12.5) =>
        new()
        {
            Id = id,
            Name = name ?? id,
            Ip = ip ?? string.Empty,
            Display = display ?? (string.IsNullOrWhiteSpace(ip) || string.Equals(name ?? id, ip, StringComparison.OrdinalIgnoreCase)
                ? (name ?? id)
                : $"{name ?? id} [{ip}]"),
            Samples = samples,
            Blocked = blocked,
            Stats = new PingMonStats { Sent = samples, Ok = blocked ? 0 : samples, LastMs = blocked ? -1 : lastMs }
        };

    [Fact]
    public void ResolvePinnedTargets_NothingSaved_PicksFirstNonGatewayWithSamplesAndNotBlocked()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway", ip: "192.168.1.1", samples: 20, blocked: false),
            MakeTarget("blocked.host", samples: 20, blocked: true),
            MakeTarget("pending.host", samples: 0, blocked: false),
            MakeTarget("1.1.1.1", samples: 15, blocked: false),
            MakeTarget("8.8.8.8", samples: 15, blocked: false)
        ];

        PinnedSelectionResult result = WidgetTargetSelection.ResolvePinnedTargets(null, targets);

        Assert.True(result.IsUsingDefault);
        Assert.False(result.SavedIdsChanged);
        Assert.Single(result.PinnedTargets);
        Assert.Equal("1.1.1.1", result.PinnedTargets[0].Id);
        Assert.Empty(result.CleanedSavedPinnedIds);
    }

    [Fact]
    public void ResolvePinnedTargets_EnforcesMaxOfFour()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1"),
            MakeTarget("8.8.8.8"),
            MakeTarget("9.9.9.9"),
            MakeTarget("4.2.2.1"),
            MakeTarget("google.com", ip: "142.250.4.100")
        ];

        string[] saved = ["gateway", "1.1.1.1", "8.8.8.8", "9.9.9.9", "4.2.2.1", "google.com"];

        PinnedSelectionResult result = WidgetTargetSelection.ResolvePinnedTargets(saved, targets);

        Assert.False(result.IsUsingDefault);
        Assert.True(result.SavedIdsChanged);
        Assert.Equal(WidgetTargetSelection.MaxPinnedTargets, result.PinnedTargets.Count);
        Assert.Equal(["gateway", "1.1.1.1", "8.8.8.8", "9.9.9.9"], result.PinnedTargets.Select(t => t.Id).ToArray());
    }

    [Fact]
    public void TogglePinned_RefusesFifthTargetWhenFourArePinned()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1"),
            MakeTarget("8.8.8.8"),
            MakeTarget("9.9.9.9"),
            MakeTarget("4.2.2.1")
        ];

        string[] fourPinned = ["gateway", "1.1.1.1", "8.8.8.8", "9.9.9.9"];

        IReadOnlyList<string> afterAttempt = WidgetTargetSelection.TogglePinned(fourPinned, targets, "4.2.2.1");

        Assert.Equal(4, afterAttempt.Count);
        Assert.DoesNotContain("4.2.2.1", afterAttempt);
        Assert.Equal(fourPinned, afterAttempt);
    }

    [Fact]
    public void ResolvePinnedTargets_RemovedTargetIsDroppedAutomatically()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1"),
            MakeTarget("9.9.9.9")
        ];

        string[] saved = ["1.1.1.1", "8.8.8.8", "9.9.9.9"];

        PinnedSelectionResult result = WidgetTargetSelection.ResolvePinnedTargets(saved, targets);

        Assert.False(result.IsUsingDefault);
        Assert.True(result.SavedIdsChanged);
        Assert.Equal(["1.1.1.1", "9.9.9.9"], result.PinnedTargets.Select(t => t.Id).ToArray());
        Assert.Equal(["1.1.1.1", "9.9.9.9"], result.CleanedSavedPinnedIds.ToArray());
    }

    [Fact]
    public void ResolvePinnedTargets_AllSavedTargetsRemoved_FallsBackToDefault()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1")
        ];

        string[] saved = ["removed.example"];

        PinnedSelectionResult result = WidgetTargetSelection.ResolvePinnedTargets(saved, targets);

        Assert.True(result.IsUsingDefault);
        Assert.True(result.SavedIdsChanged);
        Assert.Single(result.PinnedTargets);
        Assert.Equal("1.1.1.1", result.PinnedTargets[0].Id);
        Assert.Empty(result.CleanedSavedPinnedIds);
    }

    [Fact]
    public void ResolvePinnedTargets_OrderFollowsPingTracerOrder()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1"),
            MakeTarget("8.8.8.8"),
            MakeTarget("google.com", ip: "142.250.4.100")
        ];

        // Saved in reverse order; resolved order must follow Ping Tracer order.
        string[] saved = ["google.com", "8.8.8.8", "gateway"];

        PinnedSelectionResult result = WidgetTargetSelection.ResolvePinnedTargets(saved, targets);

        Assert.Equal(["gateway", "8.8.8.8", "google.com"], result.PinnedTargets.Select(t => t.Id).ToArray());
        Assert.Equal(["gateway", "8.8.8.8", "google.com"], result.CleanedSavedPinnedIds.ToArray());
    }

    [Fact]
    public void TogglePinned_FromDefault_AddsSecondTargetInPingTracerOrder()
    {
        List<PingMonTargetStatus> targets =
        [
            MakeTarget("gateway"),
            MakeTarget("1.1.1.1"),
            MakeTarget("8.8.8.8")
        ];

        // Default is 1.1.1.1; pinning gateway must place gateway first (Ping Tracer order).
        IReadOnlyList<string> next = WidgetTargetSelection.TogglePinned(null, targets, "gateway");

        Assert.Equal(["gateway", "1.1.1.1"], next.ToArray());
    }

    [Fact]
    public void FormatTargetLabel_MatchesPingTracerDisplayFormat()
    {
        PingMonTargetStatus withDisplay = MakeTarget("google.com", name: "google.com", ip: "142.250.4.100", display: "google.com [142.250.4.100]");
        Assert.Equal("google.com [142.250.4.100]", WidgetTargetSelection.FormatTargetLabel(withDisplay));

        PingMonTargetStatus noDisplayWithIp = new()
        {
            Id = "gateway",
            Name = "gateway",
            Ip = "192.168.1.1",
            Display = string.Empty
        };
        Assert.Equal("gateway [192.168.1.1]", WidgetTargetSelection.FormatTargetLabel(noDisplayWithIp));

        PingMonTargetStatus ipOnly = new()
        {
            Id = "1.1.1.1",
            Name = "1.1.1.1",
            Ip = "1.1.1.1",
            Display = string.Empty
        };
        Assert.Equal("1.1.1.1", WidgetTargetSelection.FormatTargetLabel(ipOnly));
    }

    [Fact]
    public void FormatTargetHostName_ShowsHostWithoutIp()
    {
        PingMonTargetStatus host = MakeTarget("instagram.com", name: "instagram.com", ip: "157.240.1.35", display: "instagram.com [157.240.1.35]");
        Assert.Equal("instagram.com", WidgetTargetSelection.FormatTargetHostName(host));
        Assert.Equal("instagram.com [157.240.1.35]", WidgetTargetSelection.FormatTargetLabel(host));
    }

    [Fact]
    public void FormatTargetHostName_IpTargetShowsIp()
    {
        PingMonTargetStatus ipTarget = new()
        {
            Id = "1.1.1.1",
            Name = "1.1.1.1",
            Ip = "1.1.1.1",
            Display = "1.1.1.1"
        };
        Assert.Equal("1.1.1.1", WidgetTargetSelection.FormatTargetHostName(ipTarget));
        Assert.Equal("1.1.1.1", WidgetTargetSelection.FormatTargetLabel(ipTarget));
    }

    [Fact]
    public void FormatTargetHostName_FallsBackToIpThenId()
    {
        PingMonTargetStatus noName = new() { Id = "gateway", Name = "", Ip = "192.168.1.1" };
        Assert.Equal("192.168.1.1", WidgetTargetSelection.FormatTargetHostName(noName));

        PingMonTargetStatus idOnly = new() { Id = "gateway", Name = " ", Ip = "" };
        Assert.Equal("gateway", WidgetTargetSelection.FormatTargetHostName(idOnly));
    }
}
