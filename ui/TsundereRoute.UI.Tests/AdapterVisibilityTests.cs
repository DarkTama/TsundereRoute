using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Settings;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class AdapterVisibilityTests
{
    private static readonly AdapterInfo Ethernet = new() { Name = "Ethernet", Type = "ethernet" };
    private static readonly AdapterInfo WifiDirect = new() { Name = "Wi-Fi Direct", Virtual = true };
    private static readonly AdapterInfo BluetoothPan = new() { Name = "Bluetooth Network Connection", Virtual = true };
    private static readonly AdapterInfo TapAdapter = new() { Name = "OpenVPN TAP-Windows6", Virtual = true };
    private static readonly AdapterInfo HyperV = new() { Name = "vEthernet (Default Switch)", Virtual = true };

    [Fact]
    public void IsVisible_HidesVirtualAdaptersByDefault()
    {
        Assert.True(AdapterVisibility.IsVisible(Ethernet, showAll: false, "Ethernet", "Wi-Fi"));
        Assert.False(AdapterVisibility.IsVisible(WifiDirect, showAll: false, "Ethernet", "Wi-Fi"));
        Assert.False(AdapterVisibility.IsVisible(BluetoothPan, showAll: false, "Ethernet", "Wi-Fi"));
        Assert.False(AdapterVisibility.IsVisible(TapAdapter, showAll: false, "Ethernet", "Wi-Fi"));
        Assert.False(AdapterVisibility.IsVisible(HyperV, showAll: false, "Ethernet", "Wi-Fi"));
    }

    [Fact]
    public void IsVisible_ShowAllListsEverything()
    {
        Assert.True(AdapterVisibility.IsVisible(WifiDirect, showAll: true, "Ethernet", "Wi-Fi"));
        Assert.True(AdapterVisibility.IsVisible(HyperV, showAll: true, null, null));
    }

    [Fact]
    public void IsVisible_ConfiguredVirtualAdapterStaysVisible()
    {
        Assert.True(AdapterVisibility.IsVisible(HyperV, showAll: false, "vEthernet (Default Switch)", "Wi-Fi"));
        Assert.True(AdapterVisibility.IsVisible(TapAdapter, showAll: false, "Ethernet", "openvpn tap-windows6"));
        Assert.False(AdapterVisibility.IsVisible(HyperV, showAll: false, "Ethernet", "Wi-Fi"));
    }

    [Fact]
    public void IsVisible_EmptyConfiguredNamesDoNotMatchEverything()
    {
        AdapterInfo unnamed = new() { Name = "", Virtual = true };
        Assert.False(AdapterVisibility.IsVisible(WifiDirect, showAll: false, "", "   "));
        Assert.False(AdapterVisibility.IsVisible(unnamed, showAll: false, "", ""));
    }

    [Fact]
    public void Filter_KeepsOrderAndDropsHiddenVirtuals()
    {
        IReadOnlyList<AdapterInfo> all = [WifiDirect, Ethernet, HyperV, BluetoothPan];

        IReadOnlyList<AdapterInfo> hidden = AdapterVisibility.Filter(all, showAll: false, "Ethernet", "Wi-Fi");
        Assert.Equal(["Ethernet"], hidden.Select(a => a.Name).ToArray());

        IReadOnlyList<AdapterInfo> shown = AdapterVisibility.Filter(all, showAll: true, "Ethernet", "Wi-Fi");
        Assert.Equal(["Wi-Fi Direct", "Ethernet", "vEthernet (Default Switch)", "Bluetooth Network Connection"], shown.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void AdapterInfo_ReadsVirtualFlagFromJson()
    {
        AdapterInfo? parsed = System.Text.Json.JsonSerializer.Deserialize<AdapterInfo>(
            """{"name":"vEthernet (Default Switch)","type":"other","virtual":true}""");
        Assert.NotNull(parsed);
        Assert.True(parsed.Virtual);

        AdapterInfo? plain = System.Text.Json.JsonSerializer.Deserialize<AdapterInfo>("""{"name":"Ethernet","type":"ethernet"}""");
        Assert.NotNull(plain);
        Assert.False(plain.Virtual);
    }
}
