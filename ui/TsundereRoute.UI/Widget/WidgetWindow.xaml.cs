using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Widget;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace TsundereRoute.UI.Widget;

public sealed partial class WidgetWindow : Window
{
    private const double CompactWidthDip = 240.0;
    private const double CompactHeightDip = 76.0;
    private const double ExpandedHeightBaseDip = 164.0;
    private const double ExpandedHeightWithPingMonDip = 186.0;

    private const string ChevronDownGlyph = "\uE70D";
    private const string ChevronUpGlyph = "\uE70E";

    private static readonly TimeSpan SparklineMinRepaintInterval = TimeSpan.FromMilliseconds(500);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AppServices _services;
    private readonly LatencyRingBuffer _ringBuffer = new(LatencyRingBuffer.DefaultCapacity);
    private readonly SseClient _pingMonSse;
    private readonly DispatcherQueueTimer _summarySampleTimer;
    private readonly DispatcherQueueTimer _sparklineTimer;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private nint _hwnd;
    private bool _isExpanded;
    private int _opacityPercent = WidgetWindowState.DefaultOpacityPercent;
    private bool _isLocked;
    private bool _isPointerDown;
    private bool _isDragging;
    private bool _isClosed;

    private uint _dragPointerId;
    private WidgetNativeMethods.POINT _dragStartScreenPos;
    private PointInt32 _dragStartWindowPos;

    private bool _isPingMonRunning;
    private string? _activePingMonTargetId;
    private long _lastPingMonSampleTsMs;
    private bool _hasPingMonStats;
    private double _pingMonLossPct;
    private double _pingMonJitterMs = -1;
    private double? _latestLatencyMs;

    private bool _sparklineDirty;
    private long _lastSparklineRenderTicks;
    private XamlRoot? _subscribedXamlRoot;
    private bool _usesSolidFallback;

