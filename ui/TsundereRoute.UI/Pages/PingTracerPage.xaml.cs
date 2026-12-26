using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Rendering;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Pages.PingTracer;
using TsundereRoute.UI.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace TsundereRoute.UI.Pages;

public sealed class PingStatsRow : PingStatsRowModel
{
    private readonly Func<int, Brush> _brushResolver;
    private Brush _swatchBrush;

    public PingStatsRow(PingStatsRowSnapshot snapshot, Func<int, Brush> brushResolver)
        : base(snapshot)
    {
        _brushResolver = brushResolver;
        _swatchBrush = brushResolver(snapshot.ColorIndex);
    }

    public Visibility IpVisibility => string.IsNullOrEmpty(IpText) ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IpText))
        {
            OnPropertyChanged(nameof(IpVisibility));
        }
    }

    public Brush SwatchBrush
    {
        get => _swatchBrush;
        private set => SetProperty(ref _swatchBrush, value);
    }

    public override void Apply(PingStatsRowSnapshot snapshot)
    {
        bool colorChanged = ColorIndex != snapshot.ColorIndex;
        base.Apply(snapshot);
        if (colorChanged)
        {
            SwatchBrush = _brushResolver(snapshot.ColorIndex);
        }
    }

    public void RefreshSwatch()
    {
        SwatchBrush = _brushResolver(ColorIndex);
    }
}

public sealed partial class PingTracerPage : Page
{
    private const double HeaderStackThreshold = 860.0;
    private const int CollapsedEventCount = 10;
    private const double ControlsStackThreshold = 680.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly int[] IntervalOptionsMs = [500, 1000, 2000, 5000];
    private static readonly long[] WindowOptionsMs = [60_000L, 300_000L, 900_000L];

    private readonly PingSeriesBuffer _seriesBuffer = new();
    private readonly PingVpnTransitionBuffer _vpnTransitions = new();
    private readonly PingStatsTableModel<PingStatsRow> _statsTable;
    private readonly Dictionary<int, SolidColorBrush> _swatchBrushes = [];
    private readonly HashSet<string> _historyLoadedTargets = new(StringComparer.Ordinal);

    private AppServices? _services;
    private DeferredRender? _deferredRender;
    private SseClient? _streamSseClient;
    private PingMonStatus? _currentStatus;
    private PingMonConfig? _currentConfig;
    private CancellationTokenSource? _pageCts;
    private long _selectedWindowMs = 300_000L;
    private bool _suppressSelectionEvents;
    private bool? _lastRunningState;
    private bool? _isHeaderStacked;
    private bool? _isControlsStacked;
    private bool _showAllEvents;
    private bool _showWifiSignal = true;
    private PingChartViewMode _chartView = PingChartViewMode.AllLines;
    private PingReportContent _reportContent = PingReportContent.Full;
    private string? _eventsSignature;

    // The one place the high ping limit comes from.
    private double HighPingLimitMs =>
        HighPingThreshold.Normalize(_currentConfig?.HighPingMs ?? HighPingThreshold.DefaultMs);

