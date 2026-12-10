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
    private static readonly Color[] LightPalette =
    [
        Color.FromArgb(255, 0, 103, 192),   // Fluent Blue
        Color.FromArgb(255, 16, 124, 16),   // Green
        Color.FromArgb(255, 157, 93, 0),    // Amber
        Color.FromArgb(255, 136, 23, 152),  // Purple
        Color.FromArgb(255, 0, 130, 114),   // Teal
        Color.FromArgb(255, 196, 43, 28)    // Crimson
    ];

    private static readonly Color[] DarkPalette =
    [
        Color.FromArgb(255, 96, 205, 255),  // Light Blue
        Color.FromArgb(255, 108, 203, 95),  // Light Green
        Color.FromArgb(255, 252, 225, 0),   // Gold
        Color.FromArgb(255, 210, 145, 255), // Lavender
        Color.FromArgb(255, 78, 216, 198),  // Mint
        Color.FromArgb(255, 255, 153, 164)  // Coral
    ];

    private IReadOnlyList<ChartTargetSeries> _series = [];
    private long _windowMs = 5L * 60L * 1000L;
    private long _nowMs;
    private string _lossLabel = "Loss / Timeout";
    private string _emptyText = string.Empty;

    public PingLatencyChart()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Render();
    }

    public Color GetColorForTargetIndex(int index)
    {
        Color[] palette = ActualTheme == ElementTheme.Dark ? DarkPalette : LightPalette;
        return palette[Math.Abs(index) % palette.Length];
    }

    public void UpdateData(
        IReadOnlyList<ChartTargetSeries> series,
        long windowMs,
        long nowMs,
        string lossLabel,
        string emptyText)
    {
        _series = series;
        _windowMs = Math.Max(1000L, windowMs);
        _nowMs = nowMs;
        _lossLabel = lossLabel;
        _emptyText = emptyText;
        Render();
    }

    private void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PlotCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        Render();
    }

    private void Render()
    {
        PlotCanvas.Children.Clear();
        LegendPanel.Children.Clear();

        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;

        UpdateAxisLabels();
        BuildLegend();

        bool hasAnySample = _series.Any(s => s.Samples.Count > 0);
        EmptyOverlayText.Text = _emptyText;
        EmptyOverlayText.Visibility = hasAnySample ? Visibility.Collapsed : Visibility.Visible;

        if (width < 10 || height < 10)
        {
            return;
        }

        Brush gridBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        DrawGridLines(width, height, gridBrush);

        if (!hasAnySample)
        {
            YMaxText.Text = "100 ms";
            YMidText.Text = "50 ms";
            return;
        }

        double maxLatency = 50.0;
        foreach (ChartTargetSeries target in _series)
        {
            foreach (PingSamplePoint sample in target.Samples)
            {
                if (sample.IsSuccess && sample.LatencyMs > maxLatency)
                {
                    maxLatency = sample.LatencyMs;
                }
            }
        }

        // Round up Y-axis max cleanly (nearest 25 ms)
        double yMax = Math.Ceiling(maxLatency * 1.15 / 25.0) * 25.0;
        if (yMax < 50.0)
        {
            yMax = 50.0;
        }

        YMaxText.Text = $"{yMax:0} ms";
        YMidText.Text = $"{yMax / 2.0:0} ms";

        long startMs = _nowMs - _windowMs;
        double padY = 6.0;
        double plotHeight = Math.Max(1.0, height - padY * 2.0);
        Color lossColor = ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 255, 107, 107)
            : Color.FromArgb(255, 196, 43, 28);
        SolidColorBrush lossBrush = new(lossColor);

        foreach (ChartTargetSeries target in _series)
        {
            if (target.Samples.Count == 0)
            {
                continue;
            }

            SolidColorBrush lineBrush = new(target.Color);
            Polyline? currentSegment = null;

            for (int i = 0; i < target.Samples.Count; i++)
            {
                PingSamplePoint sample = target.Samples[i];
                if (sample.TimestampMs < startMs)
                {
                    continue;
                }

                double x = Math.Clamp((double)(sample.TimestampMs - startMs) / _windowMs, 0.0, 1.0) * width;

                if (sample.IsSuccess)
                {
                    double normY = Math.Clamp(sample.LatencyMs / yMax, 0.0, 1.0);
                    double y = padY + (1.0 - normY) * plotHeight;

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
                    // Break the line on loss/timeout and draw a failure marker at the bottom baseline
                    currentSegment = null;

                    Line tick = new()
                    {
                        X1 = x,
                        X2 = x,
                        Y1 = height - 14,
                        Y2 = height - 2,
                        Stroke = lossBrush,
                        StrokeThickness = 2.0
                    };
                    PlotCanvas.Children.Add(tick);

                    Ellipse marker = new()
                    {
                        Width = 6,
                        Height = 6,
                        Fill = lossBrush
                    };
                    Canvas.SetLeft(marker, x - 3);
                    Canvas.SetTop(marker, height - 17);
                    PlotCanvas.Children.Add(marker);
                }
            }
        }
    }

    private void DrawGridLines(double width, double height, Brush gridBrush)
    {
        for (int i = 1; i <= 3; i++)
        {
            double y = height * i / 4.0;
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

    private void BuildLegend()
    {
        List<UIElement> items = new(_series.Count + 1);
        foreach (ChartTargetSeries target in _series)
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
            item.Children.Add(new TextBlock
            {
                Text = target.DisplayName,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center
            });
            items.Add(item);
        }

        Color lossColor = ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 255, 107, 107)
            : Color.FromArgb(255, 196, 43, 28);

        StackPanel lossItem = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        lossItem.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(lossColor),
            VerticalAlignment = VerticalAlignment.Center
        });
        lossItem.Children.Add(new TextBlock
        {
            Text = _lossLabel,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center
        });
        items.Add(lossItem);

        const int itemsPerRow = 4;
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
