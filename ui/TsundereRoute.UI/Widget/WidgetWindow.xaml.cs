using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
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
using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Widget;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace TsundereRoute.UI.Widget;

public sealed partial class WidgetWindow : Window
{
    private const string ChevronDownGlyph = "\uE70D";
    private const string ChevronUpGlyph = "\uE70E";

    private static readonly TimeSpan SparklineMinRepaintInterval = TimeSpan.FromMilliseconds(500);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AppServices _services;
    private readonly LatencyRingBuffer _ringBuffer = new(LatencyRingBuffer.DefaultCapacity);
    private readonly WidgetDownDetector _downDetector = new();
    private readonly ObservableCollection<WidgetPinnedRowViewModel> _pinnedRows = [];
    private readonly ObservableCollection<WidgetAlertRowViewModel> _alertRows = [];
    private readonly SseClient _pingMonSse;
    private readonly SseClient _eventsSse;
    private readonly DispatcherQueueTimer _summarySampleTimer;
    private readonly DispatcherQueueTimer _sparklineTimer;
    private readonly CancellationTokenSource _lifetimeCts = new();
#if DEBUG
    private readonly WidgetDemoFeed? _demoFeed;
    private readonly DispatcherQueueTimer? _demoTimer;
#endif

    private nint _hwnd;
    private bool _isExpanded;
    private int _opacityPercent = WidgetWindowState.DefaultOpacityPercent;
    private bool _isLocked;
    private bool _isPointerDown;
    private bool _isDragging;
    private bool _isClosed;
    private bool _hideInFullscreen;
    private bool _hiddenForFullscreen;
    private bool _lastAttentionFailover;
    private bool _lastAttentionAllDown;
    private string? _contextTargetId;
    private PingMonTargetStatus? _menuTarget;
    private WidgetVerdictResult _verdict = WidgetVerdictResult.Empty;
    private double _verdictHeightDip;
    private ToolTip? _sparklineToolTip;
    private ModeController? _modeController;
    private readonly WidgetFullscreenGate _fullscreenGate = new();
    private readonly WidgetFullscreenWatcher _fullscreenWatcher;
    private readonly DispatcherQueueTimer _fullscreenPollTimer;
    private readonly DispatcherQueueTimer _attentionTimer;

    private uint _dragPointerId;
    private WidgetNativeMethods.POINT _dragStartScreenPos;
    private PointInt32 _dragStartWindowPos;

    private List<string> _pinnedTargetIds = [];
    private List<string> _ignoredTargetIds = [];
    private IReadOnlyList<PingMonTargetStatus> _latestTargets = [];
    private IReadOnlyList<PingMonTargetStatus> _activePinnedTargets = [];
    private WidgetAlertSummary _latestAlerts = new([], 0, 0);
    private long _lastPingMonNowMs;

    private bool _isPingMonRunning;
    private bool _isStartingPingMon;
    private string? _activePingMonTargetId;
    private long _lastPingMonSampleTsMs;
    private bool _hasPingMonStats;
    private double _pingMonLossPct;
    private double _pingMonJitterMs = -1;
    private double? _latestLatencyMs;
    private bool _isPrimaryTargetTimedOut;
    private int _highPingMs = HighPingThreshold.DefaultMs;

    private bool _sparklineDirty;
    private long _lastSparklineRenderTicks;
    private XamlRoot? _subscribedXamlRoot;
    private bool _usesSolidFallback;
    private EngineStatus? _lastEngineStatus;
    private bool _isFetchingEngineStatus;

    public WidgetWindow(AppServices services, WidgetWindowState? initialState)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        ExtraPinnedItemsControl.ItemsSource = _pinnedRows;
        AlertItemsControl.ItemsSource = _alertRows;

        _hwnd = WindowNative.GetWindowHandle(this);

        if (initialState is not null)
        {
            _isExpanded = initialState.IsExpanded;
            _opacityPercent = WidgetWindowState.NormalizeOpacityPercent(initialState.OpacityPercent);
            _isLocked = initialState.IsLocked;
            _hideInFullscreen = initialState.HideInFullscreen;
            _pinnedTargetIds = WidgetTargetSelection.NormalizeIdList(initialState.PinnedTargetIds);
            _ignoredTargetIds = WidgetTargetSelection.NormalizeIdList(initialState.IgnoredTargetIds);
        }

        AppWindow.SetIcon(AppIcon.Path);
        ConfigureBackdrop();
        ConfigureWindowChrome(initialState);

        _pingMonSse = _services.CreateSseClient("/api/pingmon/stream");
        _pingMonSse.EventReceived += OnPingMonEventReceived;
        _pingMonSse.Disconnected += OnPingMonDisconnected;

        _eventsSse = _services.CreateSseClient("/api/events");
        _eventsSse.Connected += OnEngineEventsConnected;
        _eventsSse.EventReceived += OnEngineEventReceived;

        DispatcherQueue queue = DispatcherQueue.GetForCurrentThread();
        _summarySampleTimer = queue.CreateTimer();
        _summarySampleTimer.Interval = TimeSpan.FromSeconds(1);
        _summarySampleTimer.Tick += OnSummarySampleTimerTick;

        _sparklineTimer = queue.CreateTimer();
        _sparklineTimer.Interval = SparklineMinRepaintInterval;
        _sparklineTimer.IsRepeating = false;
        _sparklineTimer.Tick += OnSparklineTimerTick;

        // Hide in fullscreen apps: the poll only runs while a fullscreen app is on the widget monitor.
        _fullscreenWatcher = new WidgetFullscreenWatcher(() => _hwnd, OnFullscreenWatcherChanged);
        _fullscreenPollTimer = queue.CreateTimer();
        _fullscreenPollTimer.Interval = TimeSpan.FromSeconds(1);
        _fullscreenPollTimer.Tick += OnFullscreenTimerTick;
        _attentionTimer = queue.CreateTimer();
        _attentionTimer.IsRepeating = false;
        _attentionTimer.Tick += OnFullscreenTimerTick;

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.HighPingLimitSaved += OnHighPingLimitSaved;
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
        ApplyFullscreenWatcherState();
#if DEBUG
        if (IsWidgetDemoRequested())
        {
            _demoFeed = new WidgetDemoFeed();
            _demoTimer = queue.CreateTimer();
            _demoTimer.Interval = TimeSpan.FromSeconds(1);
            _demoTimer.Tick += OnDemoTimerTick;
            ApplyPingMonPayload(_demoFeed.NextPayload());
            _demoTimer.Start();
        }
        else
        {
            _pingMonSse.Start();
            _eventsSse.Start();
        }
#else
        _pingMonSse.Start();
        _eventsSse.Start();
#endif
        _ = LoadHighPingThresholdAsync();
        if (_services.SummaryStore.IsConnected)
        {
            _ = FetchEngineStatusAsync();
        }
    }

    private void OnHighPingLimitSaved(object? sender, int limitMs) => ApplyHighPingLimit(limitMs);

    private void ApplyHighPingLimit(int limitMs)
    {
        int normalized = HighPingThreshold.Normalize(limitMs);
        if (_isClosed || normalized == _highPingMs)
        {
            return;
        }

        _highPingMs = normalized;
        UpdateLatencyDisplay();
        ReconcilePinnedRows();
        UpdateVerdict();
        ResizeAndClamp();
        RequestSparklineRepaint(forceImmediate: true);
    }

    /// <summary>Reads pingmon.high_ping_ms on open; the default stays in place if the backend is unreachable.</summary>
    private async Task LoadHighPingThresholdAsync()
    {
        try
        {
            PingMonConfig config = await _services.ApiClient.GetPingMonConfigAsync(_lifetimeCts.Token);
            if (_isClosed)
            {
                return;
            }

            ApplyHighPingLimit(config.HighPingMs);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ApiException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        catch (HttpRequestException)
        {
        }
    }

#if DEBUG
    private static bool IsWidgetDemoRequested() =>
        Environment.GetCommandLineArgs().Any(arg =>
            string.Equals(arg, "--widget-demo", StringComparison.OrdinalIgnoreCase));

    private void OnDemoTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isClosed || _demoFeed is null)
        {
            return;
        }

        ApplyPingMonPayload(_demoFeed.NextPayload());
    }
