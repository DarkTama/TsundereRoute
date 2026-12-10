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
    IReadOnlyList<PingSamplePoint> Samples);

public sealed partial class PingLatencyChart : UserControl
{
    private const double LossRowHeight = 5.0;
    private const double LossRowSpacing = 3.0;
    private const double MinLossSegmentWidth = 4.0;
    private const double PlotVerticalPadding = 8.0;

    private IReadOnlyList<ChartTargetSeries> _series = [];
    private long _windowMs = 5L * 60L * 1000L;
    private long _nowMs;
    private string _lossLabel = "Loss / Timeout (bars below chart)";
    private string _emptyText = string.Empty;
    private string? _noReplyLabel;

    public PingLatencyChart()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Render();
    }

    public Color GetColorForTargetIndex(int index)
    {
        RgbColor rgb = PingChartPalette.GetColorForIndex(index, ActualTheme == ElementTheme.Dark);
        return Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
    }

    public void UpdateData(
        IReadOnlyList<ChartTargetSeries> series,
        long windowMs,
        long nowMs,
        string lossLabel,
        string emptyText,
        string? noReplyLabel = null)
    {
        _series = series;
        _windowMs = Math.Max(1000L, windowMs);
        _nowMs = nowMs;
        _lossLabel = lossLabel;
        _emptyText = emptyText;
        _noReplyLabel = noReplyLabel;
        Render();
    }

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PlotCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        LossLaneCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, Math.Max(0, LossLaneCanvas.Height))
        };
        Render();
    }

    private void Render()
    {
        PlotCanvas.Children.Clear();
        YAxisCanvas.Children.Clear();
        LossLaneCanvas.Children.Clear();
        LegendPanel.Children.Clear();

        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;

        UpdateAxisLabels();

        long startMs = _nowMs - _windowMs;
        List<(ChartTargetSeries Target, PingLossAnalysis Loss)> targetAnalyses = new(_series.Count);
        bool hasAnySample = false;
        double maxObservedLatency = 0.0;

        foreach (ChartTargetSeries target in _series)
        {
            PingLossAnalysis loss = PingLossSegmenter.Analyze(target.Samples, startMs, _nowMs);
            targetAnalyses.Add((target, loss));

            if (loss.HasAnyVisibleSample || target.Samples.Count > 0)
            {
                hasAnySample = true;
            }

            foreach (PingSamplePoint sample in target.Samples)
            {
                if (sample.TimestampMs >= startMs && sample.TimestampMs <= _nowMs &&
                    sample.IsSuccess && sample.LatencyMs > maxObservedLatency)
                {
                    maxObservedLatency = sample.LatencyMs;
                }
            }
        }

        BuildLegend(targetAnalyses);

        EmptyOverlayText.Text = _emptyText;
        EmptyOverlayText.Visibility = hasAnySample ? Visibility.Collapsed : Visibility.Visible;

        if (width < 10 || height < 10)
        {
            LossLaneContainer.Visibility = Visibility.Collapsed;
            return;
        }

        IReadOnlyList<double> ticks = PingNiceAxis.ComputeTicks(
            hasAnySample && maxObservedLatency > 0 ? maxObservedLatency : 100.0);
        double yMax = ticks[^1];
        double plotHeight = Math.Max(1.0, height - PlotVerticalPadding * 2.0);

        Brush gridBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        DrawYAxisAndGridLines(width, height, plotHeight, yMax, ticks, gridBrush);

        if (!hasAnySample)
        {
            LossLaneContainer.Visibility = Visibility.Collapsed;
            return;
        }

        foreach ((ChartTargetSeries target, PingLossAnalysis loss) in targetAnalyses)
        {
            if (target.Samples.Count == 0 || loss.IsAllLost)
            {
                continue;
            }

            SolidColorBrush lineBrush = new(target.Color);
            Polyline? currentSegment = null;

            for (int i = 0; i < target.Samples.Count; i++)
            {
                PingSamplePoint sample = target.Samples[i];
                if (sample.TimestampMs < startMs || sample.TimestampMs > _nowMs)
                {
                    continue;
                }

                if (sample.IsSuccess)
                {
                    double x = Math.Clamp((double)(sample.TimestampMs - startMs) / _windowMs, 0.0, 1.0) * width;
                    double normY = yMax > 0 ? Math.Clamp(sample.LatencyMs / yMax, 0.0, 1.0) : 0.0;
                    double y = PlotVerticalPadding + (1.0 - normY) * plotHeight;

                    if (currentSegment is null)
                    {
                        currentSegment = new Polyline
                        {
                            Stroke = lineBrush,
                            StrokeThickness = 1.75,
                            StrokeLineJoin = PenLineJoin.Round
                        };
                        PlotCanvas.Children.Add(currentSegment);
                    }

                    currentSegment.Points.Add(new Point(x, y));
                }
                else
                {
                    currentSegment = null;
                }
            }
        }

        RenderLossLane(width, startMs, targetAnalyses);
    }

    private void RenderLossLane(
        double width,
        long startMs,
        IReadOnlyList<(ChartTargetSeries Target, PingLossAnalysis Loss)> targetAnalyses)
    {
        List<(ChartTargetSeries Target, IReadOnlyList<PingLossSegment> Segments)> lossRows = [];
        foreach ((ChartTargetSeries target, PingLossAnalysis loss) in targetAnalyses)
        {
            if (loss.HasLosses)
            {
                lossRows.Add((target, loss.Segments));
            }
        }

        if (lossRows.Count == 0)
        {
            LossLaneContainer.Visibility = Visibility.Collapsed;
            LossLaneCanvas.Height = 0;
            return;
        }

        double laneHeight = lossRows.Count * LossRowHeight + Math.Max(0, lossRows.Count - 1) * LossRowSpacing;
        LossLaneCanvas.Height = laneHeight;
        LossLaneCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, width, laneHeight)
        };
        LossLaneContainer.Visibility = Visibility.Visible;

        for (int rowIndex = 0; rowIndex < lossRows.Count; rowIndex++)
        {
            (ChartTargetSeries target, IReadOnlyList<PingLossSegment> segments) = lossRows[rowIndex];
            SolidColorBrush rowBrush = new(target.Color);
            double top = rowIndex * (LossRowHeight + LossRowSpacing);

            foreach (PingLossSegment seg in segments)
            {
                double x1 = Math.Clamp((double)(seg.StartMs - startMs) / _windowMs, 0.0, 1.0) * width;
                double x2 = Math.Clamp((double)(seg.EndMs - startMs) / _windowMs, 0.0, 1.0) * width;
                double segWidth = Math.Max(MinLossSegmentWidth, x2 - x1);
                if (x1 + segWidth > width)
                {
                    x1 = Math.Max(0.0, width - segWidth);
                }

                Rectangle bar = new()
                {
                    Width = segWidth,
                    Height = LossRowHeight,
                    RadiusX = LossRowHeight / 2.0,
                    RadiusY = LossRowHeight / 2.0,
                    Fill = rowBrush
                };
                Canvas.SetLeft(bar, x1);
                Canvas.SetTop(bar, top);
                LossLaneCanvas.Children.Add(bar);
            }
        }
    }

    private void DrawYAxisAndGridLines(
        double width,
        double height,
        double plotHeight,
        double yMax,
        IReadOnlyList<double> ticks,
        Brush gridBrush)
    {
        Style captionStyle = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        Brush secondaryTextBrush = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        foreach (double tick in ticks)
        {
            double normY = yMax > 0 ? Math.Clamp(tick / yMax, 0.0, 1.0) : 0.0;
            double y = PlotVerticalPadding + (1.0 - normY) * plotHeight;

            if (tick > 0 && tick < yMax)
            {
                PlotCanvas.Children.Add(new Line
                {
                    X1 = 0,
                    X2 = width,
                    Y1 = y,
                    Y2 = y,
                    Stroke = gridBrush,
                    StrokeThickness = 1,
                    StrokeDashArray = [3, 3]
                });
            }

            TextBlock label = new()
            {
                Text = $"{tick.ToString("0.##", CultureInfo.CurrentCulture)} ms",
                Style = captionStyle,
                Foreground = secondaryTextBrush,
                Width = 50,
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Clamp(y - 8.0, 0.0, Math.Max(0.0, height - 16.0)));
            YAxisCanvas.Children.Add(label);
        }
    }

    private void UpdateAxisLabels()
    {
        double totalMinutes = _windowMs / 60000.0;
        XStartText.Text = totalMinutes >= 1
            ? $"-{totalMinutes:0}m"
            : $"-{_windowMs / 1000}s";
        XMidText.Text = totalMinutes >= 2
            ? $"-{totalMinutes / 2.0:0.#}m"
            : $"-{_windowMs / 2000}s";
    }

    private void BuildLegend(IReadOnlyList<(ChartTargetSeries Target, PingLossAnalysis Loss)> targetAnalyses)
    {
        string noReplyText = _noReplyLabel
            ?? App.CurrentApp?.Services?.Localizer["PingTracer.Chart.NoReply"]
            ?? "no reply";

        Style captionStyle = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        Brush secondaryTextBrush = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        List<UIElement> items = new(targetAnalyses.Count + 1);
        foreach ((ChartTargetSeries target, PingLossAnalysis loss) in targetAnalyses)
        {
            StackPanel item = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            item.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = new SolidColorBrush(target.Color),
                VerticalAlignment = VerticalAlignment.Center
            });

            string labelText = loss.IsAllLost
                ? $"{target.DisplayName} ({noReplyText})"
                : target.DisplayName;

            item.Children.Add(new TextBlock
            {
                Text = labelText,
                Style = captionStyle,
                Foreground = loss.IsAllLost ? secondaryTextBrush : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
                VerticalAlignment = VerticalAlignment.Center
            });
            items.Add(item);
        }

        StackPanel lossItem = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        lossItem.Children.Add(new Rectangle
        {
            Width = 12,
            Height = 4,
            RadiusX = 2,
            RadiusY = 2,
            Fill = secondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        lossItem.Children.Add(new TextBlock
        {
            Text = _lossLabel,
            Style = captionStyle,
            Foreground = secondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        items.Add(lossItem);

        int itemsPerRow = LegendPanel.ActualWidth > 0 && LegendPanel.ActualWidth < 560 ? 2 : 4;
        for (int i = 0; i < items.Count; i += itemsPerRow)
        {
            StackPanel row = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16
            };
            for (int j = i; j < Math.Min(i + itemsPerRow, items.Count); j++)
            {
                row.Children.Add(items[j]);
            }
            LegendPanel.Children.Add(row);
        }
    }
}
