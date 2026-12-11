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
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace TsundereRoute.UI.Pages.PingTracer;

/// <summary>Builds the report off screen and turns it into a 1200 px wide PNG.</summary>
internal static class LatencyReportImage
{
    private const int ImageWidth = 1200;
    private const double Margin = 40;
    private const double ChartHeight = 348;
    private const double YAxisWidth = 58;

    private sealed record Palette(
        SolidColorBrush Background,
        SolidColorBrush Plot,
        SolidColorBrush Ink,
        SolidColorBrush Muted,
        SolidColorBrush Grid,
        SolidColorBrush Line,
        SolidColorBrush Chip,
        SolidColorBrush Critical,
        Brush Caution,
        SolidColorBrush WifiSignal);

    private static SolidColorBrush Hex(uint rgb) =>
        new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private static Palette PaletteFor(bool isDark)
    {
        SolidColorBrush critical = new(PingLatencyChart.ToColor(PingChartPalette.Critical(isDark)));
        Brush caution = StatusVisualHelper.GetHighPingBrush();
        SolidColorBrush wifiSignal = new(PingLatencyChart.ToColor(PingChartPalette.WifiSignal(isDark)));
        return isDark
            ? new(Hex(0x202020), Hex(0x272727), Hex(0xFFFFFF), Hex(0xB8B8B8), Hex(0x383838), Hex(0x3A3A3A), Hex(0x2C2C2C), critical, caution, wifiSignal)
            : new(Hex(0xFFFFFF), Hex(0xFAFAFA), Hex(0x1A1A1A), Hex(0x5C5C5C), Hex(0xE8E8E8), Hex(0xE0E0E0), Hex(0xF4F4F4), critical, caution, wifiSignal);
    }

    /// <param name="host">An off-screen canvas in the live tree; XAML only renders attached elements.</param>
    public static async Task<InMemoryRandomAccessStream> RenderPngAsync(
        Canvas host,
        LatencyReport report,
        PingChartScene scene,
        bool isDark)
    {
        BitmapImage logo = new();
        using (FileStream file = File.OpenRead(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")))
        using (IRandomAccessStream stream = file.AsRandomAccessStream())
        {
            await logo.SetSourceAsync(stream);
        }

        Grid view = Build(report, scene, PaletteFor(isDark), logo);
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

            RenderTargetBitmap bitmap = new();
            await bitmap.RenderAsync(view);
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                throw new InvalidOperationException("Nothing was rendered.");
            }

            byte[] pixels = (await bitmap.GetPixelsAsync()).ToArray();
            return await EncodeAsync(pixels, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight);
        }
        finally
        {
            host.Children.Remove(view);
        }
    }

    private static async Task<InMemoryRandomAccessStream> EncodeAsync(byte[] pixels, uint width, uint height)
    {
        InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels);
        // The render follows the display scale; the image is always ImageWidth wide.
        if (width != ImageWidth)
        {
            encoder.BitmapTransform.ScaledWidth = ImageWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Round(height * (double)ImageWidth / width);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();
        output.Seek(0);
        return output;
    }

    private static Grid Build(LatencyReport report, PingChartScene scene, Palette p, BitmapImage logo)
    {
        StackPanel page = new() { Margin = new Thickness(Margin, 22, Margin, 14), Spacing = 12 };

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
        foreach (ChartTargetSeries target in scene.Series)
        {
            legend.Children.Add(LegendItem(
                new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(target.Color) },
                target.DisplayName,
                p));
        }

        bool hasWifi = scene.WifiSignalSegments is { Count: > 0 };
        if (hasWifi && !string.IsNullOrEmpty(report.WifiSignalLegend))
        {
            legend.Children.Add(LegendItem(
                PingLatencyChart.CreateDashedMarker(p.WifiSignal),
                report.WifiSignalLegend,
                p));
        }

        legend.Children.Add(LegendItem(
            new Rectangle { Width = 10, Height = 10, Fill = p.Caution, Opacity = 0.5 },
            report.AboveLimitLegend,
            p));
        Canvas cross = new() { Width = 10, Height = 10 };
        PingChartRenderer.AddCross(cross, 5, 5, 4, p.Critical);
        legend.Children.Add(LegendItem(cross, report.RtoLegend, p));
        page.Children.Add(legend);

        double rightAxisWidth = hasWifi ? 44 : 0;
        double plotWidth = ImageWidth - 2 * Margin - YAxisWidth - rightAxisWidth;
        Canvas yAxis = new() { Width = 50, Height = ChartHeight, HorizontalAlignment = HorizontalAlignment.Left };
        Canvas plot = new() { Width = plotWidth, Height = ChartHeight };
        Canvas xAxis = new() { Width = plotWidth, Height = 20 };
        Canvas? rightYAxis = hasWifi
            ? new Canvas { Width = 38, Height = ChartHeight, HorizontalAlignment = HorizontalAlignment.Right }
            : null;
        PingChartRenderer.Draw(
            plot,
            yAxis,
            xAxis,
            plotWidth,
            ChartHeight,
            scene,
            new PingChartStyle(p.Grid, p.Muted, p.Critical, p.Caution, p.Plot, 13, ScaleText: false, WifiSignal: p.WifiSignal),
            rightYAxis);

        Grid chart = hasWifi
            ? Columns(new GridLength(YAxisWidth), new GridLength(plotWidth), new GridLength(rightAxisWidth))
            : Columns(new GridLength(YAxisWidth), new GridLength(plotWidth));
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Add(chart, yAxis, 0);
        Add(chart, new Border { Background = p.Plot, Child = plot }, 1);
        if (rightYAxis is not null)
        {
            Add(chart, rightYAxis, 2);
        }
        Grid.SetRow(xAxis, 1);
        Add(chart, xAxis, 1);
        page.Children.Add(chart);

        StackPanel events = new() { Spacing = 5 };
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
            hosts.TextWrapping = TextWrapping.Wrap;
            Add(line, hosts, 2);
            events.Children.Add(line);
        }

        page.Children.Add(events);
        page.Children.Add(Divider(p));

        Grid footer = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(footer, Text(report.Footer, 12, p.Muted), 0);
        Add(footer, Text(report.Exported, 12, p.Muted), 1);
        page.Children.Add(footer);

        Grid root = new() { Width = ImageWidth, Background = p.Background };
        root.Children.Add(page);
        return root;
    }

    private static StackPanel LegendItem(FrameworkElement marker, string text, Palette p)
    {
        marker.VerticalAlignment = VerticalAlignment.Center;
        StackPanel item = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        item.Children.Add(marker);
        item.Children.Add(Text(text, 14, p.Ink));
        return item;
    }

    private static TextBlock Text(string text, double size, Brush foreground, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        // The system text-size setting must not reflow a fixed-width image.
        IsTextScaleFactorEnabled = false
    };

    private static Border Divider(Palette p) => new() { Height = 1, Background = p.Line };

    private static Grid Columns(params GridLength[] widths)
    {
        Grid grid = new();
        foreach (GridLength width in widths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        return grid;
    }

    private static void Add(Grid grid, FrameworkElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