    public WidgetWindow(AppServices services, WidgetWindowState? initialState)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);

        if (initialState is not null)
        {
            _isExpanded = initialState.IsExpanded;
            _opacityPercent = WidgetWindowState.NormalizeOpacityPercent(initialState.OpacityPercent);
            _isLocked = initialState.IsLocked;
        }

        ConfigureBackdrop();
        ConfigureWindowChrome(initialState);

        _pingMonSse = _services.CreateSseClient("/api/pingmon/stream");
        _pingMonSse.EventReceived += OnPingMonEventReceived;
        _pingMonSse.Disconnected += OnPingMonDisconnected;

        DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
        _summarySampleTimer = queue.CreateTimer();
        _summarySampleTimer.Interval = TimeSpan.FromSeconds(1);
        _summarySampleTimer.Tick += OnSummarySampleTimerTick;

        _sparklineTimer = queue.CreateTimer();
        _sparklineTimer.Interval = SparklineMinRepaintInterval;
        _sparklineTimer.IsRepeating = false;
        _sparklineTimer.Tick += OnSparklineTimerTick;

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;
        AppWindow.Changed += OnAppWindowChanged;
        RootBorder.Loaded += OnRootBorderLoaded;
        Closed += OnWindowClosed;

        ApplyModeVisuals(resizeWindow: false);
        ApplyLocalizedText();
        SyncMenuChecks();
        SeedInitialSummarySample();
        RefreshUi();

        _summarySampleTimer.Start();
        _pingMonSse.Start();
    }

    public WidgetWindowState CaptureState(bool isOpen)
    {
        PointInt32 pos = AppWindow.Position;
        return new WidgetWindowState
        {
            X = pos.X,
            Y = pos.Y,
            IsExpanded = _isExpanded,
            OpacityPercent = _opacityPercent,
            IsLocked = _isLocked,
            IsOpen = isOpen
        };
    }

    public void PersistState(bool isOpen)
    {
        if (_isClosed)
        {
            return;
        }

        _services.WindowStateStore.SaveWidgetState(CaptureState(isOpen));
    }

    private void ConfigureBackdrop()
    {
        try
        {
            if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                _usesSolidFallback = false;
                return;
            }
        }
        catch (Exception)
        {
            // Fall back to solid Fluent surface when DesktopAcrylic is unavailable.
        }

        _usesSolidFallback = true;
        ApplySolidFallbackBackground();
    }

    private void ApplySolidFallbackBackground()
    {
        if (!_usesSolidFallback)
        {
            return;
        }

        if (Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out object? brush) &&
            brush is Brush resolved)
        {
            RootBorder.Background = resolved;
        }
    }

    public void EnsureAlwaysOnTop()
    {
        if (_isClosed)
        {
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
        }

        WidgetNativeMethods.EnsureTopMost(_hwnd);
    }

    private void ConfigureWindowChrome(WidgetWindowState? saved)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
        }

        WidgetNativeMethods.ApplyRoundedCorners(_hwnd, IsDarkTheme());
        WidgetNativeMethods.ApplyWindowOpacity(_hwnd, _opacityPercent);

        double dpiScale = GetCurrentDpiScale();
        SizeInt32 targetSize = GetTargetPixelSize(dpiScale);
        (IReadOnlyList<PixelRect> workAreas, PixelRect primaryWorkArea) = GetVisibleWorkAreas();
        int defaultMarginPx = WidgetGeometry.ScaleDipToPixels(WidgetGeometry.DefaultEdgeMarginDip, dpiScale);

        PixelPoint restoredPos = WidgetGeometry.RestoreOrDefaultPosition(
            saved,
            targetSize.Width,
            targetSize.Height,
            workAreas,
            primaryWorkArea,
            defaultMarginPx);

        AppWindow.MoveAndResize(new RectInt32(restoredPos.X, restoredPos.Y, targetSize.Width, targetSize.Height));
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isClosed || !sender.IsVisible)
        {
            return;
        }

        if ((args.DidZOrderChange || args.DidVisibilityChange) && !WidgetNativeMethods.IsTopMost(_hwnd))
        {
            EnsureAlwaysOnTop();
        }
    }

    private void OnRootBorderLoaded(object sender, RoutedEventArgs e)
    {
        if (RootBorder.XamlRoot is not null && !ReferenceEquals(_subscribedXamlRoot, RootBorder.XamlRoot))
        {
            if (_subscribedXamlRoot is not null)
            {
                _subscribedXamlRoot.Changed -= OnXamlRootChanged;
            }

            _subscribedXamlRoot = RootBorder.XamlRoot;
            _subscribedXamlRoot.Changed += OnXamlRootChanged;
        }

        WidgetNativeMethods.ApplyRoundedCorners(_hwnd, IsDarkTheme());
        WidgetNativeMethods.ApplyWindowOpacity(_hwnd, _opacityPercent);
        ResizeAndClamp(preserveBottomEdge: false);
        AppWindow.IsShownInSwitchers = false;
        EnsureAlwaysOnTop();
        RequestSparklineRepaint(forceImmediate: true);
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        ResizeAndClamp(preserveBottomEdge: false);
        RequestSparklineRepaint(forceImmediate: true);
    }

    private double GetCurrentDpiScale()
    {
        if (RootBorder.XamlRoot is not null && RootBorder.XamlRoot.RasterizationScale > 0)
        {
            return RootBorder.XamlRoot.RasterizationScale;
        }

        return WidgetNativeMethods.GetDpiScale(_hwnd);
    }

    private double GetTargetHeightDip()
    {
        if (!_isExpanded)
        {
            return CompactHeightDip;
        }

        return _hasPingMonStats ? ExpandedHeightWithPingMonDip : ExpandedHeightBaseDip;
    }

    private SizeInt32 GetTargetPixelSize(double dpiScale)
    {
        int width = WidgetGeometry.ScaleDipToPixels(CompactWidthDip, dpiScale);
        int height = WidgetGeometry.ScaleDipToPixels(GetTargetHeightDip(), dpiScale);
        return new SizeInt32(width, height);
    }

    private void ResizeAndClamp(bool preserveBottomEdge)
    {
        if (_isClosed || AppWindow is null)
        {
            return;
        }

        double dpiScale = GetCurrentDpiScale();
        SizeInt32 oldSize = AppWindow.Size;
        PointInt32 oldPos = AppWindow.Position;
        SizeInt32 newSize = GetTargetPixelSize(dpiScale);

        (IReadOnlyList<PixelRect> workAreas, PixelRect primaryWorkArea) = GetVisibleWorkAreas();
        PixelRect currentRect = new(oldPos.X, oldPos.Y, oldSize.Width, oldSize.Height);
        PixelRect monitorArea = WidgetGeometry.SelectMonitorWorkArea(currentRect, workAreas, primaryWorkArea);

        int nextY = oldPos.Y;
        if (preserveBottomEdge && oldSize.Height > 0 && oldSize.Height != newSize.Height)
        {
            int snapThresholdPx = WidgetGeometry.ScaleDipToPixels(WidgetGeometry.DefaultSnapDistanceDip, dpiScale);
            bool dockedBottom = Math.Abs((oldPos.Y + oldSize.Height) - monitorArea.Bottom) <= snapThresholdPx;
            if (dockedBottom)
            {
                nextY = monitorArea.Bottom - newSize.Height;
            }
        }

        PixelPoint clamped = WidgetGeometry.ClampToWorkArea(
            new PixelPoint(oldPos.X, nextY),
            newSize.Width,
            newSize.Height,
            monitorArea);

        if (clamped.X != oldPos.X || clamped.Y != oldPos.Y ||
            newSize.Width != oldSize.Width || newSize.Height != oldSize.Height)
        {
            AppWindow.MoveAndResize(new RectInt32(clamped.X, clamped.Y, newSize.Width, newSize.Height));
        }
    }

    private static (IReadOnlyList<PixelRect> WorkAreas, PixelRect Primary) GetVisibleWorkAreas()
    {
        DisplayArea primaryDisplay = DisplayArea.Primary;
        PixelRect primaryRect = ToPixelRect(primaryDisplay.WorkArea);

        List<PixelRect> areas = [];
        IReadOnlyList<DisplayArea> all = DisplayArea.FindAll();
        for (int i = 0; i < all.Count; i++)
        {
            DisplayArea display = all[i];
            if (display is not null)
            {
                areas.Add(ToPixelRect(display.WorkArea));
            }
        }

        if (areas.Count == 0)
        {
            areas.Add(primaryRect);
        }

        return (areas, primaryRect);
    }

    private static PixelRect ToPixelRect(RectInt32 rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);

    private bool IsDarkTheme() => RootBorder.ActualTheme == ElementTheme.Dark;

    private void RootBorder_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isClosed || _isLocked)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(RootBorder);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (!WidgetNativeMethods.TryGetCursorPos(out WidgetNativeMethods.POINT cursorPos))
        {
            return;
        }

        _isPointerDown = true;
        _isDragging = false;
        _dragPointerId = e.Pointer.PointerId;
        _dragStartScreenPos = cursorPos;
        _dragStartWindowPos = AppWindow.Position;
        RootBorder.CapturePointer(e.Pointer);
    }

    private void RootBorder_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isClosed || !_isPointerDown || _isLocked || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(RootBorder);
        if (!point.Properties.IsLeftButtonPressed)
        {
            CompleteDrag();
            return;
        }

        if (!WidgetNativeMethods.TryGetCursorPos(out WidgetNativeMethods.POINT cursorPos))
        {
            return;
        }

        int dx = cursorPos.X - _dragStartScreenPos.X;
        int dy = cursorPos.Y - _dragStartScreenPos.Y;

        if (!_isDragging)
        {
            if (Math.Abs(dx) < 3 && Math.Abs(dy) < 3)
            {
                return;
            }

            _isDragging = true;
        }

        e.Handled = true;
        AppWindow.Move(new PointInt32(_dragStartWindowPos.X + dx, _dragStartWindowPos.Y + dy));
    }

    private void RootBorder_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDown && e.Pointer.PointerId == _dragPointerId)
        {
            CompleteDrag();
        }
    }

    private void RootBorder_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDown && e.Pointer.PointerId == _dragPointerId)
        {
            CompleteDrag();
        }
    }

    private void CompleteDrag()
    {
        bool wasDragging = _isDragging;
        _isPointerDown = false;
        _isDragging = false;
        RootBorder.ReleasePointerCaptures();

        if (wasDragging && !_isClosed)
        {
            SnapAfterDrag();
            PersistState(isOpen: true);
        }
    }

    private void RootBorder_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_isClosed || _isDragging)
        {
            return;
        }

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _isPointerDown = false;
        _isDragging = false;
        RootBorder.ReleasePointerCaptures();
        e.Handled = true;
        SetExpanded(!_isExpanded);
    }

    private void SnapAfterDrag()
    {
        double dpiScale = GetCurrentDpiScale();
        int snapDistancePx = WidgetGeometry.ScaleDipToPixels(WidgetGeometry.DefaultSnapDistanceDip, dpiScale);
        SizeInt32 targetSize = GetTargetPixelSize(dpiScale);
        PointInt32 currentPos = AppWindow.Position;

        (IReadOnlyList<PixelRect> workAreas, PixelRect primaryWorkArea) = GetVisibleWorkAreas();
        PixelPoint snapped = WidgetGeometry.SnapAndClamp(
            new PixelPoint(currentPos.X, currentPos.Y),
            targetSize.Width,
            targetSize.Height,
            workAreas,
            primaryWorkArea,
            snapDistancePx);

        if (snapped.X != currentPos.X || snapped.Y != currentPos.Y ||
            targetSize.Width != AppWindow.Size.Width || targetSize.Height != AppWindow.Size.Height)
        {
            AppWindow.MoveAndResize(new RectInt32(snapped.X, snapped.Y, targetSize.Width, targetSize.Height));
        }

        EnsureAlwaysOnTop();
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ButtonBase)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void ExpandButton_Click(object sender, RoutedEventArgs e) => SetExpanded(!_isExpanded);

    private void OpenAppMenuItem_Click(object sender, RoutedEventArgs e) =>
        _services.WindowManager.ShowMainWindow();

    private void CompactModeMenuItem_Click(object sender, RoutedEventArgs e) => SetExpanded(false);

    private void ExpandedModeMenuItem_Click(object sender, RoutedEventArgs e) => SetExpanded(true);

    private void Opacity100MenuItem_Click(object sender, RoutedEventArgs e) => SetOpacityPercent(100);

    private void Opacity85MenuItem_Click(object sender, RoutedEventArgs e) => SetOpacityPercent(85);

    private void Opacity70MenuItem_Click(object sender, RoutedEventArgs e) => SetOpacityPercent(70);

    private void LockPositionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _isLocked = LockPositionMenuItem.IsChecked;
        PersistState(isOpen: true);
    }

    private void CloseWidgetMenuItem_Click(object sender, RoutedEventArgs e) =>
        _services.WidgetHost.Hide();

    private void SetExpanded(bool expanded)
    {
        if (_isExpanded == expanded)
        {
            SyncMenuChecks();
            return;
        }

        _isExpanded = expanded;
        ApplyModeVisuals(resizeWindow: true);
        SyncMenuChecks();
        UpdateExpandButtonAccessibility();
        PersistState(isOpen: true);
    }

    private void SetOpacityPercent(int opacityPercent)
    {
        int normalized = WidgetWindowState.NormalizeOpacityPercent(opacityPercent);
        if (_opacityPercent == normalized)
        {
            SyncMenuChecks();
            return;
        }

        _opacityPercent = normalized;
        WidgetNativeMethods.ApplyWindowOpacity(_hwnd, _opacityPercent);
        SyncMenuChecks();
        PersistState(isOpen: true);
    }

    private void ApplyModeVisuals(bool resizeWindow)
    {
        ExpandedSection.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
        ExpandChevronIcon.Glyph = _isExpanded ? ChevronUpGlyph : ChevronDownGlyph;

        if (resizeWindow)
        {
            ResizeAndClamp(preserveBottomEdge: true);
        }
    }

    private void SyncMenuChecks()
    {
        CompactModeMenuItem.IsChecked = !_isExpanded;
        ExpandedModeMenuItem.IsChecked = _isExpanded;
        Opacity100MenuItem.IsChecked = _opacityPercent == 100;
        Opacity85MenuItem.IsChecked = _opacityPercent == 85;
        Opacity70MenuItem.IsChecked = _opacityPercent == 70;
        LockPositionMenuItem.IsChecked = _isLocked;
    }

    private void RootBorder_ActualThemeChanged(FrameworkElement sender, object args)
    {
        WidgetNativeMethods.ApplyRoundedCorners(_hwnd, IsDarkTheme());
        ApplySolidFallbackBackground();
        RefreshUi();
    }

    private void SparklineHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SparklineHost.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        RequestSparklineRepaint(forceImmediate: true);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        ApplyLocalizedText();
        RefreshUi();
    }

    private void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        if (!_services.SummaryStore.IsConnected && _isPingMonRunning)
        {
            ResetPingMonState();
        }

        if (!_isPingMonRunning && _services.SummaryStore.Summary is { LatencyMs: > 0 } summary)
        {
            _latestLatencyMs = summary.LatencyMs;
            if (_ringBuffer.IsEmpty)
            {
                _ringBuffer.Push(summary.LatencyMs);
                RequestSparklineRepaint();
            }
        }

        RefreshUi();
    }

    private void SeedInitialSummarySample()
    {
        if (_services.SummaryStore.IsConnected && _services.SummaryStore.Summary is { LatencyMs: > 0 } summary)
        {
            _latestLatencyMs = summary.LatencyMs;
            _ringBuffer.Push(summary.LatencyMs);
        }
    }

    private void OnSummarySampleTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isClosed || _isPingMonRunning)
        {
            return;
        }

        if (!_services.SummaryStore.IsConnected)
        {
            return;
        }

        SummarySnapshot? summary = _services.SummaryStore.Summary;
        if (summary is null)
        {
            return;
        }

        if (summary.LatencyMs > 0)
        {
            _latestLatencyMs = summary.LatencyMs;
            _ringBuffer.Push(summary.LatencyMs);
        }
        else
        {
            _latestLatencyMs = null;
            _ringBuffer.Push(null);
        }

        UpdateLatencyDisplay();
        RequestSparklineRepaint();
    }

    private void OnPingMonEventReceived(object? sender, SseEvent sseEvent)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(sseEvent.Data))
        {
            return;
        }

        PingMonStreamPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PingMonStreamPayload>(sseEvent.Data, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (payload is null)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => ApplyPingMonPayload(payload));
    }

    private void OnPingMonDisconnected(object? sender, SseDisconnectedEventArgs e)
    {
        if (_isClosed || e.Reason == SseDisconnectReason.Cancelled)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (_isClosed || !_isPingMonRunning)
            {
                return;
            }

            ResetPingMonState();
            RefreshUi();
        });
    }

    private void ApplyPingMonPayload(PingMonStreamPayload payload)
    {
        if (_isClosed)
        {
            return;
        }

        PingMonStatus status = payload.Status;
        if (!status.Running || status.Targets.Count == 0)
        {
            if (_isPingMonRunning || _hasPingMonStats)
            {
                ResetPingMonState();
                RefreshUi();
            }

            return;
        }

        PingMonTargetStatus selectedTarget = SelectPrimaryPingMonTarget(status.Targets);
        bool targetChanged = !_isPingMonRunning ||
                             !string.Equals(_activePingMonTargetId, selectedTarget.Id, StringComparison.Ordinal);

        if (targetChanged)
        {
            _isPingMonRunning = true;
            _activePingMonTargetId = selectedTarget.Id;
            _lastPingMonSampleTsMs = 0;
            _ringBuffer.Clear();

            _ = SeedPingMonHistoryAsync(selectedTarget.Id, status.NowMs);
        }

        if (payload.Delta.TryGetValue(selectedTarget.Id, out List<double[]>? samples) && samples.Count > 0)
        {
            foreach (double[] sample in samples)
            {
                AppendPingMonTriple(sample);
            }
        }
        else if (_ringBuffer.IsEmpty && selectedTarget.Stats.LastMs >= 0)
        {
            _ringBuffer.Push(selectedTarget.Stats.LastMs);
        }

        bool previousHasStats = _hasPingMonStats;
        _hasPingMonStats = selectedTarget.Stats.Sent > 0;
        _pingMonLossPct = selectedTarget.Stats.LossPct;
        _pingMonJitterMs = selectedTarget.Stats.JitterMs;

        _latestLatencyMs = selectedTarget.Stats.LastMs >= 0
            ? selectedTarget.Stats.LastMs
            : _ringBuffer.LatestValid;

        if (_isExpanded && previousHasStats != _hasPingMonStats)
        {
            ResizeAndClamp(preserveBottomEdge: true);
        }

        UpdateLatencyDisplay();
        UpdatePingMonStatsRow();
        RequestSparklineRepaint();
    }

    private async Task SeedPingMonHistoryAsync(string targetId, long nowMs)
    {
        try
        {
            long sinceMs = Math.Max(0, nowMs - 60_000);
            IReadOnlyList<double[]> history = await _services.ApiClient
                .GetPingMonHistoryAsync(targetId, sinceMs, _lifetimeCts.Token)
                .ConfigureAwait(false);

            if (history.Count == 0)
            {
                return;
            }

            _services.UiDispatcher.TryEnqueue(() =>
            {
                if (_isClosed || !_isPingMonRunning ||
                    !string.Equals(_activePingMonTargetId, targetId, StringComparison.Ordinal))
                {
                    return;
                }

                // Only seed if live deltas haven't already advanced past history.
                int startIdx = Math.Max(0, history.Count - LatencyRingBuffer.DefaultCapacity);
                if (_lastPingMonSampleTsMs == 0)
                {
                    _ringBuffer.Clear();
                    for (int i = startIdx; i < history.Count; i++)
                    {
                        AppendPingMonTriple(history[i]);
                    }

                    if (!_latestLatencyMs.HasValue && _ringBuffer.LatestValid.HasValue)
                    {
                        _latestLatencyMs = _ringBuffer.LatestValid;
                        UpdateLatencyDisplay();
                    }

                    RequestSparklineRepaint();
                }
            });
        }
        catch (Exception)
        {
            // Non-critical initial history seed; SSE deltas will still populate the sparkline.
        }
    }

    private void AppendPingMonTriple(double[] triple)
    {
        if (triple.Length < 3)
        {
            return;
        }

        long tsMs = (long)triple[0];
        if (tsMs <= _lastPingMonSampleTsMs)
        {
            return;
        }

        _lastPingMonSampleTsMs = tsMs;
        double rttMs = triple[1];
        int statusCode = (int)triple[2];

        if (statusCode == 0 && rttMs >= 0)
        {
            _ringBuffer.Push(rttMs);
        }
        else
        {
            _ringBuffer.Push(null);
        }
    }

    private static PingMonTargetStatus SelectPrimaryPingMonTarget(IReadOnlyList<PingMonTargetStatus> targets)
    {
        // Prefer an external (non-gateway) unblocked target with samples so the widget
        // reflects internet latency rather than local router RTT when both are monitored.
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Samples > 0 && !targets[i].Blocked &&
                !string.Equals(targets[i].Id, "gateway", StringComparison.OrdinalIgnoreCase))
            {
                return targets[i];
            }
        }

        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Samples > 0 && !targets[i].Blocked)
            {
                return targets[i];
            }
        }

        return targets[0];
    }

    private void ResetPingMonState()
    {
        bool hadStats = _hasPingMonStats;
        _isPingMonRunning = false;
        _activePingMonTargetId = null;
        _lastPingMonSampleTsMs = 0;
        _hasPingMonStats = false;
        _pingMonLossPct = 0;
        _pingMonJitterMs = -1;
        _ringBuffer.Clear();

        if (_services.SummaryStore.IsConnected && _services.SummaryStore.Summary is { LatencyMs: > 0 } summary)
        {
            _latestLatencyMs = summary.LatencyMs;
            _ringBuffer.Push(summary.LatencyMs);
        }
        else
        {
            _latestLatencyMs = null;
        }

        if (_isExpanded && hadStats)
        {
            ResizeAndClamp(preserveBottomEdge: true);
        }

        RequestSparklineRepaint(forceImmediate: true);
    }

    private void ApplyLocalizedText()
    {
        var loc = _services.Localizer;

        Title = loc["Widget.Title"];
        LatencyUnitText.Text = loc["Dashboard.LatencyUnit"];
        ModeLabelText.Text = loc["Dashboard.Mode"];

        OpenAppMenuItem.Text = loc["Widget.Menu.OpenApp"];
        CompactModeMenuItem.Text = loc["Widget.Menu.Compact"];
        ExpandedModeMenuItem.Text = loc["Widget.Menu.Expanded"];
        OpacitySubMenuItem.Text = loc["Widget.Menu.Opacity"];
        Opacity100MenuItem.Text = loc["Widget.Menu.Opacity100"];
        Opacity85MenuItem.Text = loc["Widget.Menu.Opacity85"];
        Opacity70MenuItem.Text = loc["Widget.Menu.Opacity70"];
        LockPositionMenuItem.Text = loc["Widget.Menu.LockPosition"];
        CloseWidgetMenuItem.Text = loc["Widget.Menu.Close"];

        UpdateExpandButtonAccessibility();
    }

    private void UpdateExpandButtonAccessibility()
    {
        var loc = _services.Localizer;
        string tooltip = _isExpanded ? loc["Widget.CollapseTooltip"] : loc["Widget.ExpandTooltip"];
        AutomationProperties.SetName(ExpandButton, tooltip);
        ToolTipService.SetToolTip(ExpandButton, tooltip);
    }

    private void RefreshUi()
    {
        if (_isClosed)
        {
            return;
        }

        var loc = _services.Localizer;
        SummarySnapshot? summary = _services.SummaryStore.Summary;
        ConnectionState connState = _services.SummaryStore.ConnectionState;

        WidgetVisualMapping visual = WidgetPresentation.MapVisualState(summary, connState);
        Brush statusBrush = GetBrushForTone(visual.Tone);

        StatusDot.Fill = statusBrush;
        SparklinePath.Stroke = statusBrush;
        LinkLabelText.Text = WidgetPresentation.FormatLinkLabel(summary, connState, loc);

        string? badgeLabel = WidgetPresentation.GetBadgeLabel(visual.Badge, loc);
        if (!string.IsNullOrEmpty(badgeLabel))
        {
            Brush amberBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
            StatusBadge.BorderBrush = amberBrush;
            StatusBadgeText.Foreground = amberBrush;
            StatusBadgeText.Text = badgeLabel;
            StatusBadge.Visibility = Visibility.Visible;
        }
        else
        {
            StatusBadge.Visibility = Visibility.Collapsed;
        }

        // Mute text subtly when offline while preserving native ThemeResource foreground bindings
        double contentOpacity = visual.IsOffline ? 0.6 : 1.0;
        LinkLabelText.Opacity = contentOpacity;
        LatencyValueText.Opacity = contentOpacity;
        SparklinePath.Opacity = visual.IsOffline ? 0.35 : 1.0;

        UpdateLatencyDisplay();

        // Expanded rows
        if (summary is not null && !visual.IsOffline)
        {
            PrimaryLinkNameText.Text = string.IsNullOrWhiteSpace(summary.PrimaryName)
                ? loc["Dashboard.PrimaryLink"]
                : summary.PrimaryName;
            PrimaryLinkStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.PrimaryState);
            PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.PrimaryState);

            string secondaryDisplay = string.IsNullOrWhiteSpace(summary.SecondaryName)
                ? loc["Dashboard.SecondaryLink"]
                : summary.SecondaryName;
            if (!string.IsNullOrWhiteSpace(summary.ActiveSsid) &&
                !string.Equals(summary.ActiveSsid, secondaryDisplay, StringComparison.OrdinalIgnoreCase))
            {
                secondaryDisplay = $"{secondaryDisplay} ({summary.ActiveSsid})";
            }

            SecondaryLinkNameText.Text = secondaryDisplay;
            SecondaryLinkStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.SecondaryState);
            SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.SecondaryState, isFailoverActive: visual.IsFailoverActive);

            ModeValueText.Text = StatusVisualHelper.GetLocalizedMode(loc, summary.Mode);
        }
        else
        {
            PrimaryLinkNameText.Text = loc["Dashboard.PrimaryLink"];
            PrimaryLinkStateText.Text = loc["Widget.Offline"];
            PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown);

            SecondaryLinkNameText.Text = loc["Dashboard.SecondaryLink"];
            SecondaryLinkStateText.Text = loc["Widget.Offline"];
            SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown);

            ModeValueText.Text = "--";
        }

        UpdatePingMonStatsRow();
    }

    private void UpdateLatencyDisplay()
    {
        bool isOffline = !_services.SummaryStore.IsConnected;
        double? latency = isOffline
            ? null
            : _latestLatencyMs ?? (_services.SummaryStore.Summary is { LatencyMs: > 0 } s ? s.LatencyMs : null);

        string formatted = WidgetPresentation.FormatLatencyNumber(latency, CultureInfo.CurrentCulture);
        LatencyValueText.Text = formatted;
        LatencyUnitText.Visibility = formatted == "--" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdatePingMonStatsRow()
    {
        if (!_hasPingMonStats || !_services.SummaryStore.IsConnected)
        {
            PingMonStatsRow.Visibility = Visibility.Collapsed;
            return;
        }

        var loc = _services.Localizer;
        string lossText = WidgetPresentation.FormatLossPercent(_pingMonLossPct, CultureInfo.CurrentCulture);
        string jitterText = WidgetPresentation.FormatJitter(_pingMonJitterMs, loc["Dashboard.LatencyUnit"], CultureInfo.CurrentCulture);

        LossValueText.Text = $"{loc["Widget.LossLabel"]} {lossText}";
        JitterValueText.Text = $"{loc["Widget.JitterLabel"]} {jitterText}";
        PingMonStatsRow.Visibility = Visibility.Visible;
    }

    private void RequestSparklineRepaint(bool forceImmediate = false)
    {
        if (_isClosed)
        {
            return;
        }

        long nowTicks = Stopwatch.GetTimestamp();
        double elapsedMs = _lastSparklineRenderTicks == 0
            ? double.MaxValue
            : (nowTicks - _lastSparklineRenderTicks) * 1000.0 / Stopwatch.Frequency;

        if (forceImmediate || elapsedMs >= SparklineMinRepaintInterval.TotalMilliseconds)
        {
            _sparklineDirty = false;
            _sparklineTimer.Stop();
            _lastSparklineRenderTicks = nowTicks;
            RenderSparkline();
            return;
        }

        _sparklineDirty = true;
        if (!_sparklineTimer.IsRunning)
        {
            double remainingMs = Math.Max(16.0, SparklineMinRepaintInterval.TotalMilliseconds - elapsedMs);
            _sparklineTimer.Interval = TimeSpan.FromMilliseconds(remainingMs);
            _sparklineTimer.Start();
        }
    }

    private void OnSparklineTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isClosed || !_sparklineDirty)
        {
            return;
        }

        _sparklineDirty = false;
        _lastSparklineRenderTicks = Stopwatch.GetTimestamp();
        RenderSparkline();
    }

    private void RenderSparkline()
    {
        double width = SparklineHost.ActualWidth;
        double height = SparklineHost.ActualHeight;
        if (width <= 1 || height <= 1)
        {
            return;
        }

        SparklineResult mapped = SparklineMapper.Map(
            _ringBuffer.Snapshot(),
            width,
            height,
            verticalPadding: 1.0,
            slotCount: LatencyRingBuffer.DefaultCapacity);

        if (!mapped.HasPoints)
        {
            SparklinePath.Data = null;
            return;
        }

        PathGeometry geometry = new();
        foreach (IReadOnlyList<SparklinePoint> segment in mapped.Segments)
        {
            if (segment.Count == 0)
            {
                continue;
            }

            PathFigure figure = new()
            {
                StartPoint = new Windows.Foundation.Point(segment[0].X, segment[0].Y),
                IsClosed = false,
                IsFilled = false
            };

            if (segment.Count == 1)
            {
                double x2 = Math.Max(0, segment[0].X - 0.5);
                figure.Segments.Add(new LineSegment
                {
                    Point = new Windows.Foundation.Point(x2, segment[0].Y)
                });
            }
            else
            {
                PolyLineSegment poly = new();
                for (int i = 1; i < segment.Count; i++)
                {
                    poly.Points.Add(new Windows.Foundation.Point(segment[i].X, segment[i].Y));
                }

                figure.Segments.Add(poly);
            }

            geometry.Figures.Add(figure);
        }

        SparklinePath.Data = geometry;
    }

    private static Brush GetBrushForTone(WidgetVisualTone tone) =>
        tone switch
        {
            WidgetVisualTone.Healthy => StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy),
            WidgetVisualTone.Warning => StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded),
            WidgetVisualTone.Down => StatusVisualHelper.GetStateBrush(ProbeStateKind.Down),
            _ => StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown)
        };

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();

        _summarySampleTimer.Stop();
        _summarySampleTimer.Tick -= OnSummarySampleTimerTick;
        _sparklineTimer.Stop();
        _sparklineTimer.Tick -= OnSparklineTimerTick;

        _pingMonSse.EventReceived -= OnPingMonEventReceived;
        _pingMonSse.Disconnected -= OnPingMonDisconnected;
        _pingMonSse.Dispose();

        _services.Localizer.LanguageChanged -= OnLanguageChanged;
        _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
        AppWindow.Changed -= OnAppWindowChanged;
        RootBorder.Loaded -= OnRootBorderLoaded;

        if (_subscribedXamlRoot is not null)
        {
            _subscribedXamlRoot.Changed -= OnXamlRootChanged;
            _subscribedXamlRoot = null;
        }

        Closed -= OnWindowClosed;
    }
}