    public PingTracerPage()
    {
        InitializeComponent();
        _statsTable = new PingStatsTableModel<PingStatsRow>(s => new PingStatsRow(s, GetSwatchBrush));
        StatsListView.ItemsSource = _statsTable.Rows;
        ActualThemeChanged += (_, _) =>
        {
            _swatchBrushes.Clear();
            foreach (PingStatsRow row in _statsTable.Rows)
            {
                row.RefreshSwatch();
            }
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _services = e.Parameter as AppServices ?? App.CurrentApp?.Services;
        if (_services is null)
        {
            return;
        }

        _pageCts = new CancellationTokenSource();
        PingTracerUiState uiState = _services.WindowStateStore.LoadPingTracerState();
        _showWifiSignal = uiState.ShowWifiSignal;
        _chartView = PingChartViewSettings.ParseView(uiState.ChartView);
        _reportContent = PingChartViewSettings.ParseContent(uiState.ReportContent);
        LatencyChart.ViewMode = _chartView;
        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;
        UiActivity activity = _services.Activity;
        _deferredRender = new DeferredRender(() => activity.IsActive, RenderChartAndTable);
        _services.Activity.Changed += OnActivityChanged;

        PopulateStaticDropdowns();
        ApplyLocalizedText();
        UpdateConnectivityState();
        _services.PingTracerFocus.Requested += OnFocusRequested;
        string? pendingFocus = _services.PingTracerFocus.TakePending();
        if (pendingFocus is not null)
        {
            ApplyFocusRequest(pendingFocus);
        }

        UpdateResponsiveLayout(ActualWidth);
        StartStreamSse();

        if (_services.SummaryStore.IsConnected)
        {
            _ = LoadInitialDataAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
            _services.Activity.Changed -= OnActivityChanged;
            _services.PingTracerFocus.Requested -= OnFocusRequested;
        }

        _deferredRender = null;
        StopStreamSse();

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
    }

    private void OnActivityChanged(object? sender, bool active)
    {
        if (active)
        {
            _deferredRender?.Resume();
        }
    }

    // Data keeps buffering while the window is hidden or minimized; drawing waits.
    private void RequestRender()
    {
        if (_deferredRender is null)
        {
            RenderChartAndTable();
            return;
        }

        _deferredRender.Request();
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0)
        {
            return;
        }

        bool stackHeader = width < HeaderStackThreshold;
        if (_isHeaderStacked != stackHeader)
        {
            _isHeaderStacked = stackHeader;
            if (stackHeader)
            {
                HeaderActionsColumn.Width = new GridLength(0);
                Grid.SetRow(HeaderActionsPanel, 1);
                Grid.SetColumn(HeaderActionsPanel, 0);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                HeaderActionsColumn.Width = GridLength.Auto;
                Grid.SetRow(HeaderActionsPanel, 0);
                Grid.SetColumn(HeaderActionsPanel, 1);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }

        bool stackControls = width < ControlsStackThreshold;
        if (_isControlsStacked != stackControls)
        {
            _isControlsStacked = stackControls;
            if (stackControls)
            {
                PresetActionsColumn.Width = new GridLength(0);
                Grid.SetRow(PresetSaveGroup, 1);
                Grid.SetColumn(PresetSaveGroup, 0);

                SamplingControlsColumn.Width = new GridLength(0);
                Grid.SetRow(SamplingControlsGroup, 1);
                Grid.SetColumn(SamplingControlsGroup, 0);
            }
            else
            {
                PresetActionsColumn.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(PresetSaveGroup, 0);
                Grid.SetColumn(PresetSaveGroup, 1);

                SamplingControlsColumn.Width = GridLength.Auto;
                Grid.SetRow(SamplingControlsGroup, 0);
                Grid.SetColumn(SamplingControlsGroup, 1);
            }
        }
    }

    private Brush GetSwatchBrush(int colorIndex)
    {
        if (_swatchBrushes.TryGetValue(colorIndex, out SolidColorBrush? cached))
        {
            return cached;
        }

        SolidColorBrush brush = new(LatencyChart.GetColorForTargetIndex(colorIndex));
        _swatchBrushes[colorIndex] = brush;
        return brush;
    }

    private void StartStreamSse()
    {
        if (_services is null)
        {
            return;
        }

        StopStreamSse();
        _streamSseClient = _services.CreateSseClient("/api/pingmon/stream");
        _streamSseClient.Connected += OnStreamConnected;
        _streamSseClient.EventReceived += OnStreamEventReceived;
        _streamSseClient.Start();
    }

    private void StopStreamSse()
    {
        if (_streamSseClient is null)
        {
            return;
        }

        _streamSseClient.Connected -= OnStreamConnected;
        _streamSseClient.EventReceived -= OnStreamEventReceived;
        _streamSseClient.Dispose();
        _streamSseClient = null;
    }

    private void OnStreamConnected(object? sender, SseConnectedEventArgs e)
    {
        if (_services is null || !e.IsReconnect)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() =>
        {
            _historyLoadedTargets.Clear();
            _ = LoadInitialDataAsync();
        });
    }

