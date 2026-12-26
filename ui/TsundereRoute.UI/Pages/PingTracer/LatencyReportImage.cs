using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Helpers;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace TsundereRoute.UI.Pages.PingTracer;

/// <summary>Builds the report off screen and turns it into a fixed 1200x1200 PNG.</summary>
internal static class LatencyReportImage
{
    private const int ImageWidth = LatencyReportBuilder.CanvasSizePx;
    private const int ImageHeight = LatencyReportBuilder.CanvasSizePx;
    private const double Margin = 40;
    private const double ChartHeight = LatencyReportBuilder.ChartHeightPx;
    private const double WifiLaneHeight = LatencyReportBuilder.WifiLaneHeightPx;
    private const double StripHeight = LatencyReportBuilder.RtoStripHeightPx;
    private const double YAxisWidth = 58;

    internal sealed record Palette(
        SolidColorBrush Background,
        SolidColorBrush Plot,
        SolidColorBrush Ink,
        SolidColorBrush Muted,
        SolidColorBrush Grid,
        SolidColorBrush Line,
        SolidColorBrush Chip,
        SolidColorBrush Critical,
        Brush Caution,
        SolidColorBrush WifiSignal,
        SolidColorBrush WifiWarning,
        SolidColorBrush WifiCritical,
        SolidColorBrush VpnMarker,
        SolidColorBrush Band);

    internal static SolidColorBrush Hex(uint rgb) =>
        new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    internal static Palette PaletteFor(bool isDark)
    {
        SolidColorBrush critical = new(PingLatencyChart.ToColor(PingChartPalette.Critical(isDark)));
        Brush caution = StatusVisualHelper.GetHighPingBrush();
        SolidColorBrush wifiSignal = new(PingLatencyChart.ToColor(PingChartPalette.WifiSignal(isDark)));
        SolidColorBrush wifiWarning = isDark ? Hex(0xFCE100) : Hex(0x9D5D00);
        SolidColorBrush vpnMarker = isDark ? Hex(0x60A5FA) : Hex(0x2563EB);
        return isDark
            ? new(Hex(0x202020), Hex(0x272727), Hex(0xFFFFFF), Hex(0xB8B8B8), Hex(0x383838), Hex(0x3A3A3A), Hex(0x2C2C2C), critical, caution, wifiSignal, wifiWarning, critical, vpnMarker, Hex(0x8B8BD6))
            : new(Hex(0xFFFFFF), Hex(0xFAFAFA), Hex(0x1A1A1A), Hex(0x5C5C5C), Hex(0xE8E8E8), Hex(0xE0E0E0), Hex(0xF4F4F4), critical, caution, wifiSignal, wifiWarning, critical, vpnMarker, Hex(0x7C7CC9));
    }

    /// <param name="host">An off-screen canvas in the live tree; XAML only renders attached elements.</param>
    public static async Task<InMemoryRandomAccessStream> RenderPngAsync(
        Canvas host,
        LatencyReport report,
        PingChartScene scene,
        bool isDark,
        Func<int, int, LatencyReport>? rebuildReport = null)
    {
        BitmapImage logo = await LoadLogoAsync();

        Palette palette = PaletteFor(isDark);
        Grid view = BuildWithinSquareBudget(report, scene, palette, logo, rebuildReport);
        return await RenderViewAsync(host, view, ImageWidth, ImageHeight, isDark);
    }

    /// <summary>Puts an off-screen view into the live tree, renders it and encodes a PNG of the given size.</summary>
    internal static async Task<InMemoryRandomAccessStream> RenderViewAsync(
        Canvas host,
        Grid view,
        int width,
        int height,
        bool isDark)
    {
        view.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        TaskCompletionSource loaded = new();
        view.Loaded += (_, _) => loaded.TrySetResult();
        Canvas.SetLeft(view, -20000);
        host.Children.Add(view);
        try
        {
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            view.UpdateLayout();
            // One more pass so shapes and the logo are on the composition tree.
            await Task.Delay(100);

            RenderTargetBitmap bitmap = await RenderBitmapWithRetryAsync(view);
            byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
            return await EncodeAsync(pixels, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, width, height);
        }
        finally
        {
            host.Children.Remove(view);
        }
    }

