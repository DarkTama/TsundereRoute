using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Settings;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WifiNetworkPresentationTests
{
    [Theory]
    [InlineData(-10, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(24, 1)]
    [InlineData(25, 2)]
    [InlineData(49, 2)]
    [InlineData(50, 3)]
    [InlineData(74, 3)]
    [InlineData(75, 4)]
    [InlineData(100, 4)]
    [InlineData(140, 4)]
    public void ToSignalBars_MapsPercentToFourBars(int percent, int expectedBars)
    {
        Assert.Equal(expectedBars, WifiNetworkPresentation.ToSignalBars(percent));
    }

    [Fact]
    public void MapRow_VisibleConnectedAndVisibleDisconnected()
    {
        WifiNetworksResponse response = new()
        {
            VisibilityUnavailable = false,
            Networks =
            [
                new VisibleWifiNetwork { Ssid = "Office_WiFi", SignalPercent = 82, HasProfile = true, Connected = true },
                new VisibleWifiNetwork { Ssid = "Home_WiFi", SignalPercent = 41, HasProfile = true, Connected = false }
            ]
        };

        WifiRowStatus connected = WifiNetworkPresentation.MapRow("Office_WiFi", response);
        Assert.Equal(WifiRowStatusKind.Visible, connected.Kind);
        Assert.True(connected.ShowSignal);
        Assert.False(connected.ShowNotInRange);
        Assert.True(connected.IsConnected);
        Assert.Equal(82, connected.SignalPercent);
        Assert.Equal("82%", connected.SignalPercentText);
        Assert.Equal(4, connected.SignalBars);

        WifiRowStatus visible = WifiNetworkPresentation.MapRow("Home_WiFi", response);
        Assert.Equal(WifiRowStatusKind.Visible, visible.Kind);
        Assert.True(visible.ShowSignal);
        Assert.False(visible.ShowNotInRange);
        Assert.False(visible.IsConnected);
        Assert.Equal(41, visible.SignalPercent);
        Assert.Equal("41%", visible.SignalPercentText);
        Assert.Equal(2, visible.SignalBars);
    }

    [Fact]
    public void MapRow_NotInRangeWhenVisibleScanHasNoMatch()
    {
        WifiNetworksResponse response = new()
        {
            VisibilityUnavailable = false,
            Networks =
            [
                new VisibleWifiNetwork { Ssid = "OtherNet", SignalPercent = 90 }
            ]
        };

        WifiRowStatus status = WifiNetworkPresentation.MapRow("Missing_WiFi", response);
        Assert.Equal(WifiRowStatusKind.NotInRange, status.Kind);
        Assert.False(status.ShowSignal);
        Assert.True(status.ShowNotInRange);
        Assert.False(status.IsConnected);
        Assert.Null(status.SignalPercent);
        Assert.Equal(0, status.SignalBars);
    }

    [Fact]
    public void MapRow_UnavailableWhenNullOrVisibilityUnavailable()
    {
        WifiRowStatus beforeScan = WifiNetworkPresentation.MapRow("Office_WiFi", null);
        Assert.Equal(WifiRowStatusKind.Unavailable, beforeScan.Kind);
        Assert.False(beforeScan.ShowSignal);
        Assert.False(beforeScan.ShowNotInRange);
        Assert.False(beforeScan.IsConnected);
        Assert.Null(WifiNetworkPresentation.GetUnavailableHintKey(null));

        WifiNetworksResponse denied = new()
        {
            VisibilityUnavailable = true,
            Reason = "location_denied"
        };
        WifiRowStatus deniedRow = WifiNetworkPresentation.MapRow("Office_WiFi", denied);
        Assert.Equal(WifiRowStatusKind.Unavailable, deniedRow.Kind);
        Assert.False(deniedRow.ShowSignal);
        Assert.False(deniedRow.ShowNotInRange);
        Assert.Equal("Settings.WifiSignalUnavailableLocation", WifiNetworkPresentation.GetUnavailableHintKey(denied));

        WifiNetworksResponse generic = new()
        {
            VisibilityUnavailable = true,
            Reason = "unavailable"
        };
        Assert.Equal("Settings.WifiSignalUnavailableGeneric", WifiNetworkPresentation.GetUnavailableHintKey(generic));
    }

    [Fact]
    public void BuildSuggestions_IncludesSignalForVisibleProfiles_AndOmitsExisting()
    {
        WifiNetworksResponse response = new()
        {
            VisibilityUnavailable = false,
            Networks =
            [
                new VisibleWifiNetwork { Ssid = "Cafe_WiFi", SignalPercent = 64, HasProfile = true },
                new VisibleWifiNetwork { Ssid = "Hotspot_5G", SignalPercent = 91, HasProfile = true, Connected = true }
            ]
        };

        IReadOnlyList<WifiSuggestionItem> items = WifiNetworkPresentation.BuildSuggestions(
            availableProfiles: ["AlreadyAdded", "OldHome", "Cafe_WiFi", "Hotspot_5G"],
            existingPrioritySsids: ["AlreadyAdded"],
            query: null,
            response: response);

        Assert.Equal(3, items.Count);
        Assert.Equal("Hotspot_5G", items[0].Ssid);
        Assert.Equal(91, items[0].SignalPercent);
        Assert.Equal("Hotspot_5G (91%)", items[0].DisplayText);

        Assert.Equal("Cafe_WiFi", items[1].Ssid);
        Assert.Equal(64, items[1].SignalPercent);

        Assert.Equal("OldHome", items[2].Ssid);
        Assert.Null(items[2].SignalPercent);
        Assert.Equal("OldHome", items[2].DisplayText);
    }
}