    private void OnStreamEventReceived(object? sender, SseEvent e)
    {
        if (_services is null || string.IsNullOrWhiteSpace(e.Data))
        {
            return;
        }

        PingMonStreamPayload? payload = null;
        try
        {
            payload = JsonSerializer.Deserialize<PingMonStreamPayload>(e.Data, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (payload is null)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => ApplyStreamPayload(payload));
    }

    private async Task LoadInitialDataAsync()
    {
        if (_services is null || _pageCts is null)
        {
            return;
        }

        try
        {
            Task<PingMonConfig> cfgTask = _services.ApiClient.GetPingMonConfigAsync(_pageCts.Token);
            Task<PingMonStatus> statusTask = _services.ApiClient.GetPingMonStatusAsync(_pageCts.Token);
            await Task.WhenAll(cfgTask, statusTask);

            _currentConfig = cfgTask.Result;
            _eventsSignature = null;
            SyncConfigControls();
            ApplyStatusAndEnsureHistory(statusTask.Result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        catch (ApiException ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ApplyStreamPayload(PingMonStreamPayload payload)
    {
        long nowMs = payload.Status.NowMs > 0
            ? payload.Status.NowMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long trimCutoff = nowMs - PingSeriesBuffer.MaxRetentionMs;

        foreach ((string targetId, List<double[]> samples) in payload.Delta)
        {
            _seriesBuffer.AppendDelta(targetId, samples, trimCutoff);
        }

        _vpnTransitions.AppendChanges(payload.VpnChanges, trimCutoff);
        _seriesBuffer.TrimOlderThan(trimCutoff);
        ApplyStatusAndEnsureHistory(payload.Status);
    }

    private void ApplyStatusAndEnsureHistory(PingMonStatus status)
    {
        _currentStatus = status;

        HashSet<string> activeIds = new(StringComparer.Ordinal);
        foreach (PingMonTargetStatus target in status.Targets)
        {
            activeIds.Add(target.Id);
            if (!_historyLoadedTargets.Contains(target.Id))
            {
                _historyLoadedTargets.Add(target.Id);
                _ = FetchTargetHistoryAsync(target.Id);
            }
        }

        _seriesBuffer.RemoveMissingTargets(activeIds);
        if (activeIds.Count == 0)
        {
            _vpnTransitions.Clear();
        }

        SyncStatusControls();
        RequestRender();
    }

    private async Task FetchTargetHistoryAsync(string targetId)
    {
        if (_services is null || _pageCts is null)
        {
            return;
        }

        try
        {
            long sinceMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - PingSeriesBuffer.MaxRetentionMs;
            PingMonHistoryResponse history = await _services.ApiClient.GetPingMonHistoryAsync(
                targetId,
                sinceMs,
                _pageCts.Token);

            _seriesBuffer.ReplaceHistory(targetId, history.Samples, sinceMs);
            _vpnTransitions.MergeHistory(history.VpnChanges, sinceMs);
            RequestRender();
        }
        catch (OperationCanceledException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        catch (ApiException)
        {
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _lastRunningState = null;
        PopulateStaticDropdowns();
        ApplyLocalizedText();
        SyncStatusControls();
        RequestRender();
    }

    private void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        if (e.PropertyName == nameof(SummaryStore.Summary))
        {
            RequestRender();
        }

        if (e.PropertyName == nameof(SummaryStore.IsConnected))
        {
            UpdateConnectivityState();
            if (_services.SummaryStore.IsConnected)
            {
                _historyLoadedTargets.Clear();
                _ = LoadInitialDataAsync();
            }
        }
    }

    private void PopulateStaticDropdowns()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        _suppressSelectionEvents = true;
        try
        {
            int selectedInterval = _currentConfig?.IntervalMs ?? 1000;
            IntervalComboBox.ItemsSource = new[]
            {
                loc["PingTracer.Interval.500ms"],
                loc["PingTracer.Interval.1s"],
                loc["PingTracer.Interval.2s"],
                loc["PingTracer.Interval.5s"]
            };
            int intervalIdx = Array.IndexOf(IntervalOptionsMs, selectedInterval);
            IntervalComboBox.SelectedIndex = intervalIdx >= 0 ? intervalIdx : 1;

            WindowComboBox.ItemsSource = new[]
            {
                loc["PingTracer.Window.1m"],
                loc["PingTracer.Window.5m"],
                loc["PingTracer.Window.15m"]
            };
            int windowIdx = Array.IndexOf(WindowOptionsMs, _selectedWindowMs);
            WindowComboBox.SelectedIndex = windowIdx >= 0 ? windowIdx : 1;
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        PageTitleText.Text = loc["PingTracer.Title"];
        ExportCsvButtonText.Text = loc["PingTracer.Action.ExportCsv"];
        PresetLabelText.Text = loc["PingTracer.Label.Preset"];
        IntervalLabelText.Text = loc["PingTracer.Label.Interval"];
        WindowLabelText.Text = loc["PingTracer.Label.Window"];
        NewTargetTextBox.PlaceholderText = loc["PingTracer.Label.TargetPlaceholder"];
        PresetNameTextBox.PlaceholderText = loc["PingTracer.Label.PresetNamePlaceholder"];
        AddTargetButton.Content = loc["PingTracer.Action.AddTarget"];
        SavePresetButton.Content = loc["PingTracer.Action.SavePreset"];
        DeletePresetButton.Content = loc["PingTracer.Action.DeletePreset"];
        CopyImageButtonText.Text = loc["PingTracer.Action.CopyImage"];
        SaveImageButtonText.Text = loc["PingTracer.Action.SaveImage"];
        ShowWifiSignalCheckBox.Content = loc["PingTracer.Chart.ShowWifiSignal"];
        ReportContentButtonText.Text = loc["Report.Content.Label"];
        ReportContentFullItem.Text = loc["Report.Content.Full"];
        ReportContentScreenItem.Text = loc["Report.Content.Screen"];
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ChartViewSelector, loc["PingTracer.Chart.ViewLabel"]);
        ChartViewAllItem.Text = loc["PingTracer.Chart.ViewAll"];
        ChartViewSummaryItem.Text = loc["PingTracer.Chart.ViewSummary"];
        SyncViewControls();
        _eventsSignature = null;

        ColTargetText.Text = loc["PingTracer.Table.Target"];
        ColCurrentText.Text = loc["PingTracer.Table.Current"];
        ColAvgText.Text = loc["PingTracer.Table.Average"];
        ColMinText.Text = loc["PingTracer.Table.Min"];
        ColMaxText.Text = loc["PingTracer.Table.Max"];
        ColJitterText.Text = loc["PingTracer.Table.Jitter"];
        ColLossText.Text = loc["PingTracer.Table.Loss"];
    }

    private void UpdateConnectivityState()
    {
        bool connected = _services?.SummaryStore.IsConnected ?? false;
        ToggleRunningButton.IsEnabled = connected;
        ExportCsvButton.IsEnabled = connected;
        PresetComboBox.IsEnabled = connected;
        PresetNameTextBox.IsEnabled = connected;
        SavePresetButton.IsEnabled = connected;
        DeletePresetButton.IsEnabled = connected;
        IntervalComboBox.IsEnabled = connected;
        NewTargetTextBox.IsEnabled = connected;
        AddTargetButton.IsEnabled = connected;
    }

    private void SyncConfigControls()
    {
        if (_currentConfig is null)
        {
            return;
        }

        _suppressSelectionEvents = true;
        try
        {
            List<string> presetNames = _currentConfig.Presets.Select(p => p.Name).ToList();
            PresetComboBox.ItemsSource = presetNames;
            int idx = presetNames.FindIndex(n => string.Equals(n, _currentConfig.ActivePreset, StringComparison.OrdinalIgnoreCase));
            PresetComboBox.SelectedIndex = idx >= 0 ? idx : 0;

            int intervalIdx = Array.IndexOf(IntervalOptionsMs, _currentConfig.IntervalMs);
            if (intervalIdx >= 0)
            {
                IntervalComboBox.SelectedIndex = intervalIdx;
            }
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    private void SyncStatusControls()
    {
        if (_services is null)
        {
            return;
        }

        bool running = _currentStatus?.Running ?? false;
        if (_lastRunningState == running)
        {
            return;
        }

        _lastRunningState = running;
        var loc = _services.Localizer;
        StatusText.Text = running ? loc["PingTracer.Status.Running"] : loc["PingTracer.Status.Stopped"];
        StatusDot.Fill = StatusVisualHelper.GetStateBrush(running ? ProbeStateKind.Healthy : ProbeStateKind.Unknown);
        ToggleRunningButton.Content = running ? loc["PingTracer.Action.Stop"] : loc["PingTracer.Action.Start"];
    }

    private void RenderChartAndTable()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        CultureInfo culture = AppCulture.For(loc);
        long nowMs = _currentStatus?.NowMs > 0
            ? _currentStatus.NowMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long sinceMs = nowMs - _selectedWindowMs;

        IReadOnlyList<PingMonTargetStatus> targets = _currentStatus?.Targets ?? [];
        List<ChartTargetSeries> chartSeries = new(targets.Count);
        List<PingStatsRowSnapshot> statsSnapshots = new(targets.Count);

        for (int i = 0; i < targets.Count; i++)
        {
            PingMonTargetStatus target = targets[i];
            Windows.UI.Color color = LatencyChart.GetColorForTargetIndex(i);
            IReadOnlyList<PingSamplePoint> windowSamples = _seriesBuffer.GetSamples(target.Id, sinceMs);

            string displayName = string.IsNullOrWhiteSpace(target.Display) ? target.Id : target.Display;
            string tableName = TargetHostNames.HostOnly(target);
            chartSeries.Add(new ChartTargetSeries(target.Id, displayName, color, windowSamples, IsGatewayTarget(target)));

            ComputedPingStats stats = windowSamples.Count > 0
                ? PingStatsCalculator.Compute(windowSamples)
                : new ComputedPingStats(
                    target.Stats.Sent,
                    target.Stats.Ok,
                    target.Stats.Failed,
                    target.Stats.LossPct,
                    target.Stats.LastMs,
                    target.Stats.AvgMs,
                    target.Stats.MinMs,
                    target.Stats.MaxMs,
                    target.Stats.JitterMs);

            statsSnapshots.Add(new PingStatsRowSnapshot(
                Id: target.Id,
                ColorIndex: i,
                DisplayName: tableName,
                CurrentText: FormatMs(culture, stats.CurrentMs),
                AvgText: FormatMs(culture, stats.AvgMs),
                MinText: FormatMs(culture, stats.MinMs),
                MaxText: FormatMs(culture, stats.MaxMs),
                JitterText: FormatMs(culture, stats.JitterMs),
                LossText: $"{stats.LossPct.ToString("0.0", culture)}%",
                RemoveAutomationName: $"{loc["PingTracer.Action.RemoveTarget"]} {displayName}",
                IpText: TargetHostNames.SecondaryIp(target) ?? string.Empty));
        }

        _statsTable.Update(statsSnapshots);

        int? liveWifiSignal = _currentStatus?.WifiSignalPercent;
        (IReadOnlyList<IReadOnlyList<WifiSignalPoint>> chartWifiSegments, int? chartLiveWifi, bool canShowWifi) =
            ResolveWifiOverlay(chartSeries, liveWifiSignal, sinceMs, nowMs);

        ShowWifiSignalCheckBox.Visibility = canShowWifi ? Visibility.Visible : Visibility.Collapsed;
        _suppressSelectionEvents = true;
        ShowWifiSignalCheckBox.IsChecked = _showWifiSignal;
        _suppressSelectionEvents = false;
        IReadOnlyList<PingVpnChange> vpnChanges = _vpnTransitions.GetChanges();
        IReadOnlyList<PingVpnMarker> vpnMarkers = PingVpnMarkers.ComputeMarkers(vpnChanges, IntervalMs, sinceMs, nowMs);
        IReadOnlyList<PingVpnSpan> vpnSpans = PingVpnMarkers.ComputeSpans(vpnChanges, IntervalMs, sinceMs, nowMs);

        LatencyChart.UpdateData(
            chartSeries,
            _selectedWindowMs,
            nowMs,
            IntervalMs,
            HighPingLimitMs,
            loc,
            chartWifiSegments,
            chartLiveWifi,
            vpnMarkers,
            vpnSpans);

        RenderSummaryAndEvents(ToTargetSamples(chartSeries), sinceMs, nowMs);
    }

    private (IReadOnlyList<IReadOnlyList<WifiSignalPoint>> Segments, int? LivePercent, bool CanToggle) ResolveWifiOverlay(
        IEnumerable<ChartTargetSeries> series,
        int? liveWifiSignal,
        long sinceMs,
        long nowMs)
    {
        IReadOnlyList<IReadOnlyList<WifiSignalPoint>> allSegments = WifiSignalSeries.ExtractSegments(
            series.Select(s => s.Samples),
            sinceMs,
            nowMs,
            IntervalMs);
        bool hasWifiData = allSegments.Count > 0 || liveWifiSignal.HasValue;
        SummarySnapshot? summary = _services?.SummaryStore.Summary;
        ActiveLinkTimeline? timeline = _services?.SummaryStore.LinkTimeline;

        bool wifiInWindow = hasWifiData && (timeline is not null
            ? timeline.WasSecondaryActiveInWindow(sinceMs, nowMs, summary?.ActiveLink)
            : WifiSignalSeries.IsTrafficOnWifi(summary));

        bool render = WifiSignalSeries.ShouldRenderWifiLane(
            hasWifiData,
            _showWifiSignal,
            timeline,
            sinceMs,
            nowMs,
            summary);

        return render
            ? (allSegments, liveWifiSignal, wifiInWindow)
            : ([], null, wifiInWindow);
    }

    private void ShowWifiSignalCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents || _services is null)
        {
            return;
        }

        _showWifiSignal = ShowWifiSignalCheckBox.IsChecked == true;
        SaveUiState();
        RequestRender();
    }

    private void SaveUiState()
    {
        _services?.WindowStateStore.SavePingTracerState(new PingTracerUiState
        {
            ShowWifiSignal = _showWifiSignal,
            ChartView = PingChartViewSettings.ToValue(_chartView),
            ReportContent = PingChartViewSettings.ToValue(_reportContent)
        });
    }

    private void SyncViewControls()
    {
        bool previous = _suppressSelectionEvents;
        _suppressSelectionEvents = true;
        try
        {
            ChartViewSelector.SelectedItem = _chartView == PingChartViewMode.Summary
                ? ChartViewSummaryItem
                : ChartViewAllItem;
            ReportContentFullItem.IsChecked = _reportContent == PingReportContent.Full;
            ReportContentScreenItem.IsChecked = _reportContent == PingReportContent.SameAsScreen;
        }
        finally
        {
            _suppressSelectionEvents = previous;
        }
    }

    private void ChartViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressSelectionEvents || _services is null)
        {
            return;
        }

        PingChartViewMode next = sender.SelectedItem == ChartViewSummaryItem
            ? PingChartViewMode.Summary
            : PingChartViewMode.AllLines;
        if (next == _chartView)
        {
            return;
        }

        _chartView = next;
        LatencyChart.ViewMode = next;
        SaveUiState();
    }

    private void ReportContentItem_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents || _services is null)
        {
            return;
        }

        _reportContent = ReferenceEquals(sender, ReportContentScreenItem)
            ? PingReportContent.SameAsScreen
            : PingReportContent.Full;
        SaveUiState();
    }