    internal static async Task<BitmapImage> LoadLogoAsync()
    {
        BitmapImage logo = new();
        using (FileStream file = File.OpenRead(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")))
        using (IRandomAccessStream stream = file.AsRandomAccessStream())
        {
            await logo.SetSourceAsync(stream);
        }

        return logo;
    }

    private static Grid BuildWithinSquareBudget(
        LatencyReport initialReport,
        PingChartScene scene,
        Palette palette,
        BitmapImage logo,
        Func<int, int, LatencyReport>? rebuildReport)
    {
        LatencyReport current = initialReport;
        int sigCap = current.LayoutPlan?.MaxSignificantRows ?? current.Events.Count;
        int hostCap = current.LayoutPlan?.MaxHostRows ?? (current.HostSummaryRows?.Count ?? 0);

        for (int attempt = 0; attempt < 30; attempt++)
        {
            (Grid root, StackPanel page, StackPanel footerArea, StackPanel eventsPanel, StackPanel? hostPanel) =
                Build(current, scene, palette, logo);

            root.Measure(new Size(ImageWidth, double.PositiveInfinity));
            double totalHeight = page.DesiredSize.Height + footerArea.DesiredSize.Height;
            if (totalHeight <= ImageHeight)
            {
                return root;
            }

            if (rebuildReport is not null)
            {
                if (sigCap > 0)
                {
                    sigCap--;
                    current = rebuildReport(sigCap, hostCap);
                    continue;
                }
                if (hostCap > 0)
                {
                    hostCap--;
                    current = rebuildReport(sigCap, hostCap);
                    continue;
                }
            }

            // Fallback trim directly from XAML panels if no rebuild delegate was provided.
            while (totalHeight > ImageHeight && current.Events.Count > 0 && eventsPanel.Children.Count > 1)
            {
                eventsPanel.Children.RemoveAt(1);
                root.Measure(new Size(ImageWidth, double.PositiveInfinity));
                totalHeight = page.DesiredSize.Height + footerArea.DesiredSize.Height;
            }
            while (totalHeight > ImageHeight && hostPanel is not null && hostPanel.Children.Count > 3)
            {
                hostPanel.Children.RemoveAt(3);
                root.Measure(new Size(ImageWidth, double.PositiveInfinity));
                totalHeight = page.DesiredSize.Height + footerArea.DesiredSize.Height;
            }

            return root;
        }

        return Build(current, scene, palette, logo).Root;
    }

    private static async Task<RenderTargetBitmap> RenderBitmapWithRetryAsync(FrameworkElement view)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                RenderTargetBitmap bitmap = new();
                await bitmap.RenderAsync(view);
                if (bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
                {
                    return bitmap;
                }

                if (attempt == 1)
                {
                    throw new InvalidOperationException("Nothing was rendered.");
                }
            }
            catch when (attempt == 0)
            {
                // First RenderAsync can fail before the visual tree finishes composing; wait one more frame and retry.
            }

            await Task.Delay(100);
            view.UpdateLayout();
        }

        throw new InvalidOperationException("Nothing was rendered.");
    }

