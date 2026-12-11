using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class DashboardLogicTests
{
    [Fact]
    public void BuildFailoverReason_ReturnsEmptyWhenPrimaryIsActive()
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        SummarySnapshot summary = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            Mode = LinkMode.Auto,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi",
            PrimaryState = ProbeStateKind.Healthy,
            SecondaryState = ProbeStateKind.Healthy
        };

        Assert.Equal(string.Empty, DashboardFormatting.BuildFailoverReason(localizer, summary));
    }

    [Fact]
    public void BuildFailoverReason_ExplainsStoppedRespondingAndForcedModes()
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));

        SummarySnapshot downPrimary = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            Mode = LinkMode.Auto,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi",
            PrimaryState = ProbeStateKind.Down,
            SecondaryState = ProbeStateKind.Healthy
        };

        string downReason = DashboardFormatting.BuildFailoverReason(localizer, downPrimary);
        Assert.Contains("Wi-Fi", downReason);
        Assert.Contains("Ethernet", downReason);
        Assert.Contains("stopped responding", downReason, StringComparison.OrdinalIgnoreCase);

        SummarySnapshot forced = downPrimary with
        {
            Mode = LinkMode.ForceSecondary,
            PrimaryState = ProbeStateKind.Healthy
        };

        string forcedReason = DashboardFormatting.BuildFailoverReason(localizer, forced);
        Assert.Contains("Wi-Fi", forcedReason);
        Assert.Contains("Force secondary", forcedReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ShouldShowPrimaryAction_HidesSwitchPrimaryInAutoMode()
    {
        Recommendation switchPrimary = new() { Action = "switch_primary", Target = "Ethernet" };
        Recommendation switchSecondary = new() { Action = "switch_secondary", Target = "Wi-Fi" };

        Assert.False(DashboardFormatting.ShouldShowPrimaryAction(LinkMode.Auto, switchPrimary));
        Assert.True(DashboardFormatting.ShouldShowPrimaryAction(LinkMode.ForceSecondary, switchPrimary));
        Assert.True(DashboardFormatting.ShouldShowPrimaryAction(LinkMode.Auto, switchSecondary));
        Assert.False(DashboardFormatting.ShouldShowPrimaryAction(LinkMode.Auto, null));
    }

    [Fact]
    public void EventListModel_OrdersNewestFirstAndCapsAtMax()
    {
        EventListModel model = new(maxEvents: 3);
        DateTimeOffset t0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        model.Update(
        [
            new EngineEvent { Id = 1, Timestamp = t0.AddSeconds(1), Message = "first" },
            new EngineEvent { Id = 2, Timestamp = t0.AddSeconds(3), Message = "third" },
            new EngineEvent { Id = 3, Timestamp = t0.AddSeconds(2), Message = "second" },
            new EngineEvent { Id = 4, Timestamp = t0.AddSeconds(3), Message = "fourth-same-ts-higher-id" }
        ]);

        Assert.Equal(3, model.Count);
        Assert.Equal(4, model.Events[0].Id);
        Assert.Equal(2, model.Events[1].Id);
        Assert.Equal(3, model.Events[2].Id);

        model.Clear();
        Assert.Empty(model.Events);
    }

    [Fact]
    public void EventListModel_UnchangedInput_EmitsNoCollectionNotifications()
    {
        EventListModel model = new(maxEvents: 5);
        DateTimeOffset t0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        EngineEvent[] initial =
        [
            new EngineEvent { Id = 1, Timestamp = t0.AddSeconds(1), Title = "a", Message = "one" },
            new EngineEvent { Id = 2, Timestamp = t0.AddSeconds(2), Title = "b", Message = "two" }
        ];

        model.Update(initial);

        List<NotifyCollectionChangedEventArgs> changes = [];
        model.Events.CollectionChanged += (_, args) => changes.Add(args);

        model.Update(
        [
            new EngineEvent { Id = 1, Timestamp = t0.AddSeconds(1), Title = "a", Message = "one" },
            new EngineEvent { Id = 2, Timestamp = t0.AddSeconds(2), Title = "b", Message = "two" }
        ]);

        Assert.Empty(changes);
    }

    [Fact]
    public void EventListModel_NewEvent_EmitsSingleInsertAtZeroWithoutReset()
    {
        EventListModel model = new(maxEvents: 5);
        DateTimeOffset t0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        EngineEvent ev1 = new() { Id = 1, Timestamp = t0.AddSeconds(1), Title = "a", Message = "one" };
        EngineEvent ev2 = new() { Id = 2, Timestamp = t0.AddSeconds(2), Title = "b", Message = "two" };
        model.Update([ev1, ev2]);

        List<NotifyCollectionChangedEventArgs> changes = [];
        model.Events.CollectionChanged += (_, args) => changes.Add(args);

        EngineEvent ev3 = new() { Id = 3, Timestamp = t0.AddSeconds(3), Title = "c", Message = "three" };
        model.Update([ev1, ev2, ev3]);

        NotifyCollectionChangedEventArgs change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Add, change.Action);
        Assert.Equal(0, change.NewStartingIndex);
        Assert.Equal([3L, 2L, 1L], model.Events.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void EventListModel_NewEventAtCap_EvictsOldestAndInsertsWithoutReset()
    {
        EventListModel model = new(maxEvents: 2);
        DateTimeOffset t0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        EngineEvent ev1 = new() { Id = 1, Timestamp = t0.AddSeconds(1), Title = "a" };
        EngineEvent ev2 = new() { Id = 2, Timestamp = t0.AddSeconds(2), Title = "b" };
        model.Update([ev1, ev2]);

        List<NotifyCollectionChangedEventArgs> changes = [];
        model.Events.CollectionChanged += (_, args) => changes.Add(args);

        EngineEvent ev3 = new() { Id = 3, Timestamp = t0.AddSeconds(3), Title = "c" };
        model.Update([ev1, ev2, ev3]);

        Assert.DoesNotContain(changes, c => c.Action == NotifyCollectionChangedAction.Reset);
        Assert.Contains(changes, c => c.Action == NotifyCollectionChangedAction.Remove);
        Assert.Contains(changes, c => c.Action == NotifyCollectionChangedAction.Add && c.NewStartingIndex == 0);
        Assert.Equal([3L, 2L], model.Events.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void EventListModel_ClearWhenEmpty_EmitsNoNotifications()
    {
        EventListModel model = new();
        List<NotifyCollectionChangedEventArgs> changes = [];
        model.Events.CollectionChanged += (_, args) => changes.Add(args);

        model.Clear();
        Assert.Empty(changes);
    }

    [Fact]
    public async Task ModeController_RevertsModeOnApiFailure()
    {
        FakeModeApiClient api = new();
        ModeController controller = new(api);
        controller.SyncFromSummary(LinkMode.Auto);

        api.NextResult = new SummarySnapshot { Mode = LinkMode.ForceSecondary };
        ModeChangeResult ok = await controller.SetModeAsync(LinkMode.ForceSecondary);
        Assert.True(ok.Succeeded);
        Assert.Equal(LinkMode.ForceSecondary, controller.CurrentMode);
        Assert.False(controller.IsPending);

        api.NextException = new ApiException(HttpStatusCode.InternalServerError, "route apply failed");
        ModeChangeResult fail = await controller.SetModeAsync(LinkMode.ForcePrimary);
        Assert.False(fail.Succeeded);
        Assert.Contains("route apply failed", fail.ErrorMessage);
        Assert.Equal(LinkMode.ForceSecondary, controller.CurrentMode);
        Assert.False(controller.IsPending);
    }

    private sealed class FakeModeApiClient : IApiClient
    {
        public SummarySnapshot? NextResult { get; set; }
        public Exception? NextException { get; set; }

        public Task<SummarySnapshot> SetModeAsync(string mode, CancellationToken ct = default)
        {
            if (NextException is not null)
            {
                Exception ex = NextException;
                NextException = null;
                throw ex;
            }

            return Task.FromResult(NextResult ?? new SummarySnapshot { Mode = mode });
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SummarySnapshot> GetSummaryAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EngineStatus> GetStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EngineStatus> SwitchModeAsync(string mode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ActionResponse> ExecuteActionAsync(string cmd, string? ssid = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AppConfig> GetConfigAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AppConfig> SaveConfigAsync(AppConfig config, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> GetWifiProfilesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WifiNetworksResponse> GetWifiNetworksAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WifiConnectResponse> ConnectWifiAsync(string? profile, string? ssid = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ClearEventsResponse> ClearEventsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> GetPingMonStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<double[]>> GetPingMonHistoryAsync(string target, long? sinceMs = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> StartPingMonAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> StopPingMonAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> GetPingMonConfigAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> SavePingMonConfigAsync(PingMonConfig config, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> SavePingMonPresetAsync(string name, IReadOnlyList<string>? targets = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> DeletePingMonPresetAsync(string name, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string> ExportPingMonCsvAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> StartTraceAsync(TraceStartRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> StopTraceAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> GetTraceStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<HistoryResponse> GetHistoryAsync(int days = 7, CancellationToken ct = default) => throw new NotImplementedException();
    }

    [Theory]
    [InlineData(-5, "0 s")]
    [InlineData(0, "0 s")]
    [InlineData(1, "1 s")]
    [InlineData(45, "45 s")]
    [InlineData(60, "1 m")]
    [InlineData(192, "3 m 12 s")]
    [InlineData(3600, "1 h")]
    [InlineData(3660, "1 h 1 m")]
    [InlineData(3605, "1 h 5 s")]
    [InlineData(3912, "1 h 5 m 12 s")]
    public void FormatDowntime_FormatsSecondsMinutesHours(long seconds, string expected)
    {
        Assert.Equal(expected, DashboardFormatting.FormatDowntime(seconds));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("direct", "vpn kantor", false)]
    [InlineData("vpn_fallback", "", false)]
    [InlineData("vpn_fallback", "   ", false)]
    [InlineData("vpn_fallback", "vpn kantor", true)]
    [InlineData("VPN_FALLBACK", "CloudflareWARP", true)]
    public void ShouldShowVpnBadge_RequiresVpnFallbackAndNonEmptyName(string? probeMode, string? vpnDetected, bool expected)
    {
        InterfaceStats? stats = probeMode is null
            ? null
            : new InterfaceStats { ProbeMode = probeMode, VpnDetected = vpnDetected ?? string.Empty };

        Assert.Equal(expected, DashboardFormatting.ShouldShowVpnBadge(stats));
    }

    [Fact]
    public void VpnBadgeTextAndLatencyLabels_FollowProbeModeAndLanguage()
    {
        Localizer loc = new(osCultureProvider: () => new CultureInfo("en-US"));
        InterfaceStats vpnStats = new() { ProbeMode = "vpn_fallback", VpnDetected = "vpn kantor" };
        InterfaceStats directStats = new() { ProbeMode = "direct", VpnDetected = string.Empty };

        Assert.Equal("VPN: vpn kantor", DashboardFormatting.GetVpnBadgeText(loc, vpnStats));
        Assert.Contains("vpn kantor", DashboardFormatting.GetVpnTooltipText(loc, vpnStats));
        Assert.Equal("Gateway latency (VPN)", DashboardFormatting.GetLinkLatencyLabel(loc, vpnStats));
        Assert.Equal("Gateway latency (VPN)", DashboardFormatting.GetHeroLatencyLabel(loc, vpnStats));

        Assert.Equal(string.Empty, DashboardFormatting.GetVpnBadgeText(loc, directStats));
        Assert.Equal(string.Empty, DashboardFormatting.GetVpnTooltipText(loc, directStats));
        Assert.Equal("Last latency", DashboardFormatting.GetLinkLatencyLabel(loc, directStats));
        Assert.Equal("Latency", DashboardFormatting.GetHeroLatencyLabel(loc, directStats));

        EngineStatus status = new() { Primary = directStats, Secondary = vpnStats };
        Assert.Same(vpnStats, DashboardFormatting.GetActiveLinkStats(new SummarySnapshot { ActiveLink = ActiveLinkKind.Secondary }, status));
        Assert.Same(directStats, DashboardFormatting.GetActiveLinkStats(new SummarySnapshot { ActiveLink = ActiveLinkKind.Primary }, status));
        Assert.Null(DashboardFormatting.GetActiveLinkStats(new SummarySnapshot { ActiveLink = ActiveLinkKind.None }, status));

        loc.SetLanguage("id");
        Assert.Equal("Latensi gateway (VPN)", DashboardFormatting.GetLinkLatencyLabel(loc, vpnStats));
        Assert.Equal("Latensi terakhir", DashboardFormatting.GetLinkLatencyLabel(loc, directStats));
    }
}
