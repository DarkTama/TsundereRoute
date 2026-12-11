using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetPresentationTests
{
    [Fact]
    public void FormatLinkLabel_WifiWithSsid_ShowsWifiAndSsid()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        SummarySnapshot summary = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi",
            ActiveSsid = "MyWifi"
        };

        Assert.Equal("Wi-Fi \u00B7 MyWifi", WidgetPresentation.FormatLinkLabel(summary, ConnectionState.Connected, en));
    }

    [Fact]
    public void FormatLinkLabel_WifiWithoutSsid_FallsBackToAdapterOrWifiKind()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));

        SummarySnapshot genericAdapter = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            SecondaryName = "Wi-Fi",
            ActiveSsid = ""
        };
        Assert.Equal("Wi-Fi", WidgetPresentation.FormatLinkLabel(genericAdapter, ConnectionState.Connected, en));

        SummarySnapshot customAdapter = new()
        {
            ActiveLink = ActiveLinkKind.Secondary,
            SecondaryName = "USB Wireless",
            ActiveSsid = ""
        };
        Assert.Equal("Wi-Fi \u00B7 USB Wireless", WidgetPresentation.FormatLinkLabel(customAdapter, ConnectionState.Connected, en));
    }

    [Fact]
    public void FormatLinkLabel_Cable_UsesLocalizedCableWord()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        SummarySnapshot summary = new()
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryName = "Ethernet",
            SecondaryName = "Wi-Fi"
        };

        Assert.Equal("Cable \u00B7 Ethernet", WidgetPresentation.FormatLinkLabel(summary, ConnectionState.Connected, en));
        Assert.Equal("Kabel \u00B7 Ethernet", WidgetPresentation.FormatLinkLabel(summary, ConnectionState.Connected, id));
    }

    [Fact]
    public void FormatLinkLabel_NoneAndOffline_ReturnLocalizedLabels()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        SummarySnapshot noneSummary = new()
        {
            ActiveLink = ActiveLinkKind.None
        };

        Assert.Equal("No active link", WidgetPresentation.FormatLinkLabel(noneSummary, ConnectionState.Connected, en));
        Assert.Equal("Tidak ada jalur aktif", WidgetPresentation.FormatLinkLabel(noneSummary, ConnectionState.Connected, id));
        Assert.Equal("Offline", WidgetPresentation.FormatLinkLabel(noneSummary, ConnectionState.BackendNotRunning, en));
        Assert.Equal("Offline", WidgetPresentation.FormatLinkLabel(null, ConnectionState.BackendNotRunning, en));
        Assert.Equal("Connecting...", WidgetPresentation.FormatLinkLabel(null, ConnectionState.Connecting, en));
    }

    [Fact]
    public void MapVisualState_CoversHealthyFailoverPendingDegradedDownAndOffline()
    {
        // Healthy primary
        WidgetVisualMapping healthy = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.Primary, PrimaryState = ProbeStateKind.Healthy },
            ConnectionState.Connected);
        Assert.Equal(WidgetVisualTone.Healthy, healthy.Tone);
        Assert.Equal(WidgetBadgeKind.None, healthy.Badge);
        Assert.False(healthy.IsAmberAccent);
        Assert.False(healthy.IsOffline);

        // Failover active on secondary -> amber + Failover badge
        WidgetVisualMapping failover = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.Secondary, SecondaryState = ProbeStateKind.Healthy },
            ConnectionState.Connected);
        Assert.Equal(WidgetVisualTone.Warning, failover.Tone);
        Assert.Equal(WidgetBadgeKind.Failover, failover.Badge);
        Assert.True(failover.IsAmberAccent);
        Assert.True(failover.IsFailoverActive);

        // Pending choice -> amber + AwaitingChoice badge
        WidgetVisualMapping pending = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.Primary, PrimaryState = ProbeStateKind.Down, Pending = true },
            ConnectionState.Connected);
        Assert.Equal(WidgetVisualTone.Warning, pending.Tone);
        Assert.Equal(WidgetBadgeKind.AwaitingChoice, pending.Badge);
        Assert.True(pending.IsAmberAccent);

        // Primary degraded -> warning tone, no failover badge
        WidgetVisualMapping degraded = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.Primary, PrimaryState = ProbeStateKind.Degraded },
            ConnectionState.Connected);
        Assert.Equal(WidgetVisualTone.Warning, degraded.Tone);
        Assert.Equal(WidgetBadgeKind.None, degraded.Badge);

        // Active link none or down -> Down tone
        WidgetVisualMapping down = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.None, PrimaryState = ProbeStateKind.Down, SecondaryState = ProbeStateKind.Down },
            ConnectionState.Connected);
        Assert.Equal(WidgetVisualTone.Down, down.Tone);
        Assert.Equal(WidgetBadgeKind.None, down.Badge);

        // Backend offline -> Offline tone
        WidgetVisualMapping offline = WidgetPresentation.MapVisualState(
            new SummarySnapshot { ActiveLink = ActiveLinkKind.Primary, PrimaryState = ProbeStateKind.Healthy },
            ConnectionState.BackendNotRunning);
        Assert.Equal(WidgetVisualTone.Offline, offline.Tone);
        Assert.True(offline.IsOffline);
    }

    [Fact]
    public void FormatLatencyNumber_FormatsAppropriately()
    {
        Assert.Equal("--", WidgetPresentation.FormatLatencyNumber(null, CultureInfo.InvariantCulture));
        Assert.Equal("--", WidgetPresentation.FormatLatencyNumber(-1, CultureInfo.InvariantCulture));
        Assert.Equal("0.0", WidgetPresentation.FormatLatencyNumber(0, CultureInfo.InvariantCulture));
        Assert.Equal("12.4", WidgetPresentation.FormatLatencyNumber(12.43, CultureInfo.InvariantCulture));
        Assert.Equal("142", WidgetPresentation.FormatLatencyNumber(142.3, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void FormatCompactTargetLatency_HandlesOkTimeoutAndNoSamples()
    {
        PingMonTargetStatus okTarget = new()
        {
            Id = "1.1.1.1",
            Samples = 5,
            Stats = new PingMonStats { Sent = 5, Ok = 5, LastMs = 14.6 }
        };
        (string okText, bool okTimeout) = WidgetPresentation.FormatCompactTargetLatency(okTarget, "ms", CultureInfo.InvariantCulture);
        Assert.Equal("14.6 ms", okText);
        Assert.False(okTimeout);

        PingMonTargetStatus timedOutTarget = new()
        {
            Id = "8.8.8.8",
            Samples = 5,
            Stats = new PingMonStats { Sent = 5, Ok = 4, Failed = 1, LastMs = -1 }
        };
        (string toText, bool isTimeout) = WidgetPresentation.FormatCompactTargetLatency(timedOutTarget, "ms", CultureInfo.InvariantCulture);
        Assert.Equal(WidgetPresentation.TimeoutDash, toText);
        Assert.True(isTimeout);

        PingMonTargetStatus pendingTarget = new()
        {
            Id = "9.9.9.9",
            Samples = 0,
            Stats = new PingMonStats { LastMs = -1 }
        };
        (string pendingText, bool pendingTimeout) = WidgetPresentation.FormatCompactTargetLatency(pendingTarget, "ms", CultureInfo.InvariantCulture);
        Assert.Equal("--", pendingText);
        Assert.False(pendingTimeout);
    }

    [Fact]
    public void FormatAlerts_LocalizesEnAndId()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        Assert.Equal("8.8.8.8 \u00B7 no reply 12 s", WidgetPresentation.FormatAlertFullText("8.8.8.8", 12, en));
        Assert.Equal(" \u00B7 no reply 12 s", WidgetPresentation.FormatAlertSuffix(12, en));
        Assert.Equal("+2 more", WidgetPresentation.FormatAlertOverflow(2, en));

        Assert.Equal("8.8.8.8 \u00B7 tidak ada balasan 12 dtk", WidgetPresentation.FormatAlertFullText("8.8.8.8", 12, id));
        Assert.Equal(" \u00B7 tidak ada balasan 12 dtk", WidgetPresentation.FormatAlertSuffix(12, id));
        Assert.Equal("+2 lainnya", WidgetPresentation.FormatAlertOverflow(2, id));
    }

    [Fact]
    public void MapVpnIndicator_ShowsOnlyWhenConnectedAndActiveLinkInVpnFallback()
    {
        Localizer en = new(osCultureProvider: () => new CultureInfo("en-US"));
        Localizer id = new(osCultureProvider: () => new CultureInfo("id-ID"));

        SummarySnapshot secondaryActive = new() { ActiveLink = ActiveLinkKind.Secondary };
        SummarySnapshot primaryActive = new() { ActiveLink = ActiveLinkKind.Primary };
        EngineStatus vpnOnSecondary = new()
        {
            Primary = new InterfaceStats { ProbeMode = "direct", VpnDetected = string.Empty },
            Secondary = new InterfaceStats { ProbeMode = "vpn_fallback", VpnDetected = "vpn kantor" }
        };

        WidgetVpnIndicator visible = WidgetPresentation.MapVpnIndicator(secondaryActive, vpnOnSecondary, ConnectionState.Connected, en);
        Assert.True(visible.IsVisible);
        Assert.Equal("VPN: vpn kantor", visible.TooltipText);

        WidgetVpnIndicator visibleId = WidgetPresentation.MapVpnIndicator(secondaryActive, vpnOnSecondary, ConnectionState.Connected, id);
        Assert.True(visibleId.IsVisible);
        Assert.Equal("VPN: vpn kantor", visibleId.TooltipText);

        // Target link is primary (direct), even though secondary is in vpn_fallback -> hidden
        WidgetVpnIndicator primaryDirect = WidgetPresentation.MapVpnIndicator(primaryActive, vpnOnSecondary, ConnectionState.Connected, en);
        Assert.False(primaryDirect.IsVisible);
        Assert.Equal(string.Empty, primaryDirect.TooltipText);

        // Offline -> hidden
        WidgetVpnIndicator offline = WidgetPresentation.MapVpnIndicator(secondaryActive, vpnOnSecondary, ConnectionState.BackendNotRunning, en);
        Assert.False(offline.IsVisible);

        // Empty VpnDetected -> hidden
        EngineStatus emptyVpn = new()
        {
            Secondary = new InterfaceStats { ProbeMode = "vpn_fallback", VpnDetected = " " }
        };
        Assert.False(WidgetPresentation.MapVpnIndicator(secondaryActive, emptyVpn, ConnectionState.Connected, en).IsVisible);
    }
}
