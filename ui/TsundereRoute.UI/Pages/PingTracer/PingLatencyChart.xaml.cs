using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Widget;
using TsundereRoute.UI.Helpers;
using Windows.Foundation;
using Windows.UI;

namespace TsundereRoute.UI.Pages.PingTracer;

public sealed partial class PingLatencyChart : UserControl
{
    private const double HitDistance = 8.0;

    private IReadOnlyList<ChartTargetSeries> _series = Array.Empty<ChartTargetSeries>();
    private IReadOnlyList<IReadOnlyList<WifiSignalPoint>> _wifiSignalSegments = Array.Empty<IReadOnlyList<WifiSignalPoint>>();
    private int? _currentWifiSignalPercent;
    private IReadOnlyList<PingChartHit> _hits = Array.Empty<PingChartHit>();
    private long _windowMs = 5L * 60L * 1000L;
    private long _nowMs;
    private long _intervalMs = 1000;
    private double _highPingMs = HighPingThreshold.DefaultMs;
    private ILocalizer? _localizer;
    private Point? _pointer;

    public PingLatencyChart()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Render();
    }

    public Color GetColorForTargetIndex(int index) =>
        ToColor(PingChartPalette.GetColorForIndex(index, ActualTheme == ElementTheme.Dark));

    internal static Color ToColor(RgbColor rgb) => Color.FromArgb(255, rgb.R, rgb.G, rgb.B);

    public void UpdateData(
        IReadOnlyList<ChartTargetSeries> series,
        long windowMs,
        long nowMs,
        long intervalMs,
        double highPingMs,
        ILocalizer localizer,
        IReadOnlyList<IReadOnlyList<WifiSignalPoint>>? wifiSignalSegments = null,
        int? currentWifiSignalPercent = null)
    {
        _series = series;
        _windowMs = Math.Max(1000L, windowMs);
        _nowMs = nowMs;
        _intervalMs = intervalMs;
        _highPingMs = highPingMs;
        _localizer = localizer;
        _wifiSignalSegments = wifiSignalSegments ?? Array.Empty<IReadOnlyList<WifiSignalPoint>>();
        _currentWifiSignalPercent = currentWifiSignalPercent;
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
        YAxisCanvas.Children.Clear();
        RightYAxisCanvas.Children.Clear();
        XAxisCanvas.Children.Clear();
        LegendPanel.Children.Clear();
        _hits = Array.Empty<PingChartHit>();

        if (_localizer is null)
        {
            return;
        }

        bool isDark = ActualTheme == ElementTheme.Dark;
        Brush critical = new SolidColorBrush(ToColor(PingChartPalette.Critical(isDark)));
        Brush caution = StatusVisualHelper.GetHighPingBrush();
        Brush wifiBrush = new SolidColorBrush(ToColor(PingChartPalette.WifiSignal(isDark)));

        bool showWifiAxis = _wifiSignalSegments.Count > 0;
        RightYAxisColumn.Width = showWifiAxis ? new GridLength(44) : new GridLength(0);
        RightYAxisCanvas.Visibility = showWifiAxis ? Visibility.Visible : Visibility.Collapsed;
        XAxisCanvas.Margin = showWifiAxis ? new Thickness(61, 0, 53, 0) : new Thickness(61, 0, 1, 0);

        BuildLegend(critical, caution, wifiBrush);

        bool hasAnySample = _series.Any(t => t.Samples.Count > 0);
        EmptyOverlayText.Text = _localizer["PingTracer.Chart.Empty"];
        EmptyOverlayText.Visibility = hasAnySample ? Visibility.Collapsed : Visibility.Visible;

        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;
        if (width >= 10 && height >= 10)
        {
            PingChartScene scene = new(
                _series,
                _nowMs - _windowMs,
                _nowMs,
                _intervalMs,
                _highPingMs,
                string.Format(CultureInfo.CurrentCulture, _localizer["PingTracer.Chart.Limit"], _highPingMs),
                CultureInfo.CurrentCulture,
                _wifiSignalSegments);
            PingChartStyle style = new(
                Resource("DividerStrokeColorDefaultBrush"),
                Resource("TextFillColorSecondaryBrush"),
                critical,
                caution,
                new SolidColorBrush(isDark ? Color.FromArgb(220, 44, 44, 44) : Color.FromArgb(220, 250, 250, 250)),
                12,
                WifiSignal: wifiBrush);
            _hits = PingChartRenderer.Draw(PlotCanvas, YAxisCanvas, XAxisCanvas, width, height, scene, style, RightYAxisCanvas);
        }

        UpdateHoverTip();
    }

    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    private void PlotCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _pointer = e.GetCurrentPoint(PlotCanvas).Position;
        UpdateHoverTip();
    }

    private void PlotCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointer = null;
        UpdateHoverTip();
    }

    private void UpdateHoverTip()
    {
        if (_pointer is not Point pointer || _localizer is null)
        {
            HoverTip.Visibility = Visibility.Collapsed;
            return;
        }

        List<string> lines = _hits
            .Where(h => DistanceToSegment(pointer, h.From, h.To) <= HitDistance)
            .Select(h => string.Format(CultureInfo.CurrentCulture, _localizer["PingTracer.Chart.Tooltip"], h.Host, h.Seconds))
            .ToList();

        if (_wifiSignalSegments.Count > 0 && PlotCanvas.ActualWidth >= 10)
        {
            long windowMs = Math.Max(1000L, _windowMs);
            long startMs = _nowMs - windowMs;
            double frac = Math.Clamp(pointer.X / PlotCanvas.ActualWidth, 0.0, 1.0);
            long pointerMs = startMs + (long)(frac * windowMs);
            long pixelToleranceMs = (long)(windowMs * 16.0 / PlotCanvas.ActualWidth);
            long maxDistMs = Math.Max(pixelToleranceMs, Math.Max(_intervalMs * 2L, 3000L));
            WifiSignalPoint? nearest = WifiSignalSeries.FindNearestPoint(_wifiSignalSegments, pointerMs, maxDistMs);
            if (nearest.HasValue)
            {
                string clock = PingTimeAxis.FormatClock(nearest.Value.TimestampMs, CultureInfo.CurrentCulture);
                lines.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    _localizer["PingTracer.Chart.WifiSignalTooltip"],
                    clock,
                    (int)Math.Round(nearest.Value.SignalPercent)));
            }
        }

        if (lines.Count == 0)
        {
            HoverTip.Visibility = Visibility.Collapsed;
            return;
        }

        HoverTipText.Text = string.Join(Environment.NewLine, lines);
        HoverTip.Visibility = Visibility.Visible;
        HoverTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = HoverTip.DesiredSize;
        Canvas.SetLeft(HoverTip, Math.Clamp(pointer.X + 12, 0, Math.Max(0, PlotCanvas.ActualWidth - size.Width)));
        double above = pointer.Y - size.Height - 8;
        Canvas.SetTop(HoverTip, above >= 0 ? above : pointer.Y + 16);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        double t = lengthSquared > 0
            ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1)
            : 0;
        double x = a.X + t * dx - p.X;
        double y = a.Y + t * dy - p.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private void BuildLegend(Brush critical, Brush caution, Brush wifiBrush)
    {
        ILocalizer loc = _localizer!;
        string noReplyText = loc["PingTracer.Chart.NoReply"];
        Brush primaryText = Resource("TextFillColorPrimaryBrush");
        Brush secondaryText = Resource("TextFillColorSecondaryBrush");

        List<UIElement> items = new(_series.Count + 3);
        foreach (ChartTargetSeries target in _series)
        {
            bool allLost = target.Samples.Count > 0 && !target.Samples.Any(s => s.IsSuccess);
            items.Add(LegendItem(
                new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(target.Color) },
                allLost ? $"{target.DisplayName} ({noReplyText})" : target.DisplayName,
                allLost ? secondaryText : primaryText));
        }

        if (_wifiSignalSegments.Count > 0 || _currentWifiSignalPercent.HasValue)
        {
            int? pct = _currentWifiSignalPercent ??
                (WifiSignalSeries.LatestValue(_wifiSignalSegments) is double latest
                    ? (int)Math.Round(latest)
                    : null);
            string wifiLabel = pct.HasValue
                ? string.Format(CultureInfo.CurrentCulture, loc["PingTracer.Chart.WifiSignalValue"], pct.Value)
                : loc["PingTracer.Chart.WifiSignal"];
            items.Add(LegendItem(CreateDashedMarker(wifiBrush), wifiLabel, secondaryText));
        }

        items.Add(LegendItem(
            new Ellipse { Width = 10, Height = 10, Fill = caution },
            loc["PingTracer.Chart.AboveLimit"],
            secondaryText));

        Canvas cross = new() { Width = 10, Height = 10 };
        PingChartRenderer.AddCross(cross, 5, 5, 4, critical);
        items.Add(LegendItem(cross, loc["PingTracer.Chart.Rto"], secondaryText));

        foreach (UIElement item in items)
        {
            LegendPanel.Children.Add(item);
        }
    }

    internal static Canvas CreateDashedMarker(Brush stroke)
    {
        Canvas marker = new() { Width = 14, Height = 10 };
        marker.Children.Add(new Line
        {
            X1 = 0,
            Y1 = 5,
            X2 = 14,
            Y2 = 5,
            Stroke = stroke,
            StrokeThickness = 1.75,
            StrokeDashArray = new DoubleCollection { 3, 2 },
            Opacity = 0.75
        });
        return marker;
    }

    private static StackPanel LegendItem(FrameworkElement marker, string text, Brush foreground)
    {
        marker.VerticalAlignment = VerticalAlignment.Center;
        StackPanel item = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        item.Children.Add(marker);
        item.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center
        });
        return item;
    }
}
