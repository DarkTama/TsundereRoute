using System.Text.Json;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class StartupRegistrationTests
{
    private const string Exe = @"C:\Program Files\TsundereRoute\ui\TsundereRoute.UI.exe";

    private sealed class FakeStore : IRunKeyStore
    {
        public Dictionary<string, string> Run { get; } = new();
        public Dictionary<string, byte[]> Approved { get; } = new();

        public string? GetRunValue(string name) => Run.GetValueOrDefault(name);
        public void SetRunValue(string name, string command) => Run[name] = command;
        public void DeleteRunValue(string name) => Run.Remove(name);
        public byte[]? GetApprovedValue(string name) => Approved.GetValueOrDefault(name);
        public void DeleteApprovedValue(string name) => Approved.Remove(name);
    }

    [Fact]
    public void EnableWritesQuotedTrayCommand_DisableRemovesIt()
    {
        FakeStore store = new();
        StartupRegistration startup = new(store, Exe);
        Assert.False(startup.IsEnabled);

        startup.Enable();
        Assert.Equal($"\"{Exe}\" --tray", store.Run["TsundereRoute"]);
        Assert.True(startup.IsEnabled);

        startup.Disable();
        Assert.Empty(store.Run);
        Assert.False(startup.IsEnabled);
    }

    [Theory]
    [InlineData(0x02, true)]
    [InlineData(0x06, true)]
    [InlineData(0x03, false)]
    [InlineData(0x07, false)]
    public void TaskManagerStateIsRespected(int firstByte, bool enabled)
    {
        FakeStore store = new();
        StartupRegistration startup = new(store, Exe);
        startup.Register();
        store.Approved["TsundereRoute"] = new byte[] { (byte)firstByte, 0, 0, 0 };

        Assert.Equal(enabled, startup.IsEnabled);
    }

    [Fact]
    public void RegisterKeepsTaskManagerChoice_EnableClearsIt()
    {
        FakeStore store = new();
        store.Approved["TsundereRoute"] = new byte[] { 0x03 };
        StartupRegistration startup = new(store, Exe);

        startup.Register();
        Assert.False(startup.IsEnabled);

        startup.Enable();
        Assert.True(startup.IsEnabled);
    }
}

public sealed class NotificationTests
{
    [Fact]
    public void BackendPayloadDeserializes()
    {
        BackendNotification? n = JsonSerializer.Deserialize<BackendNotification>(
            """{"kind":"wifi_roam_ask","title":"T","body":"B","action":"roam-wifi","action_label":"Connect","dismiss_label":"Not now","ssid":"Hotspot"}""");

        Assert.NotNull(n);
        Assert.Equal("wifi_roam_ask", n!.Kind);
        Assert.Equal("roam-wifi", n.Action);
        Assert.Equal("Connect", n.ActionLabel);
        Assert.Equal("Not now", n.DismissLabel);
        Assert.Equal("Hotspot", n.Ssid);
        Assert.Null(n.Quote);
    }

    [Theory]
    [InlineData("switch-to-secondary", "switch_secondary")]
    [InlineData("switch-to-primary", "switch_primary")]
    [InlineData("roam-wifi", "roam_wifi")]
    [InlineData("dismiss", "ignore")]
    [InlineData("open", null)]
    [InlineData(null, null)]
    public void ButtonsMapToApiCommands(string? action, string? command) =>
        Assert.Equal(command, NotificationActions.ToApiCommand(action));
}

public sealed class LaunchArgumentTests
{
    [Fact]
    public void TrayAndToastLaunchesStartHidden()
    {
        Assert.Equal(LaunchAction.TrayOnly, CommandLineOptions.Parse(new[] { "--tray" }).Action);
        Assert.Equal(LaunchAction.TrayOnly, CommandLineOptions.Parse(new[] { "----AppNotificationActivated:" }).Action);
    }

    [Theory]
    [InlineData("on", "on")]
    [InlineData("OFF", "off")]
    [InlineData("register", "register")]
    [InlineData("maybe", null)]
    public void AutostartCommandIsParsed(string value, string? expected) =>
        Assert.Equal(expected, CommandLineOptions.ParseAutostartCommand(new[] { "--autostart", value }));
}

public sealed class TrayPresentationTests
{
    private static readonly Localizer Loc = new(osCultureProvider: () => new System.Globalization.CultureInfo("en-US"));

    private static SummarySnapshot Summary(string primary, string secondary, string active, double latency = 12) => new()
    {
        PrimaryName = "Ethernet",
        SecondaryName = "Wi-Fi",
        PrimaryState = primary,
        SecondaryState = secondary,
        ActiveLink = active,
        LatencyMs = latency
    };

    [Theory]
    [InlineData("HEALTHY", "HEALTHY", "primary", TrayIconState.Ok, "Using Ethernet · 12 ms")]
    [InlineData("DEGRADED", "HEALTHY", "primary", TrayIconState.Failover, "Using Ethernet (degraded) · 12 ms")]
    [InlineData("DOWN", "HEALTHY", "secondary", TrayIconState.Failover, "Using Wi-Fi (failover) · 12 ms")]
    [InlineData("DOWN", "DISCONNECTED", "primary", TrayIconState.Down, "No connection")]
    [InlineData("UNKNOWN", "UNKNOWN", "primary", TrayIconState.Idle, "Starting…")]
    public void StatusFollowsLinkState(string primary, string secondary, string active, TrayIconState state, string status)
    {
        TrayPresentation p = TrayPresentation.Build(Summary(primary, secondary, active), connected: true, isAdmin: true, Loc);

        Assert.Equal(state, p.State);
        Assert.Equal(status, p.Status);
    }

    [Fact]
    public void TooltipNamesActiveNetworkAndIsCapped()
    {
        SummarySnapshot s = Summary("HEALTHY", "HEALTHY", "primary") with { ActiveSsid = "Home" };
        Assert.Equal("TsundereRoute: Ethernet (Home) · 12 ms", TrayPresentation.Build(s, true, true, Loc).Tooltip);

        SummarySnapshot longName = s with { PrimaryName = new string('x', 200) };
        Assert.Equal(TrayPresentation.MaxTooltipLength, TrayPresentation.Build(longName, true, true, Loc).Tooltip.Length);
    }

    [Fact]
    public void OfflineAndNotAdminAreReported()
    {
        TrayPresentation offline = TrayPresentation.Build(null, connected: false, isAdmin: true, Loc);
        Assert.Equal(TrayIconState.Idle, offline.State);
        Assert.Equal("Backend not running", offline.Status);

        TrayPresentation readOnly = TrayPresentation.Build(Summary("HEALTHY", "HEALTHY", "primary"), true, isAdmin: false, Loc);
        Assert.Equal("Monitoring only (not admin)", readOnly.Status);
    }
}
