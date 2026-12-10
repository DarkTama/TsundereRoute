using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Pages.PingTracer;
using TsundereRoute.UI.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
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
    private const double HeaderStackThreshold = 620.0;
    private const double ControlsStackThreshold = 680.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly int[] IntervalOptionsMs = [500, 1000, 2000, 5000];
    private static readonly long[] WindowOptionsMs = [60_000L, 300_000L, 900_000L];

    private readonly PingSeriesBuffer _seriesBuffer = new();
    private readonly PingStatsTableModel<PingStatsRow> _statsTable;
    private readonly Dictionary<int, SolidColorBrush> _swatchBrushes = [];
    private readonly HashSet<string> _historyLoadedTargets = new(StringComparer.Ordinal);

    private AppServices? _services;
    private SseClient? _streamSseClient;
    private PingMonStatus? _currentStatus;
    private PingMonConfig? _currentConfig;
    private CancellationTokenSource? _pageCts;
    private long _selectedWindowMs = 300_000L;
    private bool _suppressSelectionEvents;
    private bool? _lastRunningState;
    private bool? _isHeaderStacked;
    private bool? _isControlsStacked;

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
        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;

        PopulateStaticDropdowns();
        ApplyLocalizedText();
        UpdateConnectivityState();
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
        }

        StopStreamSse();

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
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

        SyncStatusControls();
        RenderChartAndTable();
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
            IReadOnlyList<double[]> history = await _services.ApiClient.GetPingMonHistoryAsync(
                targetId,
                sinceMs,
                _pageCts.Token);

            _seriesBuffer.ReplaceHistory(targetId, history, sinceMs);
            RenderChartAndTable();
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
        RenderChartAndTable();
    }

    private void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null)
        {
            return;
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
        ChartTitleText.Text = loc["PingTracer.Chart.Title"];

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
            chartSeries.Add(new ChartTargetSeries(target.Id, displayName, color, windowSamples));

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
                DisplayName: displayName,
                CurrentText: FormatMs(stats.CurrentMs),
                AvgText: FormatMs(stats.AvgMs),
                MinText: FormatMs(stats.MinMs),
                MaxText: FormatMs(stats.MaxMs),
                JitterText: FormatMs(stats.JitterMs),
                LossText: $"{stats.LossPct.ToString("0.0", CultureInfo.CurrentCulture)}%",
                RemoveAutomationName: $"{loc["PingTracer.Action.RemoveTarget"]} {displayName}"));
        }

        _statsTable.Update(statsSnapshots);

        LatencyChart.UpdateData(
            chartSeries,
            _selectedWindowMs,
            nowMs,
            loc["PingTracer.Chart.LossTimeout"],
            loc["PingTracer.Chart.Empty"]);
    }

    private static string FormatMs(double value) =>
        value >= 0 ? $"{value.ToString("0.0", CultureInfo.CurrentCulture)} ms" : "--";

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
            RenderChartAndTable();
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

            Window? mainWindow = _services.WindowManager.MainWindow;
            if (mainWindow is not null)
            {
                nint hwnd = WindowNative.GetWindowHandle(mainWindow);
                InitializeWithWindow.Initialize(picker, hwnd);
            }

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
