using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.PingTracer;
using Windows.Foundation;
using Windows.UI;

namespace TsundereRoute.UI.Pages.PingTracer;

public sealed record ChartTargetSeries(
    string Id,
    string DisplayName,
    Color Color,
    IReadOnlyList<PingSamplePoint> Samples,
    bool IsGateway = false);

internal sealed record PingChartScene(
    IReadOnlyList<ChartTargetSeries> Series,
    long StartMs,
    long EndMs,
    long IntervalMs,
    double HighPingMs,
    string LimitLabel,
    CultureInfo Culture,
    IReadOnlyList<IReadOnlyList<WifiSignalPoint>>? WifiSignalSegments = null,
    int? CurrentWifiSignalPercent = null,
    IReadOnlyList<PingVpnMarker>? VpnMarkers = null,
    IReadOnlyList<PingVpnSpan>? VpnSpans = null,
    Func<PingVpnCluster, string>? FormatVpnClusterLabel = null,
    PingChartViewMode ViewMode = PingChartViewMode.AllLines,
    string? FocusedId = null,
    string? LimitAboveLabel = null);

internal sealed record PingChartStyle(
    Brush Grid,
    Brush Text,
    Brush Critical,
    Brush Caution,
    Brush LabelBackground,
    double FontSize,
    bool ScaleText = true,
    Brush? WifiSignal = null,
    Brush? WifiSignalWarning = null,
    Brush? WifiSignalCritical = null,
    Brush? VpnMarker = null,
    Brush? VpnOffMarker = null,
    Brush? VpnTint = null,
    Brush? SummaryMedian = null,
    Brush? SummaryBand = null);

/// <summary>The dashed bridge of one lost span, for the hover tooltip.</summary>
internal sealed record PingChartHit(string Host, int Seconds, Point From, Point To);

/// <summary>An outlier latency sample drawn clipped at the top edge, with its real value for tooltips.</summary>
internal sealed record PingChartSampleHit(string Host, long TimestampMs, double LatencyMs, Point Position);

/// <summary>Draws the latency plot; shared by the live chart and the exported image.</summary>
internal static class PingChartRenderer
{
    private const double VerticalPadding = 8.0;
    private const double CrossHalfSize = 4.5;
    private const double AxisLabelWidth = 80.0;

