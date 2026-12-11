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
    Func<PingVpnCluster, string>? FormatVpnClusterLabel = null);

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
    Brush? VpnTint = null);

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
        PingYScale yScale = PingNiceAxis.ComputeRobustScale(
            series.SelectMany(s => s.Samples),
            scene.HighPingMs);
        IReadOnlyList<double> ticks = yScale.Ticks;
        double yMax = yScale.YMax;
        double plotHeight = Math.Max(1.0, height - VerticalPadding * 2.0);

        double X(long ms) => Math.Clamp((double)(ms - scene.StartMs) / windowMs, 0.0, 1.0) * width;
        double Y(double ms) => VerticalPadding + (1.0 - Math.Clamp(ms / yMax, 0.0, 1.0)) * plotHeight;

        double limitY = Y(scene.HighPingMs);
        DrawVpnSpans(plot, height, scene, style, X);

        Rectangle aboveFill = new()
        {
            Width = width,
            Height = Math.Max(0, limitY - VerticalPadding),
            Fill = style.Caution,
            Opacity = 0.09
        };
        Canvas.SetTop(aboveFill, VerticalPadding);
        plot.Children.Add(aboveFill);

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

        DrawTimeAxis(xAxis, width, scene, windowMs, style);

        if (hasSample)
        {
            foreach ((_, PingSamplePoint[] samples) in series)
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
                        Opacity = 0.45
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

            foreach ((ChartTargetSeries target, PingSamplePoint[] samples) in series)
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
                            StrokeThickness = 1.75,
                            StrokeLineJoin = PenLineJoin.Round
                        };
                        plot.Children.Add(segment);
                    }

                    double x = X(sample.TimestampMs);
                    double y = Y(sample.LatencyMs);
                    segment.Points.Add(new Point(x, y));

                    if (PingNiceAxis.IsClipped(sample.LatencyMs, yMax))
                    {
                        AddClippedCaret(plot, x, VerticalPadding, brush);
                        clippedHits?.Add(new PingChartSampleHit(target.DisplayName, sample.TimestampMs, sample.LatencyMs, new Point(x, VerticalPadding)));
                    }
                }
            }

            foreach ((ChartTargetSeries target, PingSamplePoint[] samples) in series)
            {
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
                    hits.Add(new PingChartHit(target.DisplayName, span.Seconds, from, to));
                }
            }

            PingTargetSamples[] targets = series
                .Select(s => new PingTargetSamples(s.Target.DisplayName, s.Samples, s.Target.IsGateway))
                .ToArray();
            foreach (PingRtoEvent rto in PingRtoAnalysis.FindEvents(targets, scene.IntervalMs, scene.EndMs))
            {
                double tickWidth = Math.Max(3.0, X(rto.EndMs) - X(rto.StartMs));
                Rectangle mark = new()
                {
                    Width = tickWidth,
                    Height = 7,
                    RadiusX = 1,
                    RadiusY = 1,
                    Fill = style.Critical
                };
                Canvas.SetLeft(mark, Math.Min(X(rto.StartMs), Math.Max(0, width - tickWidth)));
                Canvas.SetTop(mark, VerticalPadding + plotHeight);
                plot.Children.Add(mark);
            }
        }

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

        DrawVpnMarkers(plot, width, height, scene, style, X, renderedVpnClusters);

        return hits;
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
