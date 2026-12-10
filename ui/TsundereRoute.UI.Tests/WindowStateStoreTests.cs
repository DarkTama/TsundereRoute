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
