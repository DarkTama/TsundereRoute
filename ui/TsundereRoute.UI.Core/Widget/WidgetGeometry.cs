namespace TsundereRoute.UI.Core.Widget;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Math.Max(0, Width);
    public int Bottom => Y + Math.Max(0, Height);
    public int CenterX => X + Math.Max(0, Width) / 2;
    public int CenterY => Y + Math.Max(0, Height) / 2;
}

public readonly record struct PixelPoint(int X, int Y);

public static class WidgetGeometry
{
    public const int DefaultSnapDistanceDip = 16;
    public const int DefaultEdgeMarginDip = 16;

    public const double CompactWidthDip = 240.0;
    public const double BaseCompactHeightDip = 76.0;
    public const double PrimaryHostLabelExtraHeightDip = 18.0;
    public const double ExtraPinnedSectionTopMarginDip = 6.0;
    public const double CompactTargetRowHeightDip = 20.0;
    public const double CompactRowSpacingDip = 2.0;
    public const double AlertSectionHeaderHeightDip = 11.0;
    public const double AlertRowHeightDip = 20.0;
    public const double AlertOverflowRowHeightDip = 18.0;
    public const double ExpandedSectionBaseHeightDip = 88.0;
    public const double ExpandedSectionPingMonStatsHeightDip = 22.0;

    public static double CalculateHeightDip(
        bool isExpanded,
        bool hasPrimaryHostLabel,
        int extraPinnedCount,
        int visibleAlertCount,
        bool hasAlertOverflow,
        bool hasExpandedPingMonStats)
    {
        double height = BaseCompactHeightDip;

        if (hasPrimaryHostLabel)
        {
            height += PrimaryHostLabelExtraHeightDip;
        }

        int safeExtraPinned = Math.Max(0, extraPinnedCount);
        if (safeExtraPinned > 0)
        {
            height += ExtraPinnedSectionTopMarginDip
                + safeExtraPinned * CompactTargetRowHeightDip
                + (safeExtraPinned - 1) * CompactRowSpacingDip;
        }

        int safeAlerts = Math.Max(0, visibleAlertCount);
        if (safeAlerts > 0)
        {
            height += AlertSectionHeaderHeightDip
                + safeAlerts * AlertRowHeightDip
                + (safeAlerts - 1) * CompactRowSpacingDip;

            if (hasAlertOverflow)
            {
                height += AlertOverflowRowHeightDip;
            }
        }

        if (isExpanded)
        {
            height += ExpandedSectionBaseHeightDip;
            if (hasExpandedPingMonStats)
            {
                height += ExpandedSectionPingMonStatsHeightDip;
            }
        }

        return height;
    }

    public static int ScaleDipToPixels(double dip, double dpiScale)
    {
        double safeScale = dpiScale > 0 && !double.IsNaN(dpiScale) && !double.IsInfinity(dpiScale)
            ? dpiScale
            : 1.0;
        return Math.Max(1, (int)Math.Round(dip * safeScale, MidpointRounding.AwayFromZero));
    }

    public static PixelRect SelectMonitorWorkArea(
        PixelRect windowRect,
        IReadOnlyList<PixelRect> workAreas,
        PixelRect primaryWorkArea)
    {
        if (workAreas is null || workAreas.Count == 0)
        {
            return primaryWorkArea;
        }

        PixelRect bestIntersecting = primaryWorkArea;
        long bestIntersectionArea = 0;

        foreach (PixelRect area in workAreas)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            long overlapArea = GetIntersectionArea(windowRect, area);
            if (overlapArea > bestIntersectionArea)
            {
                bestIntersectionArea = overlapArea;
                bestIntersecting = area;
            }
        }

        if (bestIntersectionArea > 0)
        {
            return bestIntersecting;
        }

        // Window does not overlap any visible monitor (e.g. monitor was unplugged).
        // Pick the nearest visible work area by distance from window center to the work area.
        PixelRect nearest = primaryWorkArea;
        double bestDistanceSq = double.PositiveInfinity;
        int cx = windowRect.CenterX;
        int cy = windowRect.CenterY;

        foreach (PixelRect area in workAreas)
        {
            if (area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            double clampedX = Math.Clamp(cx, area.Left, area.Right);
            double clampedY = Math.Clamp(cy, area.Top, area.Bottom);
            double dx = cx - clampedX;
            double dy = cy - clampedY;
            double distSq = dx * dx + dy * dy;

            if (distSq < bestDistanceSq)
            {
                bestDistanceSq = distSq;
                nearest = area;
            }
        }

        return nearest;
    }