#endif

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
            HideInFullscreen = _hideInFullscreen,
            IsOpen = isOpen,
            PinnedTargetIds = _pinnedTargetIds.Count > 0 ? _pinnedTargetIds.ToArray() : null,
            IgnoredTargetIds = _ignoredTargetIds.Count > 0 ? _ignoredTargetIds.ToArray() : null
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

        if (args.DidVisibilityChange && _hiddenForFullscreen)
        {
            // Shown from outside (tray toggle): resync, then re-apply the setting.
            _hiddenForFullscreen = false;
            EvaluateFullscreenVisibility();
        }
        else if (args.DidPositionChange && _hideInFullscreen && !_isDragging)
        {
            EvaluateFullscreenVisibility();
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
        ResizeAndClamp();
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

        ResizeAndClamp();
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

    private bool HasVisiblePrimaryHostLabel() =>
        _isPingMonRunning && _activePinnedTargets.Count > 0 && _services.SummaryStore.IsConnected;

    private double GetTargetHeightDip() =>
        WidgetGeometry.CalculateHeightDip(
            isExpanded: _isExpanded,
            hasPrimaryHostLabel: HasVisiblePrimaryHostLabel(),
            extraPinnedCount: _pinnedRows.Count,
            visibleAlertCount: _alertRows.Count,
            hasAlertOverflow: _alertRows.Count > 0 && _latestAlerts.OverflowCount > 0,
            verdictLineHeightDip: _isExpanded && VerdictBorder.Visibility == Visibility.Visible ? _verdictHeightDip : 0.0);

    private SizeInt32 GetTargetPixelSize(double dpiScale)
    {
        int width = WidgetGeometry.ScaleDipToPixels(WidgetGeometry.CompactWidthDip, dpiScale);
        int height = WidgetGeometry.ScaleDipToPixels(GetTargetHeightDip(), dpiScale);
        return new SizeInt32(width, height);
    }

    private void ResizeAndClamp()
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

        // Preserve top-left anchor; shift up/left via ClampToWorkArea only when extending past work area.
        PixelPoint clamped = WidgetGeometry.ClampToWorkArea(
            new PixelPoint(oldPos.X, oldPos.Y),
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
        if (_isClosed)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(RootBorder);
        if (point.Properties.IsRightButtonPressed)
        {
            _contextTargetId = FindRowTargetId(e.OriginalSource as DependencyObject);
        }

        if (_isLocked)
        {
            return;
        }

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
            if (_hideInFullscreen)
            {
                EvaluateFullscreenVisibility();
            }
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

    private void WidgetContextFlyout_Opening(object? sender, object e)
    {
        if (_isClosed)
        {
            return;
        }

        _menuTarget = ResolveMenuTarget(_contextTargetId);
        _contextTargetId = null;
        OpenInPingTracerMenuItem.IsEnabled = _menuTarget is not null;
        TraceHostMenuItem.IsEnabled = _menuTarget is not null;
        SyncMenuChecks();

        var loc = _services.Localizer;
        bool connected = _services.SummaryStore.IsConnected;
        ModeSubMenuItem.IsEnabled = connected;
        bool showTargetMenus = connected && _isPingMonRunning && _latestTargets.Count > 0;

        TargetsSubMenuItem.Visibility = showTargetMenus ? Visibility.Visible : Visibility.Collapsed;
        IgnoreSubMenuItem.Visibility = showTargetMenus ? Visibility.Visible : Visibility.Collapsed;
        StartPingTracerMenuItem.Visibility = showTargetMenus ? Visibility.Collapsed : Visibility.Visible;
        StartPingTracerMenuItem.IsEnabled = connected && !_isStartingPingMon;

        ClearDynamicMenuItems(TargetsSubMenuItem, TargetPinMenuItem_Click);
        ClearDynamicMenuItems(IgnoreSubMenuItem, TargetIgnoreMenuItem_Click);

        if (!showTargetMenus)
        {
            return;
        }

        HashSet<string> pinnedSet = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _activePinnedTargets.Count; i++)
        {
            pinnedSet.Add(_activePinnedTargets[i].Id);
        }

        bool atMaxPinned = pinnedSet.Count >= WidgetTargetSelection.MaxPinnedTargets;
        string maxHint = loc["Widget.Menu.TargetsMaxHint"];

        for (int i = 0; i < _latestTargets.Count; i++)
        {
            PingMonTargetStatus target = _latestTargets[i];
            string label = WidgetTargetSelection.FormatTargetLabel(target);
            bool isPinned = pinnedSet.Contains(target.Id);

            ToggleMenuFlyoutItem pinItem = new()
            {
                Text = label,
                IsChecked = isPinned,
                IsEnabled = isPinned || !atMaxPinned,
                Tag = target.Id
            };
            if (!pinItem.IsEnabled)
            {
                ToolTipService.SetToolTip(pinItem, maxHint);
            }

            pinItem.Click += TargetPinMenuItem_Click;
            TargetsSubMenuItem.Items.Add(pinItem);
        }

        if (atMaxPinned)
        {
            TargetsSubMenuItem.Items.Add(new MenuFlyoutSeparator());
            TargetsSubMenuItem.Items.Add(new MenuFlyoutItem
            {
                Text = maxHint,
                IsEnabled = false
            });
        }

        HashSet<string> ignoredSet = new(_ignoredTargetIds, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _latestTargets.Count; i++)
        {
            PingMonTargetStatus target = _latestTargets[i];
            ToggleMenuFlyoutItem ignoreItem = new()
            {
                Text = WidgetTargetSelection.FormatTargetLabel(target),
                IsChecked = ignoredSet.Contains(target.Id),
                Tag = target.Id
            };
            ignoreItem.Click += TargetIgnoreMenuItem_Click;
            IgnoreSubMenuItem.Items.Add(ignoreItem);
        }
    }

    /// <summary>The row under the right click, else the main host; null when Ping Tracer is not running.</summary>
    private PingMonTargetStatus? ResolveMenuTarget(string? rowTargetId)
    {
        if (!_isPingMonRunning || !_services.SummaryStore.IsConnected)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(rowTargetId))
        {
            for (int i = 0; i < _latestTargets.Count; i++)
            {
                if (string.Equals(_latestTargets[i].Id, rowTargetId, StringComparison.OrdinalIgnoreCase))
                {
                    return _latestTargets[i];
                }
            }
        }

        return _activePinnedTargets.Count > 0 ? _activePinnedTargets[0] : null;
    }

    private static string? FindRowTargetId(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: WidgetPinnedRowViewModel row })
            {
                return row.TargetId;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void OpenPingTracerOn(string targetId)
    {
        _services.PingTracerFocus.Request(targetId);
        _services.WindowManager.ShowMainWindow("pingtracer");
    }

    private void PinnedRow_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || sender is not Button { Tag: string targetId })
        {
            return;
        }

        OpenPingTracerOn(targetId);
    }

    private void OpenInPingTracerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _menuTarget is null)
        {
            return;
        }

        OpenPingTracerOn(_menuTarget.Id);
    }

    private void TraceHostMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _menuTarget is null)
        {
            return;
        }

        _services.TracerouteHandoff.Request(WidgetTargetSelection.GetTraceHost(_menuTarget));
        _services.WindowManager.ShowMainWindow("traceroute");
    }

    private void ModeAutoMenuItem_Click(object sender, RoutedEventArgs e) => _ = SetLinkModeAsync(LinkMode.Auto);

    private void ModeCableMenuItem_Click(object sender, RoutedEventArgs e) => _ = SetLinkModeAsync(LinkMode.ForcePrimary);

    private void ModeWifiMenuItem_Click(object sender, RoutedEventArgs e) => _ = SetLinkModeAsync(LinkMode.ForceSecondary);

    /// <summary>Same API as the Dashboard mode buttons; the summary stream brings the new mode back.</summary>
    private async Task SetLinkModeAsync(string mode)
    {
        if (_isClosed || !_services.SummaryStore.IsConnected)
        {
            return;
        }

        _modeController ??= new ModeController(_services.ApiClient);
        _modeController.SyncFromSummary(_services.SummaryStore.Summary?.Mode);
        _ = await _modeController.SetModeAsync(mode, _lifetimeCts.Token).ConfigureAwait(false);
        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (!_isClosed)
            {
                RefreshUi();
            }
        });
    }

    private void HideInFullscreenMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _hideInFullscreen = HideInFullscreenMenuItem.IsChecked;
        PersistState(isOpen: true);
        ApplyFullscreenWatcherState();
    }

    private static void ClearDynamicMenuItems(MenuFlyoutSubItem subMenu, RoutedEventHandler clickHandler)
    {
        for (int i = 0; i < subMenu.Items.Count; i++)
        {
            if (subMenu.Items[i] is ToggleMenuFlyoutItem toggle)
            {
                toggle.Click -= clickHandler;
            }
        }

        subMenu.Items.Clear();
    }

    private void TargetPinMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || sender is not ToggleMenuFlyoutItem item || item.Tag is not string targetId)
        {
            return;
        }

        if (!_isPingMonRunning || _latestTargets.Count == 0)
        {
            return;
        }

        IReadOnlyList<string> nextPinned = WidgetTargetSelection.TogglePinned(_pinnedTargetIds, _latestTargets, targetId);
        _pinnedTargetIds = [.. nextPinned];
        PersistState(isOpen: true);

        ApplySelectionAndRefresh(GetEffectiveNowMs(), forceSparkline: true);
    }

    private void TargetIgnoreMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || sender is not ToggleMenuFlyoutItem item || item.Tag is not string targetId)
        {
            return;
        }

        IReadOnlyList<string> nextIgnored = WidgetTargetSelection.ToggleIgnored(_ignoredTargetIds, targetId);
        _ignoredTargetIds = [.. nextIgnored];
        PersistState(isOpen: true);

        ApplySelectionAndRefresh(GetEffectiveNowMs(), forceSparkline: false);
    }

    private async void StartPingTracerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _isStartingPingMon || !_services.SummaryStore.IsConnected)
        {
            return;
        }

        _isStartingPingMon = true;
        try
        {
            PingMonStatus status = await _services.ApiClient.StartPingMonAsync(_lifetimeCts.Token);
            if (!_isClosed && status.Running && status.Targets.Count > 0)
            {
                ApplyPingMonPayload(new PingMonStreamPayload { Status = status });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // Backend offline or error; keep fallback summary display active.
        }
        finally
        {
            _isStartingPingMon = false;
        }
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
        UpdateVerdict();

        if (resizeWindow)
        {
            ResizeAndClamp();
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
        HideInFullscreenMenuItem.IsChecked = _hideInFullscreen;

        string mode = _services.SummaryStore.Summary?.Mode ?? LinkMode.Auto;
        ModeAutoMenuItem.IsChecked = mode == LinkMode.Auto;
        ModeCableMenuItem.IsChecked = mode == LinkMode.ForcePrimary;
        ModeWifiMenuItem.IsChecked = mode == LinkMode.ForceSecondary;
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

    private void SparklineHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        double width = SparklineHost.ActualWidth;
        (int Index, double X)? hit = SparklineMapper.HitTest(
            e.GetCurrentPoint(SparklineHost).Position.X,
            width,
            _ringBuffer.Count,
            LatencyRingBuffer.DefaultCapacity);
        if (hit is null)
        {
            HideSparklineHover();
            return;
        }

        var loc = _services.Localizer;
        double? latency = _ringBuffer[hit.Value.Index];
        long timestamp = _ringBuffer.GetTimestamp(hit.Value.Index);
        string time = timestamp > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp).ToLocalTime().ToString("T", CultureInfo.CurrentCulture)
            : "--";
        string text = latency.HasValue
            ? loc.Format(
                "Widget.Hover.Sample",
                time,
                WidgetPresentation.FormatLatencyNumber(latency, NumberCulture),
                loc["Dashboard.LatencyUnit"])
            : loc.Format("Widget.Hover.Lost", time);

        SparklineHoverLine.Margin = new Thickness(Math.Clamp(hit.Value.X, 0, Math.Max(0, width - 1)), 0, 0, 0);
        SparklineHoverLine.Visibility = Visibility.Visible;

        if (_sparklineToolTip is null)
        {
            _sparklineToolTip = new ToolTip { Placement = PlacementMode.Bottom };
            ToolTipService.SetToolTip(SparklineHost, _sparklineToolTip);
        }

        _sparklineToolTip.Content = text;
        _sparklineToolTip.HorizontalOffset = hit.Value.X - width / 2.0;
        _sparklineToolTip.IsOpen = true;
    }

    private void SparklineHost_PointerExited(object sender, PointerRoutedEventArgs e) => HideSparklineHover();

    private void HideSparklineHover()
    {
        SparklineHoverLine.Visibility = Visibility.Collapsed;
        if (_sparklineToolTip is not null)
        {
            _sparklineToolTip.IsOpen = false;
        }
    }

    // ---- Hide in fullscreen apps ----

    private void ApplyFullscreenWatcherState()
    {
        if (_hideInFullscreen)
        {
            _fullscreenWatcher.Start();
        }
        else
        {
            _fullscreenWatcher.Stop();
            _fullscreenPollTimer.Stop();
            _attentionTimer.Stop();
        }

        EvaluateFullscreenVisibility();
    }

    private void OnFullscreenWatcherChanged()
    {
        if (!_isClosed)
        {
            EvaluateFullscreenVisibility();
        }
    }

    private void OnFullscreenTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!_isClosed)
        {
            EvaluateFullscreenVisibility();
        }
    }

    /// <summary>Feeds failover / all-links-down edges to the gate; the 5 second peek starts there.</summary>
    private void UpdateFullscreenAttention(SummarySnapshot? summary, WidgetVisualMapping visual)
    {
        bool connected = _services.SummaryStore.IsConnected && summary is not null;
        bool failover = connected && visual.IsFailoverActive;
        bool allDown = connected && WidgetFullscreenGate.IsAllLinksDown(summary);
        if (failover == _lastAttentionFailover && allDown == _lastAttentionAllDown)
        {
            return;
        }

        _lastAttentionFailover = failover;
        _lastAttentionAllDown = allDown;
        _fullscreenGate.UpdateAttention(failover, allDown, Environment.TickCount64);
        if (_hideInFullscreen)
        {
            EvaluateFullscreenVisibility();
        }
    }

    private void EvaluateFullscreenVisibility()
    {
        if (_isClosed)
        {
            return;
        }

        long nowMs = Environment.TickCount64;
        WidgetFullscreenInput input = _hideInFullscreen ? _fullscreenWatcher.Capture() : default;
        bool fullscreen = _hideInFullscreen && WidgetFullscreenGate.IsFullscreenOnWidgetMonitor(input);
        bool hide = _fullscreenGate.ShouldHide(_hideInFullscreen, input, nowMs);

        // Light poll only while a fullscreen app is on this monitor (catches it leaving fullscreen).
        if (fullscreen)
        {
            if (!_fullscreenPollTimer.IsRunning)
            {
                _fullscreenPollTimer.Start();
            }

            if (_fullscreenGate.AttentionRemainingMs(nowMs) is long remaining)
            {
                _attentionTimer.Interval = TimeSpan.FromMilliseconds(remaining + 50);
                _attentionTimer.Start();
            }
        }
        else
        {
            _fullscreenPollTimer.Stop();
            _attentionTimer.Stop();
        }

        if (hide == _hiddenForFullscreen)
        {
            return;
        }

        _hiddenForFullscreen = hide;
        if (hide)
        {
            AppWindow.Hide();
        }
        else
        {
            // Never take focus from the app that is in front.
            WidgetNativeMethods.ShowNoActivate(_hwnd);
            EnsureAlwaysOnTop();
        }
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

        if (!_services.SummaryStore.IsConnected)
        {
            _lastEngineStatus = null;
            if (_isPingMonRunning)
            {
                ResetPingMonState();
            }
        }
        else if (_lastEngineStatus is null)
        {
            _ = FetchEngineStatusAsync();
        }

        if (!_isPingMonRunning && _services.SummaryStore.Summary is { LatencyMs: > 0 } summary)
        {
            _latestLatencyMs = summary.LatencyMs;
            if (_ringBuffer.IsEmpty)
            {
                _ringBuffer.Push(summary.LatencyMs, NowUnixMs());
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
            _ringBuffer.Push(summary.LatencyMs, NowUnixMs());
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
            _ringBuffer.Push(summary.LatencyMs, NowUnixMs());
        }
        else
        {
            _latestLatencyMs = null;
            _ringBuffer.Push(null, NowUnixMs());
        }

        UpdateLatencyDisplay();
        RequestSparklineRepaint();
    }

    private void OnEngineEventsConnected(object? sender, SseConnectedEventArgs e)
    {
        if (_isClosed || !e.IsReconnect)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => _ = FetchEngineStatusAsync());
    }

    private void OnEngineEventReceived(object? sender, SseEvent sseEvent)
    {
        if (_isClosed)
        {
            return;
        }

        EngineStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(sseEvent.Data))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<EngineStatus>(sseEvent.Data, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (_isClosed)
            {
                return;
            }

            if (parsed is not null)
            {
                _lastEngineStatus = parsed;
                RefreshUi();
            }
            else
            {
                _ = FetchEngineStatusAsync();
            }
        });
    }

    private async Task FetchEngineStatusAsync()
    {
        if (_isClosed || _isFetchingEngineStatus)
        {
            return;
        }

        _isFetchingEngineStatus = true;
        try
        {
            EngineStatus status = await _services.ApiClient.GetStatusAsync(_lifetimeCts.Token);
            if (!_isClosed)
            {
                _lastEngineStatus = status;
                RefreshUi();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ApiException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        finally
        {
            _isFetchingEngineStatus = false;
        }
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
            if (_isPingMonRunning || _hasPingMonStats || _pinnedRows.Count > 0 || _alertRows.Count > 0)
            {
                ResetPingMonState();
                RefreshUi();
            }

            return;
        }

        long nowMs = status.NowMs > 0
            ? status.NowMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _lastPingMonNowMs = nowMs;
        _latestTargets = status.Targets;

        _downDetector.ProcessPayload(status, payload.Delta);

        PinnedSelectionResult selection = WidgetTargetSelection.ResolvePinnedTargets(_pinnedTargetIds, status.Targets);
        if (selection.SavedIdsChanged)
        {
            _pinnedTargetIds = [.. selection.CleanedSavedPinnedIds];
            PersistState(isOpen: true);
        }

        _activePinnedTargets = selection.PinnedTargets;
        if (_activePinnedTargets.Count == 0)
        {
            ResetPingMonState();
            RefreshUi();
            return;
        }

        PingMonTargetStatus primaryTarget = _activePinnedTargets[0];
        bool targetChanged = !_isPingMonRunning ||
                             !string.Equals(_activePingMonTargetId, primaryTarget.Id, StringComparison.OrdinalIgnoreCase);

        if (targetChanged)
        {
            _isPingMonRunning = true;
            _activePingMonTargetId = primaryTarget.Id;
            _lastPingMonSampleTsMs = 0;
            _ringBuffer.Clear();
#if DEBUG
            if (_demoFeed is null)
            {
                _ = SeedPingMonHistoryAsync(primaryTarget.Id, nowMs);
            }
#else
            _ = SeedPingMonHistoryAsync(primaryTarget.Id, nowMs);
#endif
        }

        if (payload.Delta.TryGetValue(primaryTarget.Id, out List<double[]>? samples) && samples.Count > 0)
        {
            for (int i = 0; i < samples.Count; i++)
            {
                AppendPingMonTriple(samples[i]);
            }
        }
        else if (_ringBuffer.IsEmpty && primaryTarget.Stats.LastMs >= 0)
        {
            _ringBuffer.Push(primaryTarget.Stats.LastMs, NowUnixMs());
        }

        ApplyPrimaryTargetMetrics(primaryTarget);
        UpdateAlertsSnapshot(nowMs);
        UpdateTargetRowsAndResize();
        RequestSparklineRepaint();
    }

    private void ApplySelectionAndRefresh(long nowMs, bool forceSparkline)
    {
        if (!_isPingMonRunning || _latestTargets.Count == 0)
        {
            return;
        }

        PinnedSelectionResult selection = WidgetTargetSelection.ResolvePinnedTargets(_pinnedTargetIds, _latestTargets);
        if (selection.SavedIdsChanged)
        {
            _pinnedTargetIds = [.. selection.CleanedSavedPinnedIds];
            PersistState(isOpen: true);
        }

        _activePinnedTargets = selection.PinnedTargets;
        if (_activePinnedTargets.Count == 0)
        {
            ResetPingMonState();
            RefreshUi();
            return;
        }

        PingMonTargetStatus primaryTarget = _activePinnedTargets[0];
        bool primaryChanged = !string.Equals(_activePingMonTargetId, primaryTarget.Id, StringComparison.OrdinalIgnoreCase);
        if (primaryChanged)
        {
            _activePingMonTargetId = primaryTarget.Id;
            _lastPingMonSampleTsMs = 0;
            _ringBuffer.Clear();
            if (primaryTarget.Stats.LastMs >= 0)
            {
                _ringBuffer.Push(primaryTarget.Stats.LastMs, NowUnixMs());
            }
#if DEBUG
            if (_demoFeed is null)
            {
                _ = SeedPingMonHistoryAsync(primaryTarget.Id, nowMs);
            }
#else
            _ = SeedPingMonHistoryAsync(primaryTarget.Id, nowMs);
#endif
        }

        ApplyPrimaryTargetMetrics(primaryTarget);
        UpdateAlertsSnapshot(nowMs);
        UpdateTargetRowsAndResize();

        if (forceSparkline || primaryChanged)
        {
            RequestSparklineRepaint(forceImmediate: true);
        }
    }

    private void ApplyPrimaryTargetMetrics(PingMonTargetStatus primaryTarget)
    {
        _hasPingMonStats = primaryTarget.Stats.Sent > 0;
        _pingMonLossPct = primaryTarget.Stats.LossPct;
        _pingMonJitterMs = primaryTarget.Stats.JitterMs;

        if (primaryTarget.Stats.LastMs >= 0)
        {
            _latestLatencyMs = primaryTarget.Stats.LastMs;
            _isPrimaryTargetTimedOut = false;
        }
        else if (primaryTarget.Samples > 0)
        {
            _latestLatencyMs = null;
            _isPrimaryTargetTimedOut = true;
        }
        else
        {
            _latestLatencyMs = null;
            _isPrimaryTargetTimedOut = false;
        }
    }

    private void UpdateAlertsSnapshot(long nowMs)
    {
        List<string> pinnedIds = new(_activePinnedTargets.Count);
        for (int i = 0; i < _activePinnedTargets.Count; i++)
        {
            pinnedIds.Add(_activePinnedTargets[i].Id);
        }

        _latestAlerts = _downDetector.GetAlerts(_latestTargets, pinnedIds, _ignoredTargetIds, nowMs);
    }

    private void UpdateTargetRowsAndResize()
    {
        UpdatePrimaryHostLabel();
        UpdateLatencyDisplay();
        ReconcilePinnedRows();
        ReconcileAlertRows();
        UpdateLossJitterText();
        UpdateVerdict();
        ResizeAndClamp();
    }

    private long GetEffectiveNowMs() =>
        _lastPingMonNowMs > 0
            ? _lastPingMonNowMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async Task SeedPingMonHistoryAsync(string targetId, long nowMs)
    {
        try
        {
            long sinceMs = Math.Max(0, nowMs - 60_000);
            PingMonHistoryResponse history = await _services.ApiClient
                .GetPingMonHistoryAsync(targetId, sinceMs, _lifetimeCts.Token)
                .ConfigureAwait(false);
            IReadOnlyList<double[]> samples = history.Samples;

            if (samples.Count == 0)
            {
                return;
            }

            _services.UiDispatcher.TryEnqueue(() =>
            {
                if (_isClosed || !_isPingMonRunning ||
                    !string.Equals(_activePingMonTargetId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                // Only seed if live deltas haven't already advanced past history.
                int startIdx = Math.Max(0, samples.Count - LatencyRingBuffer.DefaultCapacity);
                if (_lastPingMonSampleTsMs == 0)
                {
                    _ringBuffer.Clear();
                    for (int i = startIdx; i < samples.Count; i++)
                    {
                        AppendPingMonTriple(samples[i]);
                    }

                    if (!_latestLatencyMs.HasValue && !_isPrimaryTargetTimedOut && _ringBuffer.LatestValid.HasValue)
                    {
                        _latestLatencyMs = _ringBuffer.LatestValid;
                        UpdateLatencyDisplay();
                    }

                    RequestSparklineRepaint(forceImmediate: true);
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
            _ringBuffer.Push(rttMs, tsMs);
        }
        else
        {
            _ringBuffer.Push(null, tsMs);
        }
    }

    private static long NowUnixMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void ResetPingMonState()
    {
        _isPingMonRunning = false;
        _activePingMonTargetId = null;
        _lastPingMonSampleTsMs = 0;
        _lastPingMonNowMs = 0;
        _latestTargets = [];
        _activePinnedTargets = [];
        _latestAlerts = new WidgetAlertSummary([], 0, 0);
        _downDetector.Reset();

        _hasPingMonStats = false;
        _pingMonLossPct = 0;
        _pingMonJitterMs = -1;
        _isPrimaryTargetTimedOut = false;
        _ringBuffer.Clear();

        if (_services.SummaryStore.IsConnected && _services.SummaryStore.Summary is { LatencyMs: > 0 } summary)
        {
            _latestLatencyMs = summary.LatencyMs;
            _ringBuffer.Push(summary.LatencyMs, NowUnixMs());
        }
        else
        {
            _latestLatencyMs = null;
        }

        UpdatePrimaryHostLabel();
        ReconcilePinnedRows();
        ReconcileAlertRows();
        UpdateLossJitterText();
        UpdateVerdict();
        ResizeAndClamp();
        RequestSparklineRepaint(forceImmediate: true);
    }

    private void ApplyLocalizedText()
    {
        var loc = _services.Localizer;

        Title = loc["Widget.Title"];
        LatencyUnitText.Text = loc["Dashboard.LatencyUnit"];

        OpenAppMenuItem.Text = loc["Widget.Menu.OpenApp"];
        TargetsSubMenuItem.Text = loc["Widget.Menu.Targets"];
        IgnoreSubMenuItem.Text = loc["Widget.Menu.IgnoreInWidget"];
        StartPingTracerMenuItem.Text = loc["Widget.Menu.StartPingTracer"];
        CompactModeMenuItem.Text = loc["Widget.Menu.Compact"];
        ExpandedModeMenuItem.Text = loc["Widget.Menu.Expanded"];
        OpacitySubMenuItem.Text = loc["Widget.Menu.Opacity"];
        Opacity100MenuItem.Text = loc["Widget.Menu.Opacity100"];
        Opacity85MenuItem.Text = loc["Widget.Menu.Opacity85"];
        Opacity70MenuItem.Text = loc["Widget.Menu.Opacity70"];
        LockPositionMenuItem.Text = loc["Widget.Menu.LockPosition"];
        CloseWidgetMenuItem.Text = loc["Widget.Menu.Close"];
        OpenInPingTracerMenuItem.Text = loc["Widget.Menu.OpenInPingTracer"];
        TraceHostMenuItem.Text = loc["Widget.Menu.TraceHost"];
        ModeSubMenuItem.Text = loc["Widget.Menu.Mode"];
        ModeAutoMenuItem.Text = loc["Widget.Menu.ModeAuto"];
        ModeCableMenuItem.Text = loc["Widget.Menu.ModeCable"];
        ModeWifiMenuItem.Text = loc["Widget.Menu.ModeWifi"];
        HideInFullscreenMenuItem.Text = loc["Widget.Menu.HideInFullscreen"];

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

        WidgetVpnIndicator vpnIndicator = WidgetPresentation.MapVpnIndicator(summary, _lastEngineStatus, connState, loc);
        if (vpnIndicator.IsVisible)
        {
            ToolTipService.SetToolTip(VpnShieldBadge, vpnIndicator.TooltipText);
            AutomationProperties.SetName(VpnShieldBadge, vpnIndicator.TooltipText);
            VpnShieldBadge.Visibility = Visibility.Visible;
        }
        else
        {
            ToolTipService.SetToolTip(VpnShieldBadge, null);
            AutomationProperties.SetName(VpnShieldBadge, string.Empty);
            VpnShieldBadge.Visibility = Visibility.Collapsed;
        }

        // Mute text subtly when offline while preserving native ThemeResource foreground bindings
        double contentOpacity = visual.IsOffline ? 0.6 : 1.0;
        LinkLabelText.Opacity = contentOpacity;
        LatencyValueText.Opacity = contentOpacity;
        SparklinePath.Opacity = visual.IsOffline ? 0.35 : 1.0;
        SparklineHighPath.Opacity = visual.IsOffline ? 0.35 : 1.0;

        UpdatePrimaryHostLabel();
        UpdateLatencyDisplay();
        ReconcilePinnedRows();
        ReconcileAlertRows();

        // Expanded line: link dots (Ethernet / Wi-Fi) on the left, loss and jitter on the right.
        PrimaryLinkRow.Visibility = summary?.WifiOnly == true ? Visibility.Collapsed : Visibility.Visible;
        PrimaryLinkNameText.Text = loc["Widget.Link.Ethernet"];
        SecondaryLinkNameText.Text = loc["Widget.LinkKind.Wifi"];
        if (summary is not null && !visual.IsOffline)
        {
            PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.PrimaryState);
            SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.SecondaryState, isFailoverActive: visual.IsFailoverActive);
        }
        else
        {
            PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown);
            SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown);
        }

        UpdateLossJitterText();
        UpdateVerdict();
        UpdateFullscreenAttention(summary, visual);
        SyncMenuChecks();
        ResizeAndClamp();
    }

    private static Brush Tint(Brush source, byte alpha)
    {
        if (source is SolidColorBrush solid)
        {
            Windows.UI.Color color = solid.Color;
            return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, color.R, color.G, color.B));
        }

        return source;
    }

    private static Brush BrushForSeverity(WidgetVerdictSeverity severity) =>
        severity switch
        {
            WidgetVerdictSeverity.Bad => StatusVisualHelper.GetStateBrush(ProbeStateKind.Down),
            WidgetVerdictSeverity.Warning => StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded),
            _ => StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy)
        };

    /// <summary>
    /// Header chip: the mode (AUTO / FORCE CABLE / FORCE WI-FI / FAILOVER) when expanded, the
    /// failover/pending badge when compact. Compact also gets the OK / warning count badge.
    /// </summary>
    private void RefreshHeaderBadges()
    {
        var loc = _services.Localizer;
        SummarySnapshot? summary = _services.SummaryStore.Summary;
        WidgetVisualMapping visual = WidgetPresentation.MapVisualState(summary, _services.SummaryStore.ConnectionState);

        if (_isExpanded)
        {
            if (visual.IsOffline || summary is null)
            {
                StatusBadge.Visibility = Visibility.Collapsed;
            }
            else
            {
                string text;
                Brush? accent = null;
                if (visual.Badge == WidgetBadgeKind.AwaitingChoice)
                {
                    text = WidgetPresentation.GetBadgeLabel(visual.Badge, loc) ?? string.Empty;
                    accent = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
                }
                else if (visual.IsFailoverActive)
                {
                    text = loc["Widget.Chip.Failover"];
                    accent = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);
                }
                else
                {
                    text = summary.Mode switch
                    {
                        LinkMode.ForcePrimary => loc["Widget.Chip.ForceCable"],
                        LinkMode.ForceSecondary => loc["Widget.Chip.ForceWifi"],
                        _ => loc["Widget.Chip.Auto"]
                    };
                }

                StatusBadge.CornerRadius = new CornerRadius(8);
                StatusBadge.BorderThickness = new Thickness(0);
                StatusBadge.Padding = new Thickness(6, 1, 6, 1);
                StatusBadge.Background = accent is null
                    ? (Brush)GetThemeBrush("SubtleFillColorSecondaryBrush", StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown))
                    : Tint(accent, 0x33);
                StatusBadgeText.Foreground = accent ?? GetThemeBrush("TextFillColorSecondaryBrush", StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown));
                StatusBadgeText.Text = text;
                StatusBadge.Visibility = Visibility.Visible;
            }

            CompactIssueBadge.Visibility = Visibility.Collapsed;
            return;
        }

        string? badgeLabel = WidgetPresentation.GetBadgeLabel(visual.Badge, loc);
        if (!string.IsNullOrEmpty(badgeLabel))
        {
            Brush amberBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
            StatusBadge.CornerRadius = new CornerRadius(4);
            StatusBadge.BorderThickness = new Thickness(1);
            StatusBadge.Padding = new Thickness(5, 1, 5, 1);
            StatusBadge.Background = GetThemeBrush("SubtleFillColorSecondaryBrush", amberBrush);
            StatusBadge.BorderBrush = amberBrush;
            StatusBadgeText.Foreground = amberBrush;
            StatusBadgeText.Text = badgeLabel;
            StatusBadge.Visibility = Visibility.Visible;
        }
        else
        {
            StatusBadge.Visibility = Visibility.Collapsed;
        }

        if (!_isPingMonRunning || visual.IsOffline)
        {
            CompactIssueBadge.Visibility = Visibility.Collapsed;
            return;
        }

        int problems = _verdict.Problems.Count;
        bool anyDown = _verdict.Problems.Any(static p => p.State == WidgetTargetHealthState.Down);
        Brush badgeBrush = StatusVisualHelper.GetStateBrush(
            problems == 0 ? ProbeStateKind.Healthy : (anyDown ? ProbeStateKind.Down : ProbeStateKind.Degraded));
        CompactIssueBadge.Background = Tint(badgeBrush, 0x33);
        CompactIssueBadgeText.Foreground = badgeBrush;
        CompactIssueBadgeText.Text = problems == 0
            ? loc["Widget.Badge.Ok"]
            : loc.Format("Widget.Badge.Issues", problems);
        ToolTipService.SetToolTip(
            CompactIssueBadge,
            problems == 0 ? null : WidgetVerdict.FormatBadgeTooltip(_verdict, loc));
        CompactIssueBadge.Visibility = Visibility.Visible;
    }

    /// <summary>Recomputes the verdict, then repaints the expanded line and the header badges.</summary>
    private void UpdateVerdict()
    {
        ComputeVerdictLine();
        RefreshHeaderBadges();
    }

    /// <summary>Paints the expanded verdict line and measures its height for the window size.</summary>
    private void ComputeVerdictLine()
    {
        SummarySnapshot? summary = _services.SummaryStore.Summary;
        bool connected = _services.SummaryStore.IsConnected && summary is not null;
        var loc = _services.Localizer;

        if (!connected)
        {
            _verdict = WidgetVerdictResult.Empty;
        }
        else
        {
            long nowMs = GetEffectiveNowMs();
            IReadOnlyList<WidgetTargetHealth> health = _isPingMonRunning
                ? WidgetVerdict.BuildHealth(
                    _latestTargets,
                    _ignoredTargetIds,
                    id => _downDetector.TryGetDown(id, nowMs, out _),
                    _highPingMs)
                : Array.Empty<WidgetTargetHealth>();
            WidgetVisualMapping visual = WidgetPresentation.MapVisualState(summary, _services.SummaryStore.ConnectionState);
            bool noLink = string.Equals(summary!.ActiveLink, ActiveLinkKind.None, StringComparison.OrdinalIgnoreCase);
            _verdict = WidgetVerdict.Evaluate(health, visual.IsFailoverActive, noLink);
        }

        string text = WidgetVerdict.FormatText(_verdict, loc);
        if (!_isExpanded || _verdict.Kind == WidgetVerdictKind.None || string.IsNullOrEmpty(text))
        {
            VerdictBorder.Visibility = Visibility.Collapsed;
            _verdictHeightDip = 0;
            return;
        }

        Brush accent = BrushForSeverity(_verdict.Severity);
        VerdictBorder.Background = Tint(accent, 0x26);
        VerdictIconText.Foreground = accent;
        VerdictText.Foreground = accent;
        VerdictIconText.Text = _verdict.Severity switch
        {
            WidgetVerdictSeverity.Good => "\u2713",
            WidgetVerdictSeverity.Warning => "\u26A0",
            _ => "\u2715"
        };
        VerdictText.Text = text;
        ToolTipService.SetToolTip(VerdictBorder, text);
        VerdictBorder.Visibility = Visibility.Visible;

        // Measure at the real content width so a wrapped (two line) verdict gets the right window height.
        double contentWidth = WidgetGeometry.CompactWidthDip - 20.0;
        VerdictBorder.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
        _verdictHeightDip = Math.Ceiling(VerdictBorder.DesiredSize.Height);
    }

    private void UpdateLossJitterText()
    {
        if (!_hasPingMonStats || !_services.SummaryStore.IsConnected)
        {
            LossJitterText.Text = string.Empty;
            return;
        }

        var loc = _services.Localizer;
        string lossText = WidgetPresentation.FormatLossPercent(_pingMonLossPct, NumberCulture);
        string jitterText = WidgetPresentation.FormatLatencyNumber(_pingMonJitterMs, NumberCulture);
        string unit = jitterText == "--" ? string.Empty : " " + loc["Dashboard.LatencyUnit"];
        LossJitterText.Text =
            $"{loc["Widget.LossLabel"]} {lossText}{WidgetPresentation.MiddleDotSeparator}{loc["Widget.JitterLabel"]} {jitterText}{unit}";
    }

    /// <summary>Numbers follow the app language, not the Windows regional settings.</summary>
    private CultureInfo NumberCulture => AppCulture.For(_services.Localizer.CurrentLanguage);

    private void UpdatePrimaryHostLabel()
    {
        if (HasVisiblePrimaryHostLabel())
        {
            PrimaryHostLabelText.Text = TargetHostNames.HostOnly(_activePinnedTargets[0]);
            ToolTipService.SetToolTip(PrimaryHostLabelText, WidgetTargetSelection.FormatTargetLabel(_activePinnedTargets[0]));
            PrimaryHostLabelText.Visibility = Visibility.Visible;
        }
        else
        {
            PrimaryHostLabelText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateLatencyDisplay()
    {
        bool isOffline = !_services.SummaryStore.IsConnected;
        if (!isOffline && _isPingMonRunning && _isPrimaryTargetTimedOut)
        {
            LatencyValueText.Text = WidgetPresentation.TimeoutDash;
            LatencyValueText.Foreground = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);
            LatencyUnitText.Visibility = Visibility.Collapsed;
            return;
        }

        LatencyValueText.ClearValue(TextBlock.ForegroundProperty);

        double? latency = isOffline
            ? null
            : _latestLatencyMs ?? (!_isPingMonRunning && _services.SummaryStore.Summary is { LatencyMs: > 0 } s ? s.LatencyMs : null);

        if (HighPingThreshold.IsHigh(latency, _highPingMs))
        {
            LatencyValueText.Foreground = StatusVisualHelper.GetHighPingBrush();
        }

        string formatted = WidgetPresentation.FormatLatencyNumber(latency, NumberCulture);
        LatencyValueText.Text = formatted;
        LatencyUnitText.Visibility = formatted == "--" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ReconcilePinnedRows()
    {
        if (!_isPingMonRunning || !_services.SummaryStore.IsConnected || _activePinnedTargets.Count <= 1)
        {
            while (_pinnedRows.Count > 0)
            {
                _pinnedRows.RemoveAt(_pinnedRows.Count - 1);
            }

            ExtraPinnedSection.Visibility = Visibility.Collapsed;
            return;
        }

        string unit = _services.Localizer["Dashboard.LatencyUnit"];
        long nowMs = GetEffectiveNowMs();
        Brush healthyBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy);
        Brush slowBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
        Brush downBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);
        Brush unknownBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Unknown);
        Brush secondaryTextBrush = GetThemeBrush("TextFillColorSecondaryBrush", unknownBrush);

        int desiredCount = _activePinnedTargets.Count - 1;
        HashSet<string> desiredIds = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < _activePinnedTargets.Count; i++)
        {
            desiredIds.Add(_activePinnedTargets[i].Id);
        }

        for (int i = _pinnedRows.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(_pinnedRows[i].TargetId))
            {
                _pinnedRows.RemoveAt(i);
            }
        }

        for (int desiredIdx = 0; desiredIdx < desiredCount; desiredIdx++)
        {
            PingMonTargetStatus target = _activePinnedTargets[desiredIdx + 1];
            string displayName = TargetHostNames.HostOnly(target);
            string fullLabel = WidgetTargetSelection.FormatTargetLabel(target);
            (string latencyText, bool isTimeout) = WidgetPresentation.FormatCompactTargetLatency(
                target,
                unit,
                NumberCulture);

            bool isDown = _downDetector.TryGetDown(target.Id, nowMs, out int downSeconds);
            WidgetTargetHealthState health = WidgetVerdict.Classify(target, isDown, _highPingMs);
            Brush dotBrush;
            Brush latencyBrush;
            switch (health)
            {
                case WidgetTargetHealthState.Down:
                    latencyText = _services.Localizer.Format("Widget.Row.Rto", downSeconds);
                    dotBrush = downBrush;
                    latencyBrush = downBrush;
                    break;
                case WidgetTargetHealthState.Slow:
                    dotBrush = slowBrush;
                    latencyBrush = slowBrush;
                    break;
                case WidgetTargetHealthState.Ok:
                    dotBrush = healthyBrush;
                    latencyBrush = secondaryTextBrush;
                    break;
                default:
                    // A single lost probe shows orange until the 3-timeout rule makes it red.
                    dotBrush = isTimeout ? slowBrush : unknownBrush;
                    latencyBrush = isTimeout ? slowBrush : secondaryTextBrush;
                    break;
            }

            int existingIdx = FindPinnedRowIndex(target.Id);
            if (existingIdx == desiredIdx)
            {
                _pinnedRows[existingIdx].Update(displayName, latencyText, dotBrush, latencyBrush, fullLabel);
            }
            else if (existingIdx >= 0)
            {
                _pinnedRows.Move(existingIdx, desiredIdx);
                _pinnedRows[desiredIdx].Update(displayName, latencyText, dotBrush, latencyBrush, fullLabel);
            }
            else
            {
                _pinnedRows.Insert(
                    desiredIdx,
                    new WidgetPinnedRowViewModel(target.Id, displayName, latencyText, dotBrush, latencyBrush, fullLabel));
            }
        }

        ExtraPinnedSection.Visibility = _pinnedRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReconcileAlertRows()
    {
        if (!_isPingMonRunning || !_services.SummaryStore.IsConnected || _latestAlerts.VisibleAlerts.Count == 0)
        {
            while (_alertRows.Count > 0)
            {
                _alertRows.RemoveAt(_alertRows.Count - 1);
            }

            AlertOverflowText.Visibility = Visibility.Collapsed;
            AlertsSection.Visibility = Visibility.Collapsed;
            return;
        }

        var loc = _services.Localizer;
        Brush alertBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);
        IReadOnlyList<WidgetDownAlert> desired = _latestAlerts.VisibleAlerts;

        HashSet<string> desiredIds = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < desired.Count; i++)
        {
            desiredIds.Add(desired[i].TargetId);
        }

        for (int i = _alertRows.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(_alertRows[i].TargetId))
            {
                _alertRows.RemoveAt(i);
            }
        }

        for (int desiredIdx = 0; desiredIdx < desired.Count; desiredIdx++)
        {
            WidgetDownAlert alert = desired[desiredIdx];
            string suffix = WidgetPresentation.FormatAlertSuffix(alert.DownDurationSeconds, loc);
            string accessibleName = WidgetPresentation.FormatAlertFullText(alert.DisplayName, alert.DownDurationSeconds, loc);

            int existingIdx = FindAlertRowIndex(alert.TargetId);
            if (existingIdx == desiredIdx)
            {
                _alertRows[existingIdx].Update(alert.DisplayName, suffix, accessibleName, alert.FullLabel, alertBrush);
            }
            else if (existingIdx >= 0)
            {
                _alertRows.Move(existingIdx, desiredIdx);
                _alertRows[desiredIdx].Update(alert.DisplayName, suffix, accessibleName, alert.FullLabel, alertBrush);
            }
            else
            {
                _alertRows.Insert(
                    desiredIdx,
                    new WidgetAlertRowViewModel(
                        alert.TargetId,
                        alert.DisplayName,
                        suffix,
                        accessibleName,
                        alert.FullLabel,
                        alertBrush));
            }
        }

        if (_latestAlerts.OverflowCount > 0)
        {
            AlertOverflowText.Text = WidgetPresentation.FormatAlertOverflow(_latestAlerts.OverflowCount, loc);
            AlertOverflowText.Foreground = alertBrush;
            AlertOverflowText.Visibility = Visibility.Visible;
        }
        else
        {
            AlertOverflowText.Visibility = Visibility.Collapsed;
        }

        AlertsSection.Visibility = Visibility.Visible;
    }

    private int FindPinnedRowIndex(string targetId)
    {
        for (int i = 0; i < _pinnedRows.Count; i++)
        {
            if (string.Equals(_pinnedRows[i].TargetId, targetId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private int FindAlertRowIndex(string targetId)
    {
        for (int i = 0; i < _alertRows.Count; i++)
        {
            if (string.Equals(_alertRows[i].TargetId, targetId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static Brush GetThemeBrush(string key, Brush fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? resource) && resource is Brush brush)
        {
            return brush;
        }

        return fallback;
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
            verticalPadding: LossMarkerHeight + 2.0,
            slotCount: LatencyRingBuffer.DefaultCapacity,
            highPingMs: _highPingMs);

        RenderLossMarkers(mapped);

        SparklinePath.Data = BuildSparklineGeometry(mapped.Segments);
        SparklineHighPath.Data = BuildSparklineGeometry(mapped.HighPingSegments);
    }

    private static PathGeometry? BuildSparklineGeometry(IReadOnlyList<IReadOnlyList<SparklinePoint>> segments)
    {
        if (segments.Count == 0)
        {
            return null;
        }

        PathGeometry geometry = new();
        foreach (IReadOnlyList<SparklinePoint> segment in segments)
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

        return geometry;
    }

    private const double LossMarkerHeight = 3.0;

    /// <summary>Draws one red bar per lost sample at the top edge; adjacent losses join into one bar.</summary>
    private void RenderLossMarkers(SparklineResult mapped)
    {
        if (!mapped.HasLoss)
        {
            SparklineLossPath.Data = null;
            return;
        }

        double barWidth = Math.Max(2.0, mapped.SlotWidth);
        GeometryGroup group = new();
        foreach (double x in mapped.LossMarkers)
        {
            group.Children.Add(new RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(Math.Max(0, x - barWidth / 2.0), 0, barWidth, LossMarkerHeight)
            });
        }

        SparklineLossPath.Data = group;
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
        _fullscreenWatcher.Dispose();
        _fullscreenPollTimer.Stop();
        _fullscreenPollTimer.Tick -= OnFullscreenTimerTick;
        _attentionTimer.Stop();
        _attentionTimer.Tick -= OnFullscreenTimerTick;
#if DEBUG
        if (_demoTimer is not null)
        {
            _demoTimer.Stop();
            _demoTimer.Tick -= OnDemoTimerTick;
        }
#endif

        _pingMonSse.EventReceived -= OnPingMonEventReceived;
        _pingMonSse.Disconnected -= OnPingMonDisconnected;
        _pingMonSse.Dispose();

        _eventsSse.Connected -= OnEngineEventsConnected;
        _eventsSse.EventReceived -= OnEngineEventReceived;
        _eventsSse.Dispose();

        _services.Localizer.LanguageChanged -= OnLanguageChanged;
        _services.HighPingLimitSaved -= OnHighPingLimitSaved;
        _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
        AppWindow.Changed -= OnAppWindowChanged;
        RootBorder.Loaded -= OnRootBorderLoaded;

        ClearDynamicMenuItems(TargetsSubMenuItem, TargetPinMenuItem_Click);
        ClearDynamicMenuItems(IgnoreSubMenuItem, TargetIgnoreMenuItem_Click);

        if (_subscribedXamlRoot is not null)
        {
            _subscribedXamlRoot.Changed -= OnXamlRootChanged;
            _subscribedXamlRoot = null;
        }

        Closed -= OnWindowClosed;
    }
}
