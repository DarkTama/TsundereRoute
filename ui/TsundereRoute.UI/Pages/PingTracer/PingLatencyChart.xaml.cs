using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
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
    private IReadOnlyList<PingVpnMarker> _vpnMarkers = Array.Empty<PingVpnMarker>();
    private IReadOnlyList<PingVpnSpan> _vpnSpans = Array.Empty<PingVpnSpan>();
    private IReadOnlyList<PingVpnCluster> _renderedVpnClusters = Array.Empty<PingVpnCluster>();
    private IReadOnlyList<PingRtoStripItem> _stripItems = Array.Empty<PingRtoStripItem>();
    private PingChartViewMode _viewMode = PingChartViewMode.AllLines;
    private string? _focusedId;
    private IReadOnlyList<PingChartHit> _hits = Array.Empty<PingChartHit>();
    private long _windowMs = 5L * 60L * 1000L;
    private long _nowMs;
    private long _intervalMs = 1000;
    private double _highPingMs = HighPingThreshold.DefaultMs;
    private ILocalizer? _localizer;
    private Point? _pointer;
    private PointerSource _pointerSource;

    private enum PointerSource
    {
        Plot,
        WifiLane,
        RtoStrip
    }

    /// <summary>Raised when the focused host changes from a click on the legend.</summary>
    public event EventHandler? FocusChanged;

    public PingChartViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (_viewMode != value)
            {
                _viewMode = value;
                Render();
            }
        }
    }

    /// <summary>The target id drawn thick while the others fade; null when nothing is focused.</summary>
    public string? FocusedTargetId
    {
        get => _focusedId;
        set
        {
            if (!string.Equals(_focusedId, value, StringComparison.Ordinal))
            {
                _focusedId = value;
                Render();
            }
        }
    }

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
        int? currentWifiSignalPercent = null,
        IReadOnlyList<PingVpnMarker>? vpnMarkers = null,
        IReadOnlyList<PingVpnSpan>? vpnSpans = null)
    {
        _series = series;
        _windowMs = Math.Max(1000L, windowMs);
        _nowMs = nowMs;
        _intervalMs = intervalMs;
        _highPingMs = highPingMs;
        _localizer = localizer;
        _wifiSignalSegments = wifiSignalSegments ?? Array.Empty<IReadOnlyList<WifiSignalPoint>>();
        _currentWifiSignalPercent = currentWifiSignalPercent;
        _vpnMarkers = vpnMarkers ?? Array.Empty<PingVpnMarker>();
        _vpnSpans = vpnSpans ?? Array.Empty<PingVpnSpan>();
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

    private void WifiSignalCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        WifiSignalCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        Render();
    }

    private void RtoStripCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RtoStripCanvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        Render();
    }

    private void Render()
    {
        PlotCanvas.Children.Clear();
        RtoStripCanvas.Children.Clear();
        _stripItems = Array.Empty<PingRtoStripItem>();
        WifiSignalCanvas.Children.Clear();
        YAxisCanvas.Children.Clear();
        XAxisCanvas.Children.Clear();
        LegendPanel.Children.Clear();
        _hits = Array.Empty<PingChartHit>();
        _renderedVpnClusters = Array.Empty<PingVpnCluster>();

        if (_localizer is null)
        {
            return;
        }

        bool isDark = ActualTheme == ElementTheme.Dark;
        Brush critical = new SolidColorBrush(ToColor(PingChartPalette.Critical(isDark)));
        Brush caution = StatusVisualHelper.GetHighPingBrush();
        Brush wifiBrush = new SolidColorBrush(ToColor(PingChartPalette.WifiSignal(isDark)));
        Brush wifiWarning = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
        Brush wifiCritical = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);

        bool showWifiLane = _wifiSignalSegments.Count > 0 || _currentWifiSignalPercent.HasValue;
        Visibility laneVisibility = showWifiLane ? Visibility.Visible : Visibility.Collapsed;
        WifiSignalLaneLabel.Visibility = laneVisibility;
        WifiSignalLaneBorder.Visibility = laneVisibility;
        WifiSignalLaneLabel.Text = _localizer["PingTracer.Chart.WifiSignal"];
        RtoStripLabel.Text = _localizer["PingTracer.Chart.StripLabel"];

        int? latestWifiPct = _currentWifiSignalPercent ??
            (WifiSignalSeries.LatestValue(_wifiSignalSegments) is double latest
                ? (int)Math.Round(latest)
                : null);
        if (showWifiLane && latestWifiPct.HasValue)
        {
            WifiSignalValueText.Text = string.Format(CultureInfo.CurrentCulture, "{0}%", latestWifiPct.Value);
            WifiSignalValueBadge.Visibility = Visibility.Visible;
        }
        else
        {
            WifiSignalValueText.Text = string.Empty;
            WifiSignalValueBadge.Visibility = Visibility.Collapsed;
        }

        BuildLegend(critical, caution, wifiBrush);

        bool hasAnySample = _series.Any(t => t.Samples.Count > 0);
        EmptyOverlayText.Text = _localizer["PingTracer.Chart.Empty"];
        EmptyOverlayText.Visibility = hasAnySample ? Visibility.Collapsed : Visibility.Visible;

        double width = PlotCanvas.ActualWidth;
        double height = PlotCanvas.ActualHeight;
        if (width >= 10 && height >= 10)
        {
            Brush vpnBrush = new SolidColorBrush(isDark ? Color.FromArgb(255, 96, 165, 250) : Color.FromArgb(255, 37, 99, 235));
            Brush vpnTint = new SolidColorBrush(isDark ? Color.FromArgb(255, 96, 165, 250) : Color.FromArgb(255, 37, 99, 235));
            Brush vpnOffBrush = Resource("TextFillColorSecondaryBrush");
            ILocalizer loc = _localizer;

            PingChartScene scene = new(
                _series,
                _nowMs - _windowMs,
                _nowMs,
                _intervalMs,
                _highPingMs,
                string.Format(CultureInfo.CurrentCulture, _localizer["PingTracer.Chart.Limit"], _highPingMs),
                CultureInfo.CurrentCulture,
                _wifiSignalSegments,
                latestWifiPct,
                _vpnMarkers,
                _vpnSpans,
                cluster => PingVpnMarkers.FormatClusterLabel(cluster, loc),
                _viewMode,
                _focusedId,
                string.Format(CultureInfo.CurrentCulture, _localizer["PingTracer.Chart.LimitAbove"], _highPingMs));
            PingChartStyle style = new(
                Resource("DividerStrokeColorDefaultBrush"),
                Resource("TextFillColorSecondaryBrush"),
                critical,
                caution,
                new SolidColorBrush(isDark ? Color.FromArgb(220, 44, 44, 44) : Color.FromArgb(220, 250, 250, 250)),
                12,
                WifiSignal: wifiBrush,
                WifiSignalWarning: wifiWarning,
                WifiSignalCritical: wifiCritical,
                VpnMarker: vpnBrush,
                VpnOffMarker: vpnOffBrush,
                VpnTint: vpnTint,
                SummaryMedian: Resource("TextFillColorPrimaryBrush"),
                SummaryBand: new SolidColorBrush(isDark ? Color.FromArgb(255, 139, 139, 214) : Color.FromArgb(255, 124, 124, 201)));
            List<PingVpnCluster> clusters = [];
            _hits = PingChartRenderer.Draw(PlotCanvas, YAxisCanvas, XAxisCanvas, width, height, scene, style, clusters);
            _renderedVpnClusters = clusters;

            double stripWidth = RtoStripCanvas.ActualWidth >= 10 ? RtoStripCanvas.ActualWidth : width;
            _stripItems = PingChartRenderer.DrawRtoStrip(RtoStripCanvas, stripWidth, RtoStripCanvas.Height, scene, style);

            if (showWifiLane)
            {
                double laneWidth = WifiSignalCanvas.ActualWidth >= 10 ? WifiSignalCanvas.ActualWidth : width;
                double laneHeight = WifiSignalCanvas.ActualHeight >= 10 ? WifiSignalCanvas.ActualHeight : 40.0;
                PingChartRenderer.DrawWifiSignalLane(WifiSignalCanvas, laneWidth, laneHeight, scene, style);
            }
        }

        UpdateHoverTip();
    }

    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    private void PlotCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _pointer = e.GetCurrentPoint(PlotCanvas).Position;
        _pointerSource = PointerSource.Plot;
        UpdateHoverTip();
    }

    private void PlotCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerSource == PointerSource.Plot)
        {
            _pointer = null;
            UpdateHoverTip();
        }
    }

    private void RtoStripCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _pointer = e.GetCurrentPoint(RtoStripCanvas).Position;
        _pointerSource = PointerSource.RtoStrip;
        UpdateHoverTip();
    }

    private void RtoStripCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerSource == PointerSource.RtoStrip)
        {
            _pointer = null;
            UpdateHoverTip();
        }
    }

    private void WifiSignalCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _pointer = e.GetCurrentPoint(WifiSignalCanvas).Position;
        _pointerSource = PointerSource.WifiLane;
        UpdateHoverTip();
    }

    private void WifiSignalCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerSource == PointerSource.WifiLane)
        {
            _pointer = null;
            UpdateHoverTip();
        }
    }

    private void UpdateHoverTip()
    {
        Crosshair.Visibility = Visibility.Collapsed;
        if (_pointer is not Point pointer || _localizer is null)
        {
            HoverTip.Visibility = Visibility.Collapsed;
            return;
        }

        double plotWidth = PlotCanvas.ActualWidth;
        long windowMs = Math.Max(1000L, _windowMs);
        long startMs = _nowMs - windowMs;
        List<(Brush? Color, string Text)> lines = [];

        if (_pointerSource == PointerSource.RtoStrip)
        {
            PingRtoStripItem? item = _stripItems
                .Where(i => pointer.X >= i.LeftPx - 3 && pointer.X <= i.LeftPx + i.WidthPx + 3)
                .OrderBy(i => Math.Abs(pointer.X - (i.LeftPx + i.WidthPx / 2.0)))
                .Cast<PingRtoStripItem?>()
                .FirstOrDefault();
            if (item is not null)
            {
                lines.Add((null, string.Format(
                    CultureInfo.CurrentCulture,
                    _localizer["PingTracer.Chart.StripTime"],
                    PingTimeAxis.FormatClock(item.StartMs, CultureInfo.CurrentCulture),
                    PingTimeAxis.FormatClock(item.EndMs, CultureInfo.CurrentCulture),
                    item.Seconds)));
                lines.Add((null, string.Format(
                    CultureInfo.CurrentCulture,
                    _localizer["PingTracer.Chart.StripHosts"],
                    string.Join(", ", item.Hosts))));
            }
        }
        else if (_pointerSource == PointerSource.Plot)
        {
            if (plotWidth >= 10)
            {
                double frac = Math.Clamp(pointer.X / plotWidth, 0.0, 1.0);
                long pointerMs = startMs + (long)(frac * windowMs);
                long toleranceMs = Math.Max((long)(_intervalMs * 1.5), (long)(windowMs * 6.0 / plotWidth));
                IReadOnlyList<PingHoverRow> rows = PingHoverReadout.Build(
                    _series.Select(t => new PingSummaryInput(t.Id, t.DisplayName, t.Samples, t.IsGateway)).ToArray(),
                    pointerMs,
                    toleranceMs);
                if (rows.Count > 0)
                {
                    Crosshair.X1 = pointer.X;
                    Crosshair.X2 = pointer.X;
                    Crosshair.Y1 = 0;
                    Crosshair.Y2 = PlotCanvas.ActualHeight;
                    Crosshair.Visibility = Visibility.Visible;
                    lines.Add((null, PingTimeAxis.FormatClock(pointerMs, CultureInfo.CurrentCulture)));
                    foreach (PingHoverRow row in rows)
                    {
                        ChartTargetSeries? owner = _series.FirstOrDefault(t => t.Id == row.TargetId);
                        string value = row.LatencyMs is double ms
                            ? ms.ToString("0.#", CultureInfo.CurrentCulture) + " ms"
                            : _localizer["PingTracer.Chart.HoverRto"];
                        lines.Add((owner is null ? null : new SolidColorBrush(owner.Color), $"{row.Host}: {value}"));
                    }
                }
            }

            foreach (PingChartHit hit in _hits.Where(h => DistanceToSegment(pointer, h.From, h.To) <= HitDistance))
            {
                lines.Add((null, string.Format(CultureInfo.CurrentCulture, _localizer["PingTracer.Chart.Tooltip"], hit.Host, hit.Seconds)));
            }

            if (_renderedVpnClusters.Count > 0 && plotWidth >= 10)
            {
                foreach (PingVpnCluster cluster in _renderedVpnClusters)
                {
                    double x = Math.Clamp((double)(cluster.TimestampMs - startMs) / windowMs, 0.0, 1.0) * plotWidth;
                    if (Math.Abs(pointer.X - x) <= HitDistance)
                    {
                        lines.AddRange(PingVpnMarkers
                            .FormatClusterTooltipLines(cluster, _localizer, CultureInfo.CurrentCulture)
                            .Select(l => ((Brush?)null, l)));
                    }
                }
            }
        }

        if (_pointerSource == PointerSource.WifiLane && _wifiSignalSegments.Count > 0 && plotWidth >= 10)
        {
            double frac = Math.Clamp(pointer.X / plotWidth, 0.0, 1.0);
            long pointerMs = startMs + (long)(frac * windowMs);
            long pixelToleranceMs = (long)(windowMs * 16.0 / plotWidth);
            long maxDistMs = Math.Max(pixelToleranceMs, Math.Max(_intervalMs * 2L, 3000L));
            WifiSignalPoint? nearest = WifiSignalSeries.FindNearestPoint(_wifiSignalSegments, pointerMs, maxDistMs);
            if (nearest.HasValue)
            {
                string clock = PingTimeAxis.FormatClock(nearest.Value.TimestampMs, CultureInfo.CurrentCulture);
                lines.Add((null, string.Format(
                    CultureInfo.CurrentCulture,
                    _localizer["PingTracer.Chart.WifiSignalTooltip"],
                    clock,
                    (int)Math.Round(nearest.Value.SignalPercent))));
            }
        }

        if (lines.Count == 0)
        {
            HoverTip.Visibility = Visibility.Collapsed;
            return;
        }

        HoverTipText.Inlines.Clear();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                HoverTipText.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
            }

            if (lines[i].Color is Brush dot)
            {
                HoverTipText.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "\u25CF ", Foreground = dot });
            }

            HoverTipText.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = lines[i].Text });
        }

        HoverTip.Visibility = Visibility.Visible;
        HoverTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = HoverTip.DesiredSize;
        bool nearBottom = _pointerSource != PointerSource.Plot;
        double left = pointer.X + 12;
        if (left + size.Width > plotWidth)
        {
            left = pointer.X - 12 - size.Width;
        }

        Canvas.SetLeft(HoverTip, Math.Clamp(left, 0, Math.Max(0, plotWidth - size.Width)));
        if (nearBottom)
        {
            Canvas.SetTop(HoverTip, Math.Max(0, PlotCanvas.ActualHeight - size.Height - 4));
        }
        else
        {
            double top = pointer.Y - size.Height / 2.0;
            Canvas.SetTop(HoverTip, Math.Clamp(top, 0, Math.Max(0, PlotCanvas.ActualHeight - size.Height)));
        }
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

        List<UIElement> items = new(_series.Count + 5);
        ChartTargetSeries? focus = _focusedId is null ? null : _series.FirstOrDefault(t => t.Id == _focusedId);
        foreach (ChartTargetSeries target in _series)
        {
            bool allLost = target.Samples.Count > 0 && !target.Samples.Any(s => s.IsSuccess);
            StackPanel item = LegendItem(
                new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(target.Color) },
                allLost ? $"{target.DisplayName} ({noReplyText})" : target.DisplayName,
                allLost ? secondaryText : primaryText);
            items.Add(FocusableLegendItem(item, target, focus));
        }

        if (_viewMode == PingChartViewMode.Summary)
        {
            int externalCount = _series.Count(t => !t.IsGateway);
            items.Add(LegendItem(
                new Border { Width = 14, Height = 2, Background = primaryText },
                string.Format(CultureInfo.CurrentCulture, loc["Report.Full.MedianLegend"], externalCount),
                secondaryText));
            items.Add(LegendItem(
                new Border { Width = 14, Height = 8, Background = secondaryText, Opacity = 0.35 },
                loc["Report.Full.RangeLegend"],
                secondaryText));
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
            items.Add(LegendItem(CreateSignalAreaMarker(wifiBrush), wifiLabel, secondaryText));
        }

        PingYScale scale = PingNiceAxis.ComputeDataScale(_series.SelectMany(t => t.Samples
            .Where(x => x.TimestampMs >= _nowMs - _windowMs && x.TimestampMs <= _nowMs)));
        if (scale.Contains(_highPingMs))
        {
            items.Add(LegendItem(
                new Ellipse { Width = 10, Height = 10, Fill = caution },
                loc["PingTracer.Chart.AboveLimit"],
                secondaryText));
        }

        items.Add(LegendItem(
            new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = critical },
            loc["PingTracer.Chart.Rto"],
            secondaryText));

        foreach (UIElement item in items)
        {
            LegendPanel.Children.Add(item);
        }
    }

    private Border FocusableLegendItem(StackPanel content, ChartTargetSeries target, ChartTargetSeries? focus)
    {
        bool isFocus = focus is not null && focus.Id == target.Id;
        Border wrapper = new()
        {
            Child = content,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(-6, -2, -6, -2),
            Background = isFocus
                ? Resource("ControlFillColorSecondaryBrush")
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Opacity = focus is not null && !isFocus ? 0.45 : 1.0
        };
        ToolTipService.SetToolTip(wrapper, _localizer?["PingTracer.Chart.FocusHint"]);
        string id = target.Id;
        wrapper.Tapped += (_, e) =>
        {
            e.Handled = true;
            _focusedId = string.Equals(_focusedId, id, StringComparison.Ordinal) ? null : id;
            Render();
            FocusChanged?.Invoke(this, EventArgs.Empty);
        };
        return wrapper;
    }

    internal static Border CreateSignalAreaMarker(Brush fill) => new()
    {
        Width = 10,
        Height = 10,
        CornerRadius = new CornerRadius(2),
        Background = fill,
        BorderBrush = fill,
        BorderThickness = new Thickness(1),
        Opacity = 0.75
    };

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