    private static async Task<InMemoryRandomAccessStream> EncodeAsync(byte[] pixels, uint width, uint height, int targetWidth, int targetHeight)
    {
        InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
        // The render follows the display scale; the output PNG has the requested size.
        if (width != targetWidth || height != targetHeight)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)targetWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)targetHeight;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        output.Seek(0);
        return output;
    }

    private static (Grid Root, StackPanel Page, StackPanel FooterArea, StackPanel EventsPanel, StackPanel? HostPanel) Build(
        LatencyReport report,
        PingChartScene scene,
        Palette p,
        BitmapImage logo)
    {
        StackPanel page = new() { Margin = new Thickness(Margin, 22, Margin, 8), Spacing = 12, VerticalAlignment = VerticalAlignment.Top };

        Grid header = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
        header.ColumnSpacing = 12;
        Add(header, new Image { Source = logo, Width = 48, Height = 48 }, 0);
        StackPanel titles = new() { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Text(report.Title, 26, p.Ink, bold: true));
        titles.Children.Add(Text(report.Subtitle, 16, p.Muted));
        Add(header, titles, 1);
        StackPanel brand = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock brandName = Text(report.Brand, 16, p.Ink, bold: true);
        brandName.HorizontalAlignment = HorizontalAlignment.Right;
        TextBlock pageName = Text(report.PageName, 14, p.Muted);
        pageName.HorizontalAlignment = HorizontalAlignment.Right;
        brand.Children.Add(brandName);
        brand.Children.Add(pageName);
        Add(header, brand, 2);
        page.Children.Add(header);
        page.Children.Add(Divider(p));

        Grid chips = Columns(report.Chips.Select(_ => new GridLength(1, GridUnitType.Star)).ToArray());
        chips.ColumnSpacing = 12;
        for (int i = 0; i < report.Chips.Count; i++)
        {
            ReportChip chip = report.Chips[i];
            StackPanel content = new();
            content.Children.Add(Text(chip.Label, 12, p.Muted));
            content.Children.Add(Text(chip.Value, 16, chip.IsCritical ? p.Critical : p.Ink, bold: true));
            Add(chips, new Border
            {
                Background = p.Chip,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 5, 12, 6),
                Child = content
            }, i);
        }

        page.Children.Add(chips);

        WrapRow legend = new() { ColumnGap = 18, RowGap = 4 };
        ChartTargetSeries? focus = scene.FocusedId is null
            ? null
            : scene.Series.FirstOrDefault(t => t.Id == scene.FocusedId);
        foreach (ChartTargetSeries target in scene.Series)
        {
            StackPanel item = LegendItem(
                new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(target.Color) },
                target.DisplayName,
                p);
            item.Opacity = focus is not null && focus.Id != target.Id ? 0.45 : 1.0;
            legend.Children.Add(item);
        }

        if (scene.ViewMode == PingChartViewMode.Summary)
        {
            legend.Children.Add(LegendItem(
                new Rectangle { Width = 14, Height = 2, Fill = p.Ink },
                report.MedianLegend ?? string.Empty,
                p));
            legend.Children.Add(LegendItem(
                new Rectangle { Width = 14, Height = 8, Fill = p.Band, Opacity = 0.45 },
                report.RangeLegend ?? string.Empty,
                p));
        }

        bool hasWifi = scene.WifiSignalSegments is { Count: > 0 };
        if (hasWifi && !string.IsNullOrEmpty(report.WifiSignalLegend))
        {
            legend.Children.Add(LegendItem(
                PingLatencyChart.CreateSignalAreaMarker(p.WifiSignal),
                report.WifiSignalLegend,
                p));
        }

        PingYScale scale = PingNiceAxis.ComputeDataScale(scene.Series.SelectMany(t => t.Samples
            .Where(x => x.TimestampMs >= scene.StartMs && x.TimestampMs <= scene.EndMs)));
        if (scale.Contains(scene.HighPingMs))
        {
            legend.Children.Add(LegendItem(
                new Rectangle { Width = 10, Height = 10, Fill = p.Caution, Opacity = 0.5 },
                report.AboveLimitLegend,
                p));
        }

        legend.Children.Add(LegendItem(
            new Rectangle { Width = 10, Height = 10, Fill = p.Critical, RadiusX = 2, RadiusY = 2 },
            report.RtoLegend,
            p));
        page.Children.Add(legend);

        double plotWidth = ImageWidth - 2 * Margin - YAxisWidth;
        Canvas yAxis = new() { Width = 50, Height = ChartHeight, HorizontalAlignment = HorizontalAlignment.Left };
        Canvas plot = new() { Width = plotWidth, Height = ChartHeight };
        Canvas xAxis = new() { Width = plotWidth, Height = 20, Margin = new Thickness(0, 6, 0, 0) };
        PingChartStyle chartStyle = new(
            p.Grid,
            p.Muted,
            p.Critical,
            p.Caution,
            p.Plot,
            13,
            ScaleText: false,
            WifiSignal: p.WifiSignal,
            WifiSignalWarning: p.WifiWarning,
            WifiSignalCritical: p.WifiCritical,
            VpnMarker: p.VpnMarker,
            VpnOffMarker: p.Muted,
            VpnTint: p.VpnMarker,
            SummaryMedian: p.Ink,
            SummaryBand: p.Band);
        PingChartRenderer.Draw(
            plot,
            yAxis,
            xAxis,
            plotWidth,
            ChartHeight,
            scene,
            chartStyle);

        Canvas stripCanvas = new() { Width = plotWidth, Height = StripHeight };
        PingChartRenderer.DrawRtoStrip(stripCanvas, plotWidth, StripHeight, scene, chartStyle);

        Grid chart = Columns(new GridLength(YAxisWidth), new GridLength(plotWidth));
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Add(chart, yAxis, 0);
        Add(chart, new Border { Background = p.Plot, Child = plot }, 1);

        TextBlock stripLabel = Text(report.StripLabel ?? string.Empty, 12, p.Muted);
        stripLabel.Width = 50;
        stripLabel.TextAlignment = TextAlignment.Right;
        stripLabel.HorizontalAlignment = HorizontalAlignment.Left;
        stripLabel.VerticalAlignment = VerticalAlignment.Center;
        stripLabel.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(stripLabel, 1);
        Add(chart, stripLabel, 0);
        Border stripBorder = new() { Background = p.Plot, Margin = new Thickness(0, 8, 0, 0), Child = stripCanvas };
        Grid.SetRow(stripBorder, 1);
        Add(chart, stripBorder, 1);

        int xAxisRow = 2;
        if (hasWifi)
        {
            chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock laneLabel = Text(report.WifiSignalLegend ?? string.Empty, 12, p.Muted);
            laneLabel.Width = 50;
            laneLabel.TextAlignment = TextAlignment.Right;
            laneLabel.TextWrapping = TextWrapping.Wrap;
            laneLabel.HorizontalAlignment = HorizontalAlignment.Left;
            laneLabel.VerticalAlignment = VerticalAlignment.Center;
            laneLabel.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(laneLabel, 2);
            Add(chart, laneLabel, 0);

            Canvas signalCanvas = new() { Width = plotWidth, Height = WifiLaneHeight };
            PingChartRenderer.DrawWifiSignalLane(signalCanvas, plotWidth, WifiLaneHeight, scene, chartStyle);

            Grid signalHost = new() { Width = plotWidth, Height = WifiLaneHeight };
            signalHost.Children.Add(signalCanvas);

            int? pct = scene.CurrentWifiSignalPercent ??
                (WifiSignalSeries.LatestValue(scene.WifiSignalSegments!) is double latest
                    ? (int)Math.Round(latest)
                    : null);
            if (pct.HasValue)
            {
                Border badge = new()
                {
                    Background = p.Plot,
                    Opacity = 0.9,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(0, 4, 8, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = Text(string.Format(scene.Culture, "{0}%", pct.Value), 12, p.Ink, bold: true)
                };
                signalHost.Children.Add(badge);
            }

            Border signalBorder = new()
            {
                Background = p.Plot,
                Margin = new Thickness(0, 8, 0, 0),
                Child = signalHost
            };
            Grid.SetRow(signalBorder, 2);
            Add(chart, signalBorder, 1);
            xAxisRow = 3;
        }

        Grid.SetRow(xAxis, xAxisRow);
        Add(chart, xAxis, 1);
        page.Children.Add(chart);

        if (report.VpnEvents is { Count: > 0 } vpnEvents)
        {
            StackPanel vpnSection = new() { Spacing = 4 };
            vpnSection.Children.Add(Text(report.VpnEventsTitle ?? string.Empty, 15, p.Ink, bold: true));
            foreach (ReportVpnEventRow row in vpnEvents)
            {
                Grid line = Columns(new GridLength(90), new GridLength(1, GridUnitType.Star));
                Brush timeBrush = row.Kind == PingVpnMarkerKind.Disconnected ? p.Muted : p.VpnMarker;
                Add(line, Text(row.Time, 14, timeBrush, bold: true), 0);
                TextBlock desc = Text(row.Description, 14, p.Muted);
                desc.TextWrapping = TextWrapping.NoWrap;
                desc.TextTrimming = TextTrimming.CharacterEllipsis;
                Add(line, desc, 1);
                vpnSection.Children.Add(line);
            }

            if (!string.IsNullOrWhiteSpace(report.VpnEventsMoreNote))
            {
                vpnSection.Children.Add(Text(report.VpnEventsMoreNote, 13, p.Muted));
            }

            page.Children.Add(vpnSection);
        }

        StackPanel? hostSummary = null;
        if (report.HostSummaryRows is { Count: > 0 } hostRows)
        {
            hostSummary = new() { Spacing = 4 };
            hostSummary.Children.Add(Text(report.HostSummaryTitle ?? string.Empty, 15, p.Ink, bold: true));

            Grid headerRow = Columns(
                new GridLength(1, GridUnitType.Star),
                new GridLength(110),
                new GridLength(110),
                new GridLength(90));
            AddRightAligned(headerRow, Text(report.HostSummaryHostHeader ?? string.Empty, 13, p.Muted, bold: true), 0, HorizontalAlignment.Left);
            AddRightAligned(headerRow, Text(report.HostSummaryEventsHeader ?? string.Empty, 13, p.Muted, bold: true), 1, HorizontalAlignment.Right);
            AddRightAligned(headerRow, Text(report.HostSummaryTotalRtoHeader ?? string.Empty, 13, p.Muted, bold: true), 2, HorizontalAlignment.Right);
            AddRightAligned(headerRow, Text(report.HostSummaryLossHeader ?? string.Empty, 13, p.Muted, bold: true), 3, HorizontalAlignment.Right);
            hostSummary.Children.Add(headerRow);
            hostSummary.Children.Add(Divider(p));

            foreach (ReportHostRtoRow row in hostRows)
            {
                Grid line = Columns(
                    new GridLength(1, GridUnitType.Star),
                    new GridLength(110),
                    new GridLength(110),
                    new GridLength(90));
                TextBlock hostText = Text(row.Host, 14, p.Ink);
                hostText.TextWrapping = TextWrapping.NoWrap;
                hostText.TextTrimming = TextTrimming.CharacterEllipsis;
                AddRightAligned(line, hostText, 0, HorizontalAlignment.Left);
                AddRightAligned(line, Text(row.Events, 14, row.HasRto ? p.Critical : p.Muted, bold: row.HasRto), 1, HorizontalAlignment.Right);
                AddRightAligned(line, Text(row.Duration, 14, row.HasRto ? p.Ink : p.Muted, bold: row.HasRto), 2, HorizontalAlignment.Right);
                AddRightAligned(line, Text(row.Loss, 14, p.Muted), 3, HorizontalAlignment.Right);
                hostSummary.Children.Add(line);
            }

            if (!string.IsNullOrWhiteSpace(report.HostSummaryMoreNote))
            {
                hostSummary.Children.Add(Text(report.HostSummaryMoreNote, 13, p.Muted));
            }

            page.Children.Add(hostSummary);
        }

        StackPanel events = new() { Spacing = 4 };
        events.Children.Add(Text(report.EventsTitle, 15, p.Ink, bold: true));
        if (report.EventsNote is not null)
        {
            events.Children.Add(Text(report.EventsNote, 14, p.Muted));
        }

        foreach (ReportEventRow row in report.Events)
        {
            Grid line = Columns(new GridLength(170), new GridLength(70), new GridLength(1, GridUnitType.Star));
            Add(line, Text(row.Range, 14, p.Critical, bold: true), 0);
            Add(line, Text(row.Duration, 14, p.Ink), 1);
            TextBlock hosts = Text(row.Hosts, 14, p.Muted);
            hosts.TextWrapping = TextWrapping.NoWrap;
            hosts.TextTrimming = TextTrimming.CharacterEllipsis;
            Add(line, hosts, 2);
            events.Children.Add(line);
        }

        if (!string.IsNullOrWhiteSpace(report.MinorEventsNote))
        {
            events.Children.Add(Text(report.MinorEventsNote, 13, p.Muted));
        }

        page.Children.Add(events);

        StackPanel footerArea = new()
        {
            Margin = new Thickness(Margin, 0, Margin, 14),
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        footerArea.Children.Add(Divider(p));
        Grid footer = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(footer, Text(report.Footer, 12, p.Muted), 0);
        Add(footer, Text(report.Exported, 12, p.Muted), 1);
        footerArea.Children.Add(footer);

        Grid root = new() { Width = ImageWidth, Height = ImageHeight, Background = p.Background };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(page, 0);
        Grid.SetRow(footerArea, 1);
        root.Children.Add(page);
        root.Children.Add(footerArea);
        return (root, page, footerArea, events, hostSummary);
    }

    internal static StackPanel LegendItem(FrameworkElement marker, string text, Palette p)
    {
        marker.VerticalAlignment = VerticalAlignment.Center;
        StackPanel item = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        item.Children.Add(marker);
        item.Children.Add(Text(text, 14, p.Ink));
        return item;
    }

    internal static TextBlock Text(string text, double size, Brush foreground, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        // The system text-size setting must not reflow a fixed-width image.
        IsTextScaleFactorEnabled = false
    };

    internal static Border Divider(Palette p) => new() { Height = 1, Background = p.Line };

    internal static Grid Columns(params GridLength[] widths)
    {
        Grid grid = new();
        foreach (GridLength width in widths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        return grid;
    }

    internal static void Add(Grid grid, FrameworkElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static void AddRightAligned(Grid grid, FrameworkElement child, int column, HorizontalAlignment alignment)
    {
        child.HorizontalAlignment = alignment;
        Add(grid, child, column);
    }
}