    private void OnFocusRequested(object? sender, string targetId)
    {
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                string? pending = _services?.PingTracerFocus.TakePending();
                ApplyFocusRequest(pending ?? targetId);
            }))
        {
            ApplyFocusRequest(targetId);
        }
    }

    /// <summary>Focuses one target on the chart; the all lines view is needed to see it.</summary>
    private void ApplyFocusRequest(string targetId)
    {
        if (_chartView != PingChartViewMode.AllLines)
        {
            _chartView = PingChartViewMode.AllLines;
            LatencyChart.ViewMode = _chartView;
            SyncViewControls();
            SaveUiState();
        }

        LatencyChart.FocusedTargetId = targetId;
    }

    private long IntervalMs => _currentStatus?.IntervalMs > 0 ? _currentStatus.IntervalMs : 1000;

    private static bool IsGatewayTarget(PingMonTargetStatus target) =>
        string.Equals(target.Id, "gateway", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(target.Name, "gateway", StringComparison.OrdinalIgnoreCase);

    private static PingTargetSamples[] ToTargetSamples(IEnumerable<ChartTargetSeries> series) =>
        series.Select(s => new PingTargetSamples(s.DisplayName, s.Samples, s.IsGateway)).ToArray();

    private void RenderSummaryAndEvents(PingTargetSamples[] targets, long sinceMs, long nowMs)
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        CultureInfo culture = AppCulture.For(loc);
        string Text(string key, params object[] args) => string.Format(culture, loc[key], args);
        string Clock(long ms) => PingTimeAxis.FormatClock(ms, culture);

        PingRtoBreakdown breakdown = PingRtoAnalysis.Analyze(targets, IntervalMs, nowMs);

        ChartTitleText.Text = Text("PingTracer.Summary.Title", Clock(sinceMs), Clock(nowMs));
        SummaryDateText.Text = LatencyReportBuilder.LongDate(
            sinceMs,
            PingTimeAxis.CultureFor(loc.CurrentLanguage, culture));
        SummaryConnectionText.Text = Text(
            "PingTracer.Summary.Connection",
            LatencyReportBuilder.ConnectionName(_services.SummaryStore.Summary, loc));
        SummaryLossText.Text = Text(
            "PingTracer.Summary.Loss",
            PingRtoAnalysis.AverageLossPct(targets).ToString("0.0", culture));
        SummaryRtoText.Text = Text("PingTracer.Summary.Rto", breakdown.AllEvents.Count, breakdown.AllEvents.Sum(ev => ev.Seconds));
        SummaryRtoText.Foreground = breakdown.AllEvents.Count > 0
            ? CriticalBrush()
            : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        IReadOnlyList<PingRtoEvent> visibleEvents = _showAllEvents ? breakdown.AllEvents : breakdown.SignificantEvents;
        int first = _showAllEvents ? 0 : Math.Max(0, visibleEvents.Count - CollapsedEventCount);
        string[][] rows = visibleEvents
            .Skip(first)
            .Select(ev => new[]
            {
                Text("PingTracer.Events.Row", Clock(ev.StartMs), Clock(ev.EndMs), ev.Seconds),
                string.Join(", ", ev.Hosts)
            })
            .ToArray();

        string? emptyNote = !_showAllEvents && visibleEvents.Count == 0 && breakdown.AllEvents.Count > 0
            ? loc["PingTracer.Events.NoneSignificant"]
            : null;
        string? minorNote = !_showAllEvents
            ? LatencyReportBuilder.FormatMinorEventsNote(breakdown.MinorEventCount, loc, culture)
            : null;

        ToggleEventsButton.Visibility = (breakdown.MinorEventCount > 0 || breakdown.AllEvents.Count > CollapsedEventCount)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ToggleEventsButton.Content = _showAllEvents
            ? (breakdown.MinorEventCount > 0 ? loc["PingTracer.Events.ShowSignificant"] : loc["PingTracer.Events.ShowLatest"])
            : Text("PingTracer.Events.ShowAll", breakdown.AllEvents.Count);

        // Rebuilding unchanged rows every second would make the list flicker.
        string signature = $"{ActualTheme}|{emptyNote}|{minorNote}|{string.Join('\n', rows.Select(r => $"{r[0]} {r[1]}"))}";
        if (signature == _eventsSignature)
        {
            return;
        }

        _eventsSignature = signature;
        EventsPanel.Children.Clear();
        Style captionStyle = (Style)Application.Current.Resources["CaptionTextBlockStyle"];
        Brush critical = CriticalBrush();
        Brush muted = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        if (emptyNote is not null)
        {
            EventsPanel.Children.Add(new TextBlock
            {
                Text = emptyNote,
                Style = captionStyle,
                Foreground = muted
            });
        }
        foreach (string[] row in rows)
        {
            WrapRow line = new() { ColumnGap = 10 };
            line.Children.Add(new TextBlock
            {
                Text = row[0],
                Style = captionStyle,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = critical
            });
            line.Children.Add(new TextBlock
            {
                Text = row[1],
                Style = captionStyle,
                TextWrapping = TextWrapping.Wrap
            });
            EventsPanel.Children.Add(line);
        }
        if (minorNote is not null)
        {
            EventsPanel.Children.Add(new TextBlock
            {
                Text = minorNote,
                Style = captionStyle,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private SolidColorBrush CriticalBrush() =>
        new(PingLatencyChart.ToColor(PingChartPalette.Critical(ActualTheme == ElementTheme.Dark)));

    private void ToggleEventsButton_Click(object sender, RoutedEventArgs e)
    {
        _showAllEvents = !_showAllEvents;
        RequestRender();
    }

    private async void CopyImageButton_Click(object sender, RoutedEventArgs e)
    {
        await ExportImageAsync(async (png, _) =>
        {
            await ImageExportHelpers.RetryOnComExceptionAsync(() =>
            {
                png.Seek(0);
                DataPackage package = new();
                package.SetBitmap(RandomAccessStreamReference.CreateFromStream(png));
                Clipboard.SetContent(package);
                // Keeps the image available after the app closes, and before the stream goes away.
                Clipboard.Flush();
            });
            return "PingTracer.Image.Copied";
        });
    }

    private async void SaveImageButton_Click(object sender, RoutedEventArgs e)
    {
        await ExportImageAsync(async (png, fileName) =>
        {
            FileSavePicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = fileName
            };
            picker.FileTypeChoices.Add("PNG", new List<string> { ".png" });
            InitializePicker(picker);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return null;
            }

            using IRandomAccessStream target = await file.OpenAsync(FileAccessMode.ReadWrite);
            target.Size = 0;
            await RandomAccessStream.CopyAsync(png, target);
            await target.FlushAsync();
            return "PingTracer.Image.Saved";
        });
    }

    /// <param name="deliver">Takes the PNG and a file name; returns the success message key, or null if cancelled.</param>
    private async Task ExportImageAsync(Func<IRandomAccessStream, string, Task<string?>> deliver)
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        FeedbackInfoBar.IsOpen = false;
        CopyImageButton.IsEnabled = false;
        SaveImageButton.IsEnabled = false;
        try
        {
            CultureInfo culture = AppCulture.For(loc.CurrentLanguage);
            long nowMs = _currentStatus?.NowMs > 0
                ? _currentStatus.NowMs
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long windowStartMs = nowMs - _selectedWindowMs;
            bool isDark = ActualTheme == ElementTheme.Dark;
            bool fullReport = _reportContent == PingReportContent.Full;

            IReadOnlyList<PingMonTargetStatus> targets = _currentStatus?.Targets ?? Array.Empty<PingMonTargetStatus>();
            // Copied, because new samples keep arriving while the image renders.
            ChartTargetSeries[] series = targets
                .Select((target, i) => new ChartTargetSeries(
                    target.Id,
                    fullReport ? TargetHostNames.HostOnly(target) : (string.IsNullOrWhiteSpace(target.Display) ? target.Id : target.Display),
                    PingLatencyChart.ToColor(PingChartPalette.GetColorForIndex(i, isDark)),
                    _seriesBuffer.GetSamples(target.Id, windowStartMs).ToArray(),
                    IsGatewayTarget(target)))
                .ToArray();
            // The full report starts its time axis at the first sample when the app ran for less than the window.
            long sinceMs = fullReport
                ? PingTimeAxis.ActualStart(series.Select(s => s.Samples), windowStartMs, nowMs)
                : windowStartMs;

            IReadOnlyList<PingVpnChange> vpnChanges = _vpnTransitions.GetChanges();
            (IReadOnlyList<IReadOnlyList<WifiSignalPoint>> reportWifiSegments, int? reportLiveWifi, _) =
                ResolveWifiOverlay(series, _currentStatus?.WifiSignalPercent, sinceMs, nowMs);
            LatencyReportInput reportInput = new(
                ToTargetSamples(series),
                sinceMs,
                nowMs,
                IntervalMs,
                HighPingLimitMs,
                LatencyReportBuilder.ConnectionName(_services.SummaryStore.Summary, loc),
                AppVersion.Of(typeof(PingTracerPage).Assembly),
                DateTimeOffset.Now,
                vpnChanges,
                HasWifiLane: reportWifiSegments.Count > 0);
            LatencyReport BuildReport(int? sigCap = null, int? hostCap = null) => LatencyReportBuilder.Build(
                reportInput,
                loc,
                culture,
                maxSignificantRowsOverride: sigCap,
                maxHostRowsOverride: hostCap);
            IReadOnlyList<PingVpnMarker> reportVpnMarkers = PingVpnMarkers
                .ComputeMarkers(vpnChanges, IntervalMs, sinceMs, nowMs);
            IReadOnlyList<PingVpnSpan> reportVpnSpans = PingVpnMarkers.ComputeSpans(vpnChanges, IntervalMs, sinceMs, nowMs);
            PingChartScene scene = new(
                series,
                sinceMs,
                nowMs,
                IntervalMs,
                HighPingLimitMs,
                string.Format(culture, loc["PingTracer.Chart.Limit"], HighPingLimitMs),
                culture,
                reportWifiSegments,
                reportLiveWifi,
                reportVpnMarkers,
                reportVpnSpans,
                cluster => PingVpnMarkers.FormatClusterLabel(cluster, loc),
                _chartView,
                LatencyChart.FocusedTargetId,
                string.Format(culture, loc["PingTracer.Chart.LimitAbove"], HighPingLimitMs));

            InMemoryRandomAccessStream png;
            string fileName;
            if (fullReport)
            {
                FullReport fullReportData = FullReportBuilder.Build(reportInput, loc, culture);
                fileName = fullReportData.FileName;
                png = await FullReportImage.RenderPngAsync(
                    ReportHost,
                    fullReportData,
                    scene,
                    isDark,
                    cap => FullReportBuilder.Build(reportInput, loc, culture, maxEventRowsOverride: cap));
            }
            else
            {
                LatencyReport report = BuildReport();
                fileName = report.FileName;
                png = await LatencyReportImage.RenderPngAsync(
                    ReportHost,
                    report,
                    scene,
                    isDark,
                    (sigCap, hostCap) => BuildReport(sigCap, hostCap));
            }

            using IRandomAccessStream pngStream = png;
            string? successKey = await deliver(pngStream, fileName);
            if (successKey is not null)
            {
                ShowSuccess(loc[successKey]);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ImageExportHelpers.FormatExceptionDiagnostic(ex));
            ShowError(string.Format(
                AppCulture.For(loc),
                loc["PingTracer.Image.Failed"],
                ImageExportHelpers.FormatExceptionMessage(ex)));
        }
        finally
        {
            CopyImageButton.IsEnabled = true;
            SaveImageButton.IsEnabled = true;
        }
    }

    private void InitializePicker(FileSavePicker picker)
    {
        Window? mainWindow = _services?.WindowManager.MainWindow;
        if (mainWindow is not null)
        {
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(mainWindow));
        }
    }

    private static string FormatMs(CultureInfo culture, double value) =>
        value >= 0 ? $"{value.ToString("0.0", culture)} ms" : "--";

    private void ShowError(string message)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.Severity = InfoBarSeverity.Error;
        FeedbackInfoBar.Title = _services.Localizer["PingTracer.Error.Title"];
        FeedbackInfoBar.Message = message;
        FeedbackInfoBar.IsOpen = true;
    }

    private void ShowSuccess(string message)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.Severity = InfoBarSeverity.Success;
        FeedbackInfoBar.Title = _services.Localizer["PingTracer.Title"];
        FeedbackInfoBar.Message = message;
        FeedbackInfoBar.IsOpen = true;
    }

    private async void ToggleRunningButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        try
        {
            bool running = _currentStatus?.Running ?? false;
            PingMonStatus status = running
                ? await _services.ApiClient.StopPingMonAsync(_pageCts?.Token ?? CancellationToken.None)
                : await _services.ApiClient.StartPingMonAsync(_pageCts?.Token ?? CancellationToken.None);
            ApplyStatusAndEnsureHistory(status);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private async void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || _services is null || _currentConfig is null)
        {
            return;
        }

        if (PresetComboBox.SelectedItem is not string presetName ||
            string.Equals(presetName, _currentConfig.ActivePreset, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentConfig.ActivePreset = presetName;
        await SaveConfigAsync(_currentConfig);
    }

    private async void IntervalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents || _services is null || _currentConfig is null)
        {
            return;
        }

        int idx = IntervalComboBox.SelectedIndex;
        if (idx < 0 || idx >= IntervalOptionsMs.Length)
        {
            return;
        }

        int nextInterval = IntervalOptionsMs[idx];
        if (_currentConfig.IntervalMs == nextInterval)
        {
            return;
        }

        _currentConfig.IntervalMs = nextInterval;
        await SaveConfigAsync(_currentConfig);
    }

    private void WindowComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents)
        {
            return;
        }

        int idx = WindowComboBox.SelectedIndex;
        if (idx >= 0 && idx < WindowOptionsMs.Length)
        {
            _selectedWindowMs = WindowOptionsMs[idx];
            RequestRender();
        }
    }

    private async Task SaveConfigAsync(PingMonConfig updated)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        try
        {
            _currentConfig = await _services.ApiClient.SavePingMonConfigAsync(
                updated,
                _pageCts?.Token ?? CancellationToken.None);
            SyncConfigControls();

            PingMonStatus status = await _services.ApiClient.GetPingMonStatusAsync(
                _pageCts?.Token ?? CancellationToken.None);
            ApplyStatusAndEnsureHistory(status);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void NewTargetTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddTargetButton_Click(sender, new RoutedEventArgs());
        }
    }

    private async void AddTargetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _currentConfig is null)
        {
            return;
        }

        string target = NewTargetTextBox.Text.Trim();
        if (string.IsNullOrEmpty(target))
        {
            ShowError(_services.Localizer["PingTracer.Error.EmptyTarget"]);
            return;
        }

        PingPreset? active = _currentConfig.Presets.FirstOrDefault(
            p => string.Equals(p.Name, _currentConfig.ActivePreset, StringComparison.OrdinalIgnoreCase));
        if (active is null)
        {
            return;
        }

        if (active.Targets.Any(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase)))
        {
            ShowError(_services.Localizer["PingTracer.Error.DuplicateTarget"]);
            return;
        }

        active.Targets.Add(target);
        NewTargetTextBox.Text = string.Empty;
        await SaveConfigAsync(_currentConfig);
    }

    private async void RemoveTargetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _currentConfig is null || sender is not Button btn || btn.Tag is not string targetId)
        {
            return;
        }

        PingPreset? active = _currentConfig.Presets.FirstOrDefault(
            p => string.Equals(p.Name, _currentConfig.ActivePreset, StringComparison.OrdinalIgnoreCase));
        if (active is null)
        {
            return;
        }

        if (active.Targets.Count <= 1)
        {
            ShowError(_services.Localizer["PingTracer.Error.LastTarget"]);
            return;
        }

        active.Targets.RemoveAll(t => string.Equals(t, targetId, StringComparison.OrdinalIgnoreCase));
        await SaveConfigAsync(_currentConfig);
    }

    private async void SavePresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        string name = PresetNameTextBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            ShowError(_services.Localizer["PingTracer.Error.PresetNameRequired"]);
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        try
        {
            _currentConfig = await _services.ApiClient.SavePingMonPresetAsync(
                name,
                targets: null,
                _pageCts?.Token ?? CancellationToken.None);
            PresetNameTextBox.Text = string.Empty;
            SyncConfigControls();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private async void DeletePresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _currentConfig is null)
        {
            return;
        }

        string selected = PresetComboBox.SelectedItem as string ?? _currentConfig.ActivePreset;
        if (string.Equals(selected, "Default", StringComparison.OrdinalIgnoreCase))
        {
            ShowError(_services.Localizer["PingTracer.Error.CannotDeleteDefault"]);
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        try
        {
            _currentConfig = await _services.ApiClient.DeletePingMonPresetAsync(
                selected,
                _pageCts?.Token ?? CancellationToken.None);
            SyncConfigControls();

            PingMonStatus status = await _services.ApiClient.GetPingMonStatusAsync(
                _pageCts?.Token ?? CancellationToken.None);
            ApplyStatusAndEnsureHistory(status);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private async void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        try
        {
            string csvContent = await _services.ApiClient.ExportPingMonCsvAsync(
                _pageCts?.Token ?? CancellationToken.None);

            FileSavePicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"pingmon-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("CSV", [".csv"]);

            InitializePicker(picker);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await FileIO.WriteTextAsync(file, csvContent, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            ShowSuccess(_services.Localizer["PingTracer.Export.Success"]);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }
}