    public static IReadOnlyList<PingChartHit> Draw(
        Canvas plot,
        Canvas yAxis,
        Canvas xAxis,
        double width,
        double height,
        PingChartScene scene,
        PingChartStyle style,
        IList<PingVpnCluster>? renderedVpnClusters = null,
        IList<PingChartSampleHit>? clippedHits = null)
    {
        List<PingChartHit> hits = new();
        long windowMs = Math.Max(1000L, scene.EndMs - scene.StartMs);

        List<(ChartTargetSeries Target, PingSamplePoint[] Samples)> series = scene.Series
            .Select(t => (t, t.Samples
                .Where(s => s.TimestampMs >= scene.StartMs && s.TimestampMs <= scene.EndMs)
                .ToArray()))
            .ToList();

        bool hasSample = series.Any(s => s.Samples.Length > 0);
        // Fitted to the data; the high ping limit only shows when it lands inside the range.
        PingYScale yScale = PingNiceAxis.ComputeDataScale(series.SelectMany(s => s.Samples));
        IReadOnlyList<double> ticks = yScale.Ticks;
        double yMax = yScale.YMax;
        bool limitInRange = yScale.Contains(scene.HighPingMs);
        double plotHeight = Math.Max(1.0, height - VerticalPadding * 2.0);

        double X(long ms) => Math.Clamp((double)(ms - scene.StartMs) / windowMs, 0.0, 1.0) * width;
        double Y(double ms) => VerticalPadding + (1.0 - Math.Clamp(ms / yMax, 0.0, 1.0)) * plotHeight;

        ChartTargetSeries? focus = scene.FocusedId is null
            ? null
            : scene.Series.FirstOrDefault(s => string.Equals(s.Id, scene.FocusedId, StringComparison.Ordinal));
        bool summary = scene.ViewMode == PingChartViewMode.Summary;

        DrawVpnSpans(plot, height, scene, style, X);
        DrawMajorRtoWash(plot, height, width, scene, style, series, focus);

        double limitY = Y(scene.HighPingMs);
        if (limitInRange)
        {
            Rectangle aboveFill = new()
            {
                Width = width,
                Height = Math.Max(0, limitY - VerticalPadding),
                Fill = style.Caution,
                Opacity = 0.09
            };
            Canvas.SetTop(aboveFill, VerticalPadding);
            plot.Children.Add(aboveFill);
        }

        foreach (double tick in ticks)
        {
            double y = Y(tick);
            if (tick > 0 && tick < yMax)
            {
                plot.Children.Add(new Line
                {
                    X1 = 0,
                    X2 = width,
                    Y1 = y,
                    Y2 = y,
                    Stroke = style.Grid,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 3 }
                });
            }

            TextBlock label = Label($"{tick.ToString("0.##", scene.Culture)} ms", style);
            label.Width = 50;
            label.TextAlignment = TextAlignment.Right;
            Canvas.SetTop(label, Math.Clamp(y - 8.0, 0.0, Math.Max(0.0, height - 16.0)));
            yAxis.Children.Add(label);
        }

        if (limitInRange)
        {
            plot.Children.Add(new Line
            {
                X1 = 0,
                X2 = width,
                Y1 = limitY,
                Y2 = limitY,
                Stroke = style.Caution,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            });
        }

        DrawTimeAxis(xAxis, width, scene, windowMs, style);

        if (hasSample)
        {
            if (limitInRange)
            {
                foreach ((ChartTargetSeries hlTarget, PingSamplePoint[] samples) in series)
                {
                    foreach (PingSampleRange range in PingHighLatency.FindRanges(samples, scene.HighPingMs))
                    {
                        Polyline highlight = new()
                        {
                            Stroke = style.Caution,
                            StrokeThickness = 6,
                            StrokeLineJoin = PenLineJoin.Round,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round,
                            Opacity = focus is null || hlTarget == focus ? 0.45 : 0.12
                        };
                        for (int i = range.FirstIndex; i <= range.LastIndex; i++)
                        {
                            highlight.Points.Add(new Point(X(samples[i].TimestampMs), Y(samples[i].LatencyMs)));
                        }

                        // A lone spike still needs a visible mark.
                        if (highlight.Points.Count == 1)
                        {
                            highlight.Points.Add(new Point(highlight.Points[0].X + 0.1, highlight.Points[0].Y));
                        }

                        plot.Children.Add(highlight);
                    }
                }
            }

            if (summary)
            {
                DrawSummary(plot, series, scene, style, X, Y, yMax, focus, clippedHits);
            }
            else
            {
                foreach ((ChartTargetSeries target, PingSamplePoint[] samples) in series)
                {
                    bool isFocus = focus is not null && target == focus;
                    bool dimmed = focus is not null && !isFocus;
                    DrawLine(plot, target, samples, X, Y, yMax, isFocus ? 3.0 : 1.75, dimmed ? DimmedOpacity : 1.0, clippedHits);
                }
            }

            // The red X and dashed bridge only mark the focused host, so they cannot pile up.
            if (focus is not null)
            {
                PingSamplePoint[] samples = series.First(s => s.Target == focus).Samples;
                foreach (PingTimeoutSpan span in PingRtoAnalysis.FindSpans(samples, scene.IntervalMs, scene.EndMs))
                {
                    PingSamplePoint? before = span.FirstIndex > 0 && samples[span.FirstIndex - 1].IsSuccess
                        ? samples[span.FirstIndex - 1]
                        : null;
                    PingSamplePoint? after = span.LastIndex + 1 < samples.Length && samples[span.LastIndex + 1].IsSuccess
                        ? samples[span.LastIndex + 1]
                        : null;

                    Point from = new(
                        X(before?.TimestampMs ?? span.StartMs),
                        Y(before?.LatencyMs ?? after?.LatencyMs ?? 0));
                    Point to = new(
                        X(after?.TimestampMs ?? span.EndMs),
                        Y(after?.LatencyMs ?? before?.LatencyMs ?? 0));

                    plot.Children.Add(new Line
                    {
                        X1 = from.X,
                        Y1 = from.Y,
                        X2 = to.X,
                        Y2 = to.Y,
                        Stroke = style.Critical,
                        StrokeThickness = 1.5,
                        StrokeDashArray = new DoubleCollection { 2, 2 }
                    });
                    AddCross(plot, (from.X + to.X) / 2.0, (from.Y + to.Y) / 2.0, CrossHalfSize, style.Critical);
                    hits.Add(new PingChartHit(focus.DisplayName, span.Seconds, from, to));
                }
            }
        }

        if (limitInRange)
        {
            Border limitLabel = new()
            {
                Background = style.LabelBackground,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = Label(scene.LimitLabel, style, style.Caution)
            };
            Grid limitHost = new() { Width = width };
            limitHost.Children.Add(limitLabel);
            Canvas.SetTop(limitHost, Math.Max(0, limitY - style.FontSize - 8));
            plot.Children.Add(limitHost);
        }
        else if (!string.IsNullOrEmpty(scene.LimitAboveLabel))
        {
            Border pill = new()
            {
                Background = style.LabelBackground,
                BorderBrush = style.Caution,
                BorderThickness = new Thickness(0.8),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 0, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = Label(scene.LimitAboveLabel, style, style.Caution)
            };
            Grid pillHost = new() { Width = width };
            pillHost.Children.Add(pill);
            Canvas.SetTop(pillHost, 4);
            Canvas.SetLeft(pillHost, -6);
            plot.Children.Add(pillHost);
        }

        DrawVpnMarkers(plot, width, height, scene, style, X, renderedVpnClusters);

        return hits;
    }

