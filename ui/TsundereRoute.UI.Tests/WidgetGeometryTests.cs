using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class WidgetGeometryTests
{
    private static readonly PixelRect PrimaryMonitor = new(0, 0, 1920, 1040);
    private static readonly PixelRect LeftMonitor = new(-1920, 0, 1920, 1040);
    private static readonly PixelRect TopMonitor = new(0, -1080, 1920, 1080);

    [Fact]
    public void SnapToWorkAreaEdges_SnapsWithinThresholdOnAllFourEdges()
    {
        const int w = 240;
        const int h = 76;

        // Near left & top (within 16px)
        PixelPoint topLeft = WidgetGeometry.SnapToWorkAreaEdges(new PixelPoint(12, 16), w, h, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(0, 0), topLeft);

        // Near right & bottom (within 16px)
        PixelPoint bottomRight = WidgetGeometry.SnapToWorkAreaEdges(
            new PixelPoint(1920 - w - 10, 1040 - h - 15), w, h, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(1920 - w, 1040 - h), bottomRight);

        // Outside threshold (17px away from left and top) -> does not snap
        PixelPoint free = WidgetGeometry.SnapToWorkAreaEdges(new PixelPoint(17, 17), w, h, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(17, 17), free);
    }

    [Fact]
    public void SnapAndClamp_MultiMonitorWithNegativeCoordinates_SnapsOnLeftAndTopMonitors()
    {
        PixelRect[] monitors = [LeftMonitor, PrimaryMonitor, TopMonitor];
        const int w = 240;
        const int h = 76;

        // Near left edge of negative-X left monitor (-1920 + 10 = -1910)
        PixelPoint snappedLeft = WidgetGeometry.SnapAndClamp(
            new PixelPoint(-1910, 200), w, h, monitors, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(-1920, 200), snappedLeft);

        // Near right edge of negative-X left monitor (right edge is 0, so x = -240 - 12 = -252)
        PixelPoint snappedRightOfLeft = WidgetGeometry.SnapAndClamp(
            new PixelPoint(-252, 500), w, h, monitors, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(-240, 500), snappedRightOfLeft);

        // Near top edge of negative-Y top monitor (-1080 + 8 = -1072)
        PixelPoint snappedTop = WidgetGeometry.SnapAndClamp(
            new PixelPoint(400, -1072), w, h, monitors, PrimaryMonitor, 16);
        Assert.Equal(new PixelPoint(400, -1080), snappedTop);
    }

    [Fact]
    public void ClampToVisibleMonitor_UnpluggedMonitor_ClampsOntoNearestRemainingMonitor()
    {
        // Only PrimaryMonitor remains; widget used to be on LeftMonitor at (-800, 300)
        PixelRect[] remaining = [PrimaryMonitor];
        PixelPoint clamped = WidgetGeometry.ClampToVisibleMonitor(
            new PixelPoint(-800, 300), 240, 76, remaining, PrimaryMonitor);

        Assert.Equal(new PixelPoint(0, 300), clamped);
    }

    [Fact]
    public void ClampToVisibleMonitor_OffBottomRightAfterDpiIncrease_ClampsInsideWorkArea()
    {
        // Previously near bottom-right at 100% DPI (width 240, height 76) -> now 150% DPI (360 x 114)
        PixelPoint clamped = WidgetGeometry.ClampToVisibleMonitor(
            new PixelPoint(1680, 964), 360, 114, [PrimaryMonitor], PrimaryMonitor);

        Assert.Equal(new PixelPoint(1920 - 360, 1040 - 114), clamped);
    }

    [Fact]
    public void RestoreOrDefaultPosition_NoSavedPosition_DefaultsToBottomRightInset()
    {
        PixelPoint pos = WidgetGeometry.RestoreOrDefaultPosition(
            saved: null,
            width: 240,
            height: 76,
            workAreas: [PrimaryMonitor],
            primaryWorkArea: PrimaryMonitor,
            defaultEdgeMargin: 16);

        Assert.Equal(new PixelPoint(1920 - 240 - 16, 1040 - 76 - 16), pos);
    }

    [Fact]
    public void RestoreOrDefaultPosition_SavedNegativeMonitorStillConnected_PreservesPosition()
    {
        WidgetWindowState saved = new() { X = -1200, Y = 420, IsOpen = true };
        PixelPoint pos = WidgetGeometry.RestoreOrDefaultPosition(
            saved,
            width: 240,
            height: 76,
            workAreas: [LeftMonitor, PrimaryMonitor],
            primaryWorkArea: PrimaryMonitor);

        Assert.Equal(new PixelPoint(-1200, 420), pos);
    }

    [Fact]
    public void ScaleDipToPixels_HandlesStandardAndInvalidScales()
    {
        Assert.Equal(240, WidgetGeometry.ScaleDipToPixels(240, 1.0));
        Assert.Equal(300, WidgetGeometry.ScaleDipToPixels(240, 1.25));
        Assert.Equal(360, WidgetGeometry.ScaleDipToPixels(240, 1.5));
        Assert.Equal(240, WidgetGeometry.ScaleDipToPixels(240, 0));
        Assert.Equal(240, WidgetGeometry.ScaleDipToPixels(240, double.NaN));
    }

    [Fact]
    public void CalculateHeightDip_AdaptsToPinnedAlertsAndExpandedMode()
    {
        // Ping Tracer stopped (fallback) matches legacy compact and expanded heights.
        Assert.Equal(76.0, WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: false, extraPinnedCount: 0,
            visibleAlertCount: 0, hasAlertOverflow: false));
        Assert.Equal(108.0, WidgetGeometry.CalculateHeightDip(
            isExpanded: true, hasPrimaryHostLabel: false, extraPinnedCount: 0,
            visibleAlertCount: 0, hasAlertOverflow: false));

        // 1 pinned host (main row with label) vs 3 pinned hosts (main + 2 compact rows).
        double onePinned = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 0,
            visibleAlertCount: 0, hasAlertOverflow: false);
        double threePinned = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 0, hasAlertOverflow: false);
        double fourPinned = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 3,
            visibleAlertCount: 0, hasAlertOverflow: false);

        Assert.Equal(94.0, onePinned);
        Assert.Equal(142.0, threePinned);
        Assert.Equal(164.0, fourPinned);

        // Adding 1 alert, then 3 alerts + overflow increases height monotonically.
        double threePinnedOneAlert = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 1, hasAlertOverflow: false);
        double threePinnedThreeAlertsOverflow = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 3, hasAlertOverflow: true);

        Assert.Equal(173.0, threePinnedOneAlert);
        Assert.Equal(235.0, threePinnedThreeAlertsOverflow);

        // Expanded mode adds the base expanded height; the verdict line adds its measured height.
        double expandedWithStats = WidgetGeometry.CalculateHeightDip(
            isExpanded: true, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 1, hasAlertOverflow: false);
        Assert.Equal(threePinnedOneAlert + WidgetGeometry.ExpandedSectionBaseHeightDip, expandedWithStats);

        double withVerdict = WidgetGeometry.CalculateHeightDip(
            isExpanded: true, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 1, hasAlertOverflow: false, verdictLineHeightDip: 47.0);
        Assert.Equal(expandedWithStats + 47.0, withVerdict);

        // The verdict line is an expanded-only element.
        double compactWithVerdict = WidgetGeometry.CalculateHeightDip(
            isExpanded: false, hasPrimaryHostLabel: true, extraPinnedCount: 2,
            visibleAlertCount: 1, hasAlertOverflow: false, verdictLineHeightDip: 47.0);
        Assert.Equal(threePinnedOneAlert, compactWithVerdict);
    }

    [Fact]
    public void ClampToWorkArea_KeepsTopLeftAnchorAndShiftsUpOnlyWhenExceedingBottom()
    {
        // Plenty of space below: keeps exact top-left anchor when height grows from 94 to 173.
        PixelPoint staysAnchored = WidgetGeometry.ClampToWorkArea(
            new PixelPoint(500, 200), 240, 173, PrimaryMonitor);
        Assert.Equal(new PixelPoint(500, 200), staysAnchored);

        // Near bottom of monitor (workArea bottom = 1040): shifts up so bottom aligns with 1040.
        PixelPoint shiftedUp = WidgetGeometry.ClampToWorkArea(
            new PixelPoint(500, 950), 240, 173, PrimaryMonitor);
        Assert.Equal(new PixelPoint(500, 1040 - 173), shiftedUp);
    }
}
