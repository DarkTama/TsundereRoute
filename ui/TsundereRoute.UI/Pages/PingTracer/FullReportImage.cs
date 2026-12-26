using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.PingTracer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;
using static TsundereRoute.UI.Pages.PingTracer.LatencyReportImage;

namespace TsundereRoute.UI.Pages.PingTracer;

/// <summary>
/// The full report PNG: verdict, summary chart, per-host timeline and the major RTO events.
/// 1200 px wide; the height follows the content (capped by <see cref="FullReportBuilder.MaxHeightPx"/>).
/// </summary>
internal static class FullReportImage
{
    private const double Margin = 40;
    private const double LabelColumn = 172;
    private const double RightPad = 14;
    private const double SummaryChartHeight = 230;
    private const double RowHeight = 30;
    private const double RowGap = 6;

    /// <param name="host">An off-screen canvas in the live tree; XAML only renders attached elements.</param>
    /// <param name="scene">The data to draw; the summary view is always used here.</param>
    /// <param name="rebuildReport">Rebuilds the text with fewer event rows when the image would get too tall.</param>
    public static async Task<InMemoryRandomAccessStream> RenderPngAsync(
        Canvas host,
        FullReport report,
        PingChartScene scene,
        bool isDark,
        Func<int, FullReport>? rebuildReport = null)
    {
        BitmapImage logo = await LoadLogoAsync();
        Palette palette = PaletteFor(isDark);
        PingChartScene summaryScene = scene with
        {
            ViewMode = PingChartViewMode.Summary,
            WifiSignalSegments = null,
            CurrentWifiSignalPercent = null
        };

        FullReport current = report;
        int eventCap = current.Events.Count;
        Grid view;
        int height;
        while (true)
        {
            (view, height) = Build(current, summaryScene, palette, logo);
            if (height <= FullReportBuilder.MaxHeightPx || rebuildReport is null || eventCap <= 0)
            {
                break;
            }

            eventCap--;
            current = rebuildReport(eventCap);
        }

        height = Math.Min(height, FullReportBuilder.MaxHeightPx);
        view.Height = height;
        return await RenderViewAsync(host, view, FullReportBuilder.WidthPx, height, isDark);
    }

    private static (Grid Root, int Height) Build(FullReport report, PingChartScene scene, Palette p, BitmapImage logo)
    {
        double width = FullReportBuilder.WidthPx;
        double plotWidth = width - 2 * Margin - LabelColumn - RightPad;
        StackPanel page = new() { Margin = new Thickness(Margin, 22, Margin, 8), Spacing = 12, VerticalAlignment = VerticalAlignment.Top };

        page.Children.Add(BuildHeader(report, p, logo));
        page.Children.Add(Divider(p));
        page.Children.Add(BuildVerdict(report.Verdict, p));

        // Summary chart.
        page.Children.Add(Text(report.SummaryTitle, 15, p.Ink, bold: true));
        WrapRow legend = new() { ColumnGap = 18, RowGap = 4 };
        ChartTargetSeries? focus = scene.FocusedId is null ? null : scene.Series.FirstOrDefault(t => t.Id == scene.FocusedId);
        foreach (ChartTargetSeries gateway in scene.Series.Where(t => t.IsGateway))
        {
            legend.Children.Add(LegendItem(new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(gateway.Color) }, report.GatewayLegend, p));
        }