    private const double DimmedOpacity = 0.12;

    private static void DrawLine(
        Canvas plot,
        ChartTargetSeries target,
        PingSamplePoint[] samples,
        Func<long, double> mapX,
        Func<double, double> mapY,
        double yMax,
        double thickness,
        double opacity,
        IList<PingChartSampleHit>? clippedHits)
    {
        SolidColorBrush brush = new(target.Color);
        Polyline? segment = null;
        foreach (PingSamplePoint sample in samples)
        {
            if (!sample.IsSuccess)
            {
                segment = null;
                continue;
            }

            if (segment is null)
            {
                segment = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    Opacity = opacity
                };
                plot.Children.Add(segment);
            }

            double x = mapX(sample.TimestampMs);
            double y = mapY(sample.LatencyMs);
            segment.Points.Add(new Point(x, y));

            if (PingNiceAxis.IsClipped(sample.LatencyMs, yMax))
            {
                if (opacity >= 0.5)
                {
                    AddClippedCaret(plot, x, VerticalPadding, brush);
                }

                clippedHits?.Add(new PingChartSampleHit(target.DisplayName, sample.TimestampMs, sample.LatencyMs, new Point(x, VerticalPadding)));
            }
        }
    }

    /// <summary>External targets as a median line with a min-max band, the gateway as its own line.</summary>
    private static void DrawSummary(
        Canvas plot,
        List<(ChartTargetSeries Target, PingSamplePoint[] Samples)> series,
        PingChartScene scene,
        PingChartStyle style,
        Func<long, double> mapX,
        Func<double, double> mapY,
        double yMax,
        ChartTargetSeries? focus,
        IList<PingChartSampleHit>? clippedHits)
    {
        PingSummarySeries summary = PingSummary.Build(
            series.Select(s => new PingSummaryInput(s.Target.Id, s.Target.DisplayName, s.Samples, s.Target.IsGateway)).ToArray(),
            scene.StartMs,
            scene.EndMs,
            scene.IntervalMs);
        Brush ink = style.SummaryMedian ?? style.Text;
        Brush band = style.SummaryBand ?? style.Grid;

        foreach (IReadOnlyList<PingSummaryPoint> segment in summary.Segments)
        {
            if (segment.Count > 1)
            {
                Polygon area = new() { Fill = band, Opacity = 0.30 };
                foreach (PingSummaryPoint p in segment)
                {
                    area.Points.Add(new Point(mapX(p.TimestampMs), mapY(p.Max)));
                }

                for (int i = segment.Count - 1; i >= 0; i--)
                {
                    area.Points.Add(new Point(mapX(segment[i].TimestampMs), mapY(segment[i].Min)));
                }

                plot.Children.Add(area);
            }

            Polyline median = new()
            {
                Stroke = ink,
                StrokeThickness = 1.75,
                StrokeLineJoin = PenLineJoin.Round
            };
            foreach (PingSummaryPoint p in segment)
            {
                median.Points.Add(new Point(mapX(p.TimestampMs), mapY(p.Median)));
            }

            plot.Children.Add(median);
        }

        foreach ((ChartTargetSeries target, PingSamplePoint[] samples) in series.Where(s => s.Target.IsGateway))
        {
            DrawLine(plot, target, samples, mapX, mapY, yMax, 1.5, 1.0, clippedHits);
        }

        if (focus is not null && !focus.IsGateway)
        {
            PingSamplePoint[] samples = series.First(s => s.Target == focus).Samples;
            DrawLine(plot, focus, samples, mapX, mapY, yMax, 2.5, 1.0, clippedHits);
        }

        foreach (PingSpike spike in summary.Spikes)
        {
            ChartTargetSeries? owner = scene.Series.FirstOrDefault(s => s.Id == spike.TargetId);
            Brush color = owner is null ? style.Text : new SolidColorBrush(owner.Color);
            double x = mapX(spike.TimestampMs);
            double y = mapY(spike.LatencyMs);
            Ellipse dot = new() { Width = 6, Height = 6, Fill = color };
            Canvas.SetLeft(dot, x - 3);
            Canvas.SetTop(dot, y - 3);
            plot.Children.Add(dot);

            Border tag = new()
            {
                Background = style.LabelBackground,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(3, 0, 3, 0),
                Child = Label($"{spike.Host} {spike.LatencyMs.ToString("0", scene.Culture)} ms", style, color)
            };
            tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tagWidth = tag.DesiredSize.Width;
            double left = x + 6 + tagWidth > (plot.Width > 0 ? plot.Width : plot.ActualWidth) ? x - 6 - tagWidth : x + 6;
            Canvas.SetLeft(tag, Math.Max(0, left));
            Canvas.SetTop(tag, Math.Max(0, y - style.FontSize - 4));
            plot.Children.Add(tag);
        }
    }

    /// <summary>A faint red column over the plot for every major event.</summary>
    private static void DrawMajorRtoWash(
        Canvas plot,
        double height,
        double width,
        PingChartScene scene,
        PingChartStyle style,
        List<(ChartTargetSeries Target, PingSamplePoint[] Samples)> series,
        ChartTargetSeries? focus)
    {
        foreach (PingRtoStripItem item in BuildStrip(scene, series, width).Where(i => i.IsMajor))
        {
            bool dim = focus is not null && !PingRtoStrip.InvolvesHost(item, focus.DisplayName);
            // The summary chart has no per-host red crosses, so its event bands are drawn stronger
            // (band plus a thin edge line) to stay visible without hiding the median line.
            bool strong = scene.ViewMode == PingChartViewMode.Summary;
            Rectangle wash = new()
            {
                Width = item.WidthPx,
                Height = height,
                Fill = style.Critical,
                Opacity = dim ? 0.03 : strong ? 0.24 : 0.10,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(wash, item.LeftPx);
            plot.Children.Add(wash);
            if (strong && !dim)
            {
                Rectangle edge = new()
                {
                    Width = 1.5,
                    Height = height,
                    Fill = style.Critical,
                    Opacity = 0.85,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(edge, item.LeftPx);
                plot.Children.Add(edge);
            }
        }
    }

    private static IReadOnlyList<PingRtoStripItem> BuildStrip(
        PingChartScene scene,
        List<(ChartTargetSeries Target, PingSamplePoint[] Samples)> series,
        double width)
    {
        PingTargetSamples[] targets = series
            .Select(s => new PingTargetSamples(s.Target.DisplayName, s.Samples, s.Target.IsGateway))
            .ToArray();
        return PingRtoStrip.Build(
            PingRtoAnalysis.FindEvents(targets, scene.IntervalMs, scene.EndMs),
            scene.StartMs,
            scene.EndMs,
            width);
    }

    /// <summary>
    /// The RTO strip under the plot: major events full height, minor ones thin and muted. With a
    /// focused host only its events stay bright.
    /// </summary>
    public static IReadOnlyList<PingRtoStripItem> DrawRtoStrip(
        Canvas strip,
        double width,
        double height,
        PingChartScene scene,
        PingChartStyle style)
    {
        if (width <= 0.0 || height <= 0.0)
        {
            return [];
        }

        List<(ChartTargetSeries Target, PingSamplePoint[] Samples)> series = scene.Series
            .Select(t => (t, t.Samples
                .Where(s => s.TimestampMs >= scene.StartMs && s.TimestampMs <= scene.EndMs)
                .ToArray()))
            .ToList();
        ChartTargetSeries? focus = scene.FocusedId is null
            ? null
            : scene.Series.FirstOrDefault(s => string.Equals(s.Id, scene.FocusedId, StringComparison.Ordinal));

        IReadOnlyList<PingRtoStripItem> items = BuildStrip(scene, series, width);
        foreach (PingRtoStripItem item in items)
        {
            bool dim = focus is not null && !PingRtoStrip.InvolvesHost(item, focus.DisplayName);
            double markHeight = item.IsMajor ? height - 4 : Math.Max(4, height * 0.38);
            Rectangle mark = new()
            {
                Width = item.WidthPx,
                Height = markHeight,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = style.Critical,
                Opacity = (item.IsMajor ? 0.95 : 0.5) * (dim ? 0.25 : 1.0)
            };
            Canvas.SetLeft(mark, item.LeftPx);
            Canvas.SetTop(mark, (height - markHeight) / 2.0);
            strip.Children.Add(mark);
        }

        return items;
    }

    private static void DrawVpnSpans(
        Canvas plot,
        double height,
        PingChartScene scene,
        PingChartStyle style,
        Func<long, double> mapX)
    {
        if (scene.VpnSpans is not { Count: > 0 } spans || style.VpnTint is null)
        {
            return;
        }

        foreach (PingVpnSpan span in spans)
        {
            double x1 = mapX(span.StartMs);
            double x2 = mapX(span.EndMs);
            double w = x2 - x1;
            if (w < 1.0)
            {
                continue;
            }

            Rectangle tint = new()
            {
                Width = w,
                Height = height,
                Fill = style.VpnTint,
                Opacity = 0.06
            };
            Canvas.SetLeft(tint, x1);
            plot.Children.Add(tint);
        }
    }

    private static void DrawVpnMarkers(
        Canvas plot,
        double width,
        double height,
        PingChartScene scene,
        PingChartStyle style,
        Func<long, double> mapX,
        IList<PingVpnCluster>? renderedClusters)
    {
        if (scene.VpnMarkers is not { Count: > 0 } markers)
        {
            return;
        }

        IReadOnlyList<PingVpnCluster> clusters = PingVpnMarkers.ClusterMarkers(
            markers,
            scene.StartMs,
            scene.EndMs,
            width,
            minGapPx: 90.0);
        if (clusters.Count == 0)
        {
            return;
        }

        if (renderedClusters is not null)
        {
            foreach (PingVpnCluster cluster in clusters)
            {
                renderedClusters.Add(cluster);
            }
        }

        Brush ClusterBrush(PingVpnMarkerKind kind) => kind == PingVpnMarkerKind.Disconnected
            ? (style.VpnOffMarker ?? style.Text)
            : (style.VpnMarker ?? style.WifiSignal ?? style.Text);

        foreach (PingVpnCluster cluster in clusters)
        {
            double x = mapX(cluster.TimestampMs);
            plot.Children.Add(new Line
            {
                X1 = x,
                Y1 = 0,
                X2 = x,
                Y2 = height,
                Stroke = ClusterBrush(cluster.VisualKind),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Opacity = 0.85
            });
        }

        if (scene.FormatVpnClusterLabel is null)
        {
            return;
        }

        double fontSize = Math.Max(10.0, style.FontSize - 1.0);
        double pillHeight = fontSize + 6.0;

        Border BuildPill(string text, Brush brush)
        {
            TextBlock labelText = new()
            {
                Text = text,
                FontSize = fontSize,
                IsTextScaleFactorEnabled = style.ScaleText,
                Foreground = brush
            };
            return new()
            {
                Background = style.LabelBackground,
                BorderBrush = brush,
                BorderThickness = new Thickness(0.8),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Child = labelText
            };
        }

        double MeasurePillWidth(string text)
        {
            Border probe = BuildPill(text, style.Text);
            probe.Measure(new Size(width, height));
            return probe.DesiredSize.Width;
        }

        IReadOnlyList<PingVpnLabelPlacement> placements = PingVpnMarkers.LayoutLabels(
            clusters,
            scene.StartMs,
            scene.EndMs,
            width,
            scene.FormatVpnClusterLabel,
            MeasurePillWidth);

        foreach (PingVpnLabelPlacement placement in placements)
        {
            PingVpnCluster cluster = clusters[placement.ClusterIndex];
            Border pill = BuildPill(placement.Text, ClusterBrush(cluster.VisualKind));
            Canvas.SetLeft(pill, placement.Left);
            Canvas.SetTop(pill, 4.0 + placement.Row * (pillHeight + 3.0));
            plot.Children.Add(pill);
        }
    }

    public static void DrawWifiSignalLane(
        Canvas lane,
        double width,
        double height,
        PingChartScene scene,
        PingChartStyle style)
    {
        if (scene.WifiSignalSegments is not { Count: > 0 } segments ||
            width <= 0.0 ||
            height <= 0.0)
        {
            return;
        }

        long windowMs = Math.Max(1000L, scene.EndMs - scene.StartMs);
        Brush normalBrush = style.WifiSignal ?? style.Text;
        Brush warningBrush = style.WifiSignalWarning ?? style.Caution;
        Brush criticalBrush = style.WifiSignalCritical ?? style.Critical;

        foreach (IReadOnlyList<WifiSignalPoint> segment in segments)
        {
            IReadOnlyList<WifiSignalAreaSpan> spans = WifiSignalSeries.BuildLaneSpans(
                segment,
                scene.StartMs,
                windowMs,
                width,
                height);

            foreach (WifiSignalAreaSpan span in spans)
            {
                if (span.Points.Count == 0)
                {
                    continue;
                }

                Brush brush = span.Quality switch
                {
                    WifiSignalQuality.Warning => warningBrush,
                    WifiSignalQuality.Critical => criticalBrush,
                    _ => normalBrush
                };

                Polygon area = new()
                {
                    Fill = brush,
                    Opacity = 0.40
                };
                Polyline topEdge = new()
                {
                    Stroke = brush,
                    StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Opacity = 0.9
                };

                area.Points.Add(new Point(span.Points[0].X, height));
                foreach (WifiSignalLanePoint pt in span.Points)
                {
                    Point p = new(pt.X, pt.Y);
                    area.Points.Add(p);
                    topEdge.Points.Add(p);
                }
                area.Points.Add(new Point(span.Points[^1].X, height));

                lane.Children.Add(area);
                lane.Children.Add(topEdge);
            }
        }
    }

    public static void AddCross(Canvas canvas, double x, double y, double half, Brush brush)
    {
        for (int direction = -1; direction <= 1; direction += 2)
        {
            canvas.Children.Add(new Line
            {
                X1 = x - half,
                Y1 = y - half * direction,
                X2 = x + half,
                Y2 = y + half * direction,
                Stroke = brush,
                StrokeThickness = 2.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }
    }

    private static void AddClippedCaret(Canvas canvas, double x, double topY, Brush brush)
    {
        Polygon triangle = new()
        {
            Fill = brush,
            Points =
            {
                new Point(x, topY),
                new Point(x - 4.0, topY + 6.5),
                new Point(x + 4.0, topY + 6.5)
            }
        };
        canvas.Children.Add(triangle);
    }

    private static void DrawTimeAxis(
        Canvas xAxis,
        double width,
        PingChartScene scene,
        long windowMs,
        PingChartStyle style)
    {
        IReadOnlyList<double> fractions = PingTimeAxis.LabelFractions(width);
        for (int i = 0; i < fractions.Count; i++)
        {
            long ms = scene.StartMs + (long)(windowMs * fractions[i]);
            TextBlock label = Label(PingTimeAxis.FormatClock(ms, scene.Culture), style);
            label.Width = AxisLabelWidth;

            double left = fractions[i] * width - AxisLabelWidth / 2.0;
            label.TextAlignment = TextAlignment.Center;
            if (i == 0)
            {
                left = 0;
                label.TextAlignment = TextAlignment.Left;
            }
            else if (i == fractions.Count - 1)
            {
                left = width - AxisLabelWidth;
                label.TextAlignment = TextAlignment.Right;
            }

            Canvas.SetLeft(label, left);
            xAxis.Children.Add(label);
        }
    }

    private static TextBlock Label(string text, PingChartStyle style, Brush? foreground = null) => new()
    {
        Text = text,
        FontSize = style.FontSize,
        IsTextScaleFactorEnabled = style.ScaleText,
        Foreground = foreground ?? style.Text
    };
}