    public static PixelPoint ClampToWorkArea(PixelPoint position, int width, int height, PixelRect workArea)
    {
        int safeWidth = Math.Max(0, width);
        int safeHeight = Math.Max(0, height);

        int maxX = workArea.Left + Math.Max(0, workArea.Width - safeWidth);
        int maxY = workArea.Top + Math.Max(0, workArea.Height - safeHeight);

        int x = Math.Clamp(position.X, workArea.Left, maxX);
        int y = Math.Clamp(position.Y, workArea.Top, maxY);

        return new PixelPoint(x, y);
    }

    public static PixelPoint SnapToWorkAreaEdges(
        PixelPoint position,
        int width,
        int height,
        PixelRect workArea,
        int snapDistance = DefaultSnapDistanceDip)
    {
        int safeWidth = Math.Max(0, width);
        int safeHeight = Math.Max(0, height);
        int threshold = Math.Max(0, snapDistance);

        int x = position.X;
        int y = position.Y;

        int distLeft = Math.Abs(x - workArea.Left);
        int distRight = Math.Abs((x + safeWidth) - workArea.Right);
        if (distLeft <= threshold && distLeft <= distRight)
        {
            x = workArea.Left;
        }
        else if (distRight <= threshold)
        {
            x = workArea.Right - safeWidth;
        }

        int distTop = Math.Abs(y - workArea.Top);
        int distBottom = Math.Abs((y + safeHeight) - workArea.Bottom);
        if (distTop <= threshold && distTop <= distBottom)
        {
            y = workArea.Top;
        }
        else if (distBottom <= threshold)
        {
            y = workArea.Bottom - safeHeight;
        }

        return ClampToWorkArea(new PixelPoint(x, y), safeWidth, safeHeight, workArea);
    }

    public static PixelPoint SnapAndClamp(
        PixelPoint position,
        int width,
        int height,
        IReadOnlyList<PixelRect> workAreas,
        PixelRect primaryWorkArea,
        int snapDistance = DefaultSnapDistanceDip)
    {
        PixelRect windowRect = new(position.X, position.Y, width, height);
        PixelRect targetWorkArea = SelectMonitorWorkArea(windowRect, workAreas, primaryWorkArea);
        return SnapToWorkAreaEdges(position, width, height, targetWorkArea, snapDistance);
    }

    public static PixelPoint ClampToVisibleMonitor(
        PixelPoint position,
        int width,
        int height,
        IReadOnlyList<PixelRect> workAreas,
        PixelRect primaryWorkArea)
    {
        PixelRect windowRect = new(position.X, position.Y, width, height);
        PixelRect targetWorkArea = SelectMonitorWorkArea(windowRect, workAreas, primaryWorkArea);
        return ClampToWorkArea(position, width, height, targetWorkArea);
    }

    public static PixelPoint RestoreOrDefaultPosition(
        WidgetWindowState? saved,
        int width,
        int height,
        IReadOnlyList<PixelRect> workAreas,
        PixelRect primaryWorkArea,
        int defaultEdgeMargin = DefaultEdgeMarginDip)
    {
        if (saved is not null && saved.HasPosition)
        {
            PixelPoint requested = new(saved.X!.Value, saved.Y!.Value);
            return ClampToVisibleMonitor(requested, width, height, workAreas, primaryWorkArea);
        }

        int margin = Math.Max(0, defaultEdgeMargin);
        int defaultX = primaryWorkArea.Right - Math.Max(0, width) - margin;
        int defaultY = primaryWorkArea.Bottom - Math.Max(0, height) - margin;
        return ClampToWorkArea(new PixelPoint(defaultX, defaultY), width, height, primaryWorkArea);
    }

    private static long GetIntersectionArea(PixelRect a, PixelRect b)
    {
        int left = Math.Max(a.Left, b.Left);
        int right = Math.Min(a.Right, b.Right);
        int top = Math.Max(a.Top, b.Top);
        int bottom = Math.Min(a.Bottom, b.Bottom);

        if (right <= left || bottom <= top)
        {
            return 0;
        }

        return (long)(right - left) * (bottom - top);
    }
}
