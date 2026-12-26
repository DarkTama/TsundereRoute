using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetFullscreenGateTests
{
    private static readonly PixelRect Monitor1 = new(0, 0, 1920, 1080);
    private static readonly PixelRect Monitor2 = new(1920, 0, 2560, 1440);

    private static WidgetFullscreenInput Input(
        PixelRect window,
        long windowMonitor = 1,
        PixelRect? monitorBounds = null,
        long widgetMonitor = 1,
        bool ignored = false,
        bool maximizedWithCaption = false,
        bool hasForeground = true) =>
        new(hasForeground, ignored, windowMonitor, window, monitorBounds ?? Monitor1, maximizedWithCaption, widgetMonitor);

    [Fact]
    public void Fullscreen_OnSameMonitor_Hides()
    {
        WidgetFullscreenGate gate = new();
        Assert.True(gate.ShouldHide(true, Input(Monitor1), 0));
    }

    [Fact]
    public void BorderlessWindowLargerThanMonitor_CountsAsFullscreen()
    {
        WidgetFullscreenGate gate = new();
        Assert.True(gate.ShouldHide(true, Input(new PixelRect(-8, -8, 1936, 1096)), 0));
    }

    [Fact]
    public void FullscreenOnAnotherMonitor_DoesNotHide()
    {
        WidgetFullscreenGate gate = new();
        WidgetFullscreenInput input = Input(Monitor2, windowMonitor: 2, monitorBounds: Monitor2, widgetMonitor: 1);
        Assert.False(gate.ShouldHide(true, input, 0));
    }

    [Fact]
    public void WidgetMovedToThatMonitor_Hides()
    {
        WidgetFullscreenGate gate = new();
        WidgetFullscreenInput onOther = Input(Monitor2, windowMonitor: 2, monitorBounds: Monitor2, widgetMonitor: 1);
        Assert.False(gate.ShouldHide(true, onOther, 0));
        Assert.True(gate.ShouldHide(true, onOther with { WidgetMonitorId = 2 }, 0));
    }

    [Theory]
    [InlineData(0, 0, 1900, 1080)]
    [InlineData(0, 0, 1920, 1040)]
    [InlineData(100, 100, 800, 600)]
    public void WindowThatDoesNotCoverTheMonitor_DoesNotHide(int x, int y, int w, int h)
    {
        WidgetFullscreenGate gate = new();
        Assert.False(gate.ShouldHide(true, Input(new PixelRect(x, y, w, h)), 0));
    }

    [Fact]
    public void IgnoredWindowsMaximizedWindowsAndNoForeground_DoNotHide()
    {
        WidgetFullscreenGate gate = new();
        Assert.False(gate.ShouldHide(true, Input(Monitor1, ignored: true), 0));
        Assert.False(gate.ShouldHide(true, Input(Monitor1, maximizedWithCaption: true), 0));
        Assert.False(gate.ShouldHide(true, Input(Monitor1, hasForeground: false), 0));
    }

    [Fact]
    public void Disabled_NeverHides()
    {
        WidgetFullscreenGate gate = new();
        Assert.False(gate.ShouldHide(false, Input(Monitor1), 0));
    }

    [Fact]
    public void Failover_ShowsForFiveSecondsThenHidesAgain()
    {
        WidgetFullscreenGate gate = new();
        WidgetFullscreenInput full = Input(Monitor1);

        gate.UpdateAttention(false, false, 1_000);
        Assert.True(gate.ShouldHide(true, full, 1_500));

        gate.UpdateAttention(true, false, 2_000);
        Assert.False(gate.ShouldHide(true, full, 2_000));
        Assert.False(gate.ShouldHide(true, full, 6_999));
        Assert.Equal(1, gate.AttentionRemainingMs(6_999));
        Assert.True(gate.ShouldHide(true, full, 7_000));
        Assert.Null(gate.AttentionRemainingMs(7_000));

        // Staying in failover does not peek again.
        gate.UpdateAttention(true, false, 8_000);
        Assert.True(gate.ShouldHide(true, full, 8_000));
    }

    [Fact]
    public void AllLinksDown_Peeks_AndStartupStateDoesNot()
    {
        WidgetFullscreenGate gate = new();
        WidgetFullscreenInput full = Input(Monitor1);

        // Already down when the widget starts: only the baseline is recorded.
        gate.UpdateAttention(false, true, 0);
        Assert.True(gate.ShouldHide(true, full, 10));

        gate.UpdateAttention(false, false, 20_000);
        gate.UpdateAttention(false, true, 30_000);
        Assert.False(gate.ShouldHide(true, full, 34_000));
        Assert.True(gate.ShouldHide(true, full, 35_000));
    }

    [Theory]
    [InlineData("Progman", null, false, true)]
    [InlineData("WorkerW", null, false, true)]
    [InlineData("Shell_TrayWnd", null, false, true)]
    [InlineData("Shell_SecondaryTrayWnd", null, false, true)]
    [InlineData("UnrealWindow", "C:\\Windows\\System32\\LockApp.exe", false, true)]
    [InlineData("UnrealWindow", "C:\\Windows\\System32\\LogonUI.exe", false, true)]
    [InlineData("UnrealWindow", "C:\\Games\\game.exe", false, false)]
    [InlineData("UnrealWindow", "C:\\Games\\game.exe", true, true)]
    public void WindowFilter_IgnoresShellLockScreenAndOwnWindows(string cls, string? process, bool own, bool expected)
    {
        Assert.Equal(expected, WidgetFullscreenWindowFilter.IsIgnored(cls, process, own));
    }

    [Fact]
    public void IsAllLinksDown_ReadsActiveLinkAndStates()
    {
        Assert.False(WidgetFullscreenGate.IsAllLinksDown(null));
        Assert.True(WidgetFullscreenGate.IsAllLinksDown(new SummarySnapshot { ActiveLink = ActiveLinkKind.None }));
        Assert.True(WidgetFullscreenGate.IsAllLinksDown(new SummarySnapshot
        {
            ActiveLink = ActiveLinkKind.Primary,
            PrimaryState = ProbeStateKind.Down,
            SecondaryState = ProbeStateKind.Disconnected
        }));
        Assert.False(WidgetFullscreenGate.IsAllLinksDown(new SummarySnapshot
        {
            ActiveLink = ActiveLinkKind.Secondary,
            PrimaryState = ProbeStateKind.Down,
            SecondaryState = ProbeStateKind.Healthy
        }));
    }

    [Fact]
    public void State_DefaultsOffAndRoundTrips()
    {
        Assert.False(new WidgetWindowState().HideInFullscreen);
        string json = System.Text.Json.JsonSerializer.Serialize(new WidgetWindowState { HideInFullscreen = true });
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<WidgetWindowState>(json)!.HideInFullscreen);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<WidgetWindowState>("{\"x\":1}")!.HideInFullscreen);
    }
}