        legend.Children.Add(LegendItem(new Rectangle { Width = 14, Height = 2, Fill = p.Ink }, report.MedianLegend, p));
        legend.Children.Add(LegendItem(new Rectangle { Width = 14, Height = 8, Fill = p.Band, Opacity = 0.45 }, report.RangeLegend, p));
        if (focus is not null && !focus.IsGateway)
        {
            legend.Children.Add(LegendItem(new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(focus.Color) }, focus.DisplayName, p));
        }

        TextBlock limit = Text(report.LimitNote, 13, p.Muted);
        legend.Children.Add(limit);
        page.Children.Add(legend);

        Canvas yAxis = new() { Width = 50, Height = SummaryChartHeight, HorizontalAlignment = HorizontalAlignment.Right };
        Canvas plot = new() { Width = plotWidth, Height = SummaryChartHeight };
        Canvas xAxis = new() { Width = plotWidth, Height = 20, Margin = new Thickness(0, 6, 0, 0) };
        PingChartStyle style = new(
            p.Grid, p.Muted, p.Critical, p.Caution, p.Plot, 13,
            ScaleText: false,
            VpnMarker: p.VpnMarker, VpnOffMarker: p.Muted, VpnTint: p.VpnMarker,
            SummaryMedian: p.Ink, SummaryBand: p.Band);
        PingChartRenderer.Draw(plot, yAxis, xAxis, plotWidth, SummaryChartHeight, scene, style);

        Grid chart = Columns(new GridLength(LabelColumn), new GridLength(plotWidth));
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        yAxis.Margin = new Thickness(0, 0, 8, 0);
        Add(chart, yAxis, 0);
        Add(chart, new Border { Background = p.Plot, Child = plot }, 1);
        Grid.SetRow(xAxis, 1);
        Add(chart, xAxis, 1);
        page.Children.Add(chart);

        // Per-host timeline.
        WrapRow hostsTitle = new() { ColumnGap = 8, RowGap = 2 };
        hostsTitle.Children.Add(Text(report.HostsTitle, 15, p.Ink, bold: true));
        hostsTitle.Children.Add(Text(report.HostsHint, 12, p.Muted));
        page.Children.Add(hostsTitle);
        page.Children.Add(BuildHostTimeline(report, scene, p, plotWidth));
        if (!string.IsNullOrWhiteSpace(report.HostsMoreNote))
        {
            page.Children.Add(Text(report.HostsMoreNote, 13, p.Muted));
        }

        // Events.
        StackPanel events = new() { Spacing = 4 };
        events.Children.Add(Text(report.EventsTitle, 15, p.Ink, bold: true));
        foreach (FullReportEventRow row in report.Events)
        {
            Grid line = Columns(new GridLength(210), new GridLength(70), new GridLength(1, GridUnitType.Star));
            Add(line, Text(row.Range, 14, p.Critical, bold: true), 0);
            Add(line, Text(row.Duration, 14, p.Ink), 1);
            TextBlock hosts = Text(row.Hosts, 14, p.Muted);
            hosts.TextWrapping = TextWrapping.NoWrap;
            hosts.TextTrimming = TextTrimming.CharacterEllipsis;
            Add(line, hosts, 2);
            events.Children.Add(line);
        }

        if (!string.IsNullOrWhiteSpace(report.EventsNote))
        {
            events.Children.Add(Text(report.EventsNote, 13, p.Muted));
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

        Grid root = new() { Width = width, Background = p.Background };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(page, 0);
        Grid.SetRow(footerArea, 1);
        root.Children.Add(page);
        root.Children.Add(footerArea);

        root.Measure(new Size(width, double.PositiveInfinity));
        int height = (int)Math.Ceiling(page.DesiredSize.Height + footerArea.DesiredSize.Height) + 4;
        root.Height = height;
        return (root, height);
    }

    private static Grid BuildHeader(FullReport report, Palette p, BitmapImage logo)
    {
        Grid header = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
        header.ColumnSpacing = 12;
        Add(header, new Image { Source = logo, Width = 48, Height = 48 }, 0);
        StackPanel titles = new() { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Text(report.Title, 26, p.Ink, bold: true));
        TextBlock subtitle = Text(report.Subtitle, 14, p.Muted);
        subtitle.TextWrapping = TextWrapping.Wrap;
        titles.Children.Add(subtitle);
        Add(header, titles, 1);
        StackPanel brand = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock brandName = Text(report.Brand, 16, p.Ink, bold: true);
        brandName.HorizontalAlignment = HorizontalAlignment.Right;
        TextBlock pageName = Text(report.PageName, 14, p.Muted);
        pageName.HorizontalAlignment = HorizontalAlignment.Right;
        brand.Children.Add(brandName);
        brand.Children.Add(pageName);
        Add(header, brand, 2);
        return header;
    }

    private static Border BuildVerdict(ReportVerdictResult verdict, Palette p)
    {
        bool dark = p.Background.Color.R < 128;
        Color accent = verdict.Kind switch
        {
            ReportVerdictKind.AllGood or ReportVerdictKind.MostlyStable => dark ? Color.FromArgb(255, 74, 222, 128) : Color.FromArgb(255, 21, 128, 61),
            ReportVerdictKind.LocalNetwork => p.Critical.Color,
            _ => dark ? Color.FromArgb(255, 245, 176, 75) : Color.FromArgb(255, 180, 83, 9)
        };

        TextBlock text = new()
        {
            FontSize = 14,
            Foreground = p.Ink,
            TextWrapping = TextWrapping.Wrap,
            IsTextScaleFactorEnabled = false,
            LineHeight = 21
        };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = verdict.Label + " ",
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = new SolidColorBrush(accent)
        });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = verdict.Findings + " " });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = verdict.Conclusion,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(28, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(4, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(14, 10, 14, 10),
            Child = text
        };
    }

    private static Canvas BuildHostTimeline(FullReport report, PingChartScene scene, Palette p, double plotWidth)
    {
        int rows = Math.Min(report.Hosts.Count, scene.Series.Count);
        double rowsHeight = rows * (RowHeight + RowGap) - RowGap;
        double axisHeight = 24;
        Canvas canvas = new() { Width = LabelColumn + plotWidth + RightPad, Height = Math.Max(0, rowsHeight) + axisHeight };

        long windowMs = Math.Max(1000L, scene.EndMs - scene.StartMs);
        double X(long ms) => LabelColumn + Math.Clamp((double)(ms - scene.StartMs) / windowMs, 0.0, 1.0) * plotWidth;

        PingTargetSamples[] targets = scene.Series
            .Select(s => new PingTargetSamples(s.DisplayName, s.Samples, s.IsGateway))
            .ToArray();
        IReadOnlyList<IReadOnlyList<PingHostRtoBlock>> blocks = PingRtoTimeline.BuildBlocks(targets, scene.IntervalMs, scene.EndMs);

        // Major events cross every row.
        foreach (PingRtoEvent ev in PingRtoAnalysis.FindEvents(targets, scene.IntervalMs, scene.EndMs).Where(PingRtoAnalysis.IsSignificant))
        {
            double left = X(ev.StartMs);
            Rectangle wash = new()
            {
                Width = Math.Max(3, X(ev.EndMs) - left),
                Height = Math.Max(0, rowsHeight),
                Fill = p.Critical,
                Opacity = 0.10
            };
            Canvas.SetLeft(wash, Math.Min(left, LabelColumn + plotWidth - wash.Width));
            canvas.Children.Add(wash);
        }

        for (int i = 0; i < rows; i++)
        {
            ChartTargetSeries series = scene.Series[i];
            FullReportHostRow info = report.Hosts[i];
            double top = i * (RowHeight + RowGap);

            Rectangle track = new() { Width = plotWidth, Height = RowHeight, Fill = p.Chip, RadiusX = 3, RadiusY = 3, Opacity = 0.8 };
            Canvas.SetLeft(track, LabelColumn);
            Canvas.SetTop(track, top);
            canvas.Children.Add(track);

            Ellipse dot = new() { Width = 9, Height = 9, Fill = new SolidColorBrush(series.Color) };
            Canvas.SetLeft(dot, 2);
            Canvas.SetTop(dot, top + 6);
            canvas.Children.Add(dot);

            TextBlock name = Text(info.Name, 12.5, p.Ink, bold: true);
            name.Width = LabelColumn - 18;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            Canvas.SetLeft(name, 16);
            Canvas.SetTop(name, top - 1);
            canvas.Children.Add(name);
            Brush lossBrush = info.LossSeverity switch
            {
                ReportLossSeverity.Critical => p.Critical,
                ReportLossSeverity.Warning => new SolidColorBrush(p.Background.Color.R < 128
                    ? Color.FromArgb(255, 245, 176, 75)
                    : Color.FromArgb(255, 180, 83, 9)),
                _ => p.Muted
            };
            TextBlock stats = Text($"{info.AverageText} · {info.LossText}", 11, lossBrush);
            stats.Width = LabelColumn - 18;
            stats.TextTrimming = TextTrimming.CharacterEllipsis;
            Canvas.SetLeft(stats, 16);
            Canvas.SetTop(stats, top + 14);
            canvas.Children.Add(stats);

            // Latency line scaled to this row only.
            PingSamplePoint[] samples = series.Samples
                .Where(s => s.TimestampMs >= scene.StartMs && s.TimestampMs <= scene.EndMs)
                .ToArray();
            double[] ok = samples.Where(s => s.IsSuccess).Select(s => s.LatencyMs).ToArray();
            if (ok.Length > 1)
            {
                double lo = ok.Min();
                double hi = Math.Max(ok.Max(), lo + 4.0);
                double Y(double ms) => top + RowHeight - 3 - (RowHeight - 6) * (ms - lo) / (hi - lo);
                SolidColorBrush brush = new(series.Color);
                Polyline? line = null;
                foreach (PingSamplePoint s in samples)
                {
                    if (!s.IsSuccess)
                    {
                        line = null;
                        continue;
                    }

                    if (line is null)
                    {
                        line = new Polyline { Stroke = brush, StrokeThickness = 1.2, Opacity = 0.9, StrokeLineJoin = PenLineJoin.Round };
                        canvas.Children.Add(line);
                    }

                    line.Points.Add(new Point(X(s.TimestampMs), Y(s.LatencyMs)));
                }
            }

            foreach (PingHostRtoBlock block in blocks[i])
            {
                double left = X(block.StartMs);
                Rectangle mark = new()
                {
                    Width = Math.Max(3, X(block.EndMs) - left),
                    Height = RowHeight - 2,
                    Fill = p.Critical,
                    RadiusX = 1,
                    RadiusY = 1,
                    Opacity = block.IsMajor ? 0.95 : 0.5
                };
                Canvas.SetLeft(mark, Math.Min(left, LabelColumn + plotWidth - mark.Width));
                Canvas.SetTop(mark, top + 1);
                canvas.Children.Add(mark);
            }
        }

        // Shared time axis.
        IReadOnlyList<double> fractions = PingTimeAxis.LabelFractions(plotWidth);
        for (int i = 0; i < fractions.Count; i++)
        {
            long ms = scene.StartMs + (long)(windowMs * fractions[i]);
            TextBlock label = Text(PingTimeAxis.FormatClock(ms, scene.Culture), 13, p.Muted);
            label.Width = 80;
            label.TextAlignment = TextAlignment.Center;
            double x = LabelColumn + fractions[i] * plotWidth - 40;
            if (i == 0)
            {
                x = LabelColumn;
                label.TextAlignment = TextAlignment.Left;
            }
            else if (i == fractions.Count - 1)
            {
                x = LabelColumn + plotWidth - 80;
                label.TextAlignment = TextAlignment.Right;
            }

            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, Math.Max(0, rowsHeight) + 6);
            canvas.Children.Add(label);
        }

        return canvas;
    }
}
