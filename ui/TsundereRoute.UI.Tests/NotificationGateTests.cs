using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class NotificationGateTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(UserNotificationState.Busy)]
    [InlineData(UserNotificationState.RunningD3dFullScreen)]
    [InlineData(UserNotificationState.PresentationMode)]
    public void Submit_WhenBusyState_HoldsNotification(UserNotificationState busyState)
    {
        FakeStateProvider state = new(busyState);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        IReadOnlyList<BackendNotification> immediate = gate.Submit(Failover());

        Assert.Empty(immediate);
        Assert.True(gate.HasHeldNotifications);
        Assert.Equal(1, gate.HeldCount);
    }

    [Theory]
    [InlineData(UserNotificationState.AcceptsNotifications)]
    [InlineData(UserNotificationState.NotPresent)]
    [InlineData(UserNotificationState.QuietTime)]
    [InlineData(UserNotificationState.App)]
    public void Submit_WhenNotBusy_ShowsImmediately(UserNotificationState openState)
    {
        FakeStateProvider state = new(openState);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);
        BackendNotification incoming = Failover();

        IReadOnlyList<BackendNotification> immediate = gate.Submit(incoming);

        Assert.Single(immediate);
        Assert.Same(incoming, immediate[0]);
        Assert.False(gate.HasHeldNotifications);
    }

    [Fact]
    public void Submit_WhenHoldDisabled_ShowsImmediatelyEvenInFullScreen()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime)
        {
            HoldDuringFullscreen = false
        };
        BackendNotification incoming = Failover();

        IReadOnlyList<BackendNotification> immediate = gate.Submit(incoming);

        Assert.Single(immediate);
        Assert.Same(incoming, immediate[0]);
        Assert.Equal(0, state.QueryCount);
        Assert.False(gate.HasHeldNotifications);
    }

    [Fact]
    public void Poll_WhenQueueEmpty_DoesNotQueryShell()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        IReadOnlyList<BackendNotification> released = gate.Poll();

        Assert.Empty(released);
        Assert.Equal(0, state.QueryCount);
    }

    [Fact]
    public void Poll_StaysHeldWhileBusy_ThenReleasesSingleItemAsIs()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);
        BackendNotification original = new()
        {
            Kind = NotificationKinds.Failover,
            Title = "Switched to Wi-Fi",
            Body = "Ethernet stopped responding. Traffic now goes through Wi-Fi.",
            Quote = "Hmph!"
        };

        Assert.Empty(gate.Submit(original));
        Assert.Empty(gate.Poll());
        Assert.Equal(1, gate.HeldCount);

        state.Current = UserNotificationState.AcceptsNotifications;
        IReadOnlyList<BackendNotification> released = gate.Poll();

        Assert.Single(released);
        Assert.Same(original, released[0]);
        Assert.False(gate.HasHeldNotifications);
    }

    [Fact]
    public void Poll_WhenHoldTurnedOffWhileQueued_ReleasesImmediately()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);
        BackendNotification original = Failover();

        gate.Submit(original);
        Assert.Equal(1, gate.HeldCount);

        gate.HoldDuringFullscreen = false;
        IReadOnlyList<BackendNotification> released = gate.Poll();

        Assert.Single(released);
        Assert.Same(original, released[0]);
        Assert.False(gate.HasHeldNotifications);
    }

    [Fact]
    public void Summary_EnglishPlain_CountsByKindAndIncludesLatestState()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        gate.Submit(Failover());
        gate.Submit(Failover());

        state.Current = UserNotificationState.AcceptsNotifications;
        SummarySnapshot summarySnapshot = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };

        IReadOnlyList<BackendNotification> released = gate.Poll(summarySnapshot, tsundereQuotes: false);

        BackendNotification toast = Assert.Single(released);
        Assert.Equal(NotificationKinds.Summary, toast.Kind);
        Assert.Equal("While you were playing", toast.Title);
        Assert.Equal("2 failovers, back on Ethernet", toast.Body);
        Assert.Null(toast.Quote);
    }

    [Fact]
    public void Summary_EnglishMixedKindsAndTsundereVariant()
    {
        FakeStateProvider state = new(UserNotificationState.Busy);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        gate.Submit(Failover());
        gate.Submit(Recovered());
        gate.Submit(Failover());

        state.Current = UserNotificationState.AcceptsNotifications;
        SummarySnapshot summarySnapshot = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };

        IReadOnlyList<BackendNotification> released = gate.Poll(summarySnapshot, tsundereQuotes: true);

        BackendNotification toast = Assert.Single(released);
        Assert.Equal("While you were busy playing...", toast.Title);
        Assert.Equal("2 failovers, 1 recovery, now on Wi-Fi", toast.Body);
        Assert.False(string.IsNullOrWhiteSpace(toast.Quote));
    }

    [Fact]
    public void Summary_IndonesianPlainAndTsundereVariants()
    {
        FakeStateProvider state = new(UserNotificationState.PresentationMode);
        NotificationGate gate = new(state, CreateLocalizer("id"), () => BaseTime);

        gate.Submit(Failover());
        gate.Submit(Recovered());

        state.Current = UserNotificationState.AcceptsNotifications;
        SummarySnapshot snapshot = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };

        BackendNotification plain = Assert.Single(gate.Poll(snapshot, tsundereQuotes: false));
        Assert.Equal("Saat kamu bermain", plain.Title);
        Assert.Equal("1 failover, 1 pemulihan, kembali ke Ethernet", plain.Body);
        Assert.Null(plain.Quote);

        state.Current = UserNotificationState.RunningD3dFullScreen;
        gate.Submit(Failover());
        gate.Submit(Failover());

        state.Current = UserNotificationState.AcceptsNotifications;
        BackendNotification tsundere = Assert.Single(gate.Poll(snapshot, tsundereQuotes: true));
        Assert.Equal("Pas kamu asyik main tadi...", tsundere.Title);
        Assert.Equal("2 failover, kembali ke Ethernet", tsundere.Body);
        Assert.False(string.IsNullOrWhiteSpace(tsundere.Quote));
    }

    [Fact]
    public void Summary_WithoutSnapshot_FallsBackToLastHeldNotificationState()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        gate.Submit(Failover());
        gate.Submit(Recovered());

        state.Current = UserNotificationState.AcceptsNotifications;
        BackendNotification toast = Assert.Single(gate.Poll(currentSummary: null, tsundereQuotes: false));
        Assert.Equal("1 failover, 1 recovery, back on primary", toast.Body);
    }

    [Fact]
    public void QueueCap_DropsOldestItemsWhenExceeded()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime, maxQueueSize: 50);

        // First 5 are recoveries; next 50 are failovers -> all 5 recoveries should be evicted.
        for (int i = 0; i < 5; i++)
        {
            gate.Submit(Recovered());
        }

        for (int i = 0; i < 50; i++)
        {
            gate.Submit(Failover());
        }

        Assert.Equal(50, gate.HeldCount);

        state.Current = UserNotificationState.AcceptsNotifications;
        SummarySnapshot snapshot = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            SecondaryName = "Wi-Fi"
        };
        BackendNotification toast = Assert.Single(gate.Poll(snapshot, tsundereQuotes: false));
        Assert.Equal("50 failovers, now on Wi-Fi", toast.Body);
    }

    [Fact]
    public void ActionableNotifications_ShowOnlyLatestWhenRelevant_AndDoNotFoldIntoSummary()
    {
        DateTimeOffset clock = BaseTime;
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => clock);

        BackendNotification firstAsk = FailoverAsk("first");
        BackendNotification secondAsk = WifiRoamAsk("HotspotB");

        gate.Submit(firstAsk);
        clock = BaseTime.AddMinutes(3);
        gate.Submit(secondAsk);

        // Released 5 minutes after secondAsk (still within 10 minute relevance window).
        clock = BaseTime.AddMinutes(8);
        state.Current = UserNotificationState.AcceptsNotifications;

        IReadOnlyList<BackendNotification> released = gate.Poll();

        BackendNotification shown = Assert.Single(released);
        Assert.Same(secondAsk, shown);
    }

    [Fact]
    public void ActionableNotification_SkippedWhenOlderThanTenMinutes()
    {
        DateTimeOffset clock = BaseTime;
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => clock);

        gate.Submit(FailoverAsk("stale"));

        clock = BaseTime.AddMinutes(10).AddSeconds(1);
        state.Current = UserNotificationState.AcceptsNotifications;

        IReadOnlyList<BackendNotification> released = gate.Poll();

        Assert.Empty(released);
        Assert.False(gate.HasHeldNotifications);
    }

    [Fact]
    public void ActionableNotification_ExactlyTenMinutesOld_IsStillRelevant()
    {
        DateTimeOffset clock = BaseTime;
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => clock);
        BackendNotification ask = FailoverAsk("boundary");

        gate.Submit(ask);

        clock = BaseTime.AddMinutes(10);
        state.Current = UserNotificationState.AcceptsNotifications;

        BackendNotification shown = Assert.Single(gate.Poll());
        Assert.Same(ask, shown);
    }

    [Fact]
    public void MixedInformationalAndActionable_ShowsSummaryPlusFreshActionable_OrOnlySummaryWhenActionableStale()
    {
        DateTimeOffset clock = BaseTime;
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => clock);
        SummarySnapshot snapshot = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet"
        };

        // Scenario 1: 2 informational + 1 fresh actionable -> summary + latest actionable.
        BackendNotification freshAsk = FailoverAsk("fresh");
        gate.Submit(Failover());
        gate.Submit(Recovered());
        clock = BaseTime.AddMinutes(2);
        gate.Submit(freshAsk);

        clock = BaseTime.AddMinutes(5);
        state.Current = UserNotificationState.AcceptsNotifications;
        IReadOnlyList<BackendNotification> released = gate.Poll(snapshot, tsundereQuotes: false);

        Assert.Equal(2, released.Count);
        Assert.Equal(NotificationKinds.Summary, released[0].Kind);
        Assert.Equal("1 failover, 1 recovery, back on Ethernet", released[0].Body);
        Assert.Same(freshAsk, released[1]);

        // Scenario 2: stale actionable + 2 informational -> only summary.
        state.Current = UserNotificationState.RunningD3dFullScreen;
        clock = BaseTime.AddMinutes(20);
        gate.Submit(FailoverAsk("old"));
        clock = BaseTime.AddMinutes(32);
        gate.Submit(Failover());
        gate.Submit(Failover());

        state.Current = UserNotificationState.AcceptsNotifications;
        IReadOnlyList<BackendNotification> releasedAfterStale = gate.Poll(snapshot, tsundereQuotes: false);

        BackendNotification onlySummary = Assert.Single(releasedAfterStale);
        Assert.Equal(NotificationKinds.Summary, onlySummary.Kind);
        Assert.Equal("2 failovers, back on Ethernet", onlySummary.Body);
    }

    [Fact]
    public void Submit_AfterLeavingFullScreenWithPendingQueue_FlushesTogether()
    {
        FakeStateProvider state = new(UserNotificationState.RunningD3dFullScreen);
        NotificationGate gate = new(state, CreateLocalizer("en"), () => BaseTime);

        gate.Submit(Failover());

        // User exits game before the 5s poll ticks, and a recovery notification arrives.
        state.Current = UserNotificationState.AcceptsNotifications;
        SummarySnapshot snapshot = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet"
        };

        IReadOnlyList<BackendNotification> released = gate.Submit(Recovered(), snapshot, tsundereQuotes: false);

        BackendNotification summary = Assert.Single(released);
        Assert.Equal(NotificationKinds.Summary, summary.Kind);
        Assert.Equal("1 failover, 1 recovery, back on Ethernet", summary.Body);
        Assert.False(gate.HasHeldNotifications);
    }

    private static Localizer CreateLocalizer(string language)
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        localizer.SetLanguage(language);
        return localizer;
    }

    private static BackendNotification Failover() => new()
    {
        Kind = NotificationKinds.Failover,
        Title = "Switched to Wi-Fi",
        Body = "Ethernet stopped responding."
    };

    private static BackendNotification Recovered() => new()
    {
        Kind = NotificationKinds.Recovered,
        Title = "Ethernet is back",
        Body = "Traffic is going through Ethernet again."
    };

    private static BackendNotification FailoverAsk(string label) => new()
    {
        Kind = NotificationKinds.FailoverAsk,
        Title = $"Ethernet is down ({label})",
        Body = "Switch to Wi-Fi?",
        Action = "switch-to-secondary",
        ActionLabel = "Switch now",
        DismissLabel = "Not now"
    };

    private static BackendNotification WifiRoamAsk(string ssid) => new()
    {
        Kind = NotificationKinds.WifiRoamAsk,
        Title = "Wi-Fi is not responding",
        Body = $"Connect to '{ssid}' instead?",
        Action = "roam-wifi",
        ActionLabel = "Connect",
        DismissLabel = "Not now",
        Ssid = ssid
    };

    private sealed class FakeStateProvider(UserNotificationState initial) : IUserNotificationStateProvider
    {
        public UserNotificationState Current { get; set; } = initial;
        public int QueryCount { get; private set; }

        public UserNotificationState GetState()
        {
            QueryCount++;
            return Current;
        }
    }
}
