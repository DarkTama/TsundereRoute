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
            hasExpandedPingMonStats: _hasPingMonStats && _services.SummaryStore.IsConnected);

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

    private void WidgetContextFlyout_Opening(object? sender, object e)
    {
        if (_isClosed)
        {
            return;
        }

        var loc = _services.Localizer;
        bool connected = _services.SummaryStore.IsConnected;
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
            _ringBuffer.Push(primaryTarget.Stats.LastMs);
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
                _ringBuffer.Push(primaryTarget.Stats.LastMs);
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
        UpdatePingMonStatsRow();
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
            _ringBuffer.Push(rttMs);
        }
        else
        {
            _ringBuffer.Push(null);
        }
    }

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
            _ringBuffer.Push(summary.LatencyMs);
        }
        else
        {
            _latestLatencyMs = null;
        }

        UpdatePrimaryHostLabel();
        ReconcilePinnedRows();
        ReconcileAlertRows();
        UpdatePingMonStatsRow();
        ResizeAndClamp();
        RequestSparklineRepaint(forceImmediate: true);
    }

    private void ApplyLocalizedText()
    {
        var loc = _services.Localizer;

        Title = loc["Widget.Title"];
        LatencyUnitText.Text = loc["Dashboard.LatencyUnit"];
        ModeLabelText.Text = loc["Dashboard.Mode"];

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

        // Expanded rows
        PrimaryLinkRow.Visibility = summary?.WifiOnly == true ? Visibility.Collapsed : Visibility.Visible;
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
        ResizeAndClamp();
    }

    private void UpdatePrimaryHostLabel()
    {
        if (HasVisiblePrimaryHostLabel())
        {
            PrimaryHostLabelText.Text = WidgetTargetSelection.FormatTargetLabel(_activePinnedTargets[0]);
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

        string formatted = WidgetPresentation.FormatLatencyNumber(latency, CultureInfo.CurrentCulture);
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
        Brush healthyBrush = StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy);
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
            string displayName = WidgetTargetSelection.FormatTargetLabel(target);
            (string latencyText, bool isTimeout) = WidgetPresentation.FormatCompactTargetLatency(
                target,
                unit,
                CultureInfo.CurrentCulture);

            Brush dotBrush = target.Stats.LastMs >= 0
                ? healthyBrush
                : (isTimeout ? downBrush : unknownBrush);
            Brush latencyBrush = isTimeout ? downBrush : secondaryTextBrush;

            int existingIdx = FindPinnedRowIndex(target.Id);
            if (existingIdx == desiredIdx)
            {
                _pinnedRows[existingIdx].Update(displayName, latencyText, dotBrush, latencyBrush);
            }
            else if (existingIdx >= 0)
            {
                _pinnedRows.Move(existingIdx, desiredIdx);
                _pinnedRows[desiredIdx].Update(displayName, latencyText, dotBrush, latencyBrush);
            }
            else
            {
                _pinnedRows.Insert(
                    desiredIdx,
                    new WidgetPinnedRowViewModel(target.Id, displayName, latencyText, dotBrush, latencyBrush));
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
