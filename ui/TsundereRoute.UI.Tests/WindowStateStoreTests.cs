using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WindowStateStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _statePath;

    public WindowStateStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tr-widget-state-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _statePath = Path.Combine(_tempDir, "ui-state.json");
    }

    [Fact]
    public void SaveAndSaveWidgetState_PreserveEachOtherWithoutClobbering()
    {
        WindowStateStore store = new(_statePath);

        store.Save(new WindowBoundsState
        {
            X = 120,
            Y = 80,
            Width = 1040,
            Height = 680,
            IsMaximized = false
        });

        store.SaveWidgetState(new WidgetWindowState
        {
            X = -320,
            Y = 480,
            IsExpanded = true,
            OpacityPercent = 85,
            IsLocked = true,
            IsOpen = true
        });

        // MainWindow saving bounds again (with Widget == null) must preserve saved widget state.
        store.Save(new WindowBoundsState
        {
            X = 200,
            Y = 100,
            Width = 1100,
            Height = 700,
            IsMaximized = true
        });

        WindowBoundsState? loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(200, loaded.X);
        Assert.Equal(100, loaded.Y);
        Assert.Equal(1100, loaded.Width);
        Assert.Equal(700, loaded.Height);
        Assert.True(loaded.IsMaximized);

        WidgetWindowState? widget = store.LoadWidgetState();
        Assert.NotNull(widget);
        Assert.Equal(-320, widget.X);
        Assert.Equal(480, widget.Y);
        Assert.True(widget.IsExpanded);
        Assert.Equal(85, widget.OpacityPercent);
        Assert.True(widget.IsLocked);
        Assert.True(widget.IsOpen);
    }

    [Fact]
    public void SaveWidgetState_RoundTripsPinnedAndIgnoredTargetIds()
    {
        WindowStateStore store = new(_statePath);

        store.SaveWidgetState(new WidgetWindowState
        {
            X = 100,
            Y = 200,
            IsExpanded = false,
            OpacityPercent = 100,
            IsLocked = false,
            IsOpen = true,
            PinnedTargetIds = ["gateway", "1.1.1.1", "8.8.8.8"],
            IgnoredTargetIds = ["9.9.9.9"]
        });

        WidgetWindowState? loaded = store.LoadWidgetState();
        Assert.NotNull(loaded);
        Assert.NotNull(loaded.PinnedTargetIds);
        Assert.NotNull(loaded.IgnoredTargetIds);
        Assert.Equal(["gateway", "1.1.1.1", "8.8.8.8"], loaded.PinnedTargetIds.ToArray());
        Assert.Equal(["9.9.9.9"], loaded.IgnoredTargetIds.ToArray());
    }

    [Fact]
    public void LoadWidgetState_LegacyJsonWithoutTargetFields_DeserializesCleanly()
    {
        const string legacyJson = """
            {
              "x": 120,
              "y": 80,
              "width": 1040,
              "height": 680,
              "is_maximized": false,
              "widget": {
                "x": 1600,
                "y": 900,
                "is_expanded": true,
                "opacity_percent": 85,
                "is_locked": false,
                "is_open": true
              }
            }
            """;

        File.WriteAllText(_statePath, legacyJson);

        WindowStateStore store = new(_statePath);
        WidgetWindowState? loaded = store.LoadWidgetState();

        Assert.NotNull(loaded);
        Assert.Equal(1600, loaded.X);
        Assert.Equal(900, loaded.Y);
        Assert.True(loaded.IsExpanded);
        Assert.Equal(85, loaded.OpacityPercent);
        Assert.True(loaded.IsOpen);
        Assert.Null(loaded.PinnedTargetIds);
        Assert.Null(loaded.IgnoredTargetIds);
        Assert.True(store.LoadNotificationPreferences().HoldDuringFullscreen);
    }

    [Fact]
    public void NotificationPreferences_DefaultOn_RoundTrips_AndPreservedAcrossWindowBoundsSave()
    {
        WindowStateStore store = new(_statePath);

        Assert.True(store.LoadNotificationPreferences().HoldDuringFullscreen);

        store.UpdateNotificationPreferences(prefs => prefs with { HoldDuringFullscreen = false });
        Assert.False(store.LoadNotificationPreferences().HoldDuringFullscreen);

        // Saving window bounds without Notifications must preserve the saved preference.
        store.Save(new WindowBoundsState
        {
            X = 10,
            Y = 20,
            Width = 1000,
            Height = 700,
            IsMaximized = false
        });

        Assert.False(store.LoadNotificationPreferences().HoldDuringFullscreen);
    }

    [Fact]
    public void SaveAndSavePingTracerState_PreserveEachOtherAndDefaultToShowWifiSignal()
    {
        WindowStateStore store = new(_statePath);
        Assert.True(store.LoadPingTracerState().ShowWifiSignal);

        store.SavePingTracerState(new PingTracerUiState { ShowWifiSignal = false });
        store.Save(new WindowBoundsState
        {
            X = 50,
            Y = 60,
            Width = 900,
            Height = 600,
            IsMaximized = false
        });

        Assert.False(store.LoadPingTracerState().ShowWifiSignal);
        WindowBoundsState? bounds = store.Load();
        Assert.NotNull(bounds);
        Assert.Equal(50, bounds.X);
        Assert.NotNull(bounds.PingTracer);
        Assert.False(bounds.PingTracer.ShowWifiSignal);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception)
        {
            // Ignore temp cleanup errors in tests.
        }
    }
}
