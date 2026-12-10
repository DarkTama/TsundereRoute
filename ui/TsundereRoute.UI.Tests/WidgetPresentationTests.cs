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
}
